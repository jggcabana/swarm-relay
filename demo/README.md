# Pantry recovery demonstration (simulated)

Pantry is a fictional recipe and meal-planning app. The recorded workers
`attic-worker-1` and `attic-worker-2` share `attic-laptop`. Their six existing
beats use PAN-201 to PAN-206; see [STORY.md](STORY.md) for the presenter script
and [FLEET.md](FLEET.md) for the four-act fleet story. No code from a task runs.


From the repository root, with the pinned .NET SDK and PowerShell 7:

```powershell
dotnet build
pwsh ./demo/run-demo.ps1
dotnet test
```

The runner starts the actual Debug relay server DLL and actual Relay.Simulator DLL as
separate local processes. It refuses an occupied loopback port 5080, creates a
fresh database under ignored `demo/.runs/<unique-id>`, and supplies independent
synthetic enrollments through the relay server child's environment. It never
changes parent environment configuration or connects to an external service.
It stops only processes it started, including on assertion failure, and removes
only its own run directory. Windows child processes have no visible window.

The script asserts authenticated smoke and anonymous read rejection, distinct
leases, a Stall worker extending its lease before process loss, bounded expiry
after the kill and reassignment with a higher fence, stale
result rejection, stale base rejection, exact and conflicting idempotent retry,
a real worker's simulated exhaustion with eligible work left queued and acquired
only after clearing exhaustion, draining an active lease, acquisition
gates, relay server persistence across restart, durable retry after restart, and a
restarted worker completing queued work. Operator controls and protocol fault
injection use HTTP; they do not mutate the database. The restarted worker uses
the same worker identity and obtains a new token through normal registration.

The work budget is 150 seconds, with bounded HTTP and process cleanup waits;
normal runs should take about 20–40 seconds. No work is executed from manifests.
Failure exits nonzero and does not intentionally replace existing recordings.
Success overwrites these files only after all scenario assertions and credential
checks pass:

- `recordings/events.jsonl`: the relay server's ordered UTF-8 event export.
- `recordings/transcript.md`: timestamped assertions, without raw HTTP responses
  or child logs.
- `recordings/provenance.json`: source HEAD, dirty-worktree indicator, script and
  JSONL SHA-256 hashes, timestamp, elapsed time, stream identity and sanitized
  process commands, and lease/attempt-linked renewal, kill, process-exit and
  expiry-observation timestamps. A dirty worktree requires the accompanying reviewed diff;
  the HEAD alone does not identify uncommitted implementation changes.

The recording test validates every saved envelope against the frozen v0.1
validator, stream ordering, failure beats, hashes and credential absence. It
fails when recordings are missing or lack renewal-before-kill and linked expiry
evidence. The owner runs the test suite after recording.
Do not invent recordings or copy test-server events into this directory.

REL-009's declared write paths excluded the simulator (then `src/Relay.Worker`). Consequently this
runner uses the existing worker's CLI and keeps sessions below its token TTL;
it stops workers before restarting the relay server. Worker CLI timeout/budget
flags and transient-error retry remain separate worker-source work. This demo
does not establish that workers survive a relay server outage while running.
