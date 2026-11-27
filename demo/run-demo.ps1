#requires -Version 7.0
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$baseUrl = 'http://127.0.0.1:5080'
$watch = [Diagnostics.Stopwatch]::StartNew()
$processes = [Collections.Generic.List[object]]::new()
$beats = [Collections.Generic.List[string]]::new()
$secrets = [Collections.Generic.List[string]]::new()
$commands = [Collections.Generic.List[string]]::new()
$operatorBearer = 'synthetic-demo-operator-only'
$secrets.Add($operatorBearer)
$source = (& git -C $root rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0) { throw 'Cannot resolve source commit.' }
$dirty = @(& git -C $root status --porcelain).Count -gt 0
if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect source worktree.' }
$run = Join-Path $PSScriptRoot ('.runs/' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $run -Force
$controllerDll = Join-Path $root 'src/Relay.Controller/bin/Debug/net11.0/Relay.Controller.dll'
$workerDll = Join-Path $root 'src/Relay.Worker/bin/Debug/net11.0/Relay.Worker.dll'
$configuration = @{
    ConnectionStrings__Relay = "Data Source=$(Join-Path $run 'relay.db')"
    Relay__Operators__demo__Bearer = $operatorBearer
    Relay__Workspaces__synthetic__WriteRoots__0 = 'src'
    Relay__LeaseTtlSeconds = '6'
    Relay__WorkerOfflineAfterSeconds = '10'
    Relay__WorkerTokenTtlSeconds = '600'
    Logging__LogLevel__Default = 'None'
    Logging__LogLevel__Microsoft = 'None'
}
foreach ($id in @('mock-one', 'mock-two')) {
    $prefix = "Relay__WorkerEnrollments__${id}__"
    $configuration[$prefix + 'BootstrapBearer'] = "synthetic-enrollment-$id"
    $configuration[$prefix + 'MachineId'] = 'synthetic-machine'
    $configuration[$prefix + 'AgentId'] = "synthetic-agent-$id"
    $configuration[$prefix + 'Capabilities__0'] = 'mock'
    $secrets.Add("synthetic-enrollment-$id")
}

function Assert-Demo([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "Demo assertion failed: $Message" }
}
function Check-Time {
    if ($watch.Elapsed.TotalSeconds -ge 150) { throw 'Demo exceeded its 150 second work budget.' }
}
function Record([string]$Message) {
    $beats.Add("- PASS $([DateTime]::UtcNow.ToString('O')) $Message")
    Write-Host "PASS $Message"
}
function Start-Owned([string]$Dll, [string[]]$Arguments, [bool]$Controller = $false) {
    Check-Time
    $info = [Diagnostics.ProcessStartInfo]::new('dotnet')
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.WorkingDirectory = $root
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.ArgumentList.Add($Dll)
    foreach ($argument in $Arguments) { $info.ArgumentList.Add($argument) }
    if ($Controller) {
        foreach ($entry in $configuration.GetEnumerator()) { $info.Environment[$entry.Key] = $entry.Value }
    }
    $process = [Diagnostics.Process]::Start($info)
    # Drain both pipes asynchronously. Never echo raw child output or HTTP bodies.
    $owned = [pscustomobject]@{ Process = $process; Out = $process.StandardOutput.ReadToEndAsync(); Err = $process.StandardError.ReadToEndAsync() }
    $processes.Add($owned)
    return $owned
}
function Stop-Owned($Owned) {
    if (-not $Owned.Process.HasExited) { $Owned.Process.Kill($true) }
    Assert-Demo ($Owned.Process.WaitForExit(5000)) 'owned process stopped'
}
function Request([string]$Method, [string]$Route, [string]$Bearer = '', $Body = $null, [string]$Key = '', [int]$Expected = 200) {
    Check-Time
    $headers = @{}
    if ($Bearer) { $headers.Authorization = "Bearer $Bearer" }
    if ($Key) { $headers['Idempotency-Key'] = $Key }
    $parameters = @{ Method = $Method; Uri = $baseUrl + $Route; Headers = $headers; SkipHttpErrorCheck = $true; TimeoutSec = 3 }
    if ($null -ne $Body) { $parameters.Body = ConvertTo-Json -InputObject $Body -Depth 20 -Compress; $parameters.ContentType = 'application/json' }
    try { $response = Invoke-WebRequest @parameters }
    catch { throw "Transport failure: $Method $Route" }
    Assert-Demo ([int]$response.StatusCode -eq $Expected) "$Method $Route expected $Expected, received $([int]$response.StatusCode)"
    $content = [string]$response.Content
    # Explicit UTF-8 decoding for application/x-ndjson on hosts returning byte[].
    if ($response.Content -is [byte[]]) { $content = [Text.Encoding]::UTF8.GetString($response.Content) }
    $data = $null
    if ($content -and $Route -ne '/events/export') { $data = ConvertFrom-Json -InputObject $content }
    return [pscustomobject]@{ Content = $content; Data = $data }
}
function Wait-Until([scriptblock]$Predicate, [string]$Description, [int]$Seconds = 20) {
    $until = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        Check-Time
        if (& $Predicate) { return }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $until)
    throw "Timed out: $Description"
}
function Start-Controller {
    $commands.Add('dotnet src/Relay.Controller/bin/Debug/net11.0/Relay.Controller.dll [environment: isolated synthetic configuration]')
    $owned = Start-Owned $controllerDll @() $true
    Wait-Until {
        Assert-Demo (-not $owned.Process.HasExited) 'controller remains alive'
        try { (Request GET /ready).Data.status -eq 'ready' } catch { $false }
    } 'controller readiness'
    return $owned
}
function Start-Worker([string]$Id, [string]$Behavior) {
    $commands.Add("dotnet src/Relay.Worker/bin/Debug/net11.0/Relay.Worker.dll $baseUrl $Id $Behavior 7")
    return Start-Owned $workerDll @($baseUrl, $Id, $Behavior, '7')
}
function Submit([string]$Id, [int]$Priority = 0) {
    $manifest = @{
        taskId = $Id; title = "Synthetic $Id"; baseCommit = ('a' * 40); workspaceId = 'synthetic'
        writePaths = @('src/**'); requiredCapabilities = @('mock'); dependsOn = @()
        priority = $Priority; maxAttempts = 3; deadline = [DateTime]::UtcNow.AddMinutes(5).ToString('yyyy-MM-ddTHH:mm:ssZ')
    }
    $null = Request POST /tasks $operatorBearer $manifest "submit-$Id" 201
}
function Inspect([string]$Id) { return (Request GET "/tasks/$Id" $operatorBearer).Data }
function Register-One {
    $registration = (Request POST /workers/register 'synthetic-enrollment-mock-one' @{ capabilities = @('mock'); role = 'mock'; runtime = 'deterministic-mock-v1' }).Data
    $secrets.Add($registration.token)
    return $registration.token
}
function Control([string]$Id, [string]$Action) {
    return (Request POST "/workers/$Id/control" $operatorBearer @{ action = $Action }).Data
}

