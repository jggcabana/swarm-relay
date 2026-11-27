# REL-013 review (reviewer-deep), round 1

Verdict: **rework**

> Saved by the orchestrator at the owner's request (2026-11-27). The reviewer was denied writing this file, so its reported text is recorded verbatim below. Round 2 follows as `REL-013-review-2.md`.

## Revisions

- Base: `c07af81ed3869ece54a70d9ec8b5932115255b9c` (equals the current `main` tip)
- Head: `abd82f56d66a6861ded106a73e499a23ef88fc6b` (one commit, `wip(REL-013): additive fleet contract, records and fixtures`)
- `git merge-tree --write-tree main HEAD`: clean, tree `1f481b82e11cf97b4828caf247605f4338236217`, exit 0.
- The handoff's Base/Head section is stale: it says base `5832604`, head unchanged and work uncommitted. The actual base and head are above (P3-4).

## Creep check (plan 12)

- I read the brief, including `out_of_scope` and `expected_diff: 450`, before the diff.
- `pwsh -NoProfile -File C:/src/swarm-relay/scripts/check-scope.ps1 -Brief docs/assignments/REL-013.md -Base c07af81` gave `scope: PASS (16 paths)` with exit 0. `git diff --name-status` shows 11 modified and 5 added files, with no renames or deletes. Every path is inside `write_paths`.
- Diff size: 2167 insertions and 12 deletions in total. That is 398 insertions without `docs/contracts/fixtures/fleet.json` (1769 lines of fixture data), within `expected_diff: 450`. The handoff reports 410 lines without fixtures. No unreported overrun.
- Existing `valid.json` and `invalid.json` are unchanged. The only test-file change is the new `tests/Relay.Tests/Contracts/FleetContractTests.cs`. No existing test was edited.
- Out of scope: no new event type beyond `MessageAcknowledged`, no field, route or code renamed or removed, no v0.2 bump, and no org identity, capability classes, usage bands or TLS. But "no controller behaviour changes" is violated indirectly (P1-1).
- Trace, forward: acceptance 1 maps to both contract docs. Acceptance 2 maps to the 93 fixture cases (each new field valid and invalid, control, oversized, utf8-oversized, raw-body-2049) plus three facts. The handoff says four facts; there are three. Acceptance 3 maps to the unchanged fixtures and tests.
- Trace, reverse: the plural activeLeases/renewals and active/idleWithWork additions are justified. REL-014's acceptance needs them, and REL-014 may not edit contracts or src/Relay.Contracts. WorkerEnrollment and HeartbeatLoadPayload do not map cleanly to a bullet (P2-5).

## Verification (re-run by reviewer)

| Command | Exit | Result | Notes |
| --- | --- | --- | --- |
| check-scope.ps1 -Brief docs/assignments/REL-013.md -Base c07af81 | 0 | PASS | 16 paths |
| dotnet build | 0 | PASS | 0 warnings, 0 errors |
| dotnet test | 0 | PASS | 278/278 (96 are new: 93 fixture cases plus 3 facts) |
| git diff --check c07af81 HEAD | 0 | PASS | |
| git merge-tree --write-tree main HEAD | 0 | PASS | clean |
| pwsh ./scripts/sync-skills.ps1 -Check | n/a | NOT-RUN | not a brief verification leg |

## Findings

