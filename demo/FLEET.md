# Local fleet demonstration

This is **simulated machines on one host**, using original synthetic board items,
one relay, two capacity-3 mock controllers, simulated sub-agents and a separate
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

Run the REL-009 `pwsh ./demo/run-demo.ps1` regression in a disposable checkout of
the same source, because that runner rewrites its recording. Keep this branch's
existing REL-009 recording unchanged. No fleet recording is supplied until the
orchestrator performs the live run outside the worker sandbox.
