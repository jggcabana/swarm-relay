# REL-014 review, round 2 (reviewer-deep)

Verdict: **accept**. Every round-1 finding is closed in code and tests. What remains is two P3 items and one P3 note, none of which blocks merge. The handoff refresh (R2-1) should land with the merge commit.

## Identity

- Base: `b2e21b5318be97cd61faadb544243946bc7ded28`
- Round-1 head: `3b6bf34ea3a05343a1ca00eeaf10cbd0af4ce811`. Merge of main: `249a05315bb7f553da0512dc562334763d62af9a`.
- Head: `72a7b63e34d56010c9b634bc50f6a29cc06387b3` (branch `feat/rel-014-lease-slate`)
- Main tip checked: `c065db436984a7df07429bbd5ffeea858af530ff` (includes REL-016)
- `git merge-tree --write-tree main HEAD`: exit 0, tree `17c086bcaba699e43a33323cb7566144b213a525`. No conflicts.

## Creep check (plan 12)

I read the brief on main before the diff, including the amended `write_paths`, `out_of_scope` and `expected_diff: 600`.

- `check-scope.ps1 -Brief C:\src\swarm-relay\docs\assignments\REL-014.md -Base main`: exit 1. The only path flagged is `OUT A docs/handoffs/REL-014-review.md`, which is the round-1 reviewer artifact and exempt under a logged orchestrator decision. Every implementation path is inside `write_paths`. The rework touches `EventReader.cs` and `tests/Relay.Tests/Events/LeaseSlateSnapshotTests.cs` (the amendment) and `Workers/WorkerState.cs` (already inside `Workers/**`).
- out_of_scope: there is no inbox or messages code, no `Relay.Worker` change, no contract doc edit and no usage bands or priority. The lease store itself is unchanged in this round.
- Diff size against merge-base `9d64da1`, excluding handoffs: 17 files, +599/-58, so 657 lines. That is 1.10x of 600, under 1.5x, and the handoff reports it. The rework adds about 130 lines, which matches the 80-120 line estimate in the round-1 expansion.
- Forward trace: bullets 1-7 now each have a test. The bullet 7 worker view is covered by `Snapshot_reports_capacity_last_valid_load_and_observational_activity`.
- Reverse trace: every new behaviour maps to bullet 7 or to the round-1 expansion. That covers the snapshot `LeaseCapacity`/`Load`/`Active`/`IdleWithWork`, the `Relay:WorkerStallAfterSeconds` read in the snapshot (the existing contract key and default) and the unexpired-lease filter in `WorkerState.Progress`. There is no new route, flag, public type, table or migration.

## Verification (re-run by me, PATH reloaded)

| Leg | Result | Evidence |
| --- | --- | --- |
| scope check vs main | PASS (with exemption) | only `docs/handoffs/REL-014-review.md` flagged, exempt reviewer artifact |
| `dotnet build` | PASS | 0 warnings, 0 errors (round-1 CS8604 is gone) |
| `dotnet test --no-build` | PASS | 357/357, 0 skipped |
| `git diff --check b2e21b5 HEAD` | PASS | exit 0 |
| merge-tree vs main `c065db4` | PASS | clean, tree above |

The changed lines at head match `git diff --stat 249a053 72a7b63`: 5 files, +177/-47, 84 of them handoff lines.

## Round-1 findings

- **F1 (P1): closed.** Fixed at `src/Relay.Controller/Events/EventReader.cs:65-101`.
  - **Capacity:** the correlated subquery gives `coalesce(relay_worker_capacity.lease_capacity, 1)`. The test deletes the capacity row of worker-two to prove the fallback reports 1, and worker-one reports 2.
  - **Load:** the snapshot reads the newest `HeartbeatReceived` whose `payload.load` is an object, for that machine and agent. Only accepted load is ever journaled. `resources` is allowlisted to `cpuPercent`/`ramPercent`/`simulated` in `WorkerTelemetry.cs:39-42`, so a `load` key cannot be smuggled in through `resources`. The test proves that a `{"load":null}` heartbeat and a load-less heartbeat both keep the prior sample, and that the worker-two view stays null (samples are scoped per controller).
  - **`Active`:** requires `state == "online"`, at least one unexpired unfinished lease, and `WorkerState.Progress == "active"`. The test proves offline is never active. At t=62 the worker is offline at equality while progress is fresh and the leases are live, so offline is the only reason `Active` is false.
  - **`IdleWithWork`:** true only with an unexpired live lease and a last valid load where `ActiveSubagents == 0`. With unknown load, `null == 0` is false. The test asserts false after the claims with no load sample, and true once a 0-subagent sample arrives.
  - **Expired but unswept:** at t=300 both leases expire at equality without a sweep. `IdleWithWork` turns false there, which shows the `expires_at > $now` filter working.
  - **Consistency:** everything runs inside the existing deferred snapshot transaction. `now` is captured once, after the watermark read, and is passed both to the worker SQL and to `WorkerState.Progress` on the same transaction. Tasks, workers, capacity, load and lease liveness therefore come from one read snapshot.
  - **Ordering:** workers are still `ORDER BY worker_id`, and load uses `ORDER BY sequence DESC LIMIT 1`.
  - **No table or migration was added.** The heuristics are read-only and never touch dispatch or authority. The snapshot is a pure read and writes nothing.
