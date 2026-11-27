# REL-018 review (round 2)

Verdict: **accept**

Reviewer: independent re-review (did not author REL-018). The live demos were not re-run, by instruction. This verdict is judged from the saved recording, the tests and the scripts at head.

## Refs

- Base: `main` = `114f141307f791712c55fb9ff546bd3a6c44bc54`. Main has advanced since round 1 (`188402f`).
- Round-1 head: `b28e29ebf8c8fdd4dcfbba7eca7ef227a3a2caec`, reviewed in `docs/handoffs/REL-018-review.md`.
- Rework commit: `ddc9d696f9ba288a6d93e81e2269d7f0a7cbd07f`.
- Head: `0485e4f0d66433b4a8e9896fdbe4acd506e7e0ca`. It re-records the demo from `ddc9d69`. Provenance has `sourceCommit = ddc9d69` and `sourceWorktreeDirty = false`. The test re-hashes the script and commander files at head, and the hashes match, so the recording describes the code under review.
- `git merge-tree --write-tree main HEAD`: clean, tree `adefc8d45dd053fbd948406e78f629af034110f6`, exit 0.

## Creep check (plan 12)

- I read the brief, including `out_of_scope` and `expected_diff: 450`, and the round-1 review before the diff.
- `check-scope.ps1 -Brief docs/assignments/REL-018.md -Base main`: `scope: PASS (9 paths)`, exit 0. `docs/handoffs/REL-018-review.md` is exempt.
- out_of_scope:
  - `git diff main...HEAD -- src` is empty.
  - The non-fleet `demo/recordings` are unchanged against main.
  - There are no Deck changes.
  - All workers are mock, on one localhost relay.
- Diff size: 590 non-recording lines, excluding the review file (runner 288, test 182, handoff 59, FLEET.md 31, commander 30). That is 1.31x the expected 450, under 1.5x, and the handoff reports it as 585. No finding.
- Unrequested behaviour: none.
  - The rework adds the `fleetReader` operator principal, the `-TickMs` parameter (used for fleet-two at 3000 ms) and extra provenance fields.
  - Each traces to a round-1 finding: P2-3 (principal), P2-2 (tick) and P2-1/P2-5 (provenance).
- Trace, both ways:
  - Forward: every acceptance-2 beat now has a saved-recording assertion.
  - Reverse: the new assertions and the new loss-validator mutations (missing renewal, unextended expiry, late rejection) map to acceptance 2. Reader identity and tick speed map to acceptance 1 and 2. Nothing is unmapped.

## Verification (re-run by reviewer)

| Command | Exit | Status |
| --- | --- | --- |
| `check-scope.ps1` (above) | 0 | PASS (9 paths) |
| `dotnet build` | 0 | PASS, 0 warnings / 0 errors |
| `dotnet test` | 0 | PASS: Relay.Tests 383/383, Relay.Board.Tests 4/4 |
| `gitleaks dir demo/recordings/fleet --redact --no-banner` | 0 | PASS, no leaks (~118 KB) |
| `git merge-tree --write-tree main HEAD` | 0 | PASS, clean |
| `git diff --check main...HEAD` | 0 | PASS |
| `pwsh ./demo/run-fleet-demo.ps1` and `run-demo.ps1` | n/a | NOT-RUN, by instruction. The REL-009 recording is unchanged against main. |

Credentials:
- `synthetic-fleet-operator-only`, `synthetic-fleet-reader-only`, `Bearer`, `relay-worker-<hex>` and `token`/`authorization`/`tokenHash` keys appear in none of the three recording files. The only matches are `fencingToken` fields.
- The reader receipt saved under `provenance.reader` holds only messageId, type, senderId and the ack response (messageId, recipientId, acknowledgedAt).
- The test now also asserts that the reader bearer is absent (`FleetRecordingTests.cs:105`).

## Round-1 findings, verified against the saved recording

### P2-1: every beat asserted from saved files (closed)

Each new assertion was checked against `events.jsonl` and `provenance.json`. None of them is vacuous. Each matches concrete data that would be missing in a broken run.

- **Import.** `importCounts = [6,0,0,3,3,0]`, and the test pins the first two as 6 then 0. The runner records the expected count only after asserting that the Board CLI stdout equals `Imported N item(s).` (`run-fleet-demo.ps1:108-109`).
- **Slates.**
  - `fullLoads` holds both workers, with capacity 3 and a 3/3/3 load.
  - A `HeartbeatReceived` with a full load exists for fleet-one (seq 14, 29, 31, 33) and for fleet-two (seq 35 onward).
  - The `machineId` values in the saved worker views match the event machine IDs, so the `Contains` is not trivially false or true.
- **Board write-back.** `boardItems` are read from the live board files before the run directory is deleted. work-1 to work-6 are each `Done` with head `a*40` and a single PASS verification. exhaust-* are `Failed` and idle-* are `InProgress`, which is consistent.
- **Exhaustion.**
  - `WorkerStateChanged exhausted` appears exactly once (seq 117).
  - The three `TaskFailed` events for exhaust-1 to exhaust-3 come after it (118, 120, 122).
  - idle-1 to idle-3 are created after it (127-129).
  - Exhausted heartbeats from fleet-one follow the queue (130, 132).
  - There is no `TaskAssigned` to `synthetic-machine-fleet-one` after seq 117. The machine-ID format matches the real events (seq 112-114 use it), so the `DoesNotContain` is not vacuous.
