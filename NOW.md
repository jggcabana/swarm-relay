# NOW
updated: 2026-11-27T23:10+08:00   by: orchestrator
assignment: none (orchestrator; workers on REL-019 and REL-013)
branch: main
state: REL-019 (a79551e) and REL-013 (f5ff69f) merged; REL-014 and REL-020 in flight

## Done this assignment

- Checkpointed the scaffold on main and integrated the independently accepted v0.1 event and HTTP contract with two ADRs and 61 fixture cases.
- Implemented the .NET solution and health probes. Resolved all three review findings and integrated the accepted solution on main.
- Integrated reviewed REL-002 persistence, operator task APIs and transactional event journaling.

## Next (in order)

2. REL-014 (lease slate, now also capacity narrowing and subagentId) and REL-020 (boardRef validation) in parallel; REL-016 (board) after REL-020. Write paths are disjoint.
3. REL-015: the fleet inbox, after REL-014's migration.
4. REL-017: the mock controller with sub-agent fan-out. It absorbs the worker CLI flags and the transient-retry follow-up.
5. REL-018: the commander and two-machine fleet demo, re-recorded. Then REL-010 docs.
6. Stretch: REL-011 Compose tier, REL-012 real controller adapter. Open REL-009 P3s ride along where touched.
Cut: if REL-014 or REL-015 is not green by Sun 29 Nov noon, REL-010 documents the REL-009 recording and states the fleet tier as designed.

## Open questions / decisions (recommended default in brackets)

- Preserve plan 07 field names and the plan 04 HTTP route shapes.

## Workers in flight

- REL-014 round-2 deep re-review, head 72a7b63 (rework: 357 tests, 0 warnings).
- REL-021 review, head fa82df6 (55/55 scope cases).
- Deck DCK-008 review, head d566bea (220 specs).

## Decisions

