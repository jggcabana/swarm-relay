# REL-008 review

Verdict: **Rework**

Reviewer: independent reviewer (not the author). Every result below comes from my own re-runs. I did not rely on claims in the handoff.

## Base / head

- Base: `main` = `82beb837dcabea516028d94f21a7c7ee948486c6`
- Head: `feat/rel-008-ordered-events` = `6a8d20d9cc414ff9a9aad25257af3023b0295b03` (`wip(REL-008): ordered event replay, snapshot watermark and JSONL export`)
- `git merge-tree --write-tree main HEAD`: clean, tree `aebeb2720f176ca594d7ac6cb27909c52a967dd5`, exit 0.
- The handoff still names head as `82beb83` plus uncommitted changes. That was accurate when the worker wrote it. The orchestrator committed afterwards.

## Scope (`git diff --name-status main...HEAD`)

Every path is inside `write_paths`. There are no renames or deletes.

- A `docs/handoffs/REL-008.md`
- A `src/Relay.Contracts/Events/{EventCursor,EventReads,EventValidation}.cs`
- A `src/Relay.Controller/Events/{EventEndpoints,EventReader}.cs`
- M `src/Relay.Controller/Persistence/RelayDatabase.cs`, M `src/Relay.Controller/Program.cs`
- A `tests/Relay.Tests/Events/{EventContractTests,EventReadTests}.cs`

The changed lines at head match the description in the handoff.

## Verification (re-run by reviewer, PATH reloaded)

| Leg | Result | Evidence |
| --- | --- | --- |
| `dotnet build` | PASS | exit 0, 0 warnings, 0 errors |
| `dotnet test` | PASS | exit 0, 163 passed, 0 failed, 0 skipped. This includes the Kestrel test the sandbox could not run. |
| `git diff --check main...HEAD` | PASS | exit 0, no output |
| `git diff --name-only main...HEAD` | PASS | 10 paths, all inside write_paths |
| `git merge-tree --write-tree main HEAD` | PASS | exit 0, no conflicts |
| `pwsh ./scripts/sync-skills.ps1 -Check` | PASS | "Skill copies match.", exit 0 |
| `gitleaks git --redact --no-banner --ignore-gitleaks-allow --log-opts=--all .` | PASS | 64 commits scanned, no leaks, exit 0 |

### Reviewer probes (scratch copy of the tests, outside the repo, not committed)

1. **Concurrency.** 8 writers made 200 committed `TaskCreated` appends using BEGIN IMMEDIATE. At the same time, 4 pagers ran `Read(after, 7)` and `Snapshot()` in a loop and fed every event through `EventCursor`. I ran this in both the production rollback-journal mode and WAL. Results: every pager saw exactly 1..200 in order with no gaps or duplicates, and every snapshot had `lastSequence == tasks.Length`. The export had 200 lines. **PASS** at runtime, but the repo has no equivalent test (see P2-1).
2. **Producer/validator agreement.** I wrapped the disposal of every existing test database and classified each journal row with `EventValidation.Classify`. All events produced through the real lifecycle classified `accept`: TaskCreated/Assigned/Started/Progress/Completed/Failed/LeaseExpired/Requeued/Poisoned/Expired, ResultRejected, Heartbeat, Usage, Machine/AgentRegistered, WorkerStateChanged and ControlIssued. The only non-accepts were rows the tests corrupt on purpose.
3. **Poison event.** This probe passed through HTTP (P1-1). A worker heartbeat with `usage.intervalStart = "2026-11-27T03:59Z"` returned 200 and journaled one `UsageReported`. After that, both `GET /events` and `GET /events/export` returned **503**.

## Findings

### P1-1 One worker heartbeat can permanently brick `/events` and `/events/export`

