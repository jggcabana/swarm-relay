# Live device connectivity

Live monitors real devices and their heartbeats. It never starts a simulator or task feeder. No tasks are executed by Relay.Agent. Install PowerShell 7 and the SDK pinned in global.json; use a short checkout path.

The agent beats every 30 seconds by default (`--interval-seconds` accepts 1..60). The live runner configures the relay to mark a device offline after 90 seconds without a beat; Deck marks a live device stale after 90 seconds. Every journaled heartbeat is still one HeartbeatReceived event; coalescing is deferred to a later brief (Option C).

## Start the relay

From the Relay checkout:

```powershell
$env:SWARM_RELAY_OPERATOR = Read-Host -MaskInput 'Operator bearer for Relay and the Deck proxy'
pwsh ./demo/run-live.ps1
# Optional bounded run, measured after startup:
# pwsh ./demo/run-live.ps1 -StopAfterSeconds 60
```

The runner builds and starts only the relay, with a fresh database under ignored demo/.runs/live-*/. It listens on http://127.0.0.1:5080 and prints its devices-file path. It starts no worker by default. Deck at http://localhost:4300/ reads **No devices registered yet** until a real agent joins. Set the same SWARM_RELAY_OPERATOR in the Deck live proxy's terminal and follow Deck's live-mode instructions. Keep this credential in the proxy process, never in browser storage or a URL.

The operator bearer comes from the existing environment or a masked prompt. The runner does not change its parent environment, print credentials or save them to its run directory. Child output is drained without disclosure. Each invocation uses a fresh database and device-file location.

## Join a device

To include the relay host itself, opt in at startup:

```powershell
pwsh ./demo/run-live.ps1 -LocalAgent
```

This enrolls the host's actual hostname as its machineId and workerId, with agentId device-agent. A generated per-run bootstrap is passed only to owned child processes. Relay.Agent reports real whole-machine CPU and used physical RAM; it never acquires leases. LocalAgent is off by default.

Alternatively, enroll a separately launched device while the relay is running. Choose a worker ID and use the device's actual hostname as machineId. In a second terminal, supply the exact devices-file path printed by the runner:

```powershell
pwsh ./scripts/enroll-device.ps1 -WorkerId my-device -MachineId $env:COMPUTERNAME -AgentId device-agent -Capacity 1 -DevicesFile '<printed devices-file path>'
# Enter a distinct bootstrap at the masked prompt, then supply that same value here:
$env:RELAY_WORKER_BOOTSTRAP_BEARER = Read-Host -MaskInput 'Device bootstrap'
dotnet build ./src/Relay.Agent/Relay.Agent.csproj
dotnet ./src/Relay.Agent/bin/Debug/net11.0/Relay.Agent.dll http://127.0.0.1:5080 my-device
```

Enrollment capabilities are ceilings; the heartbeat-only agent requests none, regardless of the helper's defaults. Run one process per enrollment to avoid rotating each other's tokens. The bootstrap is required; the agent has no fallback. Registration uses role worker and a truthful relay-agent version/OS runtime. Tokens rotate before expiry or after a 401. Temporary connection failures retry with bounded backoff; network loss does not invent heartbeats.

On Windows, measurements use GetSystemTimes and GlobalMemoryStatusEx. CPU is omitted on Windows machines with multiple processor groups rather than reporting a partial-machine reading. Linux uses /proc/stat and MemAvailable/MemTotal. CPU is a whole-machine counter delta between samples, not this process's CPU. Missing, invalid or unsupported readings are omitted; other operating systems currently send liveness with no resource percentages. Every resources body has simulated:false, with no usage, load or exhausted fields.

## Watch connectivity

Fleet should show the real hostname, worker identity and current resource readings. Events should show AgentRegistered and HeartbeatReceived with simulated:false. The agent never calls acquire, progress or complete. Stop a separately launched agent or disconnect its network: after the runner's 90-second offline threshold, Fleet should show it offline. Reconnect/restart the same enrollment to recover connectivity; no task recovery is involved.

With `-LocalAgent`, stop the printed local device agent PID to check offline detection. The runner warns once, "Local device agent exited; the relay keeps running." It leaves the agent stopped and keeps the relay available so Fleet can show the device going offline. Only the relay exiting ends the run early; Ctrl+C and `-StopAfterSeconds` still stop the run normally.

Ctrl+C stops the runner's owned relay and optional local agent, then removes only its unique ignored run directory. A cleanup failure retains the directory rather than deleting a live database. Separately launched agents must be stopped separately. `-StopAfterSeconds` uses the same cleanup. A hard kill cannot run the finally block. Port 5080 (and 5443 in LAN mode) must be free; the runner never kills an existing relay.

For another physical device, follow [Live LAN](live-lan.md).
