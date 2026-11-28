# Relay.Simulator: bounded synthetic worker

Run `dotnet run --no-restore --project src/Relay.Simulator -- http://localhost:5050 attic-worker-1 Seeded 7`
against a locally configured relay server. See `demo/scenario.yaml` for the synthetic enrollment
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
the claim without a late result and resumes pulling; the relay server owns expiry/retry.
Exhaustion reports unavailability and a synthetic failure, then stops claiming. Reaching
the fake usage budget also stops claiming while allowing current work to finish. Pause
and drain are observed through heartbeat state and permit current work to finish.

Defaults are one second ticks, 30 second task bounds, 120 second unattended lifetime,
and a 1000 token fake budget. Embedding hosts can supply `WorkerOptions`, `HttpClient`,
`TimeProvider` and a cancellation token. The run bound includes registration and every
HTTP request, and cancellation exits without finalizing potentially expired work.
Transport failures, HTTP timeouts, 408, 429 and 5xx responses retry on the next tick.
A 401 re-registers on the next tick, preserving pending work. Other rejected requests
stop with a sanitized error. The run bound and cancellation still apply to retries.

`RunAsync` takes exclusive file ownership **before** registration can rotate a token and
holds it through shutdown. Files remain present; handle ownership, rather than file
existence or PID reuse, decides whether an instance is live. All instances of a worker
must use the same ownership directory on the machine. The executable uses `ownership`
under its binary directory; copied installations must share a directory through an
embedding host. Loopback aliases share a key; different worker IDs remain independent.
This is local process protection, not a distributed ownership protocol. Hosts calling
`RegisterAsync`/`TickAsync` directly must first acquire and hold `WorkerOwnership` and
provide their own cancellation deadline; these hooks support deterministic in-process tests.


Opt in to controller mode with `--controller --capacity 2`. Its enrollment must
permit that capacity (1 through 16); it registers as `opus-5.5 medium (simulated)`.
Each acquired lease has an in-process script identified in progress and load as a
`sol6.1 (simulated)` sub-agent. Scripts never receive credentials or run task commands.
The controller fills its slate, renews all entries on each heartbeat and completes
using each entry's own fence. Success, Failure, Stall and Exhaustion retain their
synthetic outcomes; controller Hang behaves as a stalled sub-agent while controller
liveness continues. `IdleWithWork` (controller only) holds and renews work with zero
sub-agents until task timeout. Blocked scripts post QUESTION once per attempt;
finished leases post STATUS. Both target commander with stable idempotency keys.
The controller reads and acknowledges its inbox, without executing or routing payloads.
Controller mode requires the REL-015 messages routes.

Optional flags (also usable with legacy positional behavior and seed):

| Flag | Default | Meaning |
| --- | --- | --- |
| `--controller` | off | Enable the slate and inbox loop |
| `--capacity N` | 1 | Requested controller lease capacity |
| `--budget N` | 1000 | Synthetic token budget; drains existing work after exhaustion |
| `--task-timeout-seconds N` | 30 | Per-task execution bound |
| `--run-timeout-seconds N` | 120 | Whole unattended session bound (at most one day) |
| `--http-timeout-seconds N` | 10 | CLI HTTP request timeout |
| `--tick-ms N` | 1000 | Natural retry and heartbeat cadence |

Embedding hosts configure their HttpClient timeout themselves. Seeded controller
selection still uses modulo five, preserving existing deterministic scenarios;
choose IdleWithWork explicitly. Exhaustion never acquires more work and continues
renewing and finishing its existing slate.
