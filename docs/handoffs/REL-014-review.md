# REL-014 review (reviewer-deep)

Verdict: **rework**. Expansion concurred: add `src/Relay.Controller/Events/EventReader.cs` and `tests/Relay.Tests/Events/**` (see "Scope expansion decision").

## Identity

- Base: `b2e21b5318be97cd61faadb544243946bc7ded28`
- Head: `3b6bf34ea3a05343a1ca00eeaf10cbd0af4ce811` (branch `feat/rel-014-lease-slate`)
- Main tip checked: `d8c5bbd47a6fee9c2741b077d12388f9d5004884` (includes REL-020)
- `git merge-tree --write-tree main HEAD`: exit 0, tree `457384e972b51e29d12c30d91929c28c8147950`. No conflicts.

## Creep check (plan 12)

I read the brief, including `out_of_scope` and `expected_diff: 600`, before the diff.

- `check-scope.ps1 -Brief docs/assignments/REL-014.md -Base b2e21b5`: **PASS (16 paths)**, exit 0. No renames or deletes. All paths are inside `write_paths`.
- out_of_scope: there is no inbox or messages code, no `Relay.Worker` change, no contract doc edit and no usage bands or priority. The lease store changes are limited to the capacity predicate in `SelectCandidate` (`LeaseStore.cs:111-115,132`), slate renewal (`WorkerHeartbeatStore.cs:41-57`) and subagent journaling. There is no unrequested refactor.
- Diff size: 593 insertions and deletions in total, about 519 excluding the handoff, against an expected 600. This is within budget.
- Forward trace: bullets 1-6 each have a test (details below). Bullet 7 is PARTIAL. Load is validated and journaled, but nothing derives `active`/`idleWithWork` on a worker view (F1).
- Reverse trace: every new behaviour maps to a bullet or to the REL-013 contract text the bullets cite. That covers the plural `activeLeases`/`renewals`/`leaseDiagnostics` (contract slate section, bullet 3), startup ceiling validation (contract, bullet 4), `AgentRegistered.leaseCapacity` (contract, bullet 4), the any-fresh-attempt `progressState` (contract line 126, bullet 7) and load normalization with credential drop (bullet 7). I found no speculative abstraction.

## Verification (re-run by me)

| Leg | Result | Evidence |
| --- | --- | --- |
| scope check | PASS | 16 paths, exit 0 |
| `dotnet build` | PASS | 0 errors, 1 warning (CS8604, `tests/Relay.Tests/Leases/LeaseSlateTests.cs:175`, F5) |
| `dotnet test` | PASS | 335/335, 0 skipped |
| `git diff --check b2e21b5 HEAD` | PASS | exit 0 |
| merge-tree vs main | PASS | clean, tree above |

I confirmed that the changed lines at head match the diffstat (16 files, +540/-53).

## Concurrency and fencing hunt

- **Capacity check is serialized.** `Mutate` opens `BEGIN IMMEDIATE`, authenticates inside it (and reads `LeaseCapacity` there, `WorkerStore.cs:150-172`), runs `ExpireDue`, then `SelectCandidate` counts the unfinished leases against `$capacity` in the same statement that selects the task. There is no read-then-write gap.
- **Narrowing is serialized.** `WorkerStore.Register` also uses `BEGIN IMMEDIATE`. It counts unexpired unfinished leases before it issues a token or writes metadata. `CapacityBelowActiveException` escapes before commit, so the transaction rolls back. Narrowing counts with `expires_at > now` without a sweep, while acquire sweeps and then counts `finished_at IS NULL`. Expiry is always capped at the deadline (`TryRenew`, `InitialExpiry`), so both predicates select the same live set. A narrowed registration rotates the token, so an acquire queued behind it with the old bearer gets 401, which the test asserts. A narrowing queued behind an acquire sees the new lease and is rejected with 409, which the contract table mandates (`task-lease-v0.1.md:145`). The orchestrator prompt mentioned "403 capacity-below-active", but 409 is the contract value. Only `capacity-not-granted` is 403.
- **Per-lease fencing.** `TryRenew` matches lease, worker, fence, current `attempt_count`, unfinished and unexpired. A stale proof falls into `rejected` without touching the other proofs. Progress and completion fencing are unchanged.
- **Process loss.** `ExpireDue` is per due lease, so every slate entry expires and requeues independently.
- **Migration.** v5 runs in the single upgrade transaction and backfills capacity 1 for every existing worker. It drops only the worker unique index, keeps `relay_live_task_lease` and is idempotent on re-run (tested).
- **Tests prove the properties:**
  - `Concurrent_slate_acquires_respect_each_capacity_and_never_share_tasks` sends 12 concurrent in-process acquires across two workers under `FakeTimeProvider`. It then asserts max 2 live per worker and distinct task count equal to live count. Leases never finish in this test, so any excess during the race would persist and fail it.
  - `Narrowing_and_acquire_serialize_without_partial_rotation(true/false)` uses `ClaimGateClock`, which blocks after `BEGIN IMMEDIATE`, to hold the write lock. The competing request is refused while the lock is held. The test then checks the winning outcome, and on rejection checks that token hash, expiry, last-seen, role, runtime, capabilities, capacity row and event count are all unchanged. There are no sleeps.
  - `Slate_renewal_is_independent_and_process_loss_requeues_every_entry` sends a stale fence on one proof. It asserts that only that lease shows up in `leaseDiagnostics`, that a stale progress report returns 409 while a sibling lease returns 204 for progress, and that all three entries expire and requeue with fence 2.