- **F2 (P2): closed.** `tests/Relay.Tests/Leases/LeaseSlateTests.cs:272-281` sends load whose `subagentId` is the fixture bootstrap bearer. It asserts `invalid-load-telemetry`, a singular renewal of the right lease with the authoritative expiry (`Start+15s`), and then the unchanged existing assertion that exactly one journaled `payload.load` event exists (line 282). Together these prove a valid renewal with no journaled credential load.
- **F3 (P3): closed.** `Narrowing_ignores_expired_unswept_leases_and_acquire_keeps_the_live_ceiling` (`LeaseSlateTests.cs:126-149`) runs under `FakeTimeProvider` with a 10s TTL.
  - Two claims are made 5s apart, then the clock reaches t=10, where the first lease expires at equality. The test asserts that 2 unfinished rows remain (the lease is unswept).
  - Narrowing to 1 returns 200. Acquire then returns 204 and the unfinished count is 1, which proves the sweep ran and the live ceiling of 1 held even though a requeued task was available.
- **F4 (P3): partly open.** See R2-1.
- **F5 (P3): closed.** The `!` operator was added at `LeaseSlateTests.cs:200`, and the build has 0 warnings.
- **F6 (P3 note):** unchanged and still harmless.

## Concurrency and fencing hunt (delta)

- `WorkerState.Progress` now adds `AND l.expires_at > $now` (`WorkerState.cs:90`). Its only other caller, the heartbeat (`WorkerHeartbeatStore.cs:70`), runs inside `Mutate`, and `Mutate` calls `ExpireDue` first under `BEGIN IMMEDIATE` (`LeaseStore.cs:89-97`). The filter therefore changes nothing on the heartbeat path; the existing `progressState` tests pass unchanged. It only aligns the read-only snapshot path, which does not sweep.
- The snapshot introduces no write, claim or event path, so there is no new lost-update, stale-attempt-acceptance or atomicity surface. The serialized acquire/narrow/renew core is unchanged from round 1, where I judged it sound and properly tested.
- The heuristics are labeled in the code comment as observational and are read by nothing on the dispatch side.

## Findings (round 2)

**R2-1 (P3): the handoff is still stale.** In `docs/handoffs/REL-014.md`:
- It says `STATUS: PARTIAL` and "Head: final rework commit to be set by orchestrator".
- The verification table lists rework build/test as FAIL (sandbox write denial) and final build/test, scope and gitleaks as NOT-RUN.
- The trace column says "NOT-RUN" for the new tests.

The code is complete and I re-ran every gate. Before merge, the orchestrator should record head `72a7b63`, build 0/0, 357/357, the scope result with the exemption and the merge-tree result, and set STATUS to done. This is documentation only and does not affect the accept.

**R2-2 (P3): the snapshot load subquery cannot use the full event index and scans all heartbeat history.** At `EventReader.cs:73-77`:
- The predicate `json_extract(event_json, "$.machineId") = w.machine_id` compares an affinity-less expression with a TEXT-affinity column. SQLite applies TEXT affinity to the expression side, so the planner uses only the `eventType` prefix of `relay_events_worker_type` and adds a temp B-tree for the ORDER BY.
- I reproduced this with SQLite 3.42 on a synthetic 8-worker, 160k-heartbeat table, comparing `EXPLAIN QUERY PLAN` and timings:
  - As written: `SEARCH ... (<expr>=?)` plus `USE TEMP B-TREE FOR ORDER BY`, about 410 ms per snapshot.
  - With `= +w.machine_id` / `= +w.agent_id`: `(<expr>=? AND <expr>=? AND <expr>=?)` with no sort, about 120 ms, the same as the parameterized `WorkerState.Latest` pattern.
- The scan always walks every heartbeat of a worker that never reports load. `Relay.Worker` does not send load today, so that is every worker, and it is O(workers x total heartbeats) per snapshot.
- Without WAL configured, the snapshot shared lock also delays writer commits (acquire/heartbeat) for that long.
- At demo scale (a handful of workers and a few thousand events) this is single-digit milliseconds, so it does not block. Recommended follow-up, not in this assignment: use the unary-plus form, and consider a bounded lookback.

**R2-3 (P3 note): reading `Active` as literally `state == "online"`.** In `EventReader.cs:98`:
- A `draining`, `paused` or `exhausted` worker that holds live leases with fresh progress reports `Active = false`.
- This matches the contract wording ("`active` means online"), so it is not a defect.
- No test pins the draining case, and none pins online with stalled progress. Coverage of the fresh-progress requirement comes indirectly from the shared `Progress` tests.
- Worth one assertion in a later pass if operators read `active` as "doing work".

## Verdict

**accept.**
- The P1 snapshot fields follow the contract: unknown load is never idle, offline is never active, and expired unswept leases confer nothing.
- They sit inside the existing consistent read, with no table or migration.
- The P2 credential-load test and the P3 FakeTimeProvider narrowing test prove the asserted properties rather than merely exercising them.
- The build is clean (0 warnings), 357/357 tests pass, scope is clean apart from the exempt artifact, and the merge to main has no conflicts.
- R2-1 should be fixed in the handoff at merge. R2-2 and R2-3 are optional follow-ups.
