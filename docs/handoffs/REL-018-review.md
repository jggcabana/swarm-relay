# REL-018 review

Verdict: **rework**

Reviewer: independent reviewer-deep pass (did not author REL-018).

## Refs

- Base (main tip): `188402f4ab4c8ab4d712c8826c2cc21fccee19f5` (includes REL-017 merge `4209d66`).
- Head: `b28e29ebf8c8fdd4dcfbba7eca7ef227a3a2caec` (`feat/rel-018-fleet-demo`).
- Recording source commit: `ac32b7456d2a7eca32d0062224cc94edb1ab040e`. `git diff ac32b74 HEAD` touches only `demo/recordings/fleet/**` and `docs/handoffs/REL-018.md`, so the recorded script and commander hashes describe the code at head.
- `git merge-tree --write-tree main HEAD`: clean, tree `740d0485303e24f16c8737508dccd98f6c03ae69`, exit 0.

## Creep check (plan 12)

- The brief, including `out_of_scope` and `expected_diff: 450`, was read before the diff.
- `pwsh -NoProfile -File C:/src/swarm-relay/scripts/check-scope.ps1 -Brief docs/assignments/REL-018.md -Base main`: `scope: PASS (8 paths)`, exit 0. All paths are inside `demo/**`, `tests/Relay.Tests/Demo/**` and `docs/handoffs/REL-018.md`. There are no renames or deletes.
- out_of_scope:
  - `git diff main...HEAD -- src` is empty.
  - The REL-009 recordings are unchanged (the diff of `demo/recordings` excluding `fleet` is empty).
  - There are no Deck changes.
  - No real machines or model calls are involved: the workers are mock, the runtime is labeled "(simulated)" and there is a single localhost relay.
- Diff size: 516 non-recording lines (1511 including the 995 generated recording lines), against an expected 450. That is 1.15x, under the 1.5x threshold, and needs no finding.
- Unrequested behaviour: none found. The 150 s run budget, process ownership cleanup and credential scrubbing are hardening inside the demo, not features.
- Trace, both ways:
  - Forward: every acceptance bullet has a demo beat. Several beats are not pinned by the saved-recording test (see the findings).
  - Reverse: `Loss_validator_rejects_partial_slate_or_no_live_ownership` maps to the lost-slate beat, and `fleet-commander.ps1` maps to the commander-reader topology. No unmapped tests, routes, flags or public types.
- Orchestrator inline edits, verified:
  - `e2bceca`/`ac32b74`: `Worker` adds absent `load/idleWithWork/leaseCapacity/active` as null. This is safe: a null fails the assertion that consumes it, and the waits guard against a null `load`.
  - `b572871`: an env-gated `FLEET_DEBUG` catch print. It is gone at `ac32b74`, the recording source, and the net diff `e31db2e..ac32b74` contains only the normalization.
  - Both edits are in scope.

## Verification (re-run by reviewer)

| Command | Exit | Status |
| --- | --- | --- |
| check-scope.ps1 (above) | 0 | PASS (8 paths) |
| `dotnet build` | 0 | PASS, 0 warnings / 0 errors |
| `dotnet test` | 0 | PASS: Relay.Tests 383/383, Relay.Board.Tests 4/4 |
| `gitleaks dir demo/recordings/fleet --redact --no-banner` | 0 | PASS, no leaks (~105.8 KB) |
| `git merge-tree --write-tree main HEAD` | 0 | PASS, clean |
| `git diff --check main...HEAD` | 0 | PASS |
| `pwsh ./demo/run-fleet-demo.ps1` | n/a | NOT-RUN by instruction: it rewrites recordings and needs a clean tree. Judged from the saved recording. |
| `pwsh ./demo/run-demo.ps1` | n/a | NOT-RUN by instruction. The REL-009 recording is byte-identical to main. |

Credentials:
- No `synthetic-enrollment`, `Bearer`, operator bearer or `relay-worker-<hex>` token appears in any of the three recording files.
- The runner refuses to write if any registered token or bearer appears (`demo/run-fleet-demo.ps1:250-251`).

## Beat-by-beat judgement of the saved recording