- `src/Relay.Controller/Events/EventReader.cs:105-111` re-validates every journal row with the strict `EventValidation.Classify`. If any row is not `accept`/`skip-unknown-event`, it throws, and the endpoint maps that to 503 (`EventEndpoints.cs:36`).
- The producer accepts more than this validator does. `src/Relay.Controller/Workers/WorkerTelemetry.cs:62` accepts any UTC string ending in `Z` that STJ can parse, such as `HH:mmZ` or more than 7 fractional digits. `WorkerHeartbeatStore.cs:50-52` then journals the raw usage element verbatim. `EventValidation.cs:79-81` (`Utc`) only allows `HH:mm:ss(.f{1,7})?Z`, so the same event is classified `invalid-payload`.
- Result: a single authenticated worker heartbeat makes every page that covers that sequence fail. That includes `after=0` and every export, and it lasts forever. The event cannot be skipped or repaired. This breaks the REL-009 recording and SwarmDeck replay, and lets a worker deny the operator stream.
- Fix options:
  - (a) Validate on write: run `EventValidation.Classify` in `EventJournal.Append` and reject or diagnose before commit. Also align `WorkerTelemetry.Timestamp` with the contract regex.
  - (b) In addition, have the read path return the valid prefix with `nextAfter` set before the bad event instead of failing the whole page.
- Add a regression test that drives this through HTTP.

### P2-1 The concurrent-writer replay ordering property has no test

- The brief and handoff claim strictly ordered, gap-free, duplicate-free replay. The only concurrency test is `tests/Relay.Tests/Events/EventReadTests.cs:81-95`. It is one deterministic interleaving (an injected clock callback), in WAL mode, while production runs in the default rollback journal (no `journal_mode` pragma anywhere in `src/`).
- It does prove that the snapshot and watermark come from one transaction. Nothing exercises parallel writers against parallel `/events` pagers, or checks contiguity through `EventCursor`.
- My probe shows the property holds, but it must be proven in-repo.
- Add a test with concurrent writers and concurrent readers in the production journal mode, ideally through HTTP clients.

### P2-2 Export sanitization and v0.1-envelope tests are close to vacuous

- `EventReadTests.cs:182-196` exports only two `TaskCreated` events. No test exports a journal from the full lifecycle (worker registration, heartbeat with renewal, usage, lease, completion, rejection) and asserts that each line is a v0.1 envelope that classifies `accept`, that each line is byte-identical to the corresponding `/events` items, and that no worker bearer (`BearerCredentials` worker token prefix), bootstrap enrollment value, operator bearer or `fencingToken` appears.
- The case-insensitive `DoesNotContain` check for "token" (line 196, and line 220 for the snapshot) would break as soon as any `UsageReported` (`inputTokens`) is exported, so it is not a scalable assertion.
- By code reading the producer payloads contain no credentials, and heartbeat resources and usage are allowlisted. Export is the REL-009 recording, so this property needs a real test.

### P3-1 The public contract surface grew, and `docs/contracts` was not updated

The routes and top-level shapes `GET /events` `{streamId, events, nextAfter}`, `GET /snapshot` `{streamId, lastSequence, asOf, tasks, workers}` and `GET /events/export` (`application/x-ndjson`) already exist in `docs/contracts/task-lease-v0.1.md:18-23,73`, and the implementation matches them. The following wire details are new and undocumented, and the orchestrator needs to decide on them:

- `400 invalid-request` for malformed, repeated, signed or out-of-range `after`/`limit`
- `503 not-ready` for an unreadable or unsupported journal
- `401` plus `WWW-Authenticate: Bearer` on these routes
- the snapshot worker field set `workerId, machineId, agentId, role, runtime, capabilities, state, lastSeenAt` (`src/Relay.Contracts/Events/EventReads.cs:9-10`); `lastSeenAt` goes beyond "identity, capability and state"
- snapshot tasks use the `TaskView` shape without `attempts`
- a cursor past the watermark is echoed back

`docs/contracts` is outside write_paths and was not changed.

### P3-2 The unsupported schema version fails the whole page

At `EventReader.cs:105-111`, a supported prefix that comes before an unsupported event is also withheld. The contract (`event-v0.1.md:73`) only forbids applying or advancing past the unsupported event itself. Safe, but coarse. See the P1 fix (b).

### P3-3 Derived indexes: the json_extract scan NOW item is addressed, but only partly proven