- **Restart.**
  - The stream and watermark are equal (147), and the tasks are byte-equal.
  - The three leases match before and after on attemptId, workerId, fencingToken, expiresAt and state. They are all `leased`, expiring at 14:02:13.44, which is later than `after.asOf` 14:02:02.63.
  - The probe message is sent at seq 147 (at or before the watermark) and acked at seq 148 (after it), with no earlier ack.

### P2-2: late result fenced while the higher-fence replacement is live (closed)

- In the recording, the replacement for work-1 is `TaskAssigned` to fleet-two at seq 73 (expiry 14:01:54.07). The lost attempt's `ResultRejected stale-attempt` follows at seq 76 (14:01:42.155). The replacement's `TaskCompleted` comes at seq 97.
- At runtime, the runner waits until `attempts[1].state` is `leased`, posts the stale result, and asserts that `attempts[1]` is still `leased` afterwards (`run-fleet-demo.ps1:174-180`).
- The test requires that the replacement assigned sequence is less than the rejected sequence, which is less than the replacement completed sequence, and that the replacement completes (`FleetRecordingTests.cs:138-145`).
- A new mutation that moves the rejection after completion must throw, and the test passes, so it does.
- The 3 s tick on fleet-two gives a window of about 12 s, so this is a real concurrent race, not a post-completion replay.

### P2-3: attributable acks, probe excluded, separate principal (closed)

- The QUESTION and STATUS checks now require `senderId` to be fleet-one or fleet-two, and exclude `restart.pendingMessageId` (the seq-147 probe, with sender `commander`).
- In the recording, the QUESTIONs come from fleet-one (16-18) and fleet-two (141-143), and the STATUS messages from both.
- Each matched ack must also appear in the reader receipt with the same `senderId`, and with an `acknowledgedAt` equal to the `MessageAcknowledged` event timestamp. Only the process that received the ack HTTP response holds that value.
- The reader runs with the distinct `fleetReader` bearer (`run-fleet-demo.ps1:32,153`). The receipt `processId` matches the `readerProcessId` saved by the runner.

### P2-4: loss requires renewal (closed)

- The validator now requires that each lost lease expiry is later than the original `TaskAssigned.payload.expiresAt`, and that a pre-kill `HeartbeatReceived` from the same machine renewed that exact lease to that exact expiry.
- In the recording, the original expiry is 14:01:36.92. It is renewed at seq 33 (14:01:29.29, before the kill at 14:01:29.73) to 14:01:41.29, and it expires at seq 65 (14:01:42.04).
- The missing-heartbeat and unextended-expiry mutations both throw.
- The runner also asserts the renewal live (`run-fleet-demo.ps1:170`).

### Round-1 finding 5: board write-back and import evidence saved (closed)

Both are now covered under P2-1 above.

### P3: handoff updated (partly closed; see finding 1)

### P3: separate reader principal (closed)

The reader runs with its own principal (P2-3 above).

## Findings (ranked)

1. **P3: the handoff header and verification table are stale again.** `docs/handoffs/REL-018.md:3-6` and `:28-36`
   - The header still says `STATUS: PARTIAL`, with "orchestrator must re-record".
   - Head is listed as `6d8a83f` with "edits uncommitted".
   - The table still lists the sandbox `dotnet build` and `dotnet test` FAIL rows, and NOT-RUN rows for the full fleet test and gitleaks.
   - Only the appended "Orchestrator update (round 2)" paragraph (`:59`) reflects the real state: recorded from `ddc9d69`, 10/10 beats, gitleaks clean, 383/383 and 4/4.
   - Fix this when the orchestrator finalizes. It does not block merge.
2. **P3: the reader principal label is self-declared.** `demo/fleet-commander.ps1:24`
   - The `principal = fleetReader` value is a literal written by the reader script. The relay maps every operator actor to `commander` in events, as the handoff notes.
   - Attribution therefore rests on the distinct bearer config and the `acknowledgedAt` binding, not on server-side evidence.
   - That is adequate without a src change. A future contract could record the operator principal on `MessageAcknowledged` (proposal-level, not this brief).
3. **P3: the P2-2 liveness bound uses the replacement final renewed expiry.** `FleetRecordingTests.cs:142-143`
   - It uses `recoveredAttempts[].expiresAt` (14:02:06, read after completion) rather than the expiry in effect at the rejection.
   - The sequence ordering (assigned, then rejected, then completed, with the replacement completing) already proves that the higher fence was live. Comparing against the replacement `TaskAssigned.payload.expiresAt` (14:01:54) would be tighter.
   - Optional.

There are no P1 or P2 findings:
- no scope breach and no out_of_scope work;
- no src change and no REL-009 recording change;
- no credentials in the recordings;
- every beat is pinned by a non-vacuous assertion on the saved files.

The exhaustion and restart assertions have no synthetic negative mutations of their own. They are direct equality and ordering checks on the saved recording, and I confirmed each against concrete event data, so this is not a finding.

## Verdict

**accept.** All four round-1 P2s and the evidence gap in round-1 finding 5 are closed. Each closure is backed by concrete recorded events and pinned by assertions or mutations that fail when the property is missing:
- the stale fence is rejected during the live higher-fence lease;
- renewal before the kill;
- attributable controller-sent acks;
- exhaustion against queued work;
- restart lease and message identity;
- the board end state.

Gates re-run clean. The remaining P3s are housekeeping and optional tightening.