The underlying run is genuine. I checked it for the REL-009 vacuity patterns, and the live run avoids them.

- **Lost machine heartbeats.** `fleet-one Stall` renews its three leases on every heartbeat. Expiry moves from 19.26 to 20.31 to 21.38 (seq 11-13, 14, 29). The kill is at 10.035, and the leases expire at 21.998 (seq 74-79), only after renewals stop. This is a real loss, not a stall that would have expired anyway.
- **Exhaustion queue.** Exhaustion is checked against a non-empty queue. `idle-1..3` are created (seq 137-139) while `fleet-one` is alive and heartbeating `exhausted: true` (seq 140, 142), and none of them is assigned until `fleet-two` starts (seq 146).

What follows is whether the saved artifacts and `FleetRecordingTests` prove each beat.

| # | Beat | Recording evidence | Pinned by test? |
| --- | --- | --- | --- |
| 1 | Import once, re-run zero | 6 `TaskCreated` (seq 1-6) and two Board runs in `commands` before any machine. The import counts (6, then 0) are not saved. | Partial: `TaskCreated == 12` total. |
| 2 | Slates fill, sub-agents visible | Heartbeats at seq 14/29/31 have `activeSubagents 3`, and provenance `fullLoads` has both workers at 3/3/3. | **No.** `fullLoads` and the heartbeat loads are never asserted. |
| 3 | Outcomes written back to board | Only `TaskCompleted` with head and verification. The board directory is deleted with the run directory (`run-fleet-demo.ps1:273`), and no board state is saved. | **No.** Only the transcript PASS line. |
| 4 | STATUS and QUESTION acked by commander | QUESTION seq 16-18 acked at seq 19-21; STATUS seq 52-56 acked at seq 57-59. | Yes, but vacuous for QUESTION (finding 3). |
| 5 | Stale result fenced; whole slate requeues elsewhere, higher fences | Expired, requeued and reassigned to fleet-two at fence 2 > 1; `ResultRejected stale-attempt` (seq 112). | Yes, mostly. It does not pin renewal (finding 4), and the rejection comes after the replacement completed (finding 2). |
| 6 | Exhausted controller drains | `WorkerStateChanged exhausted` seq 127, 3x `TaskFailed` seq 128-132, nothing claimed while alive. | **No.** None of these is asserted. |
| 7 | idle-with-work flagged | Seq 149 has 0 active / 3 assigned with renewals. Provenance `idleLoad.idleWithWork = true`. | Yes (`assignedTasks == 3`, flag true). |
| 8 | Restart restores tasks, leases, messages | `before.lastSequence == after.lastSequence == 157`; probe QUESTION seq 157 acked at seq 158, after the restart. Leases are saved only before the restart. | Partial: watermark and tasks only. Leases and message persistence are not asserted; post-restart leases are not recorded. |
| 9 | Label "simulated machines on one host" | Provenance `label` and the transcript. | Yes. |
| 10 | Provenance complete | Source commit, `sourceWorktreeDirty=false` (enforced by the clean-tree gate at :10-11), script, commander and events SHA-256. | Yes. The hashes are re-computed from the saved files, so the test checks the saved recording rather than re-deriving it. |

## Findings (ranked)

1. **P2 (rework): the saved-recording test does not pin beats 2, 3 and 6, and pins only part of beat 8. Asserted is not tested.** `tests/Relay.Tests/Demo/FleetRecordingTests.cs:21-48`
   - It never reads `fullLoads` or any heartbeat `load`.
   - It never checks `WorkerStateChanged exhausted`, the three `TaskFailed`, or the absence of any `TaskAssigned` to `synthetic-machine-fleet-one` between the exhausted state change and that machine's last heartbeat while `idle-*` tasks exist.
   - It never checks that the pending message (`restart.pendingMessageId`) was sent at or before `before.lastSequence` and acknowledged after it.
   - It never checks restart lease identity.
   - A recording with those beats missing would still pass. Add these event-based assertions. They all have evidence in `events.jsonl` and provenance today.

