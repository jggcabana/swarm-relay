# REL-009 review (independent, deep: failure-recovery)

Verdict: **Rework** (two P2 findings; no P1)

- Base: `main` = `e41c2c305c06fd6d762407571a2d2584ab10f101`
- Head: `6eb69557bb3d632dd32963697fa1c1386f2cd79c` (`feat/rel-009-recovery-demo`). Commits are `634339c` (scope), `f6740e2` (worker: runner, tests, README, handoff) and `6eb6955` (orchestrator: recordings, NOW.md).
- `git merge-tree --write-tree main HEAD` gives tree `411080dead8bbae7c44e1574e86c8c0a140afda3`, exit 0, with no conflicts.
- Changed paths (`git diff --name-status main...HEAD`): all are additions except `M NOW.md`. Every path except `NOW.md` is inside `write_paths` (`demo/**`, `tests/Relay.Tests/Demo/**`, `docs/handoffs/REL-009.md`). `NOW.md` is the orchestrator decision log, edited in the orchestrator commit. That is acceptable, but it is outside the brief. There are no renames or deletes, and nothing changed under `src/`.
- The changed lines at head match the handoff. The runner, the tests and the README are as described. Recordings came from `f6740e2`, and between `f6740e2` and HEAD only the recordings and `NOW.md` changed.

## Verification (re-run by reviewer; PATH reloaded from Machine+User)

| Leg | Result | Evidence |
| --- | --- | --- |
| `dotnet build` | PASS | exit 0, 0 warnings, 0 errors |
| `dotnet test` | PASS | exit 0, 181 passed, 0 failed, 0 skipped. The saved-recording test ran and did not skip. |
| `git diff --check main...HEAD` | PASS | exit 0, no output |
| `git diff --name-only main...HEAD` | PASS | 9 paths, as listed above |
| `git merge-tree --write-tree main HEAD` | PASS | exit 0, clean tree `411080d` |
| `pwsh ./scripts/sync-skills.ps1 -Check` | PASS | "Skill copies match.", exit 0 |
| `gitleaks git --redact --no-banner --ignore-gitleaks-allow --log-opts=--all .` | PASS | 70 commits, no leaks found, exit 0 |
| `pwsh ./demo/run-demo.ps1` | NOT-RUN | The caller instructed no re-run because it binds 5080. I inspected `demo/recordings/transcript.md`: 11 PASS beats plus the console-only credential-scan line, 20.6 s. |
| Provenance hash cross-check | PASS | `git show f6740e2:demo/run-demo.ps1` SHA-256 is `b80a8960...c6f3`, which equals the working file and `provenance.scriptSha256`. `events.jsonl` SHA-256 is `2838ea16...acc`, which equals `eventsSha256`. `sourceCommit` is `f6740e2` with `sourceWorktreeDirty=false`. |

## Findings

### P2-1 The process-loss beat does not show that the kill caused recovery
`demo/run-demo.ps1:155` starts the lease owner with the `Hang` behaviour. In `src/Relay.Worker/MockWorker.cs:69-72`, `Hang` returns before sending any heartbeat, so it "stops progress and liveness". The recording confirms this: mock-one sends no renewal for `loss` (events 6 to 27). The lease expires at its TTL (`expiresAt` 03:46:20.57, `TaskLeaseExpired` at seq 27) whether or not the process is killed. So lines 165-172 would pass exactly the same with `Stop-Owned $one` deleted. The "Killed mock-one" beat (line 166) records an action, not an effect, and "process loss leads to expiry and reassignment" is asserted but not proven.

Fix:
- Use a liveness-preserving behaviour such as `Stall`. It heartbeats with a lease proof and never progresses (`MockWorker.cs:79,107`).
- Before the kill, assert that the `loss` lease was renewed at least once, with `expiresAt` later than the original grant.
- After the kill, assert that expiry follows within TTL plus the sweep interval.
- Re-record, and make `RecordingTests` require a `HeartbeatReceived` renewal for the first `loss` attempt before its `TaskLeaseExpired`.

### P2-2 The real-worker exhaustion "stopped acquiring" check passes vacuously
At `demo/run-demo.ps1:210` the `204` acquire runs when no task is queued. `loss`, `parallel` and `protocol` are completed, and `usage-exhaustion` is terminally failed (`retryable:false`, seq 59). The `204` would be returned for an online worker too, so the claim on line 211 is untested. The later beat at lines 225-227 does show that exhaustion blocks an eligible queued task (`after-restart`). However, that exhaustion comes from a heartbeat sent by the harness itself (seq 69, `simulated:false`), not from the real worker. Fix: submit an eligible task before line 210, assert `204`, and then assert that the same task is acquired after clearing.

