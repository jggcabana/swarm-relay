# SwarmRelay

SwarmRelay is a local engineering task coordinator designed to recover from worker failure using durable leases and fencing tokens.

## Status

In progress. The v0.1 contracts, .NET 11 solution, database initialization, and authenticated task submission, task inspection, worker registration, lease acquisition and renewal, and fenced progress and completion are available. Replay endpoints and the two-worker recovery demo are planned.

## Prerequisites and quick start

Install Git, PowerShell 7, and the .NET SDK pinned in `global.json`. From the repository root, build and initialize a fresh database.

```powershell
dotnet build
dotnet run --project src/Relay.Controller -- --initialize-db
```

Initialization publishes `relay.db` with schema version 4 and refuses to overwrite an existing file. If you already initialized a version-1 through version-3 database, stop the controller and run the explicit upgrade command against that file.

```powershell
dotnet run --project src/Relay.Controller -- --migrate-db
```

The upgrade preserves existing tasks and the current event stream. Upgrading from version 1 creates the stream. Re-running the upgrade leaves the stream unchanged. To select another file, set `ConnectionStrings__Relay` to a SQLite connection string before initialization, migration, and startup.

To enable task operations, set a demo-only bearer credential for operator `local` and grant write scope under `src` for workspace `fixture`.

```powershell
$env:Relay__Operators__local__Bearer = Read-Host -MaskInput 'Enter a synthetic local bearer credential'
$env:Relay__Workspaces__fixture__WriteRoots__0 = 'src'
dotnet run --project src/Relay.Controller
```

The controller listens on `http://127.0.0.1:5080`. In another terminal, inspect its probes.

```powershell
Invoke-RestMethod http://127.0.0.1:5080/health
Invoke-RestMethod http://127.0.0.1:5080/ready
```

A live controller returns `status: live`. A reachable database with the required schema and its event stream returns `status: ready`. Readiness returns HTTP 503 with `not-ready` when the database is unavailable or its schema is unsupported or incomplete.

## Submit and inspect a synthetic task

Enter the same demo credential in the client terminal. The 40-character base is a synthetic fixture for the submission API. The demo does not run this task.

```powershell
$bearer = Read-Host -MaskInput 'Enter the configured synthetic local bearer credential'
$headers = @{ Authorization = "Bearer $bearer" }
$submitHeaders = $headers + @{ 'Idempotency-Key' = 'fixture-submit-1' }
$manifest = @{
    taskId = 'fixture-task'
    title = 'Synthetic assignment'
    baseCommit = 'a' * 40
    workspaceId = 'fixture'
    writePaths = @('src/**')
    requiredCapabilities = @('dotnet')
    dependsOn = @()
    priority = 0
    maxAttempts = 3
    deadline = [DateTime]::UtcNow.AddHours(1).ToString('O')
}
Invoke-RestMethod http://127.0.0.1:5080/tasks -Method Post -Headers $submitHeaders `
    -ContentType 'application/json' -Body ($manifest | ConvertTo-Json)
