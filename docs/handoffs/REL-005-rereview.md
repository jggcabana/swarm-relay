# REL-005 independent re-review

**Verdict** Accept. Commit `f6e11b0` closes the prior P3 finding. The four new progress rejection cases go through the real HTTP progress route and are not vacuous: an accepted or side-effecting rejection would fail them.

## Revisions reviewed

- Base and current main `b9a270fd62acc682b413919d4d49686914c5e517`
- Prior review `d3cc2ecaef921cb06f73e3d3e02b313aa72a81c6`
- Rework head `f6e11b0` (`git diff d3cc2ec..f6e11b0`), plus the full branch diff `b9a270f...f6e11b0` for the progress handler

## Rework coverage (tests/Relay.Tests/Leases/LeaseLifecycleTests.Reports.cs:10-56)

Each case calls `Progress` at line 441. That helper sends `POST /leases/{leaseId}/progress` with a worker bearer, so the production handler is exercised directly. Each case compares HTTP status and `code` through `AssertError`. It also compares three things before and after: the full serialized `TaskView`, which includes every attempt; `relay_stream.last_sequence`; and the `relay_events` row count.

- **Foreign owner** gets 403 `worker-mismatch`. `worker-two` presents the lease, token and fence owned by `worker-one`.
- **Wrong fence** gets 409 `stale-attempt`. The owner sends a fence of `FencingToken + 1` on a live lease.
- **Expired** gets 409 `stale-attempt`. `FakeTimeProvider` advances 11 s past a 10 s TTL. The before snapshot asserts the task is still `leased` with one attempt, so the case tests clock-based liveness rather than a sweep. There is no hosted sweeper in `src`, so the snapshot cannot race a background expiry.
- **Reassigned** gets 409 `stale-attempt`. Setup asserts the same task, a new attempt ID and fence + 1 before the snapshot. The old owner then reports with the old lease and old fence.

These cases are non-vacuous. An accepted report moves the lease and task to `running` and appends `TaskStarted` and `TaskProgressReported` (LeaseStore.Reports.cs:28-42), so the snapshot and sequence assertions would fail. A rejection that wrote audit rows would also fail the sequence and count assertions. In the reassigned case, `Fence == AttemptCount` (LeaseStore.Reports.cs:200) is what rejects the old attempt: the joined task row is `leased` by the replacement. The test reaches that branch.

## Progress handler sanity check (src/Relay.Controller/Leases/LeaseStore.Reports.cs:14-44, 87-102)

- **Atomicity.** `BeginTransaction(deferred: false)` takes the SQLite write lock before the clock is sampled and before authentication, lookup, the liveness check, the state update and the event append. All of these run in one immediate transaction, so no check-then-act window exists.
- **Check order.** Ownership is checked before liveness. Rejections write nothing: `Authenticate` does not update or insert, and progress does not emit `ResultRejected`.
- **Idempotency.** Progress is intentionally unkeyed under the brief, so a retried report appends another `TaskProgressReported`. Only the first report emits `TaskStarted`, because the `TaskState == "leased"` guard runs under the write lock. This is consistent with the frozen contract and is not a finding.
- **Concurrency coverage.** Concurrent and contention proof for progress-versus-expiry exists in the earlier implementation (`4fc2e9c`, reviewed). The rework adds no new concurrency surface.

## Findings

No P1 or P2 findings.

1. **P3 (advisory, non-blocking)** at `docs/handoffs/REL-005.md:5-48`. The resume handback still says `STATUS: BLOCKED`, "Head bcf225e (unchanged)" and "changes remain uncommitted". It also records build and test as FAIL from the implementer sandbox. Commit `f6e11b0` and the results below supersede all of that. During integration, add a line pointing at this re-review so the handoff is not read as current.

## Verification

- **PASS**: PATH reloaded from the Machine and User variables, then plain `dotnet build` finished with 0 warnings and 0 errors.
- **PASS**: plain `dotnet test`: 50 passed, 0 failed, 0 skipped. This includes the four new cases and the Kestrel test that failed only in the implementer sandbox.
- **PASS**: `git diff --check main...HEAD` exited 0.
- **PASS**: `git merge-tree --write-tree main HEAD` returned clean tree `e5efe6b421044a74222117e241afdee816dc5707`.
- **PASS**: `gitleaks git --redact --no-banner --ignore-gitleaks-allow --log-opts=--all .` scanned 56 commits and found no leaks.
- **NOT-RUN**: mutation check. The plan was to remove the progress ownership and liveness checks in a scratch copy and confirm the new cases fail. Tool permission was denied, so non-vacuity rests on the code-path analysis above.
- **NOT-RUN**: hosted CI and the live two-worker recovery demo. Both happen after integration or in a later assignment.

Working tree note: `NOW.md` has an uncommitted orchestrator edit. This review did not touch it.
