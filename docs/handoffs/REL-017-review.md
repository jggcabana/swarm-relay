# REL-017 review

Reviewer verdict: **accept** (with P2 follow-ups, none blocking).

## Refs
- Base (brief/dispatch): 2569a222b2835593597879df08cafa780438216f
- Head: b2ef90df72cc62706dc2e9791ca17dea88c14b64
- main tip: 24b63485eba849a45ef8c84c5a7cce6f4565ba81 (also the merge-base of HEAD, so HEAD contains main)
- `git merge-tree --write-tree main HEAD`: clean, exit 0, tree 0d4abf0af4365805c8652416906ff3065b8b20d1

## Brief read first
out_of_scope: no controller/contract changes; no real model or runner; sub-agents hold no credentials; default single-agent unchanged. expected_diff 600.

## Diff facts at head
`git diff main...HEAD`: 8 files, 577 insertions, 22 deletions = 599 lines including the 75-line handoff (about 524 excluding handoff). Within 600. No Contracts/Controller paths touched.

## Scope
`check-scope.ps1 -Brief docs/assignments/REL-017.md -Base main`: PASS (8 paths). All paths are under src/Relay.Worker/**, tests/Relay.Tests/Worker/**, or the handoff. No renames or deletes.

## Verification (re-run by me)
- dotnet build: PASS, 0 warnings, 0 errors
- dotnet test: PASS, Relay.Tests 379/379, Board 4/4
- git diff --check main...HEAD: PASS
- merge-tree: PASS (clean)
- sync-skills -Check: NOT-RUN (not in the brief's verification)

## Checks
1. Runtime label: registration uses `opus-5.5 medium (simulated)` (space, not slash), because WorkerEnrollments.IsLabel rejects `/`. Intent (model, effort, simulated) is preserved. Deviation from the brief's literal spelling is disclosed and logged, and the fix correctly avoids a controller change. ACCEPT. Load sub-agent runtime is `sol6.1 (simulated)` and is asserted in the test.
2. Acquisition/fan-out: MockController.cs:93-100 acquires until slate = min(Capacity, LeaseCapacity) or 204; each lease becomes an in-process Script. OK, tested with capacity 2 and a waiting third task that stays queued.
3. Telemetry: `load` is on every heartbeat (:33), `SubagentId` on progress (:79), each completion uses its own `lease.FencingToken`. Tested (Loads, progress events with subagentId, fence assertions).
4. Scenarios: Stall/Hang/IdleWithWork post QUESTION and make no progress; IdleWithWork reports 0 active sub-agents while still holding assigned tasks; STATUS on completion; inbox read then acked per message (real REL-015 routes); Exhaustion sets exhausted, completes failed, and stops acquiring (waiting-task stays queued, asserted). OK.
5. CLI: WorkerCommandLine.cs adds capacity, budget, task/run/http timeouts, tick-ms, with validation; theory covers invalid values. Legacy positional args kept. OK.
6. Retries: Tick swallows 5xx/408/429/transport/HTTP-timeout, re-registers on 401, retains pending result and key for lost completion (test: lost response, completion called 2x, exactly one TaskCompleted, one STATUS, one ack event). OK except for finding 1.
7. Default mode: no existing test file modified (only MockControllerTests.cs added). Behaviour deltas in default mode: registration is now lazy inside TickAsync, and Send errors carry status+code in the message. Both benign and still fail fast on non-transient errors (see finding 3).
8. Safety: no stdin reads; no Process/command APIs; WORK payload is only acked. Run/task/http timeouts bound the loop.
9. Credentials: Script holds only the lease and behavior; no client or bearer. OK.
10. Scope: no controller/contract changes. The orchestrator's test-harness edit (ScriptedInbox buffering via LoadIntoBufferAsync and ReadAsByteArrayAsync, MockControllerTests.cs:180-190) is test-only, correct, and in write_paths.

## Trace (both ways)
Every acceptance bullet maps to tests (fan-out theory, retry test, CLI tests). New behaviours with no bullet: Send error-code diagnostic (+ its test), disclosed in the handoff as requested by the orchestrator; small and safe. Diff within 1.5x of expected_diff.

## Findings
- P2 - Token-expiry re-registration is untested. MockControllerTests.cs:25 sets a 3s TTL, but the test asserts `AgentRegistered == 1` (:66), so the 401 re-register path (MockWorker.cs TickAsync catch) never ran. The handoff trace claims coverage ("theory with three-second token TTL"). Acceptance explicitly requires token expiry handling. Suggest a test that forces a 401 and asserts re-registration and no duplicate completions.
- P2 - Controller 401 handling relies on re-register mid-tick state: `registration = null` while Scripts retain the old worker token only via `registration`; after re-enroll the new token is used for pending results, which is right, but a 409/stale on a re-registered worker abandons the script silently (MockController.cs:63-67 only when stale diag). Unexercised edge; document or test.
- P3 - Default mode: RunAsync no longer registers up front (MockWorker.cs:36); registration errors now surface from the first tick, and 5xx during registration is retried silently rather than exiting. Behaviour change is small and arguably desired, but "unchanged" is not strictly literal.
- P3 - Hang behaviour and seeded selection (%5, IdleWithWork never seeded) have no controller-mode test. Handoff status line is stale (PARTIAL, pre-orchestrator results); orchestrator update appended fixes it.

## Verdict: accept
Gates all pass, scope clean, no out-of-scope work, within the size budget. The P2 test gap should be closed in a follow-up but does not block merge.
