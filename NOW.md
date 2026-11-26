# NOW
updated: 2026-11-27T00:10+08:00   by: codex
assignment: REL-001 (docs/assignments/REL-001.md)
branch: feat/rel-001-dotnet-scaffold   base: c158e939231fe1b0c59c00510b0a00c6c456ae26   last green: c158e939231fe1b0c59c00510b0a00c6c456ae26
state: in-progress

## Done this assignment

- Checkpointed the scaffold on main and integrated the independently accepted v0.1 event and HTTP contract with two ADRs and 61 fixture cases.

## Next (in order)

1. REL-001 (low effort). Scaffold and verify the Relay .NET solution with the implementer-light role.
2. Integrate the reviewed scaffold, then queue the Relay and Skills catalogs.

## Open questions / decisions (recommended default in brackets)

- Preserve plan 07 field names and the plan 04 HTTP route shapes.

## Decisions

- Freeze the task and lease HTTP API with the event contract so later slices share one baseline. Reject implementing routes opportunistically because that would entangle sequence with interface design. Reversible by reviewed contract revision.
- Use per-worker operator-configured enrollment and derive runtime identity from the token. Reject machine-wide bootstrap identity because co-located workers need independent credentials. Reversible by reviewed API revision.
- Reused the owner's corrected gitleaks workflow template after the initial hook rejection. Keep guardrail policy owner-controlled.
- Reload saved Windows PATH per tool command because the inherited PATH omits two tool directories. Reversible by ending the shell.
- Accepted the independent review's recommendations to serialize mutable lease checks, give same-fence accepted outcomes precedence, and allocate contiguous committed event sequences. Rejected ambiguous competing outcomes because both consumers need a deterministic contract. Reversible by reviewed revision.
- REL-000 is high effort and uses the Codex implementer role. The orchestrator keeps its current model and effort.

- Chose the direct SQLite provider over an ORM for a small schema and explicit transaction control around leases. Reversible by refactor before the persistence contract changes.
- The Codex explorer, implementer and reviewer-deep roles ran without model rejection. The orchestrator keeps its own launch settings.

## Verification

- Scaffold guardrails and skill mirror: PASS at af8d74af8c7d99f154a8f9b6d20389fc53796863.
- Event fixtures: PASS for 61 standalone cases with independent review and re-review of the corrected expiration fixture.
- Contract runtime and race tests: NOT-RUN (controller and consumer implementation pending).
- GitHub Actions: NOT-RUN (local repository awaits milestone approval).
- Local main history scan and skill mirror: PASS after contract integration.
