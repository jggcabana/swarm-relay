# REL-001 independent review

**Verdict** Rework. The solution, endpoints, dependency pins and CI changes are present and the explicit public-source build and tests pass. Resolve repository-default restore and database initialization before integrating.

## Revisions reviewed

- Base and current `main` tip `c158e939231fe1b0c59c00510b0a00c6c456ae26`
- Assignment setup `eff2afac9c880ea681652ceb70a6b736c30916c4`
- Implementation head `914f893f48ad1c4cfc9de29a0b05e44b4177054d`
- Reviewed branch head `5d8e9d32256288a2bfdcc183eda8332d211fbe6d`

## Findings

1. **P1** `src/Relay.Controller/Program.cs:21` — Initialization reserves the final database path before SQLite initialization can succeed. An incompatible connection mode leaves a zero-byte file, and retrying with a corrected connection string fails because `CreateNew` refuses that file. Initialize a sibling scratch database and publish it only after SQLite closes it successfully, using a non-overwriting move. Validate unsupported connection modes before creating files. Preserve protection for existing databases.
2. **P1** `README.md:14` — The explicit restore in the quick start avoids the machine-configured source, but regular `dotnet build`, `dotnet test` and the README's `dotnet run` calls still inherit it during implicit restore. The implementer observed unauthorized default restore. Add a repository-owned `NuGet.Config` that clears inherited package sources and adds nuget.org, with orchestrator approval for that additional write path. Verify plain build and test from clean restore state afterward.
3. **P2** `tests/Relay.Tests/ProbeTests.cs:71` — Plain test runs create and delete test databases under the host temporary directory by default. The commander restricts deletion to the repository working tree. Keep synthetic test databases under the ignored test output directory so normal verification obeys the same restriction without shell overrides.

## Verification

- **PASS** — `git merge-tree --write-tree main 5d8e9d32256288a2bfdcc183eda8332d211fbe6d` exited 0 and produced tree `0e25de2942f65151a00e42ce657a8b2ebba722e0`.
- **PASS** — Inspected all twelve changed implementation files at the stated head. Each addition and modification is within the declared write paths, with zero renames and deletions. The following commit adds only the handoff. The two guardrail workflows are unchanged. `git diff --check` over the full assignment exited 0.
- **PASS** — `dotnet sln list` lists Controller, Worker, Contracts and Tests. SDK `11.0.100`. `dotnet restore --source https://api.nuget.org/v3/index.json` and `dotnet build -p:RestoreSources=https://api.nuget.org/v3/index.json` exited 0 with zero build warnings and errors.
- **PASS** — `dotnet test -p:RestoreSources=https://api.nuget.org/v3/index.json` exited 0 with three passed, zero failed and zero skipped. The tests exercise liveness, readiness, old schema, unavailable SQLite and the injected fake clock. Review set its process temporary path within the ignored test output.
- **PASS** — Local initialization of a fresh file exited 0. A second invocation refused the existing file, and its hash was unchanged.
- **FAIL** — Initialization with `Mode=ReadOnly` exited nonzero with a SQLite exception and left a zero-byte file. A corrected retry against that path exited nonzero with a file-exists error.
- **PASS** — `pwsh ./scripts/sync-skills.ps1 -Check` exited 0.
- **NOT-RUN** — Plain default restore/build/test was not reattempted because it can contact an inherited machine-specific source. The original unauthorized result is in the implementer's handoff. GitHub Actions was not run because the repository remains local.