- `src/Relay.Controller/Persistence/RelayDatabase.cs:99-111` adds `relay_events_worker_type` and `relay_events_attempt_type` in `CreateSchema` and `Upgrade` without a version bump.
- They are transactional and idempotent, and the existing v1-to-v4 upgrade pattern is preserved. `EnsureCurrentSchema` does not reject extra indexes, and `DatabaseMigrationTests` still pass.
- Existing v4 databases only get the indexes after `--migrate-db`. Until then the per-heartbeat scans stay unindexed, which needs an operator note.
- The query-plan test (`EventReadTests.cs:108-116`) runs hand-written SQL, not the production `WorkerState.Latest` and correlated `WorkerState.Progress` queries (`src/Relay.Controller/Workers/WorkerState.cs:17-22,84-90`). The expressions match textually, but the plan of the correlated subquery is not asserted.
- Not worse than before; improved for new and migrated databases.

### P3-4 Smaller items

- The restart test (`EventReadTests.cs:36-38`) builds a new `EventReader` over the same file rather than a new host. The stream ID still comes from the durable singleton, so this is acceptable, but it is weaker than a real restart.
- The rollback test (`EventReadTests.cs:47-63`) uses the `AppendTask` helper in the test, not `TaskStore`. Production atomicity of state and events is covered elsewhere, for example `LeaseLifecycleTests.Journal_failure_rolls_back_sweep_assignment_attempt_and_sequence`.
- In rollback-journal mode, the fully materialized `Export()` (`EventReader.cs:29-37`) holds a SHARED lock for the whole journal read and stalls writers. It is fine at demo scale, and the handoff discloses it.
- `EventEndpoints.cs:36` maps any `InvalidOperationException` or `ArgumentException` to 503 `not-ready`, which also hides programming errors.
- `EventCursor` (`src/Relay.Contracts/Events/EventCursor.cs:10-11`) keeps every observed identity until reset, so memory grows without bound. This is disclosed.

### Positive checks

- Event append still allocates the sequence with `UPDATE ... RETURNING` inside the write transaction of the caller (`EventJournal.cs:25-57`, unchanged). Task state and events commit together.
- `Read`, `Snapshot` and `Export` each read the watermark first inside one deferred transaction and bound the query with `sequence <= watermark`. In rollback mode the SHARED lock, and in WAL mode the snapshot, keeps state and watermark consistent.
- The cursor tests are not vacuous. `EventContractTests.cs:37-56` asserts that duplicate, conflicting identity, gap, unsupported and invalid events do not advance (`LastSequence == 1`), that unknown types do advance, and covers stream change and snapshot reset. The server-side corruption tests (`EventReadTests.cs:119-139`) cover sequence mismatch, a deleted row, `schemaVersion: 2` and an invalid payload, each giving 503 with no partial export.
- All 63 frozen fixtures classify as expected and round-trip.
- Not affected: lease expiry and stale-fence logic did not change in REL-008. The existing `FakeTimeProvider` expiry and stale-fence tests in `LeaseLifecycleTests` still pass.

## Required for Accept

1. Fix P1-1, preferably by validating on write and aligning the timestamp check. Add an HTTP regression test showing that a non-canonical worker timestamp cannot make `/events` or export unreadable.
2. Add the in-repo concurrent writers and pagers test (P2-1).
3. Add a full-lifecycle export test that asserts every line is a v0.1 envelope, that lines match `/events`, and that no credentials appear (P2-2).
4. The orchestrator records a decision on the P3-1 contract additions.

## Re-review (delta `f91481a..c2c86881aaa4eb2928cff80c90bbeca088b46a94`)

Verdict: **Accept**

Head: `c2c86881aaa4eb2928cff80c90bbeca088b46a94` (`wip(REL-008): shared strict timestamps, validate before journaling, concurrency and lifecycle export tests`). Base: `main` = `82beb83`. The new paths `src/Relay.Controller/Workers/WorkerTelemetry.cs` and `docs/contracts/task-lease-v0.1.md` are outside the original write_paths. The REL-008 Decisions entry in NOW.md (2026-11-27) approves both, and the contract edit is flagged there as a public-contract change.

### Findings disposition