P1-1: Additive records silently change controller behaviour, and no downstream brief owns the fix.
- The controller deserializes with UnmappedMemberHandling.Disallow (TaskStore.cs:18, WorkerEndpoints.cs:15, progress via TaskStore.WireJson). Before this change, boardRef, leaseCapacity and subagentId got 400. They now bind to the new properties with no validation.
- boardRef is persisted in manifest_json, included in idempotency comparison, and echoed in submission, acquisition, inspection and snapshot. Blank, path-shaped and credential-shaped values pass. ContainsCredential at TaskEndpoints.cs:53-57 does not check it, and TaskCreated omits it (TaskStore.cs:92). This contradicts task-lease-v0.1.md:122.
- Registration with leaseCapacity 16 against a ceiling of 1 returns 200 with capacity 1, not 403 capacity-not-granted. Values 0 and null are accepted.
- subagentId is accepted and dropped instead of journaled.
- This violates out_of_scope "no controller behaviour changes". It is not disclosed in the handoff and not tested.
- No brief has src/Relay.Controller/Tasks/** in write_paths (REL-014: Leases/Workers/Persistence; REL-015: Messages/Persistence/Program.cs; REL-016: no controller changes). REL-014's acceptance omits subagentId.
- Required: assign an owner (recommended: add Tasks/** and the boardRef bullet to REL-014, or a small brief before REL-016), add subagentId journaling to REL-014, and disclose the interim behaviour in the REL-013 handoff.

P2-1: FleetValidation.SafeText (FleetValidation.cs:70) diverges from the existing TaskValidation path rule (TaskValidation.cs:83), which REL-015 is told to reuse. EventJournal.cs:47-48 throws InvalidOperationException when Classify is not accept, so input that passes HTTP validation can turn into a 500. Comparison of both patterns, loaded from the source files:
- "Done 3 / 4 legs": fleet rejects, existing accepts.
- "(C:" + backslash + "tmp)": fleet accepts, existing rejects.
- backslash + "foo": fleet accepts, existing rejects.
- "./x" in quotes: fleet accepts, existing rejects.
Required: use one rule for these fields, and add these cases as fixtures.

P2-2: Commander-sent AgentMessageSent drops plan 07's required machine and agent context (EventValidation.cs:25-26; event-v0.1.md:91). Under "malformed events do not advance the projection watermark", consumers built on the old rules (Deck) stop at the first such event. Required: keep the context, or record the relaxation explicitly as a flagged public-contract-change decision with a Deck compatibility note.

P2-3: "commander" and "broadcast" are not reserved. IsLabel accepts them as worker or machine IDs, while commander-ness is decided by string equality (EventValidation.cs:25-27; task-lease-v0.1.md:128-130). A worker enrolled as commander could impersonate the operator, and a machine with that name collides with the commander inbox. Required: reserve both IDs, add a rule, and add a fixture.

P2-4: task-lease-v0.1.md:134 says unknown fields get invalid-request and that MessageBody checks the JSON shape. FleetValidation.Message (FleetValidation.cs:48) accepts extra properties, and no fixture covers them. The validator also does not enforce that commander sends omit context. Required: reject unknown fields and add a fixture, or reword the doc.

P2-5: Speculative or misleading public records.
- WorkerEnrollment (Contracts/Workers/WorkerRegistration.cs:9) is not a wire shape. Enrollment is config (Relay:WorkerEnrollments), and the record duplicates the controller's internal type name. Remove it, and document the capacity config key and the invalid-config behaviour.
- HeartbeatLoadPayload (FleetPayloads.cs:8) is a partial HeartbeatReceived payload and would drop cpu, ram, exhausted and renewal. Remove it or complete it.
- The other new payload records have no round-trip test. Add one.

P2-6: The contract asserts concurrency properties that REL-015's acceptance does not require tests for: concurrent same-key sends, and concurrent acks from co-located controllers producing exactly one MessageAcknowledged. The contract does not say the capacity-below-active narrowing check (task-lease-v0.1.md:114) runs in the same serialized write transaction as acquisition. Required: state that in the contract, and add those tests to the REL-015 and REL-014 acceptance before dispatch.

P3:
- P3-1: WorkerLoad counts are int (WorkerHeartbeat.cs:31), but the validator allows values up to 2^53, so a validated load can fail deserialization.
- P3-2: For plural heartbeats (task-lease-v0.1.md:116), the contract does not say which HeartbeatReceived carries load, or how a stale-attempt diagnostic identifies its lease.
- P3-3: A FleetMessage has senderId (the worker ID) but replies target machine IDs, so a lookup is needed. "That machine's authenticated controllers" does not say whether non-controller roles may read the inbox.
- P3-4: The handoff is stale (wrong base and head, no orchestrator gate results) and claims four facts where there are three.

## Reasons

The contract is otherwise strictly additive. Fixtures and tests are unchanged, the build and tests are green, the scope check passes, capacity defaults to 1, CONTROL and oversized bodies are covered, message types and targets are closed, and the new codes have operator actions. It still cannot be merged as is. P1-1 changes live controller input handling and leaves boardRef unowned. P2-1 can turn valid input into journal exceptions. P2-2 through P2-4 leave REL-015 and Deck with ambiguities this contract exists to remove. Fix P1-1 (brief amendment plus disclosure), P2-1 through P2-5 in this branch, and P2-6 in the downstream briefs, then re-review.
