# Relay hosted secret scan checkpoint

Applied the independently reviewed portfolio workflow from the Skills repository. It uses the official checksum-pinned Gitleaks v8.30.1 release and scans all reachable history with default rules, redaction, and repository-controlled suppressions excluded. The separate PR check rejects additions to scanner exception files and inline exception markers. Local hooks and the identity workflow remain active.

- **PASS** — Workflow blob matches the reviewed Skills main workflow.
- **PASS** — Local all-ref history scan and guarded commit.
- **NOT-RUN** — Hosted run for this checkpoint begins after push.
