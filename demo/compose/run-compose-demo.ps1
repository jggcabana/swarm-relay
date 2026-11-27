#requires -Version 7.0
# REL-011 Compose simulation tier: the same Debug relay server and simulator binaries run
# in containers on a private network. Demonstrates a genuine network partition (Docker
# network disconnect) and a zombie worker frozen by the cgroup freezer (docker pause),
# both fenced by the relay server. Synthetic configuration only.
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$project = 'relay-compose-demo'
$port = 5181
$baseUrl = "http://127.0.0.1:$port"
$operatorBearer = 'synthetic-compose-operator-only'
$network = "${project}_fleet"
$watch = [Diagnostics.Stopwatch]::StartNew()
$beats = [Collections.Generic.List[string]]::new()
$commands = [Collections.Generic.List[string]]::new()
$secrets = [Collections.Generic.List[string]]@($operatorBearer, 'synthetic-enrollment-machine-one', 'synthetic-enrollment-machine-two')
$source = (& git -C $root rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0) { throw 'Cannot resolve source commit.' }
$dirty = @(& git -C $root status --porcelain).Count -gt 0

function Assert-Demo([bool]$Condition, [string]$Message) { if (-not $Condition) { throw "Demo assertion failed: $Message" } }
function Check-Time { if ($watch.Elapsed.TotalSeconds -ge 300) { throw 'Demo exceeded its 300 second work budget.' } }
function Record([string]$Message) {
    $beats.Add("- PASS $([DateTime]::UtcNow.ToString('O')) $Message")
    Write-Host "PASS $Message"
}
function Invoke-Docker([string[]]$Arguments, [switch]$Quiet) {
    Check-Time
    $commands.Add('docker ' + ($Arguments -join ' '))
    $output = & docker @Arguments 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Demo assertion failed: docker $($Arguments[0]) $($Arguments[1]) exited $LASTEXITCODE" }
    if (-not $Quiet) { return $output }
}
function Compose([string[]]$Arguments) { Invoke-Docker (@('compose', '--project-directory', $root, '-p', $project) + $Arguments) -Quiet }
function Container([string]$Service) { "$project-$Service-1" }
function Request([string]$Method, [string]$Route, $Body = $null, [string]$Key = '', [int]$Expected = 200) {
    Check-Time
    $headers = @{ Authorization = "Bearer $operatorBearer" }
    if ($Key) { $headers['Idempotency-Key'] = $Key }
    $parameters = @{ Method = $Method; Uri = $baseUrl + $Route; Headers = $headers; SkipHttpErrorCheck = $true; TimeoutSec = 3 }
    if ($null -ne $Body) { $parameters.Body = ConvertTo-Json $Body -Depth 10 -Compress; $parameters.ContentType = 'application/json' }
    try { $response = Invoke-WebRequest @parameters } catch { throw "Transport failure: $Method $Route" }
    Assert-Demo ([int]$response.StatusCode -eq $Expected) "$Method $Route expected $Expected, received $([int]$response.StatusCode)"
    $content = if ($response.Content -is [byte[]]) { [Text.Encoding]::UTF8.GetString($response.Content) } else { [string]$response.Content }
    return [pscustomobject]@{ Content = $content; Data = $(if ($content -and $Route -ne '/events/export') { ConvertFrom-Json $content }) }
}
function Wait-Until([scriptblock]$Predicate, [string]$Description, [int]$Seconds = 30) {
    $until = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        Check-Time
        try { if (& $Predicate) { return } } catch { if ($_.Exception.Message -like 'Demo assertion failed*') { throw } }
        Start-Sleep -Milliseconds 300
    } while ([DateTime]::UtcNow -lt $until)
    throw "Timed out: $Description"
}
function Submit([string]$Id) {
    $manifest = @{ taskId = $Id; title = "Synthetic $Id"; baseCommit = ('a' * 40); workspaceId = 'synthetic'
        writePaths = @('src/**'); requiredCapabilities = @('mock'); dependsOn = @(); priority = 0; maxAttempts = 3
        deadline = [DateTime]::UtcNow.AddMinutes(10).ToString('yyyy-MM-ddTHH:mm:ssZ') }
    $null = Request POST /tasks $manifest "submit-$Id" 201
}
function Inspect([string]$Id) { (Request GET "/tasks/$Id").Data }
function Attempt($Task, [string]$Worker) { @($Task.attempts | Where-Object workerId -eq $Worker)[-1] }
function Measure-Cgroups([string]$Label) {
    $running = @(Invoke-Docker @('ps', '--filter', "label=com.docker.compose.project=$project", '--format', '{{.Names}}') |
        Where-Object { $_ -in (Container relay), (Container machine-one), (Container machine-two) })
    $rows = Invoke-Docker (@('stats', '--no-stream', '--format', '{{json .}}') + $running)
    return [ordered]@{ label = $Label; at = [DateTime]::UtcNow.ToString('O')
        containers = @($rows | ForEach-Object { $s = ConvertFrom-Json $_
            [ordered]@{ name = $s.Name; cpuPercent = $s.CPUPerc; memoryUsage = $s.MemUsage; memoryPercent = $s.MemPerc; pids = $s.PIDs } }) }
}
# Runs curl inside a machine's own network namespace (its gateway container), so the
# request travels the same private-network path as that machine's simulator.
function Machine-Request([string]$Machine, [string]$Method, [string]$Route, [string]$Bearer, $Body) {
    $json = ConvertTo-Json $Body -Depth 10 -Compress
    $commands.Add("docker exec $(Container "$Machine-gw") curl -X $Method http://127.0.0.1:5080$Route [synthetic bearer, JSON body]")
    $output = & docker exec (Container "$Machine-gw") curl -s -m 5 -X $Method -H "Authorization: Bearer $Bearer" `
        -H 'Content-Type: application/json' -H "Idempotency-Key: late-$([guid]::NewGuid().ToString('N'))" -d $json `
        -w "`n%{http_code}" "http://127.0.0.1:5080$Route" 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Transport failure: machine $Method $Route" }
    $lines = @($output -split "`n")
    return [pscustomobject]@{ Status = [int]$lines[-1]; Body = ($lines[0..($lines.Count - 2)] -join "`n") }
}