### P3 findings
- P3-1 **Late result is not sent by the killed worker** (`demo/run-demo.ps1:176-184`). The late result is replayed by the harness under a freshly re-registered mock-one token, using the retired lease and fence. This is valid fault injection, and the response is `stale-attempt` from `IsLive` (`src/Relay.Controller/Leases/LeaseStore.Reports.cs:200`), which checks liveness and fence together. But the transcript says "from the killed worker" (line 184), which overstates it. Reword the transcript line. Unit coverage of a wrong fence against a live attempt, using `FakeTimeProvider`, already exists (`tests/Relay.Tests/Leases/LeaseLifecycleTests.Reports.cs:12-14`), so this is not a gap.
- P3-2 **Provenance does not bind the binaries** (`demo/run-demo.ps1:22-23,134`). The runner uses whatever Debug DLLs exist and never builds or hashes them. This run is safe because `src/` is unchanged from `main` to `f6740e2`, but provenance cannot prove it. Add the SHA-256 of the controller and worker DLLs to provenance, or run `dotnet build` first.
- P3-3 **Cleanup is not robust** (`demo/run-demo.ps1:290-296`). If one `Stop-Owned` throws, for example on a `WaitForExit(5000)` timeout, the rest of the loop and the run-directory removal are skipped, which can leave a child holding 5080. The deletion itself is safe: the absolute path is prefix-checked against `demo/.runs/` and uses `-LiteralPath`. Wrap each stop in its own try/catch.
- P3-4 **Port check race** (`demo/run-demo.ps1:136-141`). The probe-then-bind check can race with another listener. Low impact, because readiness also requires the owned controller to stay alive (line 106), although a foreign `/ready` could still answer.
- P3-5 **Restart beat not checked against the recording** (`tests/Relay.Tests/Demo/RecordingTests.cs`). The test does not tie the first `loss` attempt to its `TaskLeaseExpired`, or the `stale-attempt` rejection to that retired attempt. The restart beat is checked only by a transcript string and the command list. The test also silently skips if the recordings are deleted (lines 18-19). Consider failing when `provenance.json` exists without `events.jsonl`.
- P3-6 **Stale handoff** (`docs/handoffs/REL-009.md`). It still says `STATUS: PARTIAL`, lists the demo, test and diff-check legs as NOT-RUN, and has no head hash for the recording commit. Update it when the rework lands.

## Credential scan and sanitisation
The scan is sound for this scope.
- It checks the operator bearer, both enrollment bearers and every harness-obtained worker token.
- It checks the issued-token shape `relay-worker-[0-9a-f]{64}`, which matches `BearerCredentials.IssueWorkerToken`. This covers tokens the worker processes obtained themselves.
- It checks credential property names in all three outputs before any write.
- Workers inherit no secrets, because the configuration is applied only to the controller `ProcessStartInfo` (lines 63-65).
- The recordings contain only synthetic IDs, a placeholder commit of `a` repeated 40 times, and summaries. There are no paths or child output.
- gitleaks is clean, and the test re-checks the committed files.

## Event shapes for SwarmDeck replay (vs `docs/contracts/event-v0.1.md`)
All 89 envelopes pass `EventCursor`/`EventValidation`, and every type and field is documented. The contract allows the following, but SwarmDeck must handle them:
- **No `TaskStarted` on some tasks.** `protocol` and `drain-active` go from `TaskAssigned` straight to `TaskCompleted` with no `TaskStarted` (seq 49-51, 63-67).
- **Harness heartbeats.** These have `simulated:false` and no resource samples (seq 60, 66, 69, 72), so the flag describes absent samples, not a real host.
- **`ResultRejected` on a superseded attempt.** It arrives after that attempt's `TaskLeaseExpired` (seq 47) and must be treated as historical.
- **No event for controller restart or worker death.** Killed workers get no `offline`/`MachineDisconnected` event; offline must be derived from heartbeat age on a replay clock. mock-two ends `paused`.
- **Both workers share `machineId` `synthetic-machine`.** Agent identity is the distinguishing key.
- **Timestamp format.** Timestamps carry 7 fractional digits, and some `UsageReported` intervals are only milliseconds long (seq 5, 54, 75).

## Deferral of worker retry and CLI flags
This is acceptable for a demo. The brief requires a controller restart and a worker restart, not survival through an outage. The README (final paragraph) and `NOW.md` state the limitation, and the runner stops workers before restarting the controller. The deferral is logged and reversible.

## Reasons for verdict
The harness is real: it starts the actual controller and worker DLLs, and the two processes have independent per-worker enrollments, worker IDs and agent IDs. The idempotency, stale-base, drain, restart and fence-retirement assertions are not vacuous.

However, two acceptance beats ("process loss" and the real worker exhaustion gating) would pass without the behaviour they claim to show. For a failure-recovery assignment, an asserted but unproven property requires rework. Fix P2-1 and P2-2, re-record, and update the handoff. The P3s are optional.
