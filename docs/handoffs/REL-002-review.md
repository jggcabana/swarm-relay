# REL-002 independent review

**Verdict** Rework. Preserve atomic task submission and migration, and close the inspection and event privacy gaps before integration.

## Revisions reviewed

- Base and current `main` tip `c328b1534312990faff564b6cc7507076e798b39`
- Assignment setup `4800ef706a8bcf9dc9c4cb03b2fd1ceaa1b8b192`
- Implementation head `89773682b7a569ebc9532364fe32f97cb7b4da34`
- Handoff head `5b4cff4cde7b013876c4f52b4c4c45bdea6345b7`
- Reviewed branch head `85778622c5cfce443a265908d716c9025cd92d6d`

## Findings

1. **P2** `src/Relay.Controller/Tasks/TaskValidation.cs:16` — Submission accepts opaque IDs that the inspection route cannot retrieve. A local Kestrel probe returned 201 when submitting the ID `..` and 404 for its percent-encoded GET because path normalization happens before the catch-all handler. A submitted ID containing NUL also returned 201 and its encoded GET returned 400. Agree on a transportable ID representation or reject unrepresentable IDs before any durable writes. Exercise the regular Kestrel path so manually setting TestServer's RawTarget cannot hide the routing discrepancy.
2. **P2** `src/Relay.Controller/Tasks/TaskStore.cs:111` — The journal copies the unvalidated contents of the title, identifiers and capabilities into the replay record. Structural validation accepts any nonblank string in those fields. A configured bearer pasted into a display field would be durably copied even though v0.1 excludes credentials and arbitrary paths from events. Define the accepted event-safe input boundary, reject configured credentials from those fields before persistence, and cover a synthetic sensitive input in the tests. Keep the accepted task ID and the event's correlation semantics aligned.
3. **P3** `tests/Relay.Tests/Tasks/TaskSubmissionTests.cs:230` — The simultaneous-retry test schedules two requests, either of which may finish before the other reaches SQLite. The same assertions pass for sequential replay. Use an explicit gate to prove overlap while obtaining write authority and check the committed task, idempotency record and sequence after the concurrent calls.

## Verification

- **PASS** — `git merge-tree --write-tree main 85778622c5cfce443a265908d716c9025cd92d6d` produced `4c2661b0ea104ddb608f717c7124e0fbf78839ed`. The 15 implementation files match the declared scope. The handoff changes only its document, and the orchestrator checkpoint changes only NOW.md. `git diff --check main...HEAD` passed.
- **PASS** — Plain `dotnet build` exited 0 with no warnings or errors. Plain `dotnet test` exited 0 with 17 passing tests. The suite covers v1 row preservation, rollback of failed schema creation, repeat migration with the same stream ID, authorization, malformed requests, operator-scoped keys, replay after expiry and restart, and rollback of the task, key and sequence after an injected journal failure.
- **PASS** — Local ephemeral-port Kestrel checks used a disposable database under ignored build output. Ordinary and percent-encoded space/slash/percent IDs returned 201 then 200.
- **FAIL** — Two accepted but uninspectable identifiers reproduced through the same socket-level checks, with HTTP results 201 then 404 and 201 then 400 as described above.
- **NOT-RUN** — Fencing, competing lease mutations, and replay consumers are later assignments. Review establishes no lease or stale-attempt guarantees.

## Re-review

**Verdict** Accept. All three findings are resolved at reviewed branch head `031f5247203409b9310018fb61787549ff15fd0e`.

- **PASS** — Plain `dotnet build` completed with zero warnings and errors. Plain `dotnet test` passed 19/19.
- **PASS** — The loopback Kestrel test rejects dot segments and control characters before any writes and round-trips accepted IDs with escaped route delimiters. The input checks reject fixture bearer values and explicit filesystem paths with no event, task, or idempotency changes. The deterministic write gate holds a writer while a competing request returns 503, then verifies an identical retry response and exactly one task, key, and event at sequence one.
- **PASS** — The correction commits cover task validation, credential checks, and the affected tests. The contract and README document the approved transport and display boundary. The remaining changes are verification records and the orchestrator checkpoint. `git diff --check` passed. The merge-tree check against current `main` at `798cc1afe3cb5b9ce3674edcf967b3a6123f2dfc` returned tree `727942100377c87268efdc68b6cecc408accfad6`.
- **NOT-RUN** — Worker lease fencing and replay belong to later assignments.
