# REL-004 independent review

**Verdict** Rework. The lease ownership and SQLite transaction checks passed. Include the renewed expiry in the replay stream before integrating.

## Revisions reviewed

- Base and current `main` tip `02c768e70d91901d2d03a5af023b144a4742d002`
- Assignment setup `c22634a858b27d085536c1d16b84a4e88c454c42`
- Migration checkpoint `d18196c01450265ee8bcf505c7e95b026d4b267c`
- Implementation head `dd282f85821280cfc01c0190195875ca3d5fcd12`
- Reviewed branch head `36db52ab52e2863b45edba9653ad0407023156dc`

## Finding

1. **P2** `src/Relay.Controller/Leases/LeaseStore.cs:73` — A successful fenced heartbeat updates the durable attempt's expiry at line 169, but the journal records only a heartbeat with `simulated: false` and worker context. Ordered replay after the last snapshot retains the initial `TaskAssigned.expiresAt`, which can describe a live lease as expired while HTTP inspection shows a later deadline. A loopback Kestrel probe confirmed that the renewal response and task inspection agreed on the extended expiry, while the corresponding heartbeat had neither expiry nor attempt context. Extend `HeartbeatReceived` with an optional accepted renewal payload carrying the lease ID and UTC expiry, populate task and attempt context for that case, and document the additive event fields. Verify that replay evidence agrees with the persisted expiry and that a stale proof provides no renewal evidence.

## Verification

- **PASS** — `git merge-tree --write-tree main 36db52ab52e2863b45edba9653ad0407023156dc` produced `627b1c24af032bd68e370d517c237872a83db6ab`. All 13 implementation files match the brief. The handoff commit changes only its document. Whitespace checks passed for the implementation and full branch diffs.
- **PASS** — Plain `dotnet build` reported zero warnings and errors. Plain `dotnet test` passed all 38 tests. The independent read of the SQLite code confirmed authenticated mutations acquire immediate write authority before sampling time, and lease, task, and journal changes share that transaction.
- **PASS** — The test at `tests/Relay.Tests/Leases/LeaseLifecycleTests.cs:116` deterministically held one claim inside its acquired SQLite write authority while an overlapping client received 503. The retry received a distinct task. Independent database unique constraints reject a second live claim for either owner or task. The exact-expiry test at line 156 rejects a wrong fence, another worker's proof, and the original attempt after reassignment. Tests also cover deadline before poison, restart, ordered eligibility, protected version-1 through version-3 upgrades, and rollback of task, attempts and event sequence on a journal failure.
- **FAIL** — The loopback Kestrel renewal probe reproduced the missing replay update above. The disposable review database was removed from ignored project output after the probe.
- **PASS** — The local guardrails check found no repo overrides. Redacted Gitleaks scanned 42 reachable commits with inline allows ignored and found no leaks.
- **NOT-RUN** — Hosted CI awaits integration. Worker completion, a replay consumer and the multi-worker recovery demo are later assignments.

## Re-review

**Verdict** Accept. The renewal replay finding is resolved at `4360cd27344d40a3d0373149a0010f2cb8488f18`.

- **PASS** — The renewed expiry, its heartbeat event, and task/attempt context commit in the same write transaction. The correction retains proof checks for owner, current fence, expiry and deadline. The optional wire shape and contextual ID rules have positive and negative fixtures.
- **PASS** — A fresh loopback Kestrel check returned the same extended expiry from heartbeat, task inspection and the correlated journal event. A wrong fence returned `stale-attempt` and its journal event omitted renewal and attempt context.
- **PASS** — Plain `dotnet build` completed with zero warnings and errors. Plain `dotnet test` passed 38/38. The correction regression checks the authoritative expiry and attempt identity, plus the one accepted renewal across rejected proofs and reassignment.
- **PASS** — The correction stayed within the revised brief and the orchestrator's baton. Whitespace and merge checks passed against current `main` at `02c768e70d91901d2d03a5af023b144a4742d002`. Merge tree `0fb828ae15727656416727c5f347fa199fea7d58`.
- **NOT-RUN** — Hosted CI, completion and live recovery remain after independent review.
