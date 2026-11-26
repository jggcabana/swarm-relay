# NOW
updated: 2026-11-27T00:08+08:00   by: codex
assignment: REL-000 (docs/assignments/REL-000.md)
branch: feat/rel-000-contract   base: af8d74af8c7d99f154a8f9b6d20389fc53796863   last green: 99806eb08f291df3c470a3cdd44fbfe4b69abca4
state: in-progress

## Done this assignment

- Checkpointed the scaffold on main and implemented the v0.1 event and HTTP contract with two ADRs and 61 fixture cases.

## Next (in order)

1. Re-review the REL-000 corrections and integrate after acceptance (high effort).
2. Scaffold and verify the Relay .NET solution.

## Open questions / decisions (recommended default in brackets)

- Preserve plan 07 field names and the plan 04 HTTP route shapes.

## Decisions

- Freeze the task and lease HTTP API with the event contract so later slices share one baseline. Reject implementing routes opportunistically because that would entangle sequence with interface design. Reversible by reviewed contract revision.
- Use per-worker operator-configured enrollment and derive runtime identity from the token. Reject machine-wide bootstrap identity because co-located workers need independent credentials. Reversible by reviewed API revision.
- Reused the owner's corrected gitleaks workflow template after the initial hook rejection. Keep guardrail policy owner-controlled.
- Reload saved Windows PATH per tool command because the inherited PATH omits two tool directories. Reversible by ending the shell.
- Accepted the independent review's recommendations to serialize mutable lease checks, give same-fence accepted outcomes precedence, and allocate contiguous committed event sequences. Rejected ambiguous competing outcomes because both consumers need a deterministic contract. Reversible by reviewed revision.
- REL-000 is high effort and uses the Codex implementer role. The orchestrator keeps its current model and effort.

## Verification

- Scaffold guardrails and skill mirror: PASS at af8d74af8c7d99f154a8f9b6d20389fc53796863.
- Event fixtures: PASS for 61 standalone cases in implementation and initial review. Expiration timestamp checked again after correction.
- Contract runtime and race tests: NOT-RUN (controller and consumer implementation pending).
- GitHub Actions: NOT-RUN (local repository awaits milestone approval).