$stats = [Collections.Generic.List[object]]::new()
$failed = $false
try {
    $serverDll = Join-Path $root 'src/Relay.Server/bin/Debug/net11.0/Relay.Server.dll'
    $simulatorDll = Join-Path $root 'src/Relay.Simulator/bin/Debug/net11.0/Relay.Simulator.dll'
    Assert-Demo ((Test-Path $serverDll) -and (Test-Path $simulatorDll)) 'build Debug binaries before running (dotnet build)'
    $null = & docker info --format '{{.CgroupVersion}}' 2>&1
    Assert-Demo ($LASTEXITCODE -eq 0) 'Docker engine reachable'
    $cgroupVersion = (& docker info --format '{{.CgroupVersion}}').Trim()
    Compose @('down', '-v', '-t', '1')
    Compose @('up', '-d', '--build', 'relay-gw', 'relay')
    Wait-Until { (Invoke-RestMethod "$baseUrl/ready" -TimeoutSec 2).status -eq 'ready' } 'relay server readiness'
    $anonymous = Invoke-WebRequest "$baseUrl/snapshot" -SkipHttpErrorCheck -TimeoutSec 3
    Assert-Demo ([int]$anonymous.StatusCode -eq 401) 'anonymous snapshot rejected'
    $initial = (Request GET /snapshot).Data
    Assert-Demo ($initial.lastSequence -eq 0) 'fresh relay database'
    $relayNetworks = (Invoke-Docker @('inspect', '--format', '{{json .NetworkSettings.Networks}}', (Container relay-gw))) | ConvertFrom-Json
    Assert-Demo (@($relayNetworks.PSObject.Properties.Name) -contains $network) 'relay gateway on the private fleet network'
    Record "Relay server container ready behind its gateway; operator API on host loopback :$port only; anonymous reads rejected."

    # Partition: machine-one (Stall: holds and renews) leases alone, then loses its network.
    Compose @('up', '-d', 'machine-one-gw', 'machine-one')
    $internal = (Invoke-Docker @('network', 'inspect', '--format', '{{.Internal}}', $network)).Trim()
    Assert-Demo ($internal -eq 'true') 'fleet network is internal (no external route)'
    Submit 'partition'
    Wait-Until { (Inspect partition).state -eq 'leased' } 'machine-one lease'
    $first = Attempt (Inspect partition) 'machine-one'
    Wait-Until { [DateTimeOffset](Attempt (Inspect partition) 'machine-one').expiresAt -gt [DateTimeOffset]$first.expiresAt } 'renewal before partition' 10
    Record "machine-one container leased 'partition' (fence $($first.fencingToken)) and renewed it across the private network."
    $stats.Add((Measure-Cgroups 'machine-one holding a lease'))
    Invoke-Docker @('network', 'disconnect', $network, (Container machine-one-gw)) -Quiet
    $partitionedAt = [DateTimeOffset]::UtcNow
    Compose @('up', '-d', 'machine-two-gw', 'machine-two')
    Wait-Until { (Attempt (Inspect partition) 'machine-one').state -eq 'expired' } 'partitioned lease expiry'
    Wait-Until { (Inspect partition).state -eq 'completed' } 'replacement completion'
    $after = Inspect partition
    $replacement = Attempt $after 'machine-two'
    Assert-Demo ($replacement.state -eq 'completed' -and $replacement.fencingToken -gt $first.fencingToken) 'replacement holds a higher fence'
    Record "Disconnected machine-one's network namespace; its lease expired and machine-two completed 'partition' with fence $($replacement.fencingToken)."
    Invoke-Docker @('network', 'connect', $network, (Container machine-one-gw)) -Quiet
    $healedAt = [DateTimeOffset]::UtcNow
    # The healed simulator reports its stale proof; the relay server answers stale-attempt and it drops the lease.
    Wait-Until {
        $beats1 = @((Request GET /events/export).Content -split "`n" | Where-Object { $_ } | ForEach-Object { ConvertFrom-Json $_ } |
            Where-Object { $_.eventType -eq 'HeartbeatReceived' -and $_.agentId -eq 'synthetic-compose-agent-one' -and [DateTimeOffset]$_.timestamp -gt $healedAt })
        $beats1.Count -ge 2 -and $beats1[-1].payload.cpuPercent -eq 0
    } 'healed machine-one abandons the fenced lease' 20
    $still = Inspect partition
    Assert-Demo ($still.state -eq 'completed' -and (Attempt $still 'machine-one').state -eq 'expired' -and
        (Attempt $still 'machine-two').state -eq 'completed') 'healed zombie changed nothing'
    Record 'Reconnected machine-one: its next heartbeats show it idle (it drops a lease only on a stale-attempt answer); the completed task is unchanged.'

    # Zombie: freeze machine-one's processes with the cgroup freezer while it holds a lease.
    Invoke-Docker @('pause', (Container machine-two)) -Quiet
    Submit 'zombie'
    Wait-Until { (Inspect zombie).state -eq 'leased' } 'machine-one zombie lease'
    $zombie = Attempt (Inspect zombie) 'machine-one'
    Assert-Demo ($null -ne $zombie) 'machine-one owns the zombie lease'
    Invoke-Docker @('unpause', (Container machine-two)) -Quiet
    Invoke-Docker @('pause', (Container machine-one)) -Quiet
    $state = (Invoke-Docker @('inspect', '--format', '{{.State.Status}}', (Container machine-one))).Trim()
    Assert-Demo ($state -eq 'paused') 'machine-one frozen'
    Record "Froze machine-one (docker pause) while it held 'zombie' (fence $($zombie.fencingToken))."
    $stats.Add((Measure-Cgroups 'machine-one frozen'))
    Wait-Until { (Inspect zombie).state -eq 'completed' } 'zombie task recovered' 40
    $recovered = Attempt (Inspect zombie) 'machine-two'
    Assert-Demo ($recovered.fencingToken -gt $zombie.fencingToken) 'recovery holds a higher fence'
    Assert-Demo ((Attempt (Inspect zombie) 'machine-one').state -eq 'expired') 'frozen lease expired'
    Record "Frozen lease expired; machine-two completed 'zombie' with fence $($recovered.fencingToken)."
    Invoke-Docker @('unpause', (Container machine-one)) -Quiet
    Start-Sleep -Seconds 3
    Compose @('stop', '-t', '2', 'machine-one')
    # The zombie's late result, sent from its own network namespace with its original lease and fence.
    $registration = Machine-Request 'machine-one' POST '/workers/register' 'synthetic-enrollment-machine-one' @{ capabilities = @('mock'); role = 'mock'; runtime = 'deterministic-mock-v1' }
    Assert-Demo ($registration.Status -eq 200) 'zombie identity re-registered'
    $token = (ConvertFrom-Json $registration.Body).token
    $secrets.Add($token)
    $late = Machine-Request 'machine-one' POST "/leases/$($zombie.leaseId)/complete" $token @{
        fencingToken = $zombie.fencingToken; baseCommit = ('a' * 40); headCommit = ('a' * 40); outcome = 'succeeded'
        summary = 'Synthetic late zombie result'; verification = @(@{ command = 'synthetic late result'; status = 'PASS' }) }
    Assert-Demo ($late.Status -eq 409) "late zombie result rejected (got $($late.Status))"
    $final = Inspect zombie
    Assert-Demo ($final.state -eq 'completed' -and (Attempt $final 'machine-two').state -eq 'completed') 'late result changed nothing'
    Record "machine-one's late result with fence $($zombie.fencingToken) was rejected (409); 'zombie' stays completed by machine-two."
    $stats.Add((Measure-Cgroups 'after recovery'))

    $export = (Request GET /events/export).Content
    $events = @($export -split "`n" | Where-Object { $_.Trim() } | ForEach-Object { ConvertFrom-Json $_ })
    for ($i = 0; $i -lt $events.Count; $i++) {
        Assert-Demo ($events[$i].sequence -eq $i + 1 -and $events[$i].streamId -eq $initial.streamId) 'contiguous single-stream export'
    }
    foreach ($type in 'TaskAssigned', 'TaskLeaseExpired', 'TaskRequeued', 'TaskCompleted', 'ResultRejected', 'UsageReported') {
        Assert-Demo ($type -in $events.eventType) "export contains $type"
    }
    $usage = @($events | Where-Object eventType -eq 'UsageReported')
    Assert-Demo (@($usage | Where-Object { $_.payload.source -ne 'simulated' }).Count -eq 0) 'all usage flagged simulated'
    Assert-Demo (@($events | Where-Object { $_.eventType -eq 'HeartbeatReceived' -and $_.payload.simulated -ne $true }).Count -eq 0) 'all resource samples flagged simulated'
    Record "Export: $($events.Count) contiguous v0.1 events; all usage and resource samples are flagged simulated."

    $provenance = [ordered]@{
        assignment = 'REL-011'; sourceCommit = $source; sourceWorktreeDirty = $dirty
        scriptSha256 = (Get-FileHash $PSCommandPath -Algorithm SHA256).Hash.ToLowerInvariant()
        composeSha256 = (Get-FileHash (Join-Path $root 'compose.yaml') -Algorithm SHA256).Hash.ToLowerInvariant()
        recordedAt = [DateTime]::UtcNow.ToString('O'); elapsedSeconds = [math]::Round($watch.Elapsed.TotalSeconds, 2)
        synthetic = $true; streamId = $initial.streamId; eventCount = $events.Count
        eventsSha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($export))).ToLowerInvariant()
        docker = [ordered]@{ server = (& docker version --format '{{.Server.Version}}').Trim(); cgroupVersion = $cgroupVersion }
        isolation = [ordered]@{ partitionedAt = $partitionedAt.ToString('O'); healedAt = $healedAt.ToString('O')
            partitionMechanism = "docker network disconnect $network (machine-one network namespace)"
            zombieMechanism = 'docker pause (cgroup freezer) on machine-one' }
        cgroupStats = [ordered]@{ source = "docker stats --no-stream (Docker Engine reading cgroup v$cgroupVersion counters); measured, not synthetic"
            samples = @($stats) }
        commands = @($commands)
    }
    $provenanceText = ConvertTo-Json $provenance -Depth 10
    $transcript = "# REL-011 Compose simulation tier`n`nSource: $source (worktree dirty: $dirty).`n`n" + ($beats -join "`n") +
        "`n`nOnly assertion summaries are recorded. Container logs and authenticated HTTP bodies are never copied.`n"
    foreach ($secret in $secrets) {
        Assert-Demo (-not ($export.Contains($secret) -or $transcript.Contains($secret) -or $provenanceText.Contains($secret))) 'recordings exclude known credentials'
    }
    Assert-Demo (($export + $transcript + $provenanceText) -notmatch 'relay-worker-[0-9a-f]{64}') 'recordings exclude worker bearer shapes'
    $recordings = Join-Path $PSScriptRoot 'recordings'
    $null = New-Item -ItemType Directory -Path $recordings -Force
    [IO.File]::WriteAllText((Join-Path $recordings 'events.jsonl'), $export, [Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText((Join-Path $recordings 'transcript.md'), $transcript, [Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText((Join-Path $recordings 'provenance.json'), $provenanceText + "`n", [Text.UTF8Encoding]::new($false))
    Write-Host 'PASS Credential scan; recordings saved under demo/compose/recordings.'
} catch {
    $message = $_.Exception.Message
    if ($message -notmatch '^(Demo assertion failed:|Timed out:|Demo exceeded|Transport failure:|Cannot resolve)') { $message = 'Demo failed; no new verified recording was produced.' }
    Write-Error $message -ErrorAction Continue
    $failed = $true
} finally {
    & docker unpause (Container machine-one) *> $null
    & docker unpause (Container machine-two) *> $null
    & docker compose --project-directory $root -p $project down -v -t 1 *> $null
    if ($LASTEXITCODE -ne 0) { Write-Warning 'Compose teardown failed; run: docker compose -p relay-compose-demo down -v' ; $failed = $true }
}
if ($failed) { exit 1 }
