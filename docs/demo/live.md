# Live host-only Pantry simulation

This runs synthetic workers against a real local relay and a fresh database. It does not edit Pantry, execute model work, or overwrite the saved recordings. Install PowerShell 7 and the SDK pinned in global.json; use a short checkout path.

From the Relay checkout:

```powershell
$env:SWARM_RELAY_OPERATOR = Read-Host -MaskInput 'Choose a distinct synthetic operator bearer'
pwsh ./demo/run-live.ps1
# Optional scripted run (after startup):
# pwsh ./demo/run-live.ps1 -StopAfterSeconds 60 -IntervalSeconds 8
```

The runner builds the solution, initializes an ignored demo/.runs/live-*/relay.db, starts the loopback relay at http://127.0.0.1:5080, and starts the board adapter, Ready-item feeder, commander inbox reader, den-tower/den-controller and shelf-mini/shelf-controller. Both controllers have capacity 3. Feeder items start at PAN-401, use Pantry issue-style titles, and arrive every eight seconds. Their minimum two-digit suffix expands after PAN-499 to avoid reusing durable task identities in a long run. Workspaces and all outcomes are synthetic.

If SWARM_RELAY_OPERATOR was not set, the runner prompts masked and supplies it only to child processes. It never changes the parent environment or prints the value. In another terminal, set the **same** synthetic value in SWARM_RELAY_OPERATOR before starting Deck's live development proxy using Deck's live-mode instructions. Open http://localhost:4300/ and select its live source. The bearer belongs in the proxy process, never browser storage, a URL, a screenshot or a committed configuration file.

Watch controller registrations and filled slate stops on Fleet, Pantry task progress and attempts on Tasks, and completion/ack events on Events and Inbox. Usage and verification are simulated. The board adapter scans once per second. The unchanged commander reader is restarted after its 150-second limit or a crash, with one second of backoff and the same receipt path. It rereads from zero; acknowledgements are idempotent.

## Snapshot and recovery

In a second Relay terminal, inspect without dumping token-bearing registration responses:

```powershell
$operator = Read-Host -MaskInput 'Same synthetic operator bearer'
$snapshot = Invoke-RestMethod http://127.0.0.1:5080/snapshot -Headers @{ Authorization = "Bearer $operator" }
$snapshot.workers | Select-Object workerId, machineId, agentId, leaseCapacity, state
$snapshot.tasks | Select-Object taskId, status
```

The runner prints each simulator's PID. Wait until one holds a live lease, then stop **that printed simulator PID only**, for example `Stop-Process -Id <printed-pid>`. Its killed session is not restarted. Within roughly 12 seconds plus the surviving controller's next tick, the relay expires/requeues its leases and the survivor acquires them. The offline threshold is 30 seconds. Use the attempt inspector to distinguish the expired attempt from its replacement. If a task already finished, wait for another live lease before stopping its holder. Restart the whole run for a fresh simulation with both controllers.

Ctrl+C unwinds the runner's finally block; it stops only processes it started, including process trees, and deletes only its unique ignored run directory after they exit. `-StopAfterSeconds` does the same after startup. If cleanup fails, the runner reports failure and retains that directory rather than deleting a live database. Controller sessions are bounded to one day and replaced on normal completion; this keeps the live runner unbounded without changing simulator legacy defaults.

Ports 5080 (and 5443 in LAN mode) must be free. The runner never attaches to or kills an existing relay. Setup/child failures produce generic diagnostics rather than authenticated bodies or process output. For a second physical machine, follow [Live LAN](live-lan.md).
