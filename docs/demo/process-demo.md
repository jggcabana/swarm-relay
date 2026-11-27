# Reproduce and interpret the process demo

The fleet model is implemented locally: a commander, a file-board adapter, one relay and two mock machine controllers, each with capacity three. Sub-agents are simulated inside each worker process. This is **simulated machines on one host**.

## Recorded evidence

The checked-in [fleet transcript](../../demo/recordings/fleet/transcript.md), [provenance](../../demo/recordings/fleet/provenance.json) and [JSONL events](../../demo/recordings/fleet/events.jsonl) describe the run at `2026-11-27T14:02:02.7843332Z`:

- Source: `ddc9d696f9ba288a6d93e81e2269d7f0a7cbd07f`, clean worktree.
- Duration: 40.78 seconds (40.8 rounded); 148 ordered events; 9 recorded beats, all PASS (the runner's tenth PASS line is the save step).
- Provenance includes runner/commander/event hashes, load samples, recovered attempts, process commands and restart snapshots.

| Observed beat | Result and interpretation |
| --- | --- |
| Board source | Six Ready items imported once; immediate synchronization imported zero. |
| Controller fan-out | Both controllers held three tasks and reported three visible simulated sub-agents. |
| Process loss | A controller with three live leases was killed; its peer recovered the entire slate with higher fencing tokens. |
| Late result | The harness replayed the retired result and observed rejection while the replacement lease was live; the killed process was not restarted to send it. |
| Board outcomes | All six successes wrote head commit and PASS verification back to the board. These are synthetic outcome reports. |
| Fleet inbox | STATUS and QUESTION reached the separate commander reader and were acknowledged under its own synthetic operator principal, `fleetReader`. |
| Exhaustion | A live exhausted controller drained three outcomes while leaving eligible work unclaimed. |
| Idle with work | A controller held three live leases and reported zero active sub-agents; the idle heuristic was set. |
| Relay restart | Tasks, three identical live leases and a pending message survived; the message was acknowledged afterward. |

The REL-018 [round-2 handoff update](../handoffs/REL-018.md#orchestrator-update-round-2) reports the re-recording, gitleaks clean, 383/383 relay tests and 4/4 board tests against the new recording. The saved transcript is the assertion list; no additional scenario coverage is inferred from the handoff's beat count. The separate REL-010 clean-checkout results are recorded below.

The earlier [REL-009 recording](../../demo/recordings/transcript.md) remains regression evidence: source `326b354b35b32ad0307af67a1727cdce576f7c38`, clean tree, 97 events, 23.38 seconds. It covers the flat worker recovery protocol, including stale base and idempotent retry. It stops workers before relay restart and does not establish worker survival during an outage. The fleet run supplies the newer topology evidence.

## Reproduce the run

Use a disposable, clean local checkout of the desired committed source, Git, PowerShell 7, the pinned .NET SDK and gitleaks. Run from the repository root with port 5080 free:

On Windows, clone to a short path to avoid the 260-character MAX_PATH limit in Board tests (SQLite Error 14).

```powershell
git rev-parse HEAD
git status --porcelain
dotnet build
dotnet test
pwsh ./scripts/sync-skills.ps1 -Check
pwsh ./demo/run-fleet-demo.ps1
gitleaks dir demo/recordings/fleet --redact
dotnet test
git diff --check
```

`git status --porcelain` must be empty before the fleet runner. The runner starts the Debug DLLs, creates its own synthetic board/configuration/database, drives HTTP assertions and writes recording files only after success. It has a 150-second bound, stops owned processes and removes its temporary run directory. Worker ownership lock files remain under ignored worker build output. Keep the three recording files together: hashes and attempt identities link their evidence.

Record the actual HEAD, commands, exits, timing and scanner result for each rerun. Do not substitute the source hash above for your checkout's hash. A failed run is not new successful evidence. [Runner notes](../../demo/FLEET.md) describe individual phases. REL-010 changes documentation only and supplies no new recordings.

To reproduce the older regression, use a second disposable clean checkout of the same chosen source; run `dotnet build`, `pwsh ./demo/run-demo.ps1`, `gitleaks dir demo/recordings --redact` and `dotnet test`. That runner replaces its REL-009 recordings. Preserve the originals in the documentation branch.

## Simulation and security boundaries

HTTP transport, durable SQLite state, lease expiration, fencing, inbox acknowledgement and file-board writeback are exercised by actual local processes. Machine identities, runtime labels, sub-agent activity, usage/exhaustion, commit IDs and verification results are synthetic. The runners execute no tasks from manifests and call no models, organization services or external boards.

An inbox acknowledgement means receipt, not completion. The board owns the backlog and outcome record; the relay owns leases. The adapter only updates confirmed imports and requires its saved checkpoint. Failed board records currently lack head commit and verification because TaskFailed does not carry them. `active` requires online state, live work and fresh progress; `idleWithWork` uses the last valid zero-active load sample. Both are heuristics and can coexist; unknown load is not zero.

The local bearer setup, token hashes, scoped authorization and input redaction are MVP boundaries. They do not demonstrate TLS, organization identity, network deployment or a secure execution sandbox. No two-physical-machine run, real model orchestration, real repository execution or production throughput is claimed. Refer to [ADR 0003](../adr/0003-fleet-hierarchy.md) for the retained seams and excluded deployment features.

## REL-010 verification state

At documentation follow-up commit `3515e814d61e8f46eba9dec6fdf4157b3f77f365` on `feat/rel-010-demo-docs`, the orchestrator reported a fresh checkout at a short Windows path passing `dotnet build` and `dotnet test`: 383 Relay tests and four Board tests passed. A fresh clone under a very deep path failed Board tests with SQLite Error 14 because it hit the Windows 260-character MAX_PATH limit. These are orchestrator-reported clean-checkout results; the worker did not execute them. Initial worker `dotnet build --no-restore` and `dotnet test --no-restore` attempts exited 1 because sandbox access denied writes to build output. Git commits remain orchestrator-run. See the [REL-010 handoff](../handoffs/REL-010.md) for verification details and remaining integration checks.
