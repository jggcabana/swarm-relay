# NOW
updated: 2026-11-27T00:00+08:00   by: codex
assignment: REL-000 (docs/assignments/REL-000.md)
branch: feat/rel-000-contract   base: af8d74af8c7d99f154a8f9b6d20389fc53796863   last green: af8d74af8c7d99f154a8f9b6d20389fc53796863
state: in-progress

## Done this assignment

- Checkpointed the scaffold on main and prepared the v0.1 contract brief.

## Next (in order)

1. Implement and independently review REL-000 (high effort).
2. Scaffold and verify the Relay .NET solution.

## Open questions / decisions (recommended default in brackets)

- Preserve plan 07 field names and the plan 04 HTTP route shapes.

## Decisions

- Freeze the task and lease HTTP API with the event contract so later slices share one baseline. Reject implementing routes opportunistically because that would entangle sequence with interface design. Reversible by reviewed contract revision.
- Use per-worker operator-configured enrollment and derive runtime identity from the token. Reject machine-wide bootstrap identity because co-located workers need independent credentials. Reversible by reviewed API revision.
- Reused the owner's corrected gitleaks workflow template after the initial hook rejection. Keep guardrail policy owner-controlled.
- Reload saved Windows PATH per tool command because the inherited PATH omits two tool directories. Reversible by ending the shell.
- REL-000 is high effort and uses the Codex implementer role. The orchestrator keeps its current model and effort.

## Verification

- Scaffold guardrails and skill mirror: PASS at af8d74af8c7d99f154a8f9b6d20389fc53796863.
- Event and HTTP contract verification: NOT-RUN (implementation pending).
- GitHub Actions: NOT-RUN (local repository awaits milestone approval).
