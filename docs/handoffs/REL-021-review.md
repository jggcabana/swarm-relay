# REL-021 review

Verdict: accept

- Base (merge-base main HEAD): 5706cafe949366fae0dc9853dd9701915473ec7c
- Head: fa82df67fb64ea063d5ece48b2aeba0fb9c03219
- main tip: c065db436984a7df07429bbd5ffeea858af530ff
- git merge-tree --write-tree main HEAD: clean, tree 17df91fd40c72571809407c5a9b84b4c3ffc629a, no conflicts.

## Diff as claimed
4 files, +140/-10 (expected_diff 200): check-scope.ps1, scope-hook.ps1, Test-CheckScope.ps1, docs/handoffs/REL-021.md. Matches the handoff. Working tree clean.

## Scope
check-scope.ps1 -Base 5706caf: PASS (4 paths). name-status shows 1 A and 3 M, no renames or deletes. All four are in write_paths. No out_of_scope item built: no settings/CI, no YAML library, no new manifest field enforced, and the exemption is only the review pattern. The `-NoReviewExemption` switch is a small mechanism for the hook requirement (acceptance bullet 2), not extra behaviour.

## Verification (re-run by me)
- Test-CheckScope.ps1: PASS, 55 cases, 0 failures, "Synthetic repos deleted".
- check-scope.ps1 on the brief: PASS.
- Exemption probes with -Paths (brief id REL-021): REL-021-review.md and REL-021-review-2.md exit 0 and print `exempt:`. REL-020-review.md, REL-021-review-x.md, docs/handoffs/sub/REL-021-review.md, REL-021-Review.md and REL-021-review-1.md.x all exit 1 (out of scope). With -NoReviewExemption the matching review path exits 1.
- Invalid paths (`../x`, `/abs`) exit 2. NUL is covered by a suite case that passes.
- Hook does not get the exemption: scope-hook.ps1 passes -NoReviewExemption, and the suite has two passing hook-block cases for review and numbered review paths.
- Cleanup: full-pass run deleted its folder, and the removal is guarded by parent and GUID-name checks. The failure branch prints the retained path and exits 1. I did not force a failing run, so the failure branch is read from the code only. The scope-tests-* folders still in %TEMP% date from earlier failed or older runs, not from my passing run.
- git diff --check: not re-run by me (orchestrator reports clean).
- sync-skills -Check: NOT-RUN, not part of the brief.

## Findings
- P3 check-scope.ps1:~150: `[Environment]::Exit(2)` kills the host process. Direct callers who dot-source or `&` the script in a long-lived session would lose their session on any usage error. This is acceptable for a CLI and the hook (fail-closed), but record it. The handoff gives the reason and it is reversible.
- P3 check-scope.ps1 (reviewPattern): the id regex `[A-Za-z0-9]+-\d+` only exempts reviews for ids in that shape. Safe direction (fails closed).
- P3 Handoff head line says "5706caf plus uncommitted work" and is stale. Head is fa82df6. Cosmetic.
- No P1 or P2 findings. Trace both ways is complete: every acceptance bullet has cases and the reverse list is empty. The extra negative tests refine bullet 2.

## Verdict
accept. All four acceptance bullets verified, scope is clean, no creep, diff is 0.7x of expected. The orchestrator should re-port the three scripts byte-for-byte after merge, per the brief.
