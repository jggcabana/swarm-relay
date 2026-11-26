# NOW
updated: 2026-11-27T00:41+08:00   by: codex
assignment: REL-MILESTONE
branch: main   base: 43c56d8841fcd31e3a02d70036e490031576a1ff   last green: ea793204478e17f725d8368db87e87da8d65ea14
state: in-progress

## Done this assignment

- Checkpointed the scaffold on main and integrated the independently accepted v0.1 event and HTTP contract with two ADRs and 61 fixture cases.
- Implemented the .NET solution and health probes. Resolved all three review findings and integrated the accepted solution on main.

## Next (in order)

1. Await owner approval to create both private repositories and push the approved main checkpoint commits.
2. Continue REL-002 (high effort). The GitHub milestone approval is independent of local implementation.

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

- Approved the review's scope extension for a project-local NuGet.Config with the public source. Rejected depending on machine sources or per-command flags because the project must build with its documented plain commands. Reversible by a reviewed package source change.
- Publish the initialized database by moving its prepared sibling file after SQLite closes. Rejected creating the final file first because an interrupted initialization can block retry. Reversible with a later transactional migration bootstrap. Probe tests use project build output for temporary databases.
- Codex implementer-light and reviewer roles ran without model rejection.

- Write the transactional event journal with initial persistence rather than deferring it to replay so intervening mutations can append events atomically. Reversible with a reviewed schema migration.

- Recommend a single approval batch for the two private repositories and their verified main checkpoints. Keep local implementation independent of the GitHub write gate.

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
