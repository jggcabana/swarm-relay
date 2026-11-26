# SwarmRelay

SwarmRelay is a local engineering task coordinator designed to recover from worker failure using durable leases and fencing tokens.

## Status

In progress. The event contract, .NET solution and two-worker recovery demo are planned.

## Prerequisites and quick start

Use Git and PowerShell 7. For .NET work, use the SDK pinned in `global.json`.

```powershell
pwsh ./scripts/sync-skills.ps1 -Check
```

Expected output: `Skill copies match.`

## Representative workflow

The planned demo runs two local workers against one controller. It will show reassignment after lease expiry, rejection of stale results and ordered event export.

## Architecture and decisions

A single SQLite-backed controller is planned as the task authority. A local mock executor will run synthetic workloads.

## Verification and security

CI checks the skill mirrors on Linux and Windows. Separate workflows protect commit identity and scan Git history. The project uses synthetic inputs.

[MIT license](LICENSE)
