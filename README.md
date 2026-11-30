# SwarmRelay

**A dispatcher for a team of AI coding agents.** SwarmRelay hands engineering tasks to several machines, makes sure no two machines work on the same task, and takes work back automatically when a machine goes quiet, so nothing is lost or done twice.

> **Status: proof of concept.** SwarmRelay is a working prototype built to explore how a team can run many AI agents reliably under human direction. Its demo uses simulated workers rather than real AI models. It is not a commercial product. See [What's next](#whats-next).

**See it running:** [SwarmDeck](https://github.com/jggcabana/swarm-deck), the companion screen, replays a recorded SwarmRelay run at https://jggcabana.github.io/swarm-deck/.

## Why it exists

One AI coding agent is easy to supervise. Ten agents across several laptops is a coordination problem that looks a lot like running a small team:

- **Who is doing what?** Each task is handed to exactly one machine at a time, with a time limit. If the machine stops checking in, the task returns to the queue for someone else.
- **No double work, no lost work.** A machine that comes back late cannot overwrite the work that was reassigned while it was gone.
- **People stay in charge.** Work comes from a task board that people manage. Agents raise questions and status updates in an inbox for a person to read and answer.
- **Everything is on the record.** Every hand-off, check-in and result is written to a permanent log, so a run can be audited or replayed afterwards.

## How it was built

Both projects were built as an experiment in a *software factory*: I acted as the technical lead, writing the plans, design decisions and acceptance checks, while a small fleet of AI coding agents did most of the implementation, each in its own isolated copy of the code. Every change was reviewed and merged by me. The decision records in `docs/adr/` show the reasoning behind each call.

## What's next

This version proves the coordination rules hold up under failures. A v2 would take it from prototype to something a team could use day to day:

- **Real agents doing real work.** Replace the simulated workers with real coding agents working on real repositories, inside a safe sandbox.
- **Connect to the tools teams already use.** Pull work from an existing issue tracker instead of the demo's file board.
- **Built on current agent frameworks.** Rebuild the agent side on today's agent-native frameworks and open protocols (for example, the Model Context Protocol), so any compatible agent can join the fleet.
- **Ready for an organisation.** Team sign-in, per-team usage and cost limits, and a hosted option alongside the single-machine setup.

---

## For engineers

SwarmRelay coordinates engineering machines through durable SQLite leases and fenced results. A commander draws work from a board; each machine runs one controller that assigns its slate to sub-agents and reports through a fleet inbox. The relay owns lease authority, and the board records outcomes.

The recorded demo uses **simulated machines on one host**: two simulated controllers, each with three simulated sub-agents. It exercises real local HTTP, SQLite, board-adapter and inbox processes. It runs no models or manifest commands. See [results and boundaries](docs/demo/process-demo.md).

### Quick start

Install Git, PowerShell 7, gitleaks and the .NET SDK pinned in [global.json](global.json) (11.0.100). From a clean local checkout, with loopback port 5080 free:

On Windows, clone to a short path to avoid the 260-character MAX_PATH limit in Board tests (SQLite Error 14).

```powershell
dotnet build
dotnet test
pwsh ./scripts/sync-skills.ps1 -Check
pwsh ./demo/run-fleet-demo.ps1
gitleaks dir demo/recordings/fleet --redact
dotnet test
```

The runner requires a clean worktree, supplies synthetic configuration and creates a temporary database and file board under ignored `demo/.runs/`. It stops only its own processes and removes its run directory. Allow up to 150 seconds. Success replaces the three fleet recording files; use a disposable checkout to preserve committed evidence. Each run records its actual source HEAD. See [reproduction](docs/demo/process-demo.md#reproduce-the-run).

### Architecture

```text
Commander (operator + board adapter + inbox reader)
    | imports Ready work / records outcomes    | WORK / QUESTION / STATUS
    v                                          v
Relay.Server HTTP -> SQLite tasks, leases, events, inbox
    ^                               ^
Machine A controller                Machine B controller
    -> simulated sub-agents             -> simulated sub-agents
```

- `Relay.Server` commits task state, fencing, idempotent results and ordered events transactionally. Acquisition and heartbeat process due leases and deadlines; passive reads do not sweep.
- `Relay.Simulator` is the simulator: a mock worker that executes nothing. Each machine's controller principal holds an operator-granted slate (1–16 leases, default 1). Sub-agents are telemetry, with no relay credentials or independent lease authority.
- `Relay.Board` is a separate file-board adapter: Ready items become tasks with `boardRef`; assignment and outcome events update only confirmed imports. Keep its receipts and cursor with the board, and use one adapter writer per board.
- The commander uses the board adapter and an inbox reader; the recorded reader has its own synthetic operator principal, `fleetReader`, for attributable acknowledgements. Messages are durable; acknowledgement records receipt. Operator control uses a separate attributed route.
- Snapshots, paged events and JSONL export support inspection and replay. `active` and `idleWithWork` are labeled heuristics; they do not change dispatch.

See the [glossary](docs/GLOSSARY.md), [ADR 0003](docs/adr/0003-fleet-hierarchy.md), [lease authority](docs/adr/0001-lease-authority.md), [simulation tiers](docs/adr/0002-simulation-tiers.md), the [HTTP contract](docs/contracts/task-lease-v0.1.md) and [event contract](docs/contracts/event-v0.1.md).

### Run the relay manually

For API exploration outside the automated demo, initialize a fresh database:

```powershell
dotnet run --project src/Relay.Server -- --initialize-db
```

This creates schema version 6 in `relay.db` and refuses to overwrite an existing database. Stop the relay before upgrading an older supported database with `dotnet run --project src/Relay.Server -- --migrate-db`. To choose another file, set `ConnectionStrings__Relay` before initialization, migration and startup. Preserve the database across restarts.

Configure synthetic local inputs before startup:

```powershell
$env:Relay__Operators__local__Bearer = Read-Host -MaskInput 'Synthetic local operator bearer'
$env:Relay__Workspaces__fixture__WriteRoots__0 = 'src'
$env:Relay__WorkerEnrollments__fixture-worker__BootstrapBearer = Read-Host -MaskInput 'Distinct synthetic bootstrap bearer'
$env:Relay__WorkerEnrollments__fixture-worker__MachineId = 'fixture-machine'
$env:Relay__WorkerEnrollments__fixture-worker__AgentId = 'fixture-controller'
$env:Relay__WorkerEnrollments__fixture-worker__Capabilities__0 = 'mock'
$env:Relay__WorkerEnrollments__fixture-worker__LeaseCapacity = '3'
dotnet run --project src/Relay.Server
```

The default address is `http://127.0.0.1:5080`. In a second terminal:

```powershell
Invoke-RestMethod http://127.0.0.1:5080/health
Invoke-RestMethod http://127.0.0.1:5080/ready
$bearer = Read-Host -MaskInput 'Same synthetic operator bearer'
$headers = @{ Authorization = "Bearer $bearer" }
Invoke-RestMethod http://127.0.0.1:5080/snapshot -Headers $headers
Invoke-RestMethod 'http://127.0.0.1:5080/events?after=0&limit=100' -Headers $headers
```

`health` reports `live`; `ready` reports `ready` for accessible, supported persistence. Task and replay reads require operator authorization. Registration uses the enrollment bootstrap, returns a short-lived worker token and rotates it on re-registration. Keep returned tokens out of terminal output. The [HTTP contract](docs/contracts/task-lease-v0.1.md) specifies submission, registration, plural renewal and completion bodies; [file-board instructions](demo/board/README.md) cover manual synchronization.

### Live

Live monitors real device connectivity and heartbeats; it never starts simulators or feeders.
Start the relay alone or opt into a real local device with `-LocalAgent`: [Live devices](docs/demo/live.md).
Connect another physical machine with Relay.Agent: [Live LAN over pinned HTTPS](docs/demo/live-lan.md).

Relay.Agent beats every 30 seconds by default (override with `--interval-seconds 1..60`). The live runner sets the relay offline window to 90 seconds without a beat; Deck marks a live device stale after 90 seconds. Each journaled heartbeat still produces one HeartbeatReceived event; coalescing is deferred to a later brief.

### Errors and operator actions

| HTTP / code | Action |
| --- | --- |
| 400 `invalid-request` | Correct JSON, required fields, safe relative paths or cursor syntax. |
| 401 `unauthorized` | Supply the credential for that route; re-register an expired worker token. |
| 403 `worker-mismatch` | Use the authenticated worker's route and owned lease. |
| 403 `capability-not-granted`, `capacity-not-granted` | Narrow registration to enrollment grants; an operator must change the ceiling. |
| 409 `capacity-below-active` | Finish or expire leases before narrowing capacity. |
| 404 `not-found` | Check the task, worker, lease or message ID. |
| 409 `task-exists` | Inspect the existing task or use a new task ID. |
| 409 `idempotency-conflict` | Replay the original body/key, or use a fresh key for a new operation. |
| 409 `already-completed` | Fetch the accepted response with its original completion key and body. |
| 409 `stale-attempt` | Stop reporting that retired claim; acquire new eligible work. |
| 409 `stale-base` | Check the pinned base before resubmitting the current attempt. |
| 400 `control-not-allowed` | Use `POST /workers/{id}/control`. |
| 400 `unsupported-message-type` | Use WORK, QUESTION or STATUS. |
| 400 `invalid-message-target` | Correct the recipient kind/ID or enroll the destination machine. |
| 400 `message-reference-required` | Include taskId or boardRef with WORK. |
| 403 `message-not-addressed` | Read/ack only the authenticated recipient's inbox. |
| 413 `message-too-large` | Reduce the complete UTF-8 JSON body to at most 2048 bytes. |
| 503 `not-ready` | Check database access, schema/migration and journal validity. |

Acquisition `204` means no eligible claim: inspect capacity, queue, capabilities, dependencies, liveness, control and exhaustion. Heartbeat `200` can include diagnostics: correct invalid resource, usage, exhaustion or load telemetry and unknown fields while continuing liveness and valid renewals. A stale lease diagnostic requires retiring that proof. See the contract for exact diagnostic names.

### Verification and security boundaries

Run the build, tests and mirror check above. The solution includes separate board tests. Saved recording tests validate evidence; they do not replace a live rerun. Commit identity and gitleaks guardrails remain required.

Use original synthetic inputs and local demo credentials supplied through environment configuration. Issued tokens are stored as hashes; event inputs reject configured credential values and credential/path-shaped display text. These checks do not establish production security. Optional LAN HTTPS, leaf pinning and reloadable device enrollment are described above; the second-physical-machine verification remains an owner check. Organization enrollment and real board adapters remain outside this MVP. The mock executor does not establish real code execution, model usage, sandbox enforcement or production capacity.

[MIT license](LICENSE)