try {
    Assert-Demo ((Test-Path $controllerDll) -and (Test-Path $workerDll)) 'build Debug binaries before running'
    # Refuse to interact with a controller belonging to another run or user.
    $probe = [Net.Sockets.TcpClient]::new()
    try {
        $connection = $probe.ConnectAsync('127.0.0.1', 5080)
        $occupied = $connection.Wait(500) -and $probe.Connected
    } catch { $occupied = $false } finally { $probe.Dispose() }
    Assert-Demo (-not $occupied) 'loopback port 5080 is free'
    $commands.Add('dotnet src/Relay.Controller/bin/Debug/net11.0/Relay.Controller.dll --initialize-db [isolated synthetic configuration]')
    $initialize = Start-Owned $controllerDll @('--initialize-db') $true
    Assert-Demo ($initialize.Process.WaitForExit(10000)) 'database initialization bounded'
    Assert-Demo ($initialize.Process.ExitCode -eq 0) 'fresh database initialized'
    $controller = Start-Controller
    $null = Request GET /snapshot '' $null '' 401
    $null = Request GET /events '' $null '' 401
    $null = Request GET /events/export '' $null '' 401
    $initial = (Request GET /snapshot $operatorBearer).Data
    Assert-Demo ($initial.lastSequence -eq 0) 'authenticated empty snapshot'
    Record 'Authenticated smoke: readiness, snapshot, and anonymous read rejection.'

    Submit 'loss' 10
    $one = Start-Worker mock-one Stall
    Wait-Until { (Inspect loss).state -eq 'leased' } 'first worker lease'
    $old = (Inspect loss).attempts[0]
    Submit 'parallel'
    $two = Start-Worker mock-two Success
    Wait-Until { @((Inspect parallel).attempts).Count -eq 1 } 'second worker lease'
    $parallel = (Inspect parallel).attempts[0]
    Assert-Demo ($old.workerId -eq 'mock-one' -and $parallel.workerId -eq 'mock-two') 'independent worker identities'
    Assert-Demo ($old.leaseId -ne $parallel.leaseId) 'distinct leases'
    Record 'Two real worker processes acquired distinct tasks and leases with independent identities.'
    Wait-Until {
        Assert-Demo (-not $one.Process.HasExited) 'renewing worker remains alive before kill'
        $attempt = (Inspect loss).attempts[0]
        $attempt.state -eq 'leased' -and [DateTimeOffset]$attempt.expiresAt -gt [DateTimeOffset]$old.expiresAt
    } 'loss lease expiry extension before kill' 5
    $renewed = (Inspect loss).attempts[0]
    Assert-Demo ($renewed.leaseId -eq $old.leaseId) 'same loss lease renewed before kill'
    Record 'Observed loss lease expiry extension from a renewing Stall worker before the kill.'
    $killRequestedAt = [DateTimeOffset]::UtcNow
    Stop-Owned $one
    # A removed kill must fail here, before Stall can reach its own task timeout.
    Assert-Demo ($one.Process.HasExited) 'loss worker exited because of the kill'
    $processExitedAt = [DateTimeOffset]::UtcNow
    $lastLive = (Inspect loss).attempts[0]
    Assert-Demo ($lastLive.state -eq 'leased' -and [DateTimeOffset]$lastLive.expiresAt -gt $processExitedAt) 'killed worker still owned a live renewed lease'
    Record 'Killed renewing mock-one while it owned the live loss lease; mock-two remains running.'
    $expiryBoundSeconds = [int]$configuration.Relay__LeaseTtlSeconds + 3
    Wait-Until { (Inspect loss).attempts[0].state -eq 'expired' } 'killed owner lease expiry within TTL plus sweep allowance' $expiryBoundSeconds
    $expiryObservedAt = [DateTimeOffset]::UtcNow
    Assert-Demo (($expiryObservedAt - $processExitedAt).TotalSeconds -le $expiryBoundSeconds) 'expiry observed within TTL plus sweep allowance after process exit'
    Wait-Until { (Inspect loss).state -eq 'completed' -and (Inspect parallel).state -eq 'completed' } 'expiry and recovery' 20
    $recovered = Inspect loss
    Assert-Demo ($recovered.attempts.Count -eq 2) 'exactly two recovery attempts'
    Assert-Demo ($recovered.attempts[0].state -eq 'expired' -and $recovered.attempts[1].workerId -eq 'mock-two') 'replacement ownership'
    Assert-Demo ($recovered.attempts[1].fencingToken -gt $old.fencingToken) 'monotonic replacement fence'
    # finishedAt records the sweep that observed expiry, so it falls at or after the last renewed expiry.
    $sweptAt = [DateTimeOffset]$recovered.attempts[0].finishedAt
    $lastExpiry = [DateTimeOffset]$lastLive.expiresAt
    Assert-Demo ($sweptAt -ge $lastExpiry -and ($sweptAt - $lastExpiry).TotalSeconds -le 3) 'killed lease expired at its last renewed expiry within the sweep allowance'
    $processLoss = [ordered]@{
        taskId = 'loss'; workerId = 'mock-one'; leaseId = $old.leaseId; attemptId = $old.attemptId
        initialExpiresAt = ([DateTimeOffset]$old.expiresAt).ToString('O')
        renewedExpiresAt = ([DateTimeOffset]$renewed.expiresAt).ToString('O')
        finalExpiresAt = ([DateTimeOffset]$lastLive.expiresAt).ToString('O')
        killRequestedAt = $killRequestedAt.ToString('O'); processExitedAt = $processExitedAt.ToString('O')
        expiryObservedAt = $expiryObservedAt.ToString('O'); sweepAllowanceSeconds = 3
    }
    Record 'Lease expired and was reassigned with a higher fence; surviving worker completed both tasks.'
    $null = Control mock-two pause
    Stop-Owned $two
    # Freeze background writes before exact watermark/idempotency assertions.
    $token = Register-One
    $result = @{
        fencingToken = $old.fencingToken; baseCommit = ('a' * 40); headCommit = ('a' * 40)
        outcome = 'succeeded'; summary = 'Synthetic demonstration result'
        verification = @(@{ command = 'synthetic demonstration'; status = 'PASS' })
    }
    $rejected = Request POST "/leases/$($old.leaseId)/complete" $token $result 'late-result' 409
    Assert-Demo ($rejected.Data.code -eq 'stale-attempt') 'retired fence rejected'
    Record 'Late result replayed by the harness with the retired fence rejected as stale-attempt after reassignment.'

    Submit 'protocol'
    $lease = (Request POST /workers/mock-one/leases/acquire $token).Data
    $result.fencingToken = $lease.fencingToken
    $result.baseCommit = 'b' * 40
    $rejected = Request POST "/leases/$($lease.leaseId)/complete" $token $result 'stale-base' 409
    Assert-Demo ($rejected.Data.code -eq 'stale-base') 'wrong pinned base rejected'
    $result.baseCommit = 'a' * 40
    $accepted = Request POST "/leases/$($lease.leaseId)/complete" $token $result 'complete-protocol'
    $beforeRetry = (Request GET /snapshot $operatorBearer).Data.lastSequence
    $replayed = Request POST "/leases/$($lease.leaseId)/complete" $token $result 'complete-protocol'
    Assert-Demo ($accepted.Content -ceq $replayed.Content) 'byte-identical idempotent completion'
    Assert-Demo ((Request GET /snapshot $operatorBearer).Data.lastSequence -eq $beforeRetry) 'retry appends no event'
    $conflict = $result.Clone(); $conflict.summary = 'Different synthetic result'
    $rejected = Request POST "/leases/$($lease.leaseId)/complete" $token $conflict 'complete-protocol' 409
    Assert-Demo ($rejected.Data.code -eq 'idempotency-conflict') 'conflicting replay rejected'
    Record 'Stale base rejected; valid completion replayed byte-for-byte without new events; conflicting key rejected.'

    Submit 'usage-exhaustion'
    $one = Start-Worker mock-one Exhaustion
    Wait-Until { (Inspect usage-exhaustion).state -eq 'failed' } 'mock exhaustion result'
    $exhaustedWorker = @((Request GET /snapshot $operatorBearer).Data.workers | Where-Object workerId -eq 'mock-one')[0]
    Assert-Demo ($exhaustedWorker.state -eq 'exhausted') 'real worker reports exhaustion'
    Submit 'drain-active'
    # Leave eligible work visible to the running exhausted process for two ticks.
    $exhaustionObservedUntil = [DateTimeOffset]::UtcNow.AddSeconds(2)
    do {
        Assert-Demo (-not $one.Process.HasExited) 'exhausted worker remains alive with queued work'
        $queued = Inspect drain-active
        Assert-Demo ($queued.state -eq 'queued' -and $queued.attemptCount -eq 0) 'real exhausted worker leaves eligible work queued'
        Start-Sleep -Milliseconds 200
    } while ([DateTimeOffset]::UtcNow -lt $exhaustionObservedUntil)
    Stop-Owned $one
    $token = Register-One
    $null = Request POST /workers/mock-one/leases/acquire $token $null '' 204
    Assert-Demo ((Inspect drain-active).state -eq 'queued' -and (Inspect drain-active).attemptCount -eq 0) 'exhausted identity receives 204 with eligible work queued'
    Record 'Real Exhaustion worker left eligible work queued; harness acquisition as that exhausted identity returned 204.'
    $null = Request POST /workers/mock-one/heartbeat $token @{ exhausted = $false }

    # Drain an active lease, prove renewal and completion, and block a queued task.
    $drainLease = (Request POST /workers/mock-one/leases/acquire $token).Data
    Assert-Demo ($drainLease.task.taskId -eq 'drain-active') 'clearing real worker exhaustion permits the same queued task'
    Assert-Demo ((Control mock-one drain).state -eq 'draining') 'drain takes effect'
    $beat = (Request POST /workers/mock-one/heartbeat $token @{ activeLease = @{ leaseId = $drainLease.leaseId; fencingToken = $drainLease.fencingToken } }).Data
    Assert-Demo ($null -ne $beat.renewal) 'drain permits renewal'
    $drainResult = $result.Clone(); $drainResult.fencingToken = $drainLease.fencingToken
    $null = Request POST "/leases/$($drainLease.leaseId)/complete" $token $drainResult 'complete-drain'
    Submit 'after-restart'
    $null = Request POST /workers/mock-one/leases/acquire $token $null '' 204
    Record 'Drain preserved active renewal and completion while blocking acquisition of queued work.'
    $null = Request POST /workers/mock-one/heartbeat $token @{ exhausted = $true }
    Assert-Demo ((Control mock-one resume).state -eq 'exhausted') 'resume retains reported exhaustion'
    $null = Request POST /workers/mock-one/leases/acquire $token $null '' 204
    Record 'Exhaustion retained across resume and blocked acquisition of an eligible queued task.'

    Stop-Owned $two
    $beforeRestart = (Request GET /snapshot $operatorBearer).Data
    Stop-Owned $controller
    $controller = Start-Controller
    $afterRestart = (Request GET /snapshot $operatorBearer).Data
    Assert-Demo ($beforeRestart.streamId -eq $afterRestart.streamId -and $beforeRestart.lastSequence -eq $afterRestart.lastSequence) 'restart preserves journal watermark'
    Assert-Demo ((Inspect loss).state -eq 'completed') 'restart preserves completed tasks'
    $replayed = Request POST "/leases/$($lease.leaseId)/complete" $token $result 'complete-protocol'
    Assert-Demo ($accepted.Content -ceq $replayed.Content) 'durable idempotency after restart'
    $null = Request POST /workers/mock-one/heartbeat $token @{ exhausted = $false }
    $one = Start-Worker mock-one Success
    Wait-Until { (Inspect after-restart).state -eq 'completed' } 'restarted worker completion'
    Stop-Owned $one
    Record 'Restarted controller retained stream, tasks, and idempotency; restarted worker completed queued work.'

    $export = (Request GET /events/export $operatorBearer).Content
    $lines = @($export -split "`n" | Where-Object { $_.Trim() })
    Assert-Demo ($lines.Count -gt 0 -and $export.EndsWith("`n")) 'nonempty newline-terminated JSONL'
    $events = @($lines | ForEach-Object { ConvertFrom-Json -InputObject $_ })
    $eventIds = [Collections.Generic.HashSet[string]]::new()
    for ($i = 0; $i -lt $events.Count; $i++) {
        $event = $events[$i]
        Assert-Demo ($event.sequence -eq ($i + 1) -and $event.streamId -eq $initial.streamId -and $event.schemaVersion -eq 1) 'contiguous single-stream v0.1 export'
        Assert-Demo ($eventIds.Add($event.eventId)) 'unique event identity'
    }
    foreach ($type in @('TaskAssigned', 'TaskLeaseExpired', 'TaskRequeued', 'TaskCompleted', 'ResultRejected', 'ControlIssued', 'WorkerStateChanged')) {
        Assert-Demo ($type -in $events.eventType) "export contains $type"
    }
    $snapshot = (Request GET /snapshot $operatorBearer).Data
    Assert-Demo ($snapshot.lastSequence -eq $events[-1].sequence) 'export matches final snapshot watermark'
    Record 'Export is contiguous, ordered, single-stream v0.1 JSONL with all failure and recovery beats.'
    $provenance = [ordered]@{
        assignment = 'REL-009'; sourceCommit = $source; sourceWorktreeDirty = $dirty
        scriptSha256 = (Get-FileHash $PSCommandPath -Algorithm SHA256).Hash.ToLowerInvariant()
        recordedAt = [DateTime]::UtcNow.ToString('O'); elapsedSeconds = [math]::Round($watch.Elapsed.TotalSeconds, 2)
        synthetic = $true; streamId = $initial.streamId; eventCount = $events.Count
        processLoss = $processLoss
        eventsSha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($export))).ToLowerInvariant()
        commands = @($commands); configuration = @{ leaseTtlSeconds = 6; tokenTtlSeconds = 600; workerIds = @('mock-one', 'mock-two') }
    }
    $provenanceText = ConvertTo-Json -InputObject $provenance -Depth 10
    $transcript = "# REL-009 synthetic process demonstration`n`nSource: $source (worktree dirty: $dirty).`n`n" + ($beats -join "`n") + "`n`nOnly assertion summaries are recorded. Child output and authenticated HTTP bodies are never copied.`n"
    foreach ($secret in $secrets) {
        Assert-Demo (-not ($export.Contains($secret) -or $transcript.Contains($secret) -or $provenanceText.Contains($secret))) 'recordings exclude known credentials'
    }
    Assert-Demo (($export + $transcript + $provenanceText) -notmatch 'relay-worker-[0-9a-f]{64}') 'recordings exclude all issued worker bearer shapes'
    Assert-Demo ($export -notmatch '(?i)"(?:token|bootstrapBearer|authorization|tokenHash)"\s*:') 'export excludes credential properties'
    $recordings = Join-Path $PSScriptRoot 'recordings'
    $null = New-Item -ItemType Directory -Path $recordings -Force
    # Publish only after every assertion passes. A failed run leaves previous recordings intact.
    [IO.File]::WriteAllText((Join-Path $recordings 'events.jsonl'), $export, [Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText((Join-Path $recordings 'transcript.md'), $transcript, [Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText((Join-Path $recordings 'provenance.json'), $provenanceText + "`n", [Text.UTF8Encoding]::new($false))
    Write-Host 'PASS Credential scan; recordings saved under demo/recordings.'
} catch {
    # Exception messages from HTTP and child processes may contain input: expose only our assertions.
    $message = $_.Exception.Message
    if ($message -notmatch '^(Demo assertion failed:|Timed out:|Demo exceeded|Transport failure:|Cannot resolve|Cannot inspect)') { $message = 'Demo failed; no new verified recording was produced.' }
    Write-Error $message -ErrorAction Continue
    exit 1
} finally {
    $cleanupFailed = $false
    foreach ($owned in $processes) {
        try { Stop-Owned $owned }
        catch { $cleanupFailed = $true; Write-Warning 'Could not stop an owned demo process; continuing cleanup.' }
        finally {
            try { $owned.Process.Dispose() }
            catch { $cleanupFailed = $true; Write-Warning 'Could not dispose an owned process handle; continuing cleanup.' }
        }
    }
    # All temporary files belong to this run, under the repository's ignored demo directory.
    $resolvedRun = [IO.Path]::GetFullPath($run)
    $allowedRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '.runs')) + [IO.Path]::DirectorySeparatorChar
    try {
        if ($resolvedRun.StartsWith($allowedRoot, [StringComparison]::OrdinalIgnoreCase)) { Remove-Item -LiteralPath $resolvedRun -Recurse -Force }
    } catch { $cleanupFailed = $true; Write-Warning 'Could not remove this demo run directory after process cleanup.' }
    if ($cleanupFailed) { exit 1 }
}
