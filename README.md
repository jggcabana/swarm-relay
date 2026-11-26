# SwarmRelay

SwarmRelay is a local engineering task coordinator designed to recover from worker failure using durable leases and fencing tokens.

## Status

In progress. The v0.1 event and HTTP contracts and the .NET solution scaffold are available. Task scheduling, authentication, worker execution and the two-worker recovery demo are planned.

## Prerequisites and quick start

Install Git, PowerShell 7, and the .NET SDK pinned in `global.json`. From the repository root, create a fresh bootstrap database and run the controller.

```powershell
dotnet restore --source https://api.nuget.org/v3/index.json
dotnet build --no-restore
dotnet run --project src/Relay.Controller -- --initialize-db
dotnet run --project src/Relay.Controller
```

Initialization creates `relay.db` and refuses to overwrite an existing file. To choose a different path, set the `ConnectionStrings__Relay` environment variable to a SQLite connection string before initialization and startup. The controller listens on `http://127.0.0.1:5080` by default. In another terminal, inspect its probes.

```powershell
Invoke-RestMethod http://127.0.0.1:5080/health
Invoke-RestMethod http://127.0.0.1:5080/ready
```

A live controller returns `status: live`. A reachable database at the bootstrap schema version returns `status: ready`. Readiness returns HTTP 503 and the `not-ready` code when the database cannot be opened or its schema version differs.

## Representative workflow

The planned demo runs two local workers against one controller. It will show reassignment after lease expiry, rejection of stale results and ordered event export.

## Architecture and decisions

The SQLite-backed controller is planned as the single task authority. A local mock executor will run synthetic workloads. The current bootstrap version uses SQLite's `user_version` field as the migration readiness seam. Later migrations will manage schema changes and advance that version.

## Verification and security

Run `dotnet test --no-restore` and `pwsh ./scripts/sync-skills.ps1 -Check`. CI builds and tests on Linux and checks the skill mirrors on Linux and Windows. Separate workflows protect commit identity and scan Git history. The project uses synthetic inputs.

[MIT license](LICENSE)