2. **P2 (rework): the stale result is fenced only after the replacement attempt completed, not "while" the slate requeues.**
   - The runner waits for every task to be `completed` (`demo/run-fleet-demo.ps1:168`) before posting the late result (`:181`). In the recording, work-1 completes at seq 105, and the result is rejected at seq 112.
   - That proves an expired attempt cannot complete a finished task. It does not prove the property that matters: a lower fence is rejected while a higher-fence attempt holds a live lease. That race is the one where a lost update would happen.
   - The test (`FleetRecordingTests.cs:78-80`) accepts any `stale-attempt` on a lost attempt, at any sequence.
   - Fix: post the stale result after the replacement `TaskAssigned` and before its `TaskCompleted`. Assert in the test that assigned(replacement).sequence < rejected.sequence < completed(replacement).sequence. Optionally also assert that the replacement still completes with fence 2 afterwards.

3. **P2 (rework): the QUESTION acknowledgement check is vacuous.** `FleetRecordingTests.cs:34-38`
   - The restart persistence probe (seq 157) is a QUESTION to `commander`. The runner posts it with the operator bearer and acks it itself (`run-fleet-demo.ps1:217,231`), not the commander reader.
   - If the controllers sent no QUESTION at all, the test would still pass on that probe.
   - Fix: require the QUESTION and STATUS senders to be fleet controllers (`senderId` fleet-one or fleet-two), and exclude `restart.pendingMessageId`.
   - Related point: acks from the commander reader and from the runner are indistinguishable in the events (same operator principal, `machineId: commander`), and the commander receipt is deleted with the run directory. Saving the receipt into provenance would make "reached the separate reader" checkable.

4. **P2: the loss validator does not pin the "live, renewing lease at kill" property that separates a loss from a stall.** `FleetRecordingTests.cs:66`
   - It checks only `expiresAt > processExitedAt`. If Stall stopped heartbeating (the REL-009 Hang defect), `lostAttempts.expiresAt` would equal the original `TaskAssigned` expiry (19.26) and still be later than the kill (10.03), so the test would pass.
   - Fix: require `lostAttempts[i].expiresAt` to be later than the original `TaskAssigned.payload.expiresAt` for each attempt, which proves a renewal happened. Also require a `HeartbeatReceived` from the lost machine whose `renewals` contains that lease.
   - The synthetic mutation test should get a matching "no renewal" mutation.

5. **P2: board write-back (beat 3) and import counts (beat 1) leave no saved evidence.**
   - The runner checks board files live (`run-fleet-demo.ps1:184-188`), then deletes the run directory (`:273`). The Board CLI's "Imported N item(s)." outputs are not kept either.
   - Deck replays this recording, so persist the final board item states (id, state, headCommit, verification status) and the per-sync import counts into provenance, and assert them in the test.

6. **P3: the handoff header and verification table are stale.**
   - `docs/handoffs/REL-018.md:3-6` still says `STATUS: PARTIAL` with head `b2ef90d` (pre-edit), and the table still lists the sandbox FAIL and NOT-RUN rows.
   - Only the appended "Orchestrator update" paragraph reflects the real state.
   - Update the status, head, recording source and the gate rows when reworking.

7. **P3: ack attribution.** `demo/fleet-commander.ps1` and the runner share one operator principal. This is not a correctness defect for the demo (acks are per messageId, and the reader resets on a stream change), but it is the root cause of finding 3. A distinct synthetic commander principal would remove the ambiguity. That needs only config in the runner, no src change.

There are no P1 findings: no scope breach, no out_of_scope work, no src change, no REL-009 recording change, and no credential in the recordings.

## Verdict

**rework.** The live run is genuine and non-vacuous: real renewing leases at kill, exhaustion against a non-empty queue, a real restart watermark. Provenance is complete, and scope and secrets are clean.

The recording test is the durable proof Deck will rely on, and it leaves beats 2, 3 and 6 and parts of 8 unasserted, accepts a QUESTION the runner sent to itself, and does not pin lease renewal. The stale-result beat also misses the concurrent case the brief's "while" calls for.

Rework is confined to `demo/run-fleet-demo.ps1` (ordering of the late result, and saving board, import and receipt evidence), `tests/Relay.Tests/Demo/FleetRecordingTests.cs` and a re-record from a clean tree. No src change is needed.
