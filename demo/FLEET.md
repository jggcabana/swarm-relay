# Local fleet demonstration

This is **simulated machines on one host**, telling the fictional Pantry story with PAN-101 to PAN-112,
one relay, den-tower and shelf-mini as two capacity-3 simulated controllers, simulated sub-agents and a separate
commander inbox reader. No models or real machine integrations run.

Build Debug binaries with `dotnet build`. Commit the runner before recording:
`pwsh ./demo/run-fleet-demo.ps1` refuses a dirty worktree. Port 5080 must be free.
The runner finishes within 150 seconds and removes its own temporary board and
database under `demo/.runs/`. It kills only processes it started. Worker ownership
lock files remain under the ignored worker binary directory, by design.

The board CLI runs once per synchronization, preserving its receipts and cursor
between invocations. The commander runs separately and acknowledges STATUS and
QUESTION messages. The runner kills a renewing three-lease controller; its peer
recovers the entire slate. The late result is replayed by the harness with the
retired fence, rather than by restarting the dead process. Separate phases show
exhaustion with eligible work still queued, idle-with-work with three live leases,
and relay restart with live leases and an unacknowledged message.

Only a successful assertion run writes `demo/recordings/fleet/{transcript.md,
events.jsonl,provenance.json}`. Provenance includes source and script hashes,
observed loads, original and replacement attempts, and restart snapshots.
Run `gitleaks dir demo/recordings/fleet --redact` before accepting the recording,
then `dotnet test --no-restore` to validate it. Record the actual scanner result
in the handoff; the runner's credential-shape checks do not replace gitleaks.

See [STORY.md](STORY.md) for the four acts and the SwarmDeck presenter beats.
The recovery runner tells PAN-201 to PAN-206 on attic-laptop. For a paired refresh,
commit the source, record and commit the fleet output, then run and commit
`pwsh ./demo/run-demo.ps1` from that clean checkpoint. Both recordings retain
source commits, SHA-256 hashes and the original protocol evidence. No real
Pantry code is changed; simulated PASS verification is a scripted result.
