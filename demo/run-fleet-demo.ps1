#requires -Version 7.0
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$baseUrl = 'http://127.0.0.1:5080'
$source = (& git -C $root rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0) { throw 'Cannot resolve source.' }
$status = @(& git -C $root status --porcelain)
if ($LASTEXITCODE -ne 0 -or $status.Count) { throw 'Fleet recording requires a clean worktree.' }
$watch = [Diagnostics.Stopwatch]::StartNew()
$run = Join-Path $PSScriptRoot ('.runs/fleet-' + [guid]::NewGuid().ToString('N'))
$processes = [Collections.Generic.List[object]]::new()
$beats = [Collections.Generic.List[string]]::new()
$commands = [Collections.Generic.List[string]]::new()
$imports = [Collections.Generic.List[int]]::new()
$operator = 'synthetic-fleet-operator-only'
$readerOperator = 'synthetic-fleet-reader-only'
$secrets = [Collections.Generic.List[string]]::new()
$secrets.Add($operator)
$secrets.Add($readerOperator)
$dllRoot = Join-Path $root 'src'
$relayDll = Join-Path $dllRoot 'Relay.Server/bin/Debug/net11.0/Relay.Server.dll'
$simulatorDll = Join-Path $dllRoot 'Relay.Simulator/bin/Debug/net11.0/Relay.Simulator.dll'
$boardDll = Join-Path $dllRoot 'Relay.Board/bin/Debug/net11.0/Relay.Board.dll'
$board = Join-Path $run 'board'
$receipt = Join-Path $run 'commander.json'
$config = @{
    ConnectionStrings__Relay = "Data Source=$(Join-Path $run 'relay.db')"
    Relay__Operators__fleet__Bearer = $operator
    Relay__Operators__fleetReader__Bearer = $readerOperator
    Relay__Workspaces__synthetic__WriteRoots__0 = 'src'
    Relay__LeaseTtlSeconds = '12'; Relay__WorkerOfflineAfterSeconds = '30'
    Relay__WorkerTokenTtlSeconds = '600'
    Logging__LogLevel__Default = 'None'; Logging__LogLevel__Microsoft = 'None'
}
foreach ($id in @('den-tower', 'shelf-mini')) {
    $prefix = "Relay__WorkerEnrollments__${id}__"
    $config[$prefix + 'BootstrapBearer'] = "synthetic-enrollment-$id"
    $config[$prefix + 'MachineId'] = $id
    $config[$prefix + 'AgentId'] = (@{ 'den-tower' = 'den-controller'; 'shelf-mini' = 'shelf-controller' })[$id]
    $config[$prefix + 'Capabilities__0'] = 'mock'
    $config[$prefix + 'LeaseCapacity'] = '3'
    $secrets.Add("synthetic-enrollment-$id")
}
function Assert-Fleet([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "Fleet assertion failed: $Message" }
}
function Record([string]$Message) { $beats.Add("- PASS $Message"); Write-Host "PASS $Message" }
function Request([string]$Method, [string]$Route, [string]$Bearer = $operator, $Body = $null, [string]$Key = '', [int]$Expected = 200) {
    Assert-Fleet ($watch.Elapsed.TotalSeconds -lt 150) '150 second run budget'
    $headers = @{ Authorization = "Bearer $Bearer" }
    if ($Key) { $headers['Idempotency-Key'] = $Key }
    $parameters = @{ Method = $Method; Uri = $baseUrl + $Route; Headers = $headers; SkipHttpErrorCheck = $true; TimeoutSec = 3 }
    if ($null -ne $Body) { $parameters.Body = ConvertTo-Json $Body -Depth 20 -Compress; $parameters.ContentType = 'application/json' }
    $response = Invoke-WebRequest @parameters
    Assert-Fleet ([int]$response.StatusCode -eq $Expected) "$Method $Route status $Expected"
    $content = $response.Content
    if ($content -is [byte[]]) { $content = [Text.Encoding]::UTF8.GetString($content) }
    if ($Route -eq '/events/export') { return [string]$content }
    if ($content) { return ConvertFrom-Json $content }
}
function Wait-Until([scriptblock]$Predicate, [string]$Description, [int]$Seconds = 25) {
    $until = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        Assert-Fleet ($watch.Elapsed.TotalSeconds -lt 150) '150 second run budget'
        if (& $Predicate) { return }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $until)
    throw "Fleet assertion failed: timeout $Description"
}
function Start-Owned([string]$Exe, [string[]]$Arguments, [hashtable]$Environment = @{}) {
    $info = [Diagnostics.ProcessStartInfo]::new($Exe)
    $info.UseShellExecute = $false; $info.CreateNoWindow = $true; $info.WorkingDirectory = $root
    $info.RedirectStandardOutput = $true; $info.RedirectStandardError = $true
    foreach ($argument in $Arguments) { $info.ArgumentList.Add($argument) }
    foreach ($entry in $Environment.GetEnumerator()) { $info.Environment[$entry.Key] = $entry.Value }
    $process = [Diagnostics.Process]::Start($info)
    $owned = [pscustomobject]@{ Process = $process; Out = $process.StandardOutput.ReadToEndAsync(); Err = $process.StandardError.ReadToEndAsync() }
    $processes.Add($owned)
    return $owned
}
function Stop-Owned($Owned) {
    if (-not $Owned.Process.HasExited) { $Owned.Process.Kill($true) }
    Assert-Fleet ($Owned.Process.WaitForExit(5000)) 'owned process exited'
}
function Start-Relay {
    $commands.Add('dotnet Relay.Server.dll [isolated synthetic environment]')
    $owned = Start-Owned dotnet @($relayDll) $config
    Wait-Until {
        Assert-Fleet (-not $owned.Process.HasExited) 'relay alive'
        try { (Request GET /ready).status -eq 'ready' } catch { $false }
    } 'relay ready' 10
    return $owned
}
function Start-Machine([string]$Id, [string]$Behavior, [int]$TickMs = 1000) {
    $arguments = @($simulatorDll, $baseUrl, $Id, $Behavior, '7', '--controller', '--capacity', '3', '--budget', '100000',
        '--task-timeout-seconds', '100', '--run-timeout-seconds', '140', '--tick-ms', "$TickMs")
    $commands.Add("dotnet Relay.Simulator.dll $Id $Behavior --controller --capacity 3 --tick-ms $TickMs [bounded synthetic execution]")
    return Start-Owned dotnet $arguments
}
function Sync-Board([int]$Expected) {
    $commands.Add('dotnet Relay.Board.dll [isolated synthetic board]')
    $owned = Start-Owned dotnet @($boardDll, $baseUrl, $board) @{ RELAY_BOARD_OPERATOR_BEARER = $operator }
    Assert-Fleet ($owned.Process.WaitForExit(10000)) 'board adapter bounded'
    Assert-Fleet ($owned.Process.ExitCode -eq 0) 'board adapter exit'
    Assert-Fleet ($owned.Out.GetAwaiter().GetResult().Trim() -eq "Imported $Expected item(s).") 'board import count'
    $imports.Add($Expected) # Actual stdout was checked above; preserve the observed count.
}
$titles = @(
    'Add CSV export to the shopping list', 'Fix rounding when converting grams to cups',
    'Paginate the recipe list', 'Add a print layout for recipes', 'Debounce ingredient search',
    'Upgrade the date library', 'Migrate meal-plan charts to the new chart component',
    'Write integration tests for recipe sync', 'Refactor the recipe import pipeline',
    'Refresh README screenshots', 'Localise ingredient quantity formatting', 'Fix lint warnings in the API client'
)
function Add-Items([int]$Start, [int]$Count) {
    foreach ($n in 1..$Count) {
        $number = $Start + $n - 1
        $id = "PAN-$number"
        $item = @{ id = $id; state = 'Ready'; manifest = @{
            taskId = $id.ToLowerInvariant(); title = $titles[$number - 101]; baseCommit = ('a' * 40); workspaceId = 'synthetic'
            writePaths = @("src/$id/**"); requiredCapabilities = @('mock'); dependsOn = @(); priority = 0; maxAttempts = 3
            deadline = [DateTime]::UtcNow.AddMinutes(5).ToString('yyyy-MM-ddTHH:mm:ssZ')
        } }
        ConvertTo-Json $item -Depth 10 | Set-Content (Join-Path $board "items/$id.json") -Encoding utf8NoBOM
    }
}
function Inspect([string]$Id) { return Request GET "/tasks/$Id" }
function Worker([string]$Id) {
    $found = @((Request GET /snapshot).workers | Where-Object workerId -eq $Id)
    if ($found.Count) {
        # Optional snapshot fields are omitted until reported; normalize them so strict-mode checks can poll.
        $w = $found[0]
        foreach ($name in 'load', 'idleWithWork', 'leaseCapacity', 'active') {
            if (-not $w.PSObject.Properties[$name]) { $w | Add-Member -NotePropertyName $name -NotePropertyValue $null }
        }
        return $w
    }
    return [pscustomobject]@{ state = 'unregistered'; idleWithWork = $false; load = @{ activeSubagents = 0; assignedTasks = 0 } }
}
function Register([string]$Id) {
    $registration = Request POST /workers/register "synthetic-enrollment-$Id" @{ capabilities = @('mock'); role = 'controller'; runtime = 'opus-5.5 medium (simulated)'; leaseCapacity = 3 }
    $secrets.Add($registration.token)
    return $registration.token
}
try {
    foreach ($dll in @($relayDll, $simulatorDll, $boardDll)) { Assert-Fleet (Test-Path $dll) 'build Debug binaries first' }
    $probe = [Net.Sockets.TcpClient]::new()
    try { $occupied = $probe.ConnectAsync('127.0.0.1', 5080).Wait(300) -and $probe.Connected }
    catch { $occupied = $false } finally { $probe.Dispose() }
    Assert-Fleet (-not $occupied) 'port 5080 free'
    $null = New-Item -ItemType Directory -Path (Join-Path $board 'items') -Force
    $initialize = Start-Owned dotnet @($relayDll, '--initialize-db') $config
    Assert-Fleet ($initialize.Process.WaitForExit(10000) -and $initialize.Process.ExitCode -eq 0) 'database initialized'
    $relay = Start-Relay
    $commander = Start-Owned pwsh @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'fleet-commander.ps1'), '-BaseUrl', $baseUrl, '-Receipt', $receipt) @{ RELAY_FLEET_OPERATOR = $readerOperator }
    $commands.Add('pwsh demo/fleet-commander.ps1 [operator inbox reader, synthetic environment]')
    Record 'simulated machines on one host: relay, board adapter, commander reader and two capacity-3 controllers.'
    Add-Items 101 6
    Sync-Board 6
    Sync-Board 0
    Assert-Fleet (@((Request GET /snapshot).tasks).Count -eq 6) 'six tasks imported exactly once'
    Record 'Board imported PAN-101 to PAN-106 once; immediate re-run imported zero.'
    $one = Start-Machine den-tower Stall
    Wait-Until { $w = Worker den-tower; $null -ne $w.load -and $w.load.activeSubagents -eq 3 } 'first full slate'
    $lost = @(1..3 | ForEach-Object { Inspect "pan-$(100 + $_)" })
    Assert-Fleet (@($lost | Where-Object { $_.attempts[0].workerId -eq 'den-tower' }).Count -eq 3) 'lost slate has three leases'
    $two = Start-Machine shelf-mini Success 3000
    Wait-Until { $w = Worker shelf-mini; $null -ne $w.load -and $w.load.activeSubagents -eq 3 } 'second full slate'
    $loads = @((Worker den-tower), (Worker shelf-mini))
    foreach ($worker in $loads) {
        Assert-Fleet ($worker.leaseCapacity -eq 3 -and $worker.load.assignedTasks -eq 3 -and $worker.load.subagents.Count -eq 3) 'visible full slate and sub-agents'
    }
    Record 'den-tower and shelf-mini slates filled: three assigned tasks and three visible sub-agents per controller.'
    $renewed = @(1..3 | ForEach-Object { (Inspect "pan-$(100 + $_)").attempts[0] })
    foreach ($n in 0..2) { Assert-Fleet ([DateTimeOffset]$renewed[$n].expiresAt -gt [DateTimeOffset]$lost[$n].attempts[0].expiresAt) 'lost slate renewed before kill' }
    Stop-Owned $one
    $exitedAt = [DateTimeOffset]::UtcNow
    foreach ($attempt in $renewed) { Assert-Fleet ([DateTimeOffset]$attempt.expiresAt -gt $exitedAt) 'lost machine held live leases at exit' }
    $token = Register den-tower
    Wait-Until { $t = Inspect pan-101; $t.attempts.Count -eq 2 -and $t.attempts[1].state -eq 'leased' } 'live replacement'
    $old = $lost[0].attempts[0]
    $result = @{ fencingToken = $old.fencingToken; baseCommit = ('a' * 40); headCommit = ('a' * 40); outcome = 'succeeded'
        summary = "Late result from den-tower's lost sub-agent"; verification = @(@{ command = 'test suite (simulated)'; status = 'PASS' }) }
    $rejected = Request POST "/leases/$($old.leaseId)/complete" $token $result 'fleet-late-result' 409
    Assert-Fleet ($rejected.code -eq 'stale-attempt' -and (Inspect pan-101).attempts[1].state -eq 'leased') 'late result fenced while replacement live'
    Wait-Until { @((Request GET /snapshot).tasks | Where-Object state -ne 'completed').Count -eq 0 } 'whole slate recovery'
    $recoveries = @()
    foreach ($task in $lost) {
        $current = Inspect $task.taskId
        Assert-Fleet ($current.attempts.Count -eq 2 -and $current.attempts[0].state -eq 'expired' -and $current.attempts[1].workerId -eq 'shelf-mini') 'whole slate moved to survivor'
        Assert-Fleet ($current.attempts[1].fencingToken -gt $task.attempts[0].fencingToken) 'higher recovery fence'
        $recoveries += $current.attempts[1]
    }
    Stop-Owned $two
    Record 'Killed den-tower with three live leases; PAN-101 to PAN-103 requeued to shelf-mini with higher fences; harness late result rejected.'
    Sync-Board 0
    foreach ($n in 1..6) {
        $item = Get-Content (Join-Path $board "items/PAN-$(100 + $n).json") -Raw | ConvertFrom-Json
        Assert-Fleet ($item.state -eq 'Done' -and $item.headCommit -eq ('a' * 40) -and $item.verification[0].status -eq 'PASS') 'board outcome includes head and verification'
    }
    Record 'All six successful outcomes written back to board with head commit and PASS verification.'
    Wait-Until {
        if (-not (Test-Path $receipt)) { return $false }
        $acks = (Get-Content $receipt -Raw | ConvertFrom-Json).acknowledgements
        @($acks | Where-Object type -eq 'STATUS').Count -gt 0 -and @($acks | Where-Object type -eq 'QUESTION').Count -gt 0
    } 'commander STATUS and QUESTION acknowledgements'
    Record 'STATUS and QUESTION reached the separate commander reader and were acknowledged.'
    Add-Items 107 3
    Sync-Board 3
    $one = Start-Machine den-tower Exhaustion
    Wait-Until { (Worker den-tower).state -eq 'exhausted' -and @((Request GET /snapshot).tasks | Where-Object state -eq 'failed').Count -eq 3 } 'exhausted controller drains slate'
    Add-Items 110 3
    Sync-Board 3
    $observeUntil = [DateTime]::UtcNow.AddSeconds(2)
    do {
        Assert-Fleet (-not $one.Process.HasExited) 'exhausted controller still running'
        foreach ($n in 1..3) { Assert-Fleet ((Inspect "pan-$(109 + $n)").attemptCount -eq 0) 'exhausted controller leaves eligible work queued' }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $observeUntil)
    Stop-Owned $one
    Record 'den-tower exhausted its usage window on PAN-107 to PAN-109 and drained its three outcomes and left eligible board work unclaimed while alive.'
    $two = Start-Machine shelf-mini IdleWithWork
    Wait-Until { (Worker shelf-mini).idleWithWork -and (Worker shelf-mini).load.assignedTasks -eq 3 } 'idle-with-work heuristic'
    $idle = Worker shelf-mini
    Assert-Fleet ($idle.load.activeSubagents -eq 0 -and $idle.load.subagents.Count -eq 0) 'idle load is explicitly empty'
    Record 'shelf-mini idle-with-work flagged for PAN-110 to PAN-112 in a live three-lease slate reporting zero active sub-agents.'
    Stop-Owned $two
    Sync-Board 0
    Stop-Owned $commander
    $readerReceipt = Get-Content $receipt -Raw | ConvertFrom-Json
    $pending = Request POST /messages $operator @{ type = 'QUESTION'; recipientType = 'commander'; recipientId = 'commander'; summary = 'Relay restart check: this question should still be here after the restart' } 'restart-message' 201
    $before = Request GET /snapshot
    $leasesBefore = @(1..3 | ForEach-Object { (Inspect "pan-$(109 + $_)").attempts[0] })
    Stop-Owned $relay
    $relay = Start-Relay
    $after = Request GET /snapshot
    Assert-Fleet ($after.streamId -eq $before.streamId -and $after.lastSequence -eq $before.lastSequence) 'restart stream and watermark'
    Assert-Fleet ((ConvertTo-Json $after.tasks -Depth 15 -Compress) -ceq (ConvertTo-Json $before.tasks -Depth 15 -Compress)) 'restart tasks unchanged'
    $leasesAfter = @()
    foreach ($n in 1..3) {
        $attempt = (Inspect "pan-$(109 + $n)").attempts[0]
        $leasesAfter += $attempt
        Assert-Fleet ($attempt.leaseId -eq $leasesBefore[$n - 1].leaseId -and $attempt.state -eq 'leased' -and [DateTimeOffset]$attempt.expiresAt -gt [DateTimeOffset]::UtcNow) 'restart retains live lease'
    }
    $inbox = Request GET /messages/inbox
    Assert-Fleet ($pending.messageId -in $inbox.messages.messageId) 'restart pending message persisted'
    $ack = Request POST "/messages/$($pending.messageId)/ack"
    Assert-Fleet ($ack.recipientId -eq 'commander') 'persisted message ack'
    Record 'Relay restart restored tasks, three identical live leases and a pending message, acknowledged after restart.'
    $export = Request GET /events/export
    $events = @($export.TrimEnd("`n") -split "`n" | ForEach-Object { ConvertFrom-Json $_ })
    foreach ($n in 0..($events.Count - 1)) { Assert-Fleet ($events[$n].sequence -eq $n + 1 -and $events[$n].streamId -eq $before.streamId) 'contiguous single stream export' }
    $provenance = @{
        assignment = 'REL-018'; label = 'simulated machines on one host'; synthetic = $true
        sourceCommit = $source; sourceWorktreeDirty = $false; recordedAt = [DateTime]::UtcNow.ToString('O')
        elapsedSeconds = [math]::Round($watch.Elapsed.TotalSeconds, 2); streamId = $before.streamId; eventCount = $events.Count
        scriptSha256 = (Get-FileHash $PSCommandPath -Algorithm SHA256).Hash.ToLowerInvariant()
        commanderSha256 = (Get-FileHash (Join-Path $PSScriptRoot 'fleet-commander.ps1') -Algorithm SHA256).Hash.ToLowerInvariant()
        eventsSha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($export))).ToLowerInvariant()
        commands = @($commands); fullLoads = $loads; idleLoad = $idle; lostAttempts = $renewed; recoveredAttempts = $recoveries; processExitedAt = $exitedAt.ToString('O')
        importCounts = @($imports); boardItems = @(Get-ChildItem (Join-Path $board 'items/*.json') | ForEach-Object { Get-Content $_.FullName -Raw | ConvertFrom-Json })
        reader = $readerReceipt; readerProcessId = $commander.Process.Id
        restart = @{ before = $before; after = $after; leases = $leasesBefore; leasesAfter = $leasesAfter; pendingMessageId = $pending.messageId }
    }
    $metadata = ConvertTo-Json $provenance -Depth 25
    $transcript = "# Pantry fleet demonstration (simulated)`n`nSimulated machines on one host. Source: $source; clean worktree.`n`n" + ($beats -join "`n") + "`n"
    $combined = $export + $metadata + $transcript
    foreach ($secret in $secrets) { Assert-Fleet (-not $combined.Contains($secret)) 'recordings exclude known credentials' }
    Assert-Fleet ($combined -notmatch 'relay-worker-[0-9a-f]{64}|(?i)"(?:token|bootstrapBearer|authorization|tokenHash)"\s*:') 'credential shapes absent'
    $destination = Join-Path $PSScriptRoot 'recordings/fleet'
    $null = New-Item -ItemType Directory -Path $destination -Force
    foreach ($file in @{ 'events.jsonl' = $export; 'provenance.json' = $metadata + "`n"; 'transcript.md' = $transcript }.GetEnumerator()) {
        [IO.File]::WriteAllText((Join-Path $destination $file.Key), $file.Value, [Text.UTF8Encoding]::new($false))
    }
    Write-Host 'PASS Fleet recordings saved; run gitleaks on demo/recordings/fleet.'
} catch {
    # Never expose raw child output, request bodies or authenticated error details.
    $message = $_.Exception.Message
    if (-not $message.StartsWith('Fleet assertion failed:')) { $message = 'Fleet demo failed; no verified recording produced.' }
    Write-Error $message -ErrorAction Continue
    exit 1
} finally {
    $cleanupFailed = $false
    foreach ($owned in $processes) {
        try { Stop-Owned $owned }
        catch { $cleanupFailed = $true; Write-Warning 'Owned process cleanup failed; continuing cleanup.' }
        finally { $owned.Process.Dispose() }
    }
    $resolved = [IO.Path]::GetFullPath($run)
    $allowed = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '.runs')) + [IO.Path]::DirectorySeparatorChar
    if ($resolved.StartsWith($allowed, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path $resolved)) { Remove-Item -LiteralPath $resolved -Recurse -Force }
    if ($cleanupFailed) { exit 1 }
}