I found no lost-update, stale-attempt-acceptance or non-atomic claim/state/event path.

## Existing tests

- `LeaseLifecycleTests.cs`: the worker removed one assertion, the raw SQL insert that expected the `relay_live_worker_lease` unique-constraint error (former lines 63-70). Bullet 1 requires removing that index, so the assertion cannot survive. Removing it is **legitimate**. The HTTP capacity-one assertion (`noSecond` returns 204, lines 47-51) and the task-uniqueness assertion remain.
- The only other edit to existing tests is to the `CreateServer` helper. It adds optional parameters (`capacity` null means no setting, so the default is 1) and sets `WorkerStallAfterSeconds` to 120, which equals the code default in `WorkerTelemetryEndpoints.cs`. Existing tests therefore keep identical behaviour.
- `DatabaseMigrationTests.cs` changes the version expectations from 4 to 5 (and the newer-version guard from 5 to 6). The legacy-shape setups add `DROP TABLE relay_worker_capacity`, which they need to simulate a pre-v5 database. These edits are necessary and in write_paths.

## Findings

**F1 (P1, rework): bullet 7 is incomplete, and the contract snapshot `leaseCapacity` is wrong for capacities above 1.**
- `SnapshotWorker` (`src/Relay.Contracts/Events/EventReads.cs:11-21`) is the only worker-view record that has `LeaseCapacity`, `Load`, `Active` and `IdleWithWork`. `WorkerHeartbeat` has none of them.
- `src/Relay.Controller/Events/EventReader.cs` (around line 56) still builds snapshot workers with the default capacity 1 and no load or heuristics.
- The contract requires "effective `leaseCapacity` in registration and snapshot worker records" (`task-lease-v0.1.md:112`), and brief bullet 4 is "per the REL-013 contract". A capacity-2 controller therefore shows as capacity 1 to the operator, which is false operator state.
- The handoff discloses this, so it is not hidden creep. It still blocks accept.

**F2 (P2): the credential-bearing load rejection is asserted but untested.**
- The handoff claims that "invalid or credential-bearing load produces a diagnostic". `WorkerTelemetryEndpoints.cs:61-64` implements it, but no test sends a load whose subagent fields contain a fixture bearer.
- Add a case to `Load_and_subagent_progress_are_validated_and_journaled_without_changing_authority` that asserts `invalid-load-telemetry`, a valid renewal and no new `payload.load` event.

**F3 (P3): narrowing while an expired but unswept lease remains is untested.**
- The behaviour is correct by inspection (`WorkerStore.cs:17-26`): an expired lease does not count against the narrowed capacity.
- Add one `FakeTimeProvider` case: two leases, advance past one expiry without a sweep, narrow to 1, expect 200, then acquire returns 204.

**F4 (P3): the handoff is stale.**
- `docs/handoffs/REL-014.md` reports Head as `b2e21b5 + uncommitted`, and its verification table shows build/test FAIL or NOT-RUN.
- At rework, record head `3b6bf34` or later and the orchestrator-run results (build 0 errors, 335/335).

**F5 (P3): new nullable warning.**
- CS8604 at `tests/Relay.Tests/Leases/LeaseSlateTests.cs:175`: `Assert.All(beat.Renewals, ...)` needs a null-forgiving operator as on line 174.

**F6 (P3, note): duplicate `subagentId` validation.**
- `LeaseEndpoints.cs:121-124` rejects a present invalid or null `subagentId` before deserialization.
- `LeaseReportValidation.cs:13` re-validates non-null values. The redundancy is harmless.
- The endpoint pre-check is needed to reject explicit null. `WireJson` is case-sensitive, so a case-variant property cannot bypass it.

## Scope expansion decision (plan 12 section 3.7)

**I concur that expansion is needed.**
- The brief "worker view" can only mean the snapshot worker record. It is the only contract record carrying `load`, `active`, `idleWithWork` and `leaseCapacity`, and the contract itself puts effective capacity on "snapshot worker records".
- The telemetry endpoints do not satisfy the bullet. The heartbeat response (`WorkerHeartbeat`) has no load or heuristic fields, and adding them there would be a contract change, which out_of_scope forbids.
- Snapshots are not listed in `out_of_scope`.

Approved expansion, limited to:
- `src/Relay.Controller/Events/EventReader.cs`: within the existing consistent snapshot read, populate `LeaseCapacity` from `relay_worker_capacity` (coalesce 1), `Load` from the last accepted `HeartbeatReceived.payload.load` for that agent, and `Active`/`IdleWithWork` per `task-lease-v0.1.md:126`.
  - Unknown load leaves `IdleWithWork` null or false and never true.
  - `Active` requires online state, at least one live lease and at least one fresh current attempt.
  - The heuristics must not touch dispatch or authority.
  - Do not add a new table or migration; the journal is the stored sample.
- `tests/Relay.Tests/Events/**`: one snapshot test file covering capacity 2 reflected, last valid load retained after an invalid sample, unknown load giving no idle, and an offline worker never active.
- Expected extra size: about 80-120 lines, which keeps the total under 1.5x of 600.

Record this decision in NOW.md and in the brief write_paths amendment.

## Verdict

**rework.** The concurrency, fencing, narrowing and migration core is sound and properly tested, and I would accept that part as is. Fix F1 under the expansion above and add the F2 test. F3-F5 should be fixed in the same pass.