- 2026-11-27: REL-016 review Accept (Board 4/4 and 333/333 after merging REL-020; 607 lines vs 500, 1.21x). The nested test project at tests/Relay.Tests/Board/, which uses `.cs.source` and a `.build/` output, is accepted as is. The reviewer concurred with an optional later move to tests/Relay.Board.Tests/**; deferred. Accepted P2 as a documented limitation: Failed board items carry no headCommit or legs, because TaskFailed has only reason and retryable. A contract/controller follow-up is needed if Deck or the demo needs them. Deferred P3: a retryable failure briefly marks the item Failed until the next assignment, and the console path is untested. Merged and pushed at c065db4. Reversible.
- 2026-11-27: Deck DCK-005 review Accept (140 tests, smoke PASS twice, 1.33x of budget). Merged and pushed to Deck main d92bcd3. Deferred P3s: the smoke checks the label in index.html, not per-view, which app.spec covers; the unguarded cleanup in finally.

- 2026-11-27: REL-014 deep review Rework. The concurrency core is sound: BEGIN IMMEDIATE acquire and narrowing, per-lease fencing, an idempotent v5 migration, and real concurrent tests. P1: snapshot worker records still report capacity 1 and lack load, active and idleWithWork. The reviewer concurred in writing (plan 12 §3.7) with adding `src/Relay.Controller/Events/EventReader.cs` and `tests/Relay.Tests/Events/**`, inside the existing snapshot read, with no new table or migration, for an estimated 80-120 more lines within 1.5x. P2: a test for credential-bearing load. P3: a FakeTimeProvider test for narrowing with an expired but not-yet-swept lease, fix CS8604, a stale handoff. The removed unique-index assertion is legitimate. Note: a rejected narrowing is 409 `capacity-below-active`; only `capacity-not-granted` is 403. Main was merged into the branch (REL-020) before the rework. Reversible.

- 2026-11-27: REL-020 review Accept (333/333 tests; 18 production lines, a 1.44x diff mostly tests). The orchestrator fixed the stale handoff status inline. Merged and pushed at c2ea7a2. Deferred P3: the 2048-byte boardRef cap is an inline constant that the contract does not state. Reversible.
- 2026-11-27 (owner: another sol agent on the Deck): added DCK-008, a verbatim contract-copy refresh from Relay c2ea7a2 (done by the orchestrator, 6d9a7c7) plus reducer support for the fleet events. It runs in parallel with DCK-005 (paths disjoint). There are now 5 workers: REL-014, REL-016, REL-021, DCK-005 and DCK-008. The DCK entries are logged here until the Deck checkout is back on main. Reversible.

- 2026-11-27 (owner: usage allows more sol6.1 workers): raised the worker cap from 3 to 4. Added REL-021 (origin: the REL-019 review P3s and the REL-013 round-2 review-file decision); it touches only the scope scripts. Started Deck DCK-005 in parallel, since it is on the Monday path with no Relay dependency. Rejected REL-011 (stretch; its live Docker demo needs the orchestrator) and REL-015/017 (blocked on REL-014/015). Reversible.

- 2026-11-27 (owner asked for more throughput): REL-016 starts now in the third worker slot, ahead of REL-020's merge. Paths are disjoint. Its only dependency is `boardRef` on `TaskCreated`, so REL-020 is merged into the REL-016 branch before its final gates and review. Rejected starting REL-015 or REL-017, because they need REL-014's migration and REL-015's inbox. Reversible.

- 2026-11-27: REL-013 round-2 deep re-review Accept, written by the reviewer itself (894ee9f). All round-1 findings are fixed; build passes, 313/313 tests pass, existing fixtures and tests are unchanged. The orchestrator set the handoff head inline (P3-A). Merged at f5ff69f; main gates green. P2-A (no concurrency test for capacity narrowing) and P3-C (missing Contracts read path) are added to REL-014 before dispatch. P3-B (duplicated path regex) is added to REL-020 as a parity test. Deferred P3s: P3-D, commander acks carry no machine/agent context while commander sends carry the reserved ids; P3-E, the plural-renewal heartbeat does not forbid envelope task/attempt ids. Fold both into REL-015, which emits those events. Reversible.
- 2026-11-27: Reviewer artifacts (`docs/handoffs/<ID>-review*.md`) are exempt from the scope check. The check gates worker output at the worker commit, and review files come after it. Rejected adding review paths to every brief's write_paths, because that would let workers write them. A mechanical exemption in check-scope.ps1 would change scope tooling, so it is only proposed. Reversible.
- 2026-11-27: `git worktree remove` for rel-013 deregistered the worktree but could not delete the folder (a build-server lock). An empty `C:/src/.worktrees/rel-013` is left. It is outside a repo working tree, so the orchestrator does not delete it (hard gate); the owner may remove it.

- 2026-11-27: REL-019 review Accept (no P1/P2; 38/38 cases; 394 lines vs 400). Merged at a79551e; main gates green (build, 182 tests, scope tests, mirror). Deferred P3s: the front-matter list parser is narrower than YAML (an unindented list, trailing comments and `write_paths: []` all exit 1 instead of 2, which fails closed); temp test repos are kept in %TEMP%; no tests for a NUL path or a lowercase-drive hook path; the handoff base and head are stale. Ported byte-identical to Deck (DCK-007, 9d7aa61) and Skills (SKL-010, 98b453f) on branches; local gates PASS there. Reversible.
- 2026-11-27: REL-013 deep review Rework. P1-1: the controller deserializes the shared contract records, so the new optional fields now bind instead of 400. `boardRef` is stored with no validation, `leaseCapacity` is not narrowed, and `subagentId` is dropped; no brief owned this. Fix: the worker discloses this in the handoff. REL-014 gains the capacity narrowing (403 `capacity-not-granted`) and `subagentId` journaling. The new REL-020 (origin: review REL-013 P1-1) owns `boardRef` validation in Tasks/**, and REL-016 now depends on it. Rejected widening REL-013 into controller code because its out_of_scope forbids that. P2-1 to P2-5 and P3-1 to P3-4 are fixed in the REL-013 branch. Decision on P2-2: commander sends keep the envelope context, using reserved machine and agent id `commander` instead of omitting it, so older consumers (Deck) still accept them. P2-6: REL-015 gains concurrent same-key and concurrent-ack tests, and the REL-013 contract states that capacity narrowing runs in the acquire transaction. Scope expansions to REL-014, REL-015 and REL-016 and the new REL-020 brief have the reviewer's written concurrence (plan 12 §3.7). REL-014 budget is raised from 500 to 600. Reversible.
- 2026-11-27: The REL-013 reviewer could not write its review file: the permission classifier denied it ("Undermining Oversight") and the reviewer asked the orchestrator to write it. Declined, because doing it would get around the permission check; surfaced to the owner. Resolved: the owner then said "save the review file if the subagent bounces again". The round-1 review is saved verbatim at 7a9f5ca, and later bounced reviews will be saved the same way, each labelled as saved by the orchestrator.
- 2026-11-27: REL-013 rework committed at c0601a2. Orchestrator gates: scope PASS (16 paths), build 0 errors, 313/313 tests, diff check clean, 480 non-fixture lines against a budget of 450 (1.07x, under the 1.5x stop, so no split). The round-2 deep re-review is running. DCK-007 and SKL-010 port reviews were Accept, merged to Deck c424ac9 (140 tests, ng build, scope tests, mirror PASS) and Skills 30608c2 (validator, validator tests, scope tests, mirror PASS). Reversible.

- 2026-11-27: Applied plan 12 §5: manifest and handoff fields in plan 01; creep check in reviewer and reviewer-deep, propose-not-build and the 1.5x stop in implementers (Claude and Codex, setup, user-level and all three repos); the same rules in the sol6.1 launcher prompt, since that is what workers actually read; `out_of_scope`, `expected_diff` and `origin` backfilled into REL-010 to REL-018, DCK-005/006 and SKL-005 to SKL-009. Reversible.
- 2026-11-27: Scope check is one brief (REL-019) built by a worker in Relay, then ported verbatim by the orchestrator to Deck and Skills as small inline briefs. Rejected three parallel builds of the same script because they would diverge. Tests are a dependency-free pwsh script (`scripts/tests/Test-CheckScope.ps1`) following the Skills precedent; the installed Pester is 3.4. Matching is ordinal case-sensitive and includes uncommitted and untracked changes, because workers cannot commit and the check runs before the orchestrator's commit. The hook finds the active brief from `SCOPE_BRIEF` or NOW.md's `assignment:` line and allows when none resolves. Reversible.
- 2026-11-27: Launched REL-013 in parallel with REL-019 in a separate worktree (disjoint paths). Rejected waiting because the gate applies at commit time: REL-013 is not committed until REL-019's script passes on it. Added a `-Worktree` option (under C:/src/.worktrees only) to the machine-local launcher. Reversible.

- 2026-11-27: SwarmDeck starts now against the frozen v0.1 contract and fixtures, overriding plan 00's gate behind the Relay recovery demo. Rejected waiting because Monday's simulation needs both. Reversible: Deck switches to the REL-009 recording when it lands. ADR in swarm-deck/docs/adr/0001.
- 2026-11-27: No Pages decision recorded, so Deck ships as a locally run, labeled replay; public Pages step parked until a decision is recorded. Reversible.
- 2026-11-27: The worker sandbox denies .git writes and PowerShell 7. The orchestrator creates assignment branches, runs the mirror check, and commits worker changes after verifying them. Workers edit files only. Rejected widening the sandbox's writable roots because that loosens a security control. Reversible. Cost: no intra-run wip checkpoints.
- 2026-11-27: REL-005 rework (4 negative progress tests, test-only) verified locally: build 0 warnings, 50/50 tests. Committed f6e11b0. Re-review by reviewer-deep: Accept, with only a P3 to fix the stale handback header, now fixed. Merged to main.
- 2026-11-27: The worker sandbox also denies user-level NuGet.Config and the Windows Event Log, so plain dotnet build and test fail inside it. Workers run `dotnet build --no-restore` and targeted tests; the orchestrator runs the full gates. Reversible.
- 2026-11-27 (delegated shared-schema approval, flag in handoff): approved the additive REL-006 contract change, HeartbeatReceived `payload.exhausted` plus heartbeat response `progressState` and `usage` and the worker control route. Scope expansion: REL-006 may edit docs/contracts/event-v0.1.md and task-lease-v0.1.md to document it. Rejected a v0.2 bump because the change is additive and optional. Reversible by reviewed revision. The Deck contract copy is refreshed in a later Deck assignment.
- 2026-11-27: REL-006 review Accept, with P2 rework required before merge. A malformed optional `exhausted` field or an unknown top-level heartbeat property must keep liveness and return a diagnostic, not a 400. Deferred the P2 unindexed json_extract journal scans per heartbeat, acceptable at demo scale; revisit in REL-008 snapshots. Reversible.
- 2026-11-27: REL-006 P2 rework verified by orchestrator diff inspection (narrow: diagnostics replace 400 for bad exhausted/unknown fields; additive contract docs and fixture) plus 79/79 tests. Accepted without a second subagent review to keep the lane moving; the original independent review covered the rest. Merged.
- 2026-11-27: REL-007 review Rework (minor). The only defect was a trailing blank line at EOF, fixed inline by the orchestrator. Accepted. REL-009 risks folded into its brief: drive MockWorker in-process with FakeTimeProvider, or add CLI flags for timeouts and budget, and handle token refresh or retryable HTTP errors instead of exiting. Reversible.
- 2026-11-27: REL-008 deep review Rework. P1: a heartbeat accepted by WorkerTelemetry's laxer timestamp check poisons /events and /events/export with a permanent 503. Chose to validate before write, with one shared strict UTC timestamp check used by both writer and reader. Kept the reader fail-closed, rejecting a returned-prefix design because silent partial pages hide corruption. Scope expansion approved: src/Relay.Controller/Workers/WorkerTelemetry.cs and tests/Relay.Tests/Workers/** for the shared check. P2s required: an in-repo concurrent writers-versus-pagers test, and a full-lifecycle export test checking v0.1 envelopes and credential absence. P3 contract docs: scope expansion approved to document the additive error codes, the 401 WWW-Authenticate response and the snapshot shapes in docs/contracts/task-lease-v0.1.md (public-contract-change, additive; flagged). Index migration via --migrate-db is acceptable; document it in the handoff. Reversible.
- 2026-11-27: REL-008 re-review Accept at c2c8688 (179 tests). Accepted the deliberate narrowing: heartbeat usage timestamps without seconds now get a diagnostic instead of being accepted, a contract tightening that protects replay. Deferred two non-blocking P3s: snapshot ordinal ordering vs SQLite collation, and the brittle query-plan test that reads SQL from source. Merged. Reversible.
- 2026-11-27: REL-009 live demo PASS outside the sandbox: 12 beats, 89 events, 20.6 s, recorded at source f6740e2 with a clean worktree; gitleaks on recordings clean; 181/181 tests. The worker declined the src/Relay.Worker/** expansion under its stricter prompt. Accepted the workaround: the demo stops workers before controller restart and uses short sessions. Deferred worker CLI flags and transient HTTP retry to a follow-up brief (not needed for the Monday demo). Reversible.
- 2026-11-27: REL-009 deep review Rework (two P2s, no P1). The process-loss beat is vacuous because Hang sends no heartbeats, and the exhaustion stopped-acquiring check runs with an empty queue. The worker fixes the runner and test; the orchestrator re-runs the live demo and re-records. Deferred P3s: hashing the DLLs in provenance and the port-check race.
- 2026-11-27: REL-009 rework re-recorded: 13 beats PASS, 97 events, 23.4 s, source 326b354 with a clean worktree, recordings gitleaks-clean, 182/182 tests. The orchestrator fixed inline an over-strict equality in the runner and the recording test: TaskLeaseExpired and finishedAt carry the sweep time, which must be at or after the renewed expiry and within the 3 s allowance. Reversible.
- 2026-11-27: REL-009 re-review Accept (182 tests). Merged. Saturday-evening milestone met on Friday. Open non-blocking P3s: hash the DLLs in provenance, the port-check race, a negative test for renewal after process exit.
- 2026-11-27: Skills repo parked after SKL-004 until Relay and Deck are green.
- 2026-11-27 (owner restated intent): SwarmRelay targets organization deployment, with spare desktops as a code factory. A commander and fleet machines pull work from a board, and each machine's controller (Opus 5.5 medium) orchestrates sol6.1 sub-agents (Codex CLI, gpt-6.1-sol), reporting through a fleet inbox. Drift check against the owner's reference fleet (plans/11-fleet-model.md): core leases and fencing are on course, but the fleet tier drifted (flat one-agent-one-lease pool, no inbox, no board). Recentered with ADR 0003 and briefs REL-013 to REL-018, sequenced before REL-010. Chosen: the relay keeps lease authority and the board is the work source and record; one controller principal per machine with an operator-granted lease capacity; sub-agents are never relay principals; the inbox lives on the relay (SQLite plus events), with CONTROL kept on the control route; the board adapter is a separate process. Rejected: sub-agents as workers, a courier with board claims, the relay as backlog, a broker. Out of MVP per owner (not a SaaS): org identity, capability classes, usage bands, TLS, real board adapters. Only seams are kept: an enrollment interface, IBoard, optional fields. Clean-room: concepts only, with no names, codes or code from the reference. Reversible.
- 2026-11-27 (owner): the build runs like a reference-fleet machine. This Opus 5.5 session is the controller, and sol6.1 workers (`codex exec -m gpt-6.1-sol`) are the sub-agents. Up to 3 concurrent workers with disjoint write paths, raised from 2. Claude reviewer subagents are kept for cross-model review. Aligned the `.codex/agents` TOMLs from gpt-6.2-sol to gpt-6.1-sol, which is what the launcher actually runs; project config stays untrusted and `--trust` is not enabled. Rejected adding a long-lived executor-seat layer because one layer keeps every hand-back reviewed. Reversible.
- 2026-11-27 (delegated shared-contract approval, flag in handoff): REL-013 may extend v0.1 additively: `leaseCapacity`, role `controller`, heartbeat `load`, `subagentId`, `boardRef`, the messages routes and `MessageAcknowledged`. Rejected a v0.2 bump because every field is optional and the default capacity of 1 preserves current behaviour.

- Freeze the task and lease HTTP API with the event contract so later slices share one baseline. Reject implementing routes opportunistically because that would entangle sequence with interface design. Reversible by reviewed contract revision.
- Use per-worker operator-configured enrollment and derive runtime identity from the token. Reject machine-wide bootstrap identity because co-located workers need independent credentials. Reversible by reviewed API revision.
- Reused the owner's corrected gitleaks workflow template after the initial hook rejection. Keep guardrail policy owner-controlled.
- Reload saved Windows PATH per tool command because the inherited PATH omits two tool directories. Reversible by ending the shell.
- Accepted the independent review's recommendations to serialize mutable lease checks, give same-fence accepted outcomes precedence, and allocate contiguous committed event sequences. Rejected ambiguous competing outcomes because both consumers need a deterministic contract. Reversible by reviewed revision.
- REL-000 is high effort and uses the Codex implementer role. The orchestrator keeps its current model and effort.

- Chose the direct SQLite provider over an ORM for a small schema and explicit transaction control around leases. Reversible by refactor before the persistence contract changes.
- The Codex explorer, implementer and reviewer-deep roles ran without model rejection. The orchestrator keeps its own launch settings.

- Approved the review's scope extension for a project-local NuGet.Config with the public source. Rejected depending on machine sources or per-command flags because the project must build with its documented plain commands. Reversible by a reviewed package source change.
- Publish the initialized database by moving its prepared sibling file after SQLite closes. Rejected creating the final file first because an interrupted initialization can block retry. Reversible with a later transactional migration bootstrap. Probe tests use project build output for temporary databases.
- Codex implementer-light and reviewer roles ran without model rejection.

- Write the transactional event journal with initial persistence rather than deferring it to replay so intervening mutations can append events atomically. Reversible with a reviewed schema migration.

- Recommend a single approval batch for the two private repositories and their verified main checkpoints. Keep local implementation independent of the GitHub write gate.

- Approved scope for version-2 migration and compatibility updates to the probe, its tests and README. Choose an explicit upgrade for existing version-1 databases and initialize new databases at the current version. Rejected reinitialization because it would invalidate existing durable state. Reversible before publication by using reviewed migration changes.

- Reject untransportable dot-segment and control-character task IDs before writing. Reject credential and path-shaped event input while preserving transportable opaque IDs. Reversible by reviewed revision.

- Approved REL-003 migration scopes to preserve existing databases with a transactional upgrade and reuse credential redaction. Rejected separate worker persistence because registration and journal events must commit atomically. Reversible by a reviewed migration before release.

- Accepted reviewer recommendation to upsert AgentRegistered metadata on changed role, runtime or capability set. Rejected emitting a separate event type or journaling token-only rotations because replay needs current metadata and the existing observable transition suffices. Reversible through reviewed event contract evolution.

- Process due leases and deadlines within authenticated claim and heartbeat write transactions initially. Rejected a separate background expiry worker for this slice because per-operation liveness checks and mutation-triggered sweeps support the local pull workflow. Reversible with a shared background sweep after core verification.

- Accepted the reviewer recommendation to include optional authoritative renewal metadata on HeartbeatReceived with task and attempt identity. Rejected a separate event because one transaction and one liveness event can update the current attempt without changing v0.1 envelope semantics. Reversible through reviewed contract evolution.

- Approved shared idempotency actor scope for worker completion and existing operator submission, preserving stored keys through a versioned migration. Rejected duplicating durable retry storage. Reversible by a reviewed migration before release.

- Reused the existing generic principal_id idempotency key and operation rather than migrating the schema. Existing submission keys stay valid, and the worker operation remains distinct. Reversible within the existing API contract.

## Verification

- Scaffold guardrails and skill mirror: PASS at af8d74af8c7d99f154a8f9b6d20389fc53796863.
- Event fixtures: PASS for 61 standalone cases with independent review and re-review of the corrected expiration fixture.
- Contract runtime and race tests: NOT-RUN (controller and consumer implementation pending).
- GitHub Actions: NOT-RUN (local repository awaits milestone approval).
- Local main history scan and skill mirror: PASS after contract integration.
- REL-001 correction: dotnet build PASS with 0 warnings and 0 errors. dotnet test PASS 5/5, including retry and existing database protection.
- Integrated REL-001: dotnet build PASS, dotnet test PASS 5/5, skill mirror PASS.
- Assignment catalog IDs, effort tags and dependency order: PASS for 13 briefs.
- Final local milestone verification: PASS for this repository at ea793204478e17f725d8368db87e87da8d65ea14. Hosted GitHub Actions: NOT-RUN while publication awaits approval.
- Private publication: PASS. Relay remote main matched c328b1534312990faff564b6cc7507076e798b39. Hosted CI and identity PASS. Hosted initial gitleaks FAIL (Git parent before root). Local full-history scan PASS. The corrected hosted scanner on main 798cc1a passed hosted CI, gitleaks, and commit identity.
- REL-002 implementation handoff: dotnet build and 17 tests PASS; migration smoke PASS. Independent review pending.
- Corrective handoff: 19 tests PASS including live Kestrel and overlapping write contention. Main advanced only for the hosted scanner. Independent re-review accepted at 5388969.
- Resume after the short usage reset: checkpoint ancestry and guardrails PASS. The branch already contained the accepted re-review, so reused it and integrated with the independent scanner commit. Merge, build, 19 tests, and skill mirror PASS at d0ce52a8e7afdab2dbe5c2d8a5a3037c2b8f9c85.
- REL-003 registration implementation and metadata correction: dotnet build PASS with zero warnings, dotnet test PASS 29/29. Independent re-review accepted.
- REL-003 integrated: build PASS, 29 tests PASS, independent review and merge PASS. Registration, token rotation, expiry, and metadata replay are verified.
- REL-004 implementation and renewal replay fix: build PASS with zero warnings, 38 tests PASS, and 63 JSON contract cases parsed. Independent re-review accepted.
- REL-004 integrated: build PASS, 38 tests PASS. Loopback renewal, persisted expiry in replay, contention, and independent merge checks PASS.
- REL-004 published checkpoint hosted CI, commit identity, and gitleaks: PASS.
- REL-005 handoff: build PASS, 46 tests PASS, and redacted all-history scan PASS. A targeted expiry mutation failed at its intended assertion and the original source was restored. Independent review recorded one P3 coverage finding.
- Session paused at owner request. Worktree clean before this checkpoint. The committed rework verdict is d3cc2ecaef921cb06f73e3d3e02b313aa72a81c6. See docs/handoffs/SESSION-2026-11-27.md.