- **P1-1 resolved.**
  - `src/Relay.Contracts/Events/UtcTimestamp.cs` is the single strict check. It requires seconds, 1-7 fractional digits, `Z` and a valid calendar date. `EventValidation.Utc` and `WorkerTelemetry.Timestamp` both call it.
  - `EventJournal.Append` serializes the complete envelope and requires `Classify == "accept"` before it allocates a sequence. The sequence is then claimed by a compare-and-set `UPDATE ... WHERE last_sequence = $sequence - 1`, and every production writer holds BEGIN IMMEDIATE, so the change is race-safe.
  - `EventReadTests.Rework.cs:15-49` sends `HH:mmZ` and 8-digit fractions in each of `intervalStart`, `intervalEnd` and `resetsAt` over HTTP. It asserts the heartbeat returns 200 with `invalid-usage-telemetry` and no `UsageReported`, and that `/events` and `/events/export` both stay 200.
  - `:51-70` proves that a rejected append consumes no sequence, even when the caller commits afterwards.
- **P2-1 resolved.** `EventReadTests.Rework.cs:140-233` covers concurrent writers against pagers.
  - Setup: it asserts PRAGMA `journal_mode` is `delete` (production), then runs 4 HTTP writers and 3 HTTP pagers.
  - The run is staged so pagers must read between each pair of write batches, which makes the interleaving real rather than vacuous.
  - Every event goes through `EventCursor`, which must return `accept`, so any gap, duplicate or conflict would fail. Event IDs must be unique, and the pagers catch up to exactly 64.
  - Snapshot watermarks are checked to be monotonic and `lastSequence == tasks.Length`.
  - It is bounded by a 45 s linked cancellation and a fixed page-loop bound. The barriers have no cyclic wait.
- **P2-2 resolved.** `EventReadTests.Rework.cs:72-138` exports a full lifecycle.
  - Lifecycle: register, submit, claim, renewing heartbeat with resources and usage, progress, complete, and a duplicate result that produces `ResultRejected`.
  - Every JSONL line classifies `accept`, has a contiguous sequence and is byte-identical to its `/events` item. The 10 expected event types are all present.
  - The actual worker bearer, bootstrap and operator values, the `relay-worker-` prefix and the `fencingToken` and `tokenHash` keys are all absent. `inputTokens` is kept and its value is asserted.
- **P3-1 resolved.**
  - The contract additions in `docs/contracts/task-lease-v0.1.md:45,77-83` match the code: 401 with WWW-Authenticate, the 400 cursor and limit rules, 503 fail-closed, the echoed cursor past the watermark, the snapshot task and worker field lists, and JSONL framing.
  - They are additive, with one deliberate exception. The usage-timestamp rule narrows heartbeat input that used to be accepted, such as `03:59Z`, to a diagnostic. It is a bug fix that aligns with the event-v0.1 wire format and adds no new fields or version.
- **P3-3 resolved.** The query-plan test now pulls the SQL text out of production `WorkerState.Latest` and `WorkerState.Progress`, binds their parameters, and asserts both indexes plus `CORRELATED SCALAR SUBQUERY`. The handoff now records the operator note that existing databases need `--migrate-db` to get the indexes.
- P3-2 stays as designed. The orchestrator decided to keep fail-closed reads, and validating on write removes the practical way to trigger it.

### Residual (P3, non-blocking)

- The contract says snapshot tasks and workers are "sorted by ordinal ID", but `EventReader.Snapshot` uses `ORDER BY task_id` / `worker_id` with SQLite BINARY (UTF-8 byte order). That differs from .NET UTF-16 ordinal only between supplementary characters and U+E000-U+FFFF. Use `COLLATE relay_ordinal` or reword the contract.
- `WorkerQuery` in `EventReadTests.cs` parses the C# source text to get the SQL. It works, but it is brittle if the method layout changes.
- The handoff head line still cites `6a8d20d` plus uncommitted changes. The committed head is `c2c8688`.

### Verification (re-run by reviewer, PATH reloaded)

| Leg | Result | Evidence |
| --- | --- | --- |
| `dotnet build` | PASS | exit 0, 0 warnings, 0 errors |
| `dotnet test` | PASS | exit 0, 179 passed, 0 failed, 0 skipped |
| `git diff --check main...HEAD` | PASS | exit 0, no output |
| `git merge-tree --write-tree main HEAD` | PASS | exit 0, clean, tree `8689f13bab1a05b1bba624e175932b92827431d9` |
| `gitleaks git --redact --no-banner --ignore-gitleaks-allow --log-opts=--all .` | PASS | exit 0, no leaks found |
| `pwsh ./scripts/sync-skills.ps1 -Check` | NOT-RUN | Not requested for the re-review. The delta touches no skill files. |
