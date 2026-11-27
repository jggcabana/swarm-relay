# REL-012 review

- Base: b62b6cafb5abacefa77e0fcab9f002da8665cfab (main tip, unchanged)
- Head: e60aaad36b0fa610e72b0121a439742ee6720dcd (feat/rel-012-runner-adapter)
- `git merge-tree --write-tree main HEAD`: clean (tree def4b775f8199257c520377d47d7aff8d21390c8).
- Changed lines at head: 6 files, 470 insertions, 2 deletions (expected_diff 400; under 1.5x, handoff does not hide it). No renames or deletes.
- write_paths: all paths inside except `docs/assignments/REL-012.md`, which is the orchestrator's own brief amendment for the REL-022 rename (check-scope reports OUT for it; the handoff discloses this). No src outside `Executors/**`, no server, contract or dispatch change, not the default executor.

## Verification (re-run)
- dotnet test: PASS (389 + 4; the smoke returns early without the env var)
- check-scope.ps1 -Base main: FAIL only for the brief amendment (see P3)
- git diff --check main...HEAD: PASS
- Real smoke (RELAY_RUNNER_SMOKE): NOT-RUN by instruction (owner quota); handoff result unverified by me

## Focus checks
1. No payload-driven execution: PASS. `Prompt` is a const and the verify argv is literal. `RunAsync` throws on `!Accepts(taskId)` before the workspace or any process exists (test asserts empty Calls). `taskId` is never used in a path or argument. Model and paths come from options, not payloads.
2. Boundaries: mostly PASS. Stdin is closed, timeout uses `Kill(entireProcessTree)`, the workspace is a GUID dir removed in `finally`, `git init` and `add` only (no commit or push), no `--dangerously-*`, no API key is read by the adapter. Gaps are P2-P3 below.
3. Usage: PASS. Null unless `turn.completed.usage` has the field, never 0, and source is labeled. Tested for the null case and multi-turn sums.
4. Sanitization: partial (P3).
5. Out of scope: PASS.
6. Tests: fake specs are meaningful (exact argv, refusal, tamper, null usage, timeout). Gaps below.

## Findings
- P2 CodexRunnerAdapter.cs:~91 (Verify), ordering at ~62: the adapter runs `python -m unittest` on the host, outside the codex sandbox, over files the model just wrote (`src/slug.py`, and any new file or conftest-like module). Model-written code therefore executes with owner privileges. It also still runs when `testsTouched` is true. Fix: skip verification (report NOT-RUN) when tests were modified or unexpected paths changed, and document or sandbox the verify step (the doc should state this risk explicitly).
- P2 ProcessRunner.cs:~25: the child inherits the full environment. If OPENAI_API_KEY or similar is set, codex may use it instead of the signed-in account, contradicting "no API keys". Scrub the env (an allowlist, or remove *_API_KEY and token vars) before start.
- P2 tests: `SystemProcessRunner` has no test (stdin closed, timeout kill, tree kill, stderr drain); the closure claims rest only on code reading and the one real smoke. Add a small test with a harmless sleeping child (e.g. `dotnet`/`pwsh` sleep) asserting TimedOut and prompt return.
- P3 Sanitize (~:105): does not strip Linux temp paths (`/tmp/relay-runner-...`), `~/`, UNC, `/mnt/`, AKIA keys or JWTs. `ChangedPaths` (runner-chosen names) is unbounded and unsanitized.
- P3 TryDelete swallows IOException silently, so a locked workspace stays on disk unreported.
- P3 Smoke test passes silently when the env var is unset (shows as passed, not skipped).
- P3 check-scope exits 1 solely from the brief amendment; the orchestrator must accept this knowingly, since the amendment edits the brief under review.

No P1. No unrequested behaviour found; every acceptance bullet maps to code or a spec.

## Verdict: rework (small)
The P2s are narrow fixes (skip verify on tamper, scrub env, one runner test). After those it is acceptable. If the commander prefers, P2s 1-2 could be accepted with documented risk, but P2 env scrub is cheap and aligns with the brief's "no API keys".

## Round 2 (head c745c222241152fb4a799eea23995b837e41671b, delta e60aaad..c745c22)
- dotnet test: PASS (405 + 4). git diff --check main...HEAD: PASS. Real smoke: NOT-RUN (handoff reports 22.5 s pass).
- P2 tamper: FIXED. Verification is NOT-RUN on timeout or modified tests; spec asserts no python call. Host-execution risk is documented.
- P2 env: FIXED. `SystemProcessRunner` removes credential-shaped variables (API_KEY, TOKEN, SECRET, OPENAI_, ANTHROPIC_, GH_, AWS_ and others) from the child environment; a real-child spec and a name-recognition theory cover it.
- P2 runner tests: FIXED. Real-child specs cover closed stdin (sort), timeout with tree kill, and the env scrub.
- P3s: FIXED (UNC, ~/, /tmp and similar, AKIA, JWT; paths capped at 50 with a count; `WorkspaceRemoved` flag). The AWS-shaped test string is built at runtime, with no scanner exception.
- Residual P3 (non-blocking): the tree-kill spec asserts the timeout and elapsed time, not that the grandchild died. The `/tmp|/var|...` regex matches mid-token paths such as `src/tmp/x` (over-redaction only). Smoke still passes silently when unset.
- No new scope creep: delta stays in Executors/**, tests/Relay.Tests/Simulator/**, and the demo and handoff docs.

Round 2 verdict: accept
