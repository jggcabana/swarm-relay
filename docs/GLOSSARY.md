# Glossary

One meaning per word. When a term here and older text disagree, this file wins. Wire names (routes, JSON fields, role values, event types) are listed for lookup and are never renamed by this glossary.

Approved by the owner on 2026-11-27 (REL-022, [ADR 0004](adr/0004-vocabulary.md)).

## Product terms

| Term | Meaning | Code / wire |
|---|---|---|
| **SwarmRelay** | The whole system. | repo name |
| **Relay server** | The central HTTP and SQLite service. It is the only authority on tasks, leases and events. "The relay" on its own means the relay server. | `src/Relay.Server` |
| **Commander** | A role, not a service. It runs on the commander machine and is made up of the operator credential, the board adapter and the inbox reader. It is also a message target. | message target `commander` |
| **Operator** | A credential, used by a person or a tool, that can submit tasks, read events and pause or drain workers. | `Relay:Operators`, operator bearer |
| **Machine** | One physical desktop in the fleet. Say "machine", not "Fleet Machine". | `machineId` |
| **Worker** | A registered relay identity that holds leases. One enrollment gives one worker. Its role is `controller` or `mock`. | `workerId`, `/workers/*` |
| **Controller** | A worker with role `controller`: one per machine, an Opus session running in the target repo. It holds a slate and starts sub-agents. Never the relay server. | role `controller` |
| **Agent ID** | The label for the session behind a worker. Each machine and agent ID pair is unique. Don't write "agent" on its own: say controller or sub-agent. | `agentId` |
| **Sub-agent** | A cheaper model session (sol6.1) that a controller starts for one task. It never registers or holds a token, and appears only in heartbeat load and progress reports. | `subagentId`, `load` |
| **Simulator** | The mock worker program, with scripted behaviours (succeed, fail, stall, hang, exhaustion). It runs in single mode or controller mode. Nothing it does executes real work. | `src/Relay.Simulator` |
| **Enrollment** | The commander's pre-configured entry for one worker: its machine, agent ID, granted capabilities and lease capacity. | `Relay:WorkerEnrollments:<workerId>` |
| **Bootstrap secret** | A long-lived secret for one worker, held in its enrollment. It is used only to register. | `BootstrapBearer` |
| **Registration** | Exchanging the bootstrap secret for a worker token. Registering again replaces the old token. | `POST /workers/register` |
| **Worker token** | A short-lived credential (15 minutes by default) used for every other worker call. | `relay-worker-<hex>` |
| **Capability** | A label granted in an enrollment. A task lists the capabilities it needs. | `requiredCapabilities` |
| **Lease capacity** | The most leases a worker may hold at once (1 to 16, default 1). | `leaseCapacity` |
| **Slate** | The leases a worker holds right now. | |
| **Task** | One unit of work in the relay, described by its manifest. | `/tasks`, `taskId` |
| **Workspace** | A configured target repo plus the folders tasks may write to. | `workspaceId`, `Relay:Workspaces` |
| **Write roots** | The folders a workspace allows tasks to write to. | `WriteRoots` |
| **Write paths** | The paths one task declares it will write. They must fall under the workspace's write roots. | `writePaths` |
| **Base commit / head commit** | The commit a task starts from, and the commit it produced. | `baseCommit`, `headCommit` |
| **Lease** | A worker's time-limited right to work a task, kept alive by heartbeats. | `leaseId` |
| **Attempt** | One try at a task. Each lease is one attempt. | `attemptId` |
| **Fencing token** | The attempt number. A report carrying an older number is rejected as stale. | `fencingToken` |
| **Heartbeat** | A worker's periodic check-in. It renews leases and carries usage and load telemetry. | `POST /workers/{id}/heartbeat` |
| **Worker state** | One of `online`, `offline`, `paused`, `draining` or `exhausted`. | |
| **Control** | Pause or drain a worker, through the attributed control route. Never sent as a message. | `POST /workers/{id}/control` |
| **Event journal** | The append-only log of every change, read page by page from a numbered stream. | `/events`, `streamId` |
| **Board** | The outside source of work and record of outcomes. | `IBoard` |
| **Board item** | One entry on the board. A Ready item becomes a task when the board adapter imports it. | `boardRef` |
| **Board adapter** | The process that imports Ready board items as tasks and writes outcomes back from the event journal. | `src/Relay.Board` |
| **Message** | A fleet inbox entry of type `WORK`, `QUESTION` or `STATUS`. It is a pointer only: never a command and never a GO. | `/messages` |

## Build-process terms

How swarm-relay itself is built. These never reuse product words for build roles.

| Term | Meaning |
|---|---|
| **Orchestrator** | The Opus session on the commander machine that plans, dispatches and accepts build work. Never "controller". |
| **Implementer** | A session that carries out one assignment within its declared write paths. Never "worker". |
| **Reviewer / deep reviewer** | An independent session that gives a verdict on someone else's handoff. |
| **Assignment (brief)** | One unit of build work in `docs/assignments/`. Never "task". |
| **Handoff** | An implementer's report in `docs/handoffs/`: base and head commits, decisions and evidence. |
| **Checkpoint** | A `wip(<ID>): <summary>` commit. |

## Historical usage

Text written before REL-022 is left as written. Read it with this mapping:

| Older text | Means now |
|---|---|
| "controller" in ADRs 0001 and 0002, older handoffs and the contract docs before REL-022 | relay server |
| `Relay.Controller` | `Relay.Server` |
| `Relay.Worker`, "mock worker", "mock executor" | `Relay.Simulator` |
| "workers" in NOW.md entries for sol6.1 build sessions | implementers |
| "Fleet Machine" | machine |
