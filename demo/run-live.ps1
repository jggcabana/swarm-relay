#requires -Version 7.0
[CmdletBinding()]
param([ValidateRange(0, 2147483647)][int]$StopAfterSeconds = 0,
    [ValidateRange(1, 3600)][int]$IntervalSeconds = 8, [string]$Lan = '')
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$run = Join-Path $PSScriptRoot ('.runs/live-' + [guid]::NewGuid().ToString('N'))
$owned = [Collections.Generic.List[Diagnostics.Process]]::new()
$operatorBearer = if ($env:SWARM_RELAY_OPERATOR) { $env:SWARM_RELAY_OPERATOR } else { Read-Host -MaskInput 'Synthetic operator bearer (also supply it to Deck)' }
if ([string]::IsNullOrWhiteSpace($operatorBearer)) { throw 'A synthetic operator bearer is required.' }
function Start-Owned([string]$Exe, [string[]]$Arguments, [hashtable]$Environment = @{}) {
    $info = [Diagnostics.ProcessStartInfo]::new($Exe)
    $info.UseShellExecute = $false; $info.CreateNoWindow = $true; $info.WorkingDirectory = $root
    $info.RedirectStandardOutput = $true; $info.RedirectStandardError = $true
    foreach ($name in @($info.Environment.Keys)) {
        if ($name -match '^(Relay__|RELAY_|SWARM_RELAY_OPERATOR$|ConnectionStrings__Relay$|Kestrel__|ASPNETCORE_URLS$)') { $null = $info.Environment.Remove($name) }
    }
    foreach ($argument in $Arguments) { $info.ArgumentList.Add($argument) }
    foreach ($entry in $Environment.GetEnumerator()) { $info.Environment[$entry.Key] = $entry.Value }
    $process = [Diagnostics.Process]::Start($info)
    # Drain without retaining or printing authenticated child output.
    $null = $process.StandardOutput.BaseStream.CopyToAsync([IO.Stream]::Null)
    $null = $process.StandardError.BaseStream.CopyToAsync([IO.Stream]::Null)
    $owned.Add($process)
    return $process
}
function Encoded([string]$Command) { return [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($Command)) }
function Wait-ProcessOk([Diagnostics.Process]$Process, [int]$Milliseconds) {
    if (-not $Process.WaitForExit($Milliseconds) -or $Process.ExitCode -ne 0) { throw 'An owned setup process failed.' }
}
$relayDll = Join-Path $root 'src/Relay.Server/bin/Debug/net11.0/Relay.Server.dll'
$simulatorDll = Join-Path $root 'src/Relay.Simulator/bin/Debug/net11.0/Relay.Simulator.dll'
$boardDll = Join-Path $root 'src/Relay.Board/bin/Debug/net11.0/Relay.Board.dll'
$config = @{
    ConnectionStrings__Relay = "Data Source=$(Join-Path $run 'relay.db')"
    Relay__DevicesFile = (Join-Path $run 'relay.devices.json'); Relay__ListenUrls = 'http://127.0.0.1:5080'
    Relay__Operators__live__Bearer = $operatorBearer; SWARM_RELAY_OPERATOR = $operatorBearer
    Relay__Operators__reader__Bearer = ('synthetic-' + [guid]::NewGuid().ToString('N'))
    Relay__Workspaces__synthetic__WriteRoots__0 = 'src'
    Relay__LeaseTtlSeconds = '12'; Relay__WorkerOfflineAfterSeconds = '30'; Relay__WorkerTokenTtlSeconds = '600'
    Logging__LogLevel__Default = 'None'; Logging__LogLevel__Microsoft = 'None'
}
$bootstraps = @{}
foreach ($id in 'den-tower', 'shelf-mini') {
    $bootstraps[$id] = 'synthetic-' + [guid]::NewGuid().ToString('N')
    $prefix = "Relay__WorkerEnrollments__${id}__"
    $config[$prefix + 'BootstrapBearer'] = $bootstraps[$id]; $config[$prefix + 'MachineId'] = $id
    $config[$prefix + 'AgentId'] = if ($id -eq 'den-tower') { 'den-controller' } else { 'shelf-controller' }
    $config[$prefix + 'Capabilities__0'] = 'mock'; $config[$prefix + 'LeaseCapacity'] = '3'
}
function Start-Controller([string]$Id) {
    return Start-Owned dotnet @($simulatorDll, 'http://127.0.0.1:5080', $Id, 'Success', '7', '--controller', '--capacity', '3',
        '--budget', '1000000000', '--task-timeout-seconds', '100', '--run-timeout-seconds', '86400') @{
            RELAY_WORKER_BOOTSTRAP_BEARER = $bootstraps[$Id]
        }
}
try {
    if ($Lan) {
        [Net.IPAddress]$ip = $null
        if (-not [Net.IPAddress]::TryParse($Lan, [ref]$ip) -or $ip.AddressFamily -ne [Net.Sockets.AddressFamily]::InterNetwork) { throw 'Lan must be the host IPv4 address.' }
        $bytes = $ip.GetAddressBytes()
        if (-not ($bytes[0] -eq 10 -or ($bytes[0] -eq 172 -and $bytes[1] -ge 16 -and $bytes[1] -le 31) -or ($bytes[0] -eq 192 -and $bytes[1] -eq 168))) { throw 'Lan must be a private IPv4 address.' }
        $certificate = Join-Path $root '.certs/relay.pfx'
        if (-not (Test-Path -LiteralPath $certificate)) { throw 'Create the ignored relay certificate first.' }
        $config.Relay__ListenUrls += ";https://${Lan}:5443"
        $config.Relay__Https__CertificatePath = $certificate
        $config.Relay__Https__CertificatePassword = if ($env:Relay__Https__CertificatePassword) { $env:Relay__Https__CertificatePassword } else { Read-Host -MaskInput 'Relay PFX password' }
    }
    $ports = @(5080); if ($Lan) { $ports += 5443 }
    foreach ($port in $ports) {
        $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Any, $port)
        try { $listener.Start() } finally { $listener.Stop() }
    }
    $runParent = Join-Path $PSScriptRoot '.runs'
    if ((Test-Path -LiteralPath $runParent) -and ((Get-Item -LiteralPath $runParent).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'The run parent must not be a junction or symlink.' }
    $null = New-Item -ItemType Directory -Path (Join-Path $run 'board/items') -Force
    $build = Start-Owned dotnet @('build', (Join-Path $root 'SwarmRelay.slnx'), '--nologo')
    Wait-ProcessOk $build 120000
    $initialize = Start-Owned dotnet @($relayDll, '--initialize-db') $config
    Wait-ProcessOk $initialize 10000
    $relay = Start-Owned dotnet @($relayDll) $config
    $ready = $false
    for ($attempt = 0; $attempt -lt 100; $attempt++) {
        if ($relay.HasExited) { throw 'Owned relay exited during startup.' }
        try { $ready = (Invoke-RestMethod 'http://127.0.0.1:5080/ready' -TimeoutSec 1).status -eq 'ready' } catch { }
        if ($ready) { break }; Start-Sleep -Milliseconds 100
    }
    if (-not $ready) { throw 'Owned relay did not become ready.' }
    $board = Join-Path $run 'board'
    $boardCommand = 'while ($true) { & dotnet $env:RELAY_LIVE_BOARD_DLL http://127.0.0.1:5080 $env:RELAY_LIVE_BOARD *> $null; Start-Sleep -Seconds 1 }'
    $adapter = Start-Owned pwsh @('-NoProfile', '-EncodedCommand', (Encoded $boardCommand)) @{
        RELAY_BOARD_OPERATOR_BEARER = $operatorBearer; RELAY_LIVE_BOARD_DLL = $boardDll; RELAY_LIVE_BOARD = $board
    }
    $feeder = Start-Owned pwsh @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'live-feeder.ps1'), '-Board', $board, '-IntervalSeconds', "$IntervalSeconds")
    $commanderArgs = @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'fleet-commander.ps1'), '-BaseUrl', 'http://127.0.0.1:5080', '-Receipt', (Join-Path $run 'commander.json'))
    $readerEnv = @{ RELAY_FLEET_OPERATOR = $config.Relay__Operators__reader__Bearer }
    $reader = Start-Owned pwsh $commanderArgs $readerEnv
    $controllers = @{}
    foreach ($id in 'den-tower', 'shelf-mini') {
        $controllers[$id] = Start-Controller $id
        Write-Host "$id simulator PID: $($controllers[$id].Id)"
    }
    Write-Host 'SIMULATION: live Pantry board on http://127.0.0.1:5080. Deck: http://localhost:4300/'
    Write-Host 'Deck proxy reads SWARM_RELAY_OPERATOR. Its value is never displayed. Ctrl+C stops owned processes.'
    if ($Lan) { Write-Host "LAN listener: https://${Lan}:5443; enroll against $($config.Relay__DevicesFile)" }
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($StopAfterSeconds -eq 0 -or $watch.Elapsed.TotalSeconds -lt $StopAfterSeconds) {
        foreach ($service in $relay, $adapter, $feeder) { if ($service.HasExited) { throw 'An owned live service exited.' } }
        if ($reader.HasExited) {
            $null = $owned.Remove($reader); $reader.Dispose(); Start-Sleep -Seconds 1
            $reader = Start-Owned pwsh $commanderArgs $readerEnv
        }
        foreach ($id in @($controllers.Keys)) {
            $process = $controllers[$id]
            # Renew a normally completed one-day session; a killed simulator stays stopped for recovery.
            if ($process.HasExited -and $process.ExitCode -eq 0) {
                $null = $owned.Remove($process); $process.Dispose(); $controllers[$id] = Start-Controller $id
            }
        }
        Start-Sleep -Milliseconds 250
    }
} catch { Write-Error 'Live run stopped: check ports, build prerequisites and configuration. Child output and credentials are not disclosed.' -ErrorAction Continue; exit 1 }
finally {
    $cleanupFailed = $false
    foreach ($process in $owned) {
        try { if (-not $process.HasExited) { $process.Kill($true) }; if (-not $process.WaitForExit(5000)) { throw 'Owned process did not exit.' } }
        catch { $cleanupFailed = $true; Write-Warning 'An owned process could not be stopped.' }
        finally { $process.Dispose() }
    }
    $resolved = [IO.Path]::GetFullPath($run)
    $allowed = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '.runs')) + [IO.Path]::DirectorySeparatorChar
    if (-not $cleanupFailed -and $resolved.StartsWith($allowed, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $resolved)) {
        if ((Get-Item -LiteralPath $resolved).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Refusing recursive cleanup of a linked run directory.' }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
    if ($cleanupFailed) { Write-Warning 'Ignored run directory retained because owned-process cleanup failed.'; exit 1 }
}
