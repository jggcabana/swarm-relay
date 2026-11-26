# NOW
updated: 2026-11-26T23:59+08:00   by: codex
assignment: REL-BOOTSTRAP
branch: main   base: initial repository   last green: initial scaffold commit (this checkpoint)
state: in-progress

## Done this assignment
- Initialized main with neutral repo instructions, SDK pin, runner configuration, skill mirror check and CI guardrails.

## Next (in order)

1. Freeze the v0.1 event and task/lease API contracts and record the architecture decisions.

## Open questions / decisions (recommended default in brackets)

- Follow the resolved plans and the dependency order in the assignment manifests.

## Decisions

- Bootstrap directly on the unborn main branch because an assignment branch requires a starting commit. Reversible in future repository setup.
- Use the saved Windows PATH in each Codex command that needs the installed Git tools. The inherited PATH omits two directories. This process-only adjustment keeps the machine environment and guardrail configuration intact and is reversible by ending the shell.

- The owner corrected the CI template regex after the initial hook rejection. Copied the corrected template as supplied. Any further changes to scanner policy remain owner-controlled.

## Verification

- Repo guardrails check: PASS with gitleaks 8.30.1.
- Skill mirror verification: PASS via `pwsh ./scripts/sync-skills.ps1 -Check` in the working tree.
- GitHub Actions: NOT-RUN (local repository awaits milestone approval).
