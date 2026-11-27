# Bounded synthetic worker

Run `dotnet run --no-restore --project src/Relay.Worker -- http://localhost:5050 mock-one Seeded 7`
against a locally configured controller. See `demo/scenario.yaml` for the synthetic enrollment
and task recipe. The executable accepts only a loopback HTTP root URL and uses the synthetic
enrollment convention `synthetic-enrollment-<worker-id>`. It never reads stored credentials.

The optional behavior is Success, Failure, Stall, Hang, Exhaustion, or Seeded (default).
Seeded selection hashes invariant seed text and task ID with SHA-256, reads the first four
bytes little endian and takes modulo five in that order. Usage per active sample is
13 plus the same hash modulo 19, capped by the remaining fake budget. Usage is interval
delta input tokens; output tokens are zero. All samples declare simulated provenance.

Success reports three progress steps and a synthetic no-op completion using the pinned
base as the head; it creates no commit and executes no command. Failure reports a
nonretryable synthetic failure. Stall renews liveness without progress and fails at its
task timeout. Hang sends neither progress nor heartbeat until the task timeout, abandons
the claim without a late result and resumes pulling; the controller owns expiry/retry.
Exhaustion reports unavailability and a synthetic failure, then stops claiming. Reaching
the fake usage budget also stops claiming while allowing current work to finish. Pause
and drain are observed through heartbeat state and permit current work to finish.

Defaults are one second ticks, 30 second task bounds, 120 second unattended lifetime,
and a 1000 token fake budget. Embedding hosts can supply `WorkerOptions`, `HttpClient`,
`TimeProvider` and a cancellation token. The run bound includes registration and every
HTTP request, and cancellation exits without finalizing potentially expired work.
HTTP failures stop the process with a sanitized error; this slice does not automatically
rotate expired tokens or retry transport errors. Restart only after ownership is released.

`RunAsync` takes exclusive file ownership **before** registration can rotate a token and
holds it through shutdown. Files remain present; handle ownership, rather than file
existence or PID reuse, decides whether an instance is live. All instances of a worker
must use the same ownership directory on the machine. The executable uses `ownership`
under its binary directory; copied installations must share a directory through an
embedding host. Loopback aliases share a key; different worker IDs remain independent.
This is local process protection, not a distributed ownership protocol. Hosts calling
`RegisterAsync`/`TickAsync` directly must first acquire and hold `WorkerOwnership` and
provide their own cancellation deadline; these hooks support deterministic in-process tests.
