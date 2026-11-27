# REL-007 review

Verdict: **REWORK (minor)** - one mechanical gate failure (`git diff --check`), otherwise acceptable. Fixing the trailing blank line should make it Accept without re-review of logic.

## Refs
- Base: acf069c269156ff6d96bf230a491c256242dd892 (main tip, unchanged)
- Head: fb67a4e61da8198b6a5214cd7b43cf262e182f33 (branch feat/rel-007-mock-worker; handoff lists stale head 5b05e0d, which is the orchestrator scope-note commit)
- `git merge-tree --write-tree main HEAD`: PASS, clean, tree db18469375f933fe2f9bba50ec52d3cdac27d1db

## Changed paths vs write_paths
Changed: NOW.md, demo/scenario.yaml, docs/handoffs/REL-007.md, src/Relay.Worker/{MockWorker.cs,Program.cs,README.md,Relay.Worker.csproj,WorkerOptions.cs,WorkerOwnership.cs}, tests/Relay.Tests/Relay.Tests.csproj, tests/Relay.Tests/Worker/MockWorkerTests.cs. No renames or deletes.
- Inside write_paths: all except two.
- NOW.md: orchestrator scope note (commit 5b05e0d), not implementer work. Acceptable, flagged.
- tests/Relay.Tests/Relay.Tests.csproj: pre-approved; diff is exactly one added ProjectReference line. PASS.
- No change under src/Relay.Controller or Relay.Contracts: no new controller routes. Worker uses only /workers/register, /workers/{id}/heartbeat, /workers/{id}/leases/acquire, /leases/{id}/progress, /leases/{id}/complete.
- Changed lines confirmed at head against handoff claims (519 insertions, 2 deletions).

## Verification (re-run by reviewer, PATH reloaded)
| Leg | Result |
| --- | --- |
| dotnet build | PASS (0 warnings, 0 errors) |
| dotnet test | PASS (87/87, including Kestrel test that the worker sandbox could not run) |
| git diff --check main...HEAD | FAIL: tests/Relay.Tests/Worker/MockWorkerTests.cs:175 new blank line at EOF (exit 2). Handoff claimed PASS. |
| git diff --name-only main...HEAD | PASS (list above) |
| git merge-tree --write-tree main HEAD | PASS |
| pwsh ./scripts/sync-skills.ps1 -Check | PASS ("Skill copies match.") |
| gitleaks (all history, 62 commits) | PASS, no leaks |

## Acceptance
- Pull-based, approved endpoints only: PASS (MockWorker.cs:48,90,103,109,115).
- Injectable clock: PASS. TimeProvider drives task timeout (:68), run timeout (:30, CancellationTokenSource with clock) and Task.Delay (:38).
- Seeds: PASS. SHA-256 of seed:taskId modulo 5 (:118,:123). Test `Mock_budget_exhaustion_blocks_more_claims_and_seed_is_repeatable` covers same-seed repeatability. All five behaviors run in the Theory (test line 16-22).
- Fake usage and simulated flags: PASS. Usage spent against a budget with `source = "simulated"` (:86) and `resources.simulated = true` (:77).
- Single-instance by live ownership: PASS. Exclusive FileShare.None handle (WorkerOwnership.cs:17), acquired before registration (:29), loopback aliases canonicalized. Test line 134.
- Unattended timeout stops the worker: PASS (:30-41, cancels in-flight HTTP; test line 134).
- No real network: PASS. Program.cs requires an http loopback URL; tests are in-process.
- demo/scenario.yaml synthetic: PASS (synthetic IDs, placeholder commit, placeholder deadline).

## Findings
- P2 MockWorkerTests.cs:175: trailing blank line fails `git diff --check`, a brief verification gate. Remove it. The handoff's PASS claim was wrong.
- P2 REL-009 readiness, Program.cs:15-22: the CLI exposes only URL, worker id, behavior and seed. It has no run timeout, task timeout, tick interval or budget flags, so the default 2-minute lifetime and 1000 budget apply. The bootstrap is hard-coded to `synthetic-enrollment-<id>`, so the controller must enroll that exact value. Ownership directory defaults to the binary directory. A recorded two-worker run needs a harness or small CLI/config addition. It is not a blocker if REL-009 uses the in-process MockWorker API with FakeTimeProvider, as the tests do.
- P2 MockWorker.cs:41,93: a worker whose token expires or hits an HTTP error exits rather than refreshing (documented). A demo longer than the token TTL will stop the worker.
- P3 MockWorker.cs:71-73: a hang abandons the claim and then resumes heartbeating, so a recovered worker can re-claim its own expired task. This matches the "hang then recover" story but is worth knowing for REL-009 event ordering.
- P3 demo/scenario.yaml: documentation only. The worker does not parse it (stated in the README).
- P3 docs/handoffs/REL-007.md: head hash is stale. Update it when the handoff is touched.
