# Bounded local runner adapter (REL-012)

`src/Relay.Simulator/Executors/CodexRunnerAdapter.cs` runs one fixed synthetic engineering
workload through a real, already signed-in local runner. It is a stretch adapter behind the
deterministic process demo; the simulator stays the default executor and nothing wires this
adapter into task dispatch.

## Smoke example

Prerequisites: the Codex CLI signed in to the owner's ChatGPT account (no API key), Python 3 on
`PATH`, the pinned .NET SDK. From the repository root:

```powershell
$env:RELAY_RUNNER_SMOKE = '1'
$env:RELAY_RUNNER_SMOKE_REPORT = "$env:TEMP/relay-runner-report.json"   # optional
dotnet test --filter Real_runner_smoke_when_enabled
Remove-Item Env:RELAY_RUNNER_SMOKE, Env:RELAY_RUNNER_SMOKE_REPORT
```

Without `RELAY_RUNNER_SMOKE=1` the test returns immediately, so `dotnet test` and CI never
call the runner.

## What it does

1. Accepts only task id `fixture-slugify`; any other id throws before a process starts.
2. Creates `%TEMP%/relay-runner/relay-runner-<guid>` with a fixed fixture (`src/slug.py` stub,
   four unit tests), `git init` and `git add -A`. Nothing is committed, so no git identity,
   hooks or history are involved.
3. Runs, with stdin closed and a 5-minute hard timeout (kill process tree):
   `codex exec -m gpt-6.1-sol -s workspace-write -C <workspace> --json --ephemeral <fixed prompt>`.
   The prompt is a compile-time constant; task payloads are never forwarded or executed.
4. Verifies with its own fixed command, `python -I -m unittest discover -s tests -t .` (60 s limit).
5. Fails the run if anything under `tests/` changed, if verification is not PASS, or on a
   non-zero exit or timeout. Verification is skipped (`NOT-RUN`) after a timeout or when
   `tests/` changed.
6. Deletes the workspace; `WorkspaceRemoved` is false if that failed.

**Known risk:** step 4 executes model-written `src/slug.py` on the host, outside the codex
sandbox, as the invoking user (Python isolated mode `-I`, 60 s limit, scrubbed environment).
The fixture is synthetic and the code is a short string function, but a run should only be
started on a machine where that is acceptable. Running verification inside the runner's
sandbox would remove this; that is a later brief.

## Permissions and limits

| Item | Value |
|---|---|
| Runner | Codex CLI `codex exec`, model `gpt-6.1-sol`, owner's signed-in account; no API key or new credential |
| Sandbox | Codex `workspace-write`: writes limited to the disposable workspace (and temp); network disabled by the sandbox default |
| Approvals | none requested (non-interactive `exec`); no `--dangerously-*` flag |
| Input | stdin closed; fixed prompt |
| Environment | credential-shaped variables (`*API_KEY*`, `*TOKEN*`, `*SECRET*`, `GH_*`, `GITHUB_*`, `AWS_*`, `OPENAI_*`, `ANTHROPIC_*` and similar) removed from every child, so codex uses only its signed-in session |
| Timeout | 5 min runner, 60 s verification, 30 s per git setup command |
| External mutation | none: no push, no commit, workspace removed afterwards |

## Report

`RunnerReport` carries the sanitized command, model, exit code, timeout flag, elapsed time
and limit, token usage, usage source, changed paths, test-tamper flag, verification leg,
outcome, a summary and a change digest. `ChangedPaths` lists at most 50 paths; `ChangedPathCount` is the full count. Usage comes only from `turn.completed.usage` in the
codex JSONL (`input_tokens`, `output_tokens`, summed across turns). If none is present it is
`null`, never `0`. The summary is the last agent message, limited to 300 characters, with
Windows, UNC, home and temp paths and credential-shaped strings (OpenAI, GitHub, AWS access keys, JWTs, bearer values, relay tokens) replaced.

## Observed runs (2026-11-28, Windows, codex-cli 0.172.0)

Outcome `succeeded` in 28.9 s (limit 5 min), exit 0. Changed `src/slug.py` only, tests
untouched, verification PASS. Usage 60,565 input / 325 output tokens, from codex JSONL
`turn.completed.usage`. Summary: "Implemented `slugify` in src/slug.py using standard-library
`re`. All 4 tests pass. Tests unchanged; no dependencies added or network used."

After the review fixes (environment scrub): `succeeded` in 22.5 s, `src/slug.py` only,
verification PASS, 60,344 / 327 tokens.

## Not done

The plan's full target shape (a Claude Code Opus 5.5 controller that leases tasks and
delegates each one to a sol6.1 sub-agent) is not wired. This brief verifies only the bounded
sub-agent adapter. Connecting it to `MockController` would need simulator changes outside
`Executors/**` and a decision on dispatching real work from the board.
