# REL-019 review

Reviewer: independent (did not author). Verdict: **accept** (with P3 follow-ups, none blocking).

## Refs
- Base: c07af81ed3869ece54a70d9ec8b5932115255b9c
- Head: 0dd9b4e093454d80b3a29866735b88eb393326b6 (branch feat/rel-019-scope-check)
- main tip: c07af81ed3869ece54a70d9ec8b5932115255b9c (== base)
- `git merge-tree --write-tree main HEAD`: exit 0, clean, tree 4e8d18dbe5bde345cecfaa4919d9322d214abc2b.

## Changed lines at head
`git diff --stat`: 6 files, 394 insertions, 0 deletions (expected_diff 400; 0.99x, no overrun). Statuses: M .claude/settings.json, M .github/workflows/ci.yml, A docs/handoffs/REL-019.md, A scripts/check-scope.ps1, A scripts/scope-hook.ps1, A scripts/tests/Test-CheckScope.ps1. No renames or deletes. settings.json diff adds only the `hooks` key (permissions untouched); ci.yml adds one `shell: pwsh` step in `verify`. Matches the handoff, except the handoff's Base/Head text is stale (see P3-4).

## Scope (write_paths) check
`pwsh -NoProfile -File ./scripts/check-scope.ps1 -Brief docs/assignments/REL-019.md -Base c07af81` -> `scope: PASS (6 paths)`, exit 0. Manual path review agrees: all six are in write_paths. No out_of_scope item was built: no sync-skills, guardrail, gitleaks, git-hook, .NET or permission change; no YAML library; only write_paths is parsed.

## Verification re-run
| Leg | Result |
| --- | --- |
| check-scope on REL-019 brief | PASS (exit 0) |
| `pwsh ./scripts/tests/Test-CheckScope.ps1` | PASS, 38 cases, 0 failures, exit 0 |
| `git diff --check c07af81 HEAD` | PASS (exit 0) |
| `dotnet build --no-restore` | NOT-RUN: no .NET files changed (out_of_scope forbids them); handoff reports PASS |
| `sync-skills.ps1 -Check` | NOT-RUN: script and mirrors untouched |
| Hosted CI | NOT-RUN |
| Extra probes by me (hook path forms, list styles) | see below |

## Probes
- Hook with SCOPE_BRIEF=REL-019 brief: `c:\src\swarm-relay\scripts\check-scope.ps1` allowed (lowercase drive vs git's `C:/` root resolves correctly via GetRelativePath); `C:/src/swarm-relay/SCRIPTS/...` blocked (case-sensitive glob, as specified); `C:\src\other\x.txt` and `D:\x.txt` blocked as outside repo; `scripts/../src/x.cs` normalised then blocked; relative path from a subdir cwd works; empty stdin blocks (exit 2).
- Real NOW.md line `assignment: none (orchestrator; ...)` does not match the ID regex, so the hook allows.
- Block list written unindented (`- a/**` at column 0), `write_paths: []`, and an item with a trailing `# comment`: each yields zero or wrong globs and exit 1 (every path OUT), not exit 2. See P3-1.

## Acceptance trace (both ways)
1 front matter and git views: covered (unstaged, untracked, delete, both rename directions, committed, staged-then-undone, ignored, block and flow lists). 2 glob semantics: covered (`**` zero/multi/trailing/consecutive, `*` vs `/`, `?`, literals, case, traversal/absolute/drive/backslash/dot for globs and paths). NUL rejection is implemented (check-scope.ps1:22) but untested. 3 exit codes and WARN: covered, exit 0/1/2 and WARN. 4 `-Paths`: used by most cases. 5 hook: allow, block, outside-repo, no brief, unresolved brief, NOW assignment, notebook_path, NOW none. 6 settings: static diff verified by me. 7 test script: dependency-free, temp repos, PASS/FAIL lines, non-zero exit. 8 CI step present. No new test, flag, route or public type lacks a bullet. No unrequested behaviour found.

## Glob semantics review
Convert-Glob (check-scope.ps1:29-44): `**` as a whole segment gives zero or more whole segments; trailing `**` matches the parent itself (`allowed/**` matches `allowed`), consistent with "zero or more segments". `*` and `?` map to `[^/]*` and `[^/]`; everything else is regex-escaped; anchors `\A...\z`, no IgnoreCase, so ordinal case-sensitive. Consecutive `**` collapse. Correct.

## Rename/delete/untracked
Three name-status diffs (committed, cached, worktree), `-M -z`, rename emits both endpoints, deletes emit the path, plus `ls-files --others --exclude-standard -z`. Dedup is ordinal; the first status letter wins. Correct.

## Hook fail-open conditions
Allows (exit 0) only when: no brief resolved (no SCOPE_BRIEF and NOW.md has no `assignment: <ID>`, or says none), or the resolved brief file does not exist. Both are within "no resolvable brief". Every other error (bad JSON, no file_path, git failure, outside repo, invalid manifest) exits 2. Fail-closed on errors is the right bias.

## Findings
- P3-1 scripts/check-scope.ps1:75-78,80: list parsing is narrower than YAML. Unindented block lists, items with trailing comments and an empty `write_paths: []` produce no/odd globs and exit 1 (all OUT) instead of exit 2 "no write_paths". Fails closed and every existing brief is indented, so non-blocking. Suggest: exit 2 when the glob count is 0, and allow `^\s*-\s+`.
- P3-2 scripts/tests/Test-CheckScope.ps1:137 (and :4-5): temp repos are retained under %TEMP% and accumulate on every local run. Not a correctness issue: CI runners are ephemeral and the brief does not require cleanup. The stated reason (avoid recursive delete) is defensible; an opt-in cleanup of its own `scope-tests-*` GUID directory would be tidier. Does not matter for acceptance.
- P3-3 tests: no case for a NUL path, for lowercase-drive hook input, or for a hook path outside the repo that uses a different drive. I probed the Windows casing by hand and it works; adding these cases would lock it in.
- P3-4 docs/handoffs/REL-019.md:7-8,3: handoff Base/Head still say 5832604 plus uncommitted files and "commit pending"; the real base is c07af81 and head is 0dd9b4e. Update on merge.
- Note: Assert-Path (check-scope.ps1:23) rejects any path containing `<letter>:` anywhere, so a file such as `docs/a:b` errors with exit 2. Conservative and unlikely.

## Verdict: accept
All acceptance bullets are implemented and proven by a passing 38-case suite that I re-ran. Scope is clean, size is 0.99x of expected, and nothing out_of_scope was built. No P1 or P2 findings; the P3 items can be follow-ups.
