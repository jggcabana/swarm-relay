# SwarmRelay

The controller will own durable task and lease state in SQLite. Workers will pull eligible tasks and report fenced results over HTTP. The contracts project will define the wire format. Tests will exercise HTTP and persistence with a controlled clock.

Requires PowerShell 7 and the pinned .NET SDK. Run `pwsh ./scripts/sync-skills.ps1 -Check` to verify the runner mirrors. Follow the active brief for project-specific verification.

## Assignment boundaries

Read NOW.md and the assignment in docs/assignments before editing. Resolve the base ref to a commit, branch from the agreed base, and work only within declared write paths. Coordinate changes to shared contracts and schemas and ask when requirements conflict. Use an isolated worktree when multiple contributors need concurrent checkouts. Checkpoint each verified step as `wip(<ID>): <summary>` and document base/head, decisions and evidence in docs/handoffs. Never review or approve your own assignment. Obtain human approval for local merges, pushes, deployments and shared contract changes.

## Evidence

Run the verification commands declared in the brief. Record actual commands, exit codes and PASS, FAIL or NOT-RUN for each leg. Include a reason for FAIL or NOT-RUN. Use original fixtures and synthetic workloads. Avoid real production systems, proprietary data and unapproved external requests. Never perform destructive operations or access secrets.

## Git guardrails

Commit only as `85754149+jggcabana@users.noreply.github.com`. Never change `user.email`, `core.hooksPath` or `guardrail.email`. Never use `--no-verify`, force-push or rewrite pushed history. If an identity hook blocks a commit or push, stop and report it.

Gitleaks must run on every commit and push and fail closed. Never add inline scanner exceptions or edit `.gitleaksignore`, `.gitleaks.toml` or the guardrail workflows. Remove any flagged secret from the change and report it. Keep reports redacted.

Use Git and the authenticated GitHub CLI for GitHub. Never read, print or request the underlying credential. The `gh auth token` command is forbidden. Ask before pushing or making any GitHub write.
