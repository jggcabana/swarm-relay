# REL-003 independent review

**Verdict** Rework. Worker authentication, rotation, and schema migration pass their local checks. Journal worker metadata changes before integrating.

## Revisions reviewed

- Base and current `main` tip `e2ca5b729da0bbeebb5806e08da6feccf85aeae7`
- Assignment setup `05a12b0adcac0def6cf1e24e33d7e8ffeb00724a`
- Implementation head `43e52c50f87538ca32d05efb6b60a28e45b967d7`
- Reviewed handoff head `3937a60c0335cc32f73970b0930a7b73b94778fd`

## Findings

1. **P2** `src/Relay.Controller/Workers/WorkerStore.cs:45` — Re-registration changes persisted role, runtime, and effective capabilities, while the event append at line 66 runs only for new workers. The rotation test changes the first worker's capabilities from `dotnet` to `git`, checks that the journal stays at sequence 3, then confirms the current identity reports `git` after restart. A replay from sequence zero still projects `dotnet` and cannot reconstruct the configured current worker metadata. Emit a sanitized metadata event in the SQLite registration transaction whenever those fields change. The smallest contract change is to document `AgentRegistered` as an upsert keyed by machine and agent. Keep first-machine registration unique, omit events on token-only rotation, and test both cases.

## Verification

- **PASS** — `git merge-tree --write-tree main 3937a60c0335cc32f73970b0930a7b73b94778fd` exited 0 and produced tree `96d31440de13ff34e6170336488ad4afb3e06535`.
- **PASS** — Independently inspected the changes at the implementation hash and the final handoff. Rename and copy detection over the setup-to-head range found nine additions and modifications in the enrollment and verification changes plus four other declared worker schema or test paths, thirteen paths total. All are within the write paths, with no deletes or renames. The final handoff commit changes only its own document. `git diff --check main...HEAD` exited 0.
- **PASS** — Plain `dotnet build` exited 0 with zero warnings and errors. Plain `dotnet test` exited 0 with 29 passing tests. Independently inspected coverage for v1 and v2 migration, preserved stream and data, exact expiry and restart, same-machine rotation isolation, route and grant rejection, journal rollback, and credential redaction.
- **PASS** — Local Gitleaks 8.30.1 with `git --redact --no-banner --ignore-gitleaks-allow --log-opts=--all .` exited 0 and found no leaks in 34 reachable commits.
- **FAIL** — Source and test observations establish journal drift after an effective capability change. The current suite expects that silent change.
- **NOT-RUN** — Hosted CI, public lease-route authorization, and the replay consumer require integration or later assignments.

## Re-review

**Verdict** Accept at `55681f7a63b2ff6b394ca8d42b5d757b62355ce0`. The worker registration transaction now records an `AgentRegistered` upsert when role, runtime, or the effective capability set changes. The event and HTTP contracts describe the updated behavior. Token-only rotation and capability order alone leave the journal unchanged.

- **PASS** — Plain `dotnet build` exited 0 with zero warnings and errors. Plain `dotnet test` exited 0 with all 29 tests passing. The revised test verifies that the new grant appears in the fourth event, that token-only rotation keeps sequence 4, that the rotated token retains the new grant after restart, and that journal contents exclude the credentials.
- **PASS** — `git merge-tree --write-tree main 55681f7a63b2ff6b394ca8d42b5d757b62355ce0` against the same main tip exited 0 and produced tree `58c63609e30d5983287ecba30762c9e65aff8c92`. `git diff --check` passed for both the correction range and the full assignment.
- **PASS** — Examined all six changed paths at the corrected head. The source and test stay in the declared assignment paths, the two contract documents are covered by the recorded scope extension, and the remaining two changes update the orchestration records. No renames or deletes.
- **NOT-RUN** — Hosted CI and a replay consumer require integration or a later assignment.