Invoke-RestMethod http://127.0.0.1:5080/tasks/fixture-task -Headers $headers
```

Submission returns HTTP 201 and a `queued` task. Inspection includes its lease attempt history, initially empty. An unchanged retry with the same operator and idempotency key returns the original response. When you change the request, use a new key and a new task ID. The controller checks normalized, workspace-relative paths against the configured roots using case-sensitive segment matching. A write path may identify an exact path or end with `/**` to include descendants. The task API rejects explicit filesystem paths in display fields and configured bearer values in persisted input. Use URL escaping when inspecting an opaque task ID. See the [task contract](docs/contracts/task-lease-v0.1.md#submit-and-inspect-a-task) for the accepted input boundary.

## Register a synthetic worker

Set the worker enrollment in the controller terminal before starting or restarting the controller. Use a distinct demo-only bootstrap credential for each worker.

```powershell
$env:Relay__WorkerEnrollments__fixture-worker__BootstrapBearer = Read-Host -MaskInput 'Enter a synthetic worker bootstrap credential'
$env:Relay__WorkerEnrollments__fixture-worker__MachineId = 'fixture-machine'
$env:Relay__WorkerEnrollments__fixture-worker__AgentId = 'fixture-agent'
$env:Relay__WorkerEnrollments__fixture-worker__Capabilities__0 = 'dotnet'
$env:Relay__WorkerTokenTtlSeconds = '900'
```

In a separate terminal, submit a registration using the matching bootstrap credential. Keep the response in a variable because it contains the issued bearer.

```powershell
$bootstrap = Read-Host -MaskInput 'Enter the configured synthetic worker bootstrap credential'
$headers = @{ Authorization = "Bearer $bootstrap" }
$registration = @{ capabilities = @('dotnet'); role = 'builder'; runtime = 'fixture-runner' }
$worker = Invoke-RestMethod http://127.0.0.1:5080/workers/register -Method Post -Headers $headers `
    -ContentType 'application/json' -Body ($registration | ConvertTo-Json)
$worker | Select-Object workerId, machineId, agentId, state, tokenExpiresAt
```

Registration accepts a case-sensitive subset of the enrollment grants. Identity comes from the enrollment. Registration labels reject empty values, dot segments, control characters, path separators and colons. The controller stores only the issued token's hash and expiry. Re-registering rotates that worker's token and preserves its control state. Other workers on the same machine keep their own tokens. The default token lifetime is 900 seconds.

## Acquire and renew a lease

Call `POST /workers/<worker-id>/leases/acquire` with the current worker bearer and no request body. Relay returns HTTP 200 with the task, lease ID, fencing token and UTC expiry, or HTTP 204 when the worker or task is ineligible. Eligible tasks match the worker capabilities and have completed dependencies. The controller gives preference to higher priority, earlier creation time and then ordinal task ID.

Send `POST /workers/<worker-id>/heartbeat` with JSON `{}` to refresh liveness. To renew a live lease, send `{"activeLease":{"leaseId":"<lease-id>","fencingToken":1}}` with the actual returned ID and token. An expired, foreign or superseded lease proof reports `stale-attempt` without renewing the lease. The default lease TTL is 30 seconds and workers become ineligible to acquire after 120 seconds without a heartbeat. Configure these intervals with positive integer values in `Relay__LeaseTtlSeconds` and `Relay__WorkerOfflineAfterSeconds`.

An authenticated claim or heartbeat processes due work under the same SQLite write transaction. Expired leases requeue when attempts remain, fail when the budget is exhausted, and become expired when the task deadline is reached. Task inspection is read-only and shows the latest persisted state, including the current and retired attempts. Optional telemetry projection and operator control are planned.

## Report progress or complete an attempt

Send `POST /leases/<lease-id>/progress` with the current worker bearer and JSON containing the assigned `fencingToken`, a short `summary` and optional `progressPercent`. The first accepted report changes the attempt and task to running. The controller returns HTTP 204.

Send `POST /leases/<lease-id>/complete` with the same fence, the pinned `baseCommit`, an `outcome`, a short `summary`, a `verification` array, and an `Idempotency-Key` header. A `succeeded` outcome requires `headCommit`. A `failed` outcome requires a `reason` and a boolean `retryable`. Verification entries have a `command`, a `status` of `PASS`, `FAIL` or `NOT-RUN`, and a reason for failed or unrun checks. Use short text without credentials or explicit filesystem paths.

A matching worker and completion key replay the original response even after token rotation, reassignment or restart. Use the original body and a current worker bearer. A newly keyed report for an accepted fence returns `already-completed`. A retired, expired or superseded fence returns `stale-attempt`. A current fence with the wrong base returns `stale-base`. Acquisition and heartbeat remain the points at which the controller processes due work.

## Architecture and decisions

SQLite is the single task authority. Task creation, dependencies, idempotency, and `TaskCreated` commit together with one event sequence. The planned two-worker demo will exercise claim, reassignment after expiry, stale result rejection, and ordered event export.

## Verification and security

Run `dotnet test` and `pwsh ./scripts/sync-skills.ps1 -Check`. CI builds and tests on Linux and checks the skill mirrors on Linux and Windows. Separate workflows protect commit identity and scan Git history. Use synthetic inputs and a localhost credential supplied outside the repository.

[MIT license](LICENSE)
