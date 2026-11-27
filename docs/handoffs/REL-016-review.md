# REL-016 review

Reviewer: independent (did not write the change). Date: 2026-11-27.

## Identity
- Base: b2e21b5318be97cd61faadb544243946bc7ded28
- Worker commit (HEAD^1): 165269d94814af87615d7d2a4b8b05ba6d5427e7
- Head: d8ba6b481c8cde24cb3e07141261431c5ce60c5b (merge of main 9d64da1dc14ab8216e0e43148ee36d94282ba4cc, REL-020)
- main tip now: 9d64da1dc14ab8216e0e43148ee36d94282ba4cc (equals HEAD^2, so head is current)
- `git merge-tree --write-tree main HEAD`: exit 0, tree 93881d5d2d45160a85b765bab98ad5785bb4aa56, no conflicts.

## Diff at head matches claim
`git diff b2e21b5 d8ba6b4^1`: 12 files, 607 insertions, 0 deletions, all additions except SwarmRelay.slnx (+2). No renames or deletes. Non-handoff 514 lines vs expected_diff 500 (1.03x; whole diff 1.21x, below the 1.5x overrun line). `git diff --check` clean.
The diff contains no Relay.Controller, Relay.Contracts, Relay.Worker or docs/contracts change. The REL-020 merge brought nothing else into the review.

## write_paths check
Every changed path is inside write_paths: src/Relay.Board/**, tests/Relay.Tests/Board/**, SwarmRelay.slnx, demo/board/**, docs/handoffs/REL-016.md.
`check-scope.ps1 -Brief docs/assignments/REL-016.md -Base main`: PASS (12 paths).

## Verification re-run (by me, in the worktree)
| Leg | Result |
| --- | --- |
| check-scope.ps1 | PASS |
| git merge-tree | PASS (clean) |
| dotnet build | PASS (0 warnings, 0 errors) |
| dotnet test | PASS: Relay.Board.Tests 4/4, Relay.Tests 333/333 |
| git diff --check | PASS |
| sync-skills.ps1 -Check | NOT-RUN: not part of the brief's verification list |
| gitleaks / hooks | NOT-RUN: orchestrator commit-time guardrails |

## Creep check
- out_of_scope: no controller change, no real board adapter or external call (Program.cs accepts only loopback http URLs and needs an operator bearer from the environment), no contract edit, no lease decisions (the adapter only reads events and POSTs tasks). Nothing built that is listed out of scope.
- Unrequested behaviour: none significant. Safe-filename validation, pinned receipts and the loopback restriction each support an acceptance bullet (persistence, ambiguous-POST idempotency, local-only demo). demo/board/README.md and .gitignore are inside demo/board/**.
- Reverse trace: each of the 4 tests maps to a bullet. No unmapped flag, route or public type. `ImportReceipt` and `AdapterState` are public records that tests use to read the checkpoint; this is acceptable.

## Judgement 1: test layout
ACCEPTABLE as is; I do not require restructuring.
- It works: nested project builds and runs in the solution. The `.build/` dot-directory is excluded from Relay.Tests' default compile glob (SDK excludes `**/.*/**`), and `.cs.source` keeps BoardAdapterTests.cs out of the parent. Relay.Tests still passes 333/333 with generated .cs files present under `Board/.build/obj`.
- Cost: `.cs.source` loses IDE highlighting/analysis and is surprising. The nested Directory.Build.props affects only that subtree. This is a workaround, not a clean layout.
- Decision on expansion (plan 12 §3.7): I do NOT require a path outside write_paths now. If a later assignment wants the clean layout (tests/Relay.Board.Tests/ with a normal `.cs`), I concur with that scope expansion, limited to `tests/Relay.Board.Tests/**` (SwarmRelay.slnx is already in write_paths). I do not concur with adding a ProjectReference or Board link into Relay.Tests.csproj. Record it as a follow-up; it is reversible and not a merge blocker.

## Judgement 2: acceptance coverage (4 tests)
- Console, IBoard, FileBoard, five states: covered (FileBoard used by all tests; enum has all five; demo item is synthetic). Console itself is not executed by a test (P3).
- Import Ready via POST /tasks with operator credential, item id as idempotency key and boardRef, re-run imports nothing: covered (test 1 asserts `BoardRef == "ready"`, second run returns 0, New and foreign untouched; test 2 covers an ambiguous POST replaying the pinned manifest).
- Cursor persisted and followed: covered indirectly (checkpoint byte-stable on a re-run; test 2 asserts no skipped event after a write failure).
- InProgress on assignment, then Done/Failed with attemptId: covered. headCommit and verification legs on Done: covered. 
- Atomic write: partly covered (no leftover .tmp, injected write failure). No crash-between-temp-and-move test; the implementation (temp file + File.Move overwrite) is sound by inspection.
- Never move items not imported: covered (foreign InProgress item with an identical task id submitted manually stays unchanged; New unchanged).
- Resync on stream id change: covered (test 3: new db, checkpoint stream differs, cursor reset, old item not claimed).
- No controller changes: confirmed by diff.
Coverage is adequate for 4 tests, because the Theory runs two paths.

## Judgement 3: external calls and data
PASS. No external calls. All items synthetic (`synthetic-build`, hash `aaaa...`, loopback only). Test bearers are obviously synthetic.

## Findings
- P2 (acceptance gap) src/Relay.Board/BoardAdapter.cs:95-101, tests/.../BoardAdapterTests.cs.source:74-75: the brief asks for `Failed` write-back "with headCommit, the verification legs". The TaskFailed event payload is only `reason` and `retryable` (src/Relay.Contracts/Events/EventValidation.cs:52), so a Failed item gets null headCommit and empty legs. Without a controller or contract change this cannot be delivered, and the brief forbids both. The handoff discloses it and the test pins it. Accept as a documented limitation; the orchestrator should record it as a decision and queue the proposed controller/contract follow-up if desired.
- P2 (handoff stale) docs/handoffs/REL-016.md:3,44-49: handoff still says STATUS: PARTIAL, FAIL for build/test and NOT-RUN for gates, and says REL-020 is absent. These are now false (build and tests pass; REL-020 merged). Update before merge so the evidence record is accurate. Non-blocking for the code.
- P3 BoardAdapter.cs:95: a retryable TaskFailed marks the item Failed even though the task is requeued. A later TaskAssigned moves it back to InProgress, so the state self-corrects, but the board is transiently misleading. Document or key on retryable in a follow-up.
- P3 Program.cs: the console path (arg validation, bearer env) has no test. HttpClient has no timeout set.
- P3 tests/Relay.Tests/Board/Relay.Board.Tests.csproj:10: `.cs.source` layout, see Judgement 1.

## Verdict: accept
No P0/P1. Scope is clean, gates pass at head, and acceptance is met with one disclosed limitation (Failed evidence). Required before merge: refresh the handoff status and evidence (P2). The test layout is accepted, with an optional clean restructuring recorded as a follow-up.
