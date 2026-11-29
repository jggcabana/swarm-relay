#requires -Version 7.0
[CmdletBinding()]
param([ValidateRange(0, 2147483647)][int]$StopAfterSeconds = 0,
    [string]$Lan = '', [switch]$LocalAgent)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
# Three beats at Relay.Agent's default interval (AgentOptions.DefaultIntervalSeconds).
$workerOfflineAfterSeconds = 90
$root = Split-Path $PSScriptRoot -Parent
$run = Join-Path $PSScriptRoot ('.runs/live-' + [guid]::NewGuid().ToString('N'))
$owned = [Collections.Generic.List[Diagnostics.Process]]::new()
$operatorBearer = if ($env:SWARM_RELAY_OPERATOR) { $env:SWARM_RELAY_OPERATOR } else { Read-Host -MaskInput 'Operator bearer (also supply it to Deck)' }
if ([string]::IsNullOrWhiteSpace($operatorBearer)) { throw 'An operator bearer is required.' }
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
function Wait-ProcessOk([Diagnostics.Process]$Process, [int]$Milliseconds) {
    if (-not $Process.WaitForExit($Milliseconds) -or $Process.ExitCode -ne 0) { throw 'An owned setup process failed.' }
}
$relayDll = Join-Path $root 'src/Relay.Server/bin/Debug/net11.0/Relay.Server.dll'
$agentDll = Join-Path $root 'src/Relay.Agent/bin/Debug/net11.0/Relay.Agent.dll'
$config = @{
    ConnectionStrings__Relay = "Data Source=$(Join-Path $run 'relay.db')"
    Relay__DevicesFile = (Join-Path $run 'relay.devices.json'); Relay__ListenUrls = 'http://127.0.0.1:5080'
    Relay__Operators__live__Bearer = $operatorBearer; SWARM_RELAY_OPERATOR = $operatorBearer
    Relay__WorkerOfflineAfterSeconds = $workerOfflineAfterSeconds; Relay__WorkerTokenTtlSeconds = '600'
    Logging__LogLevel__Default = 'None'; Logging__LogLevel__Microsoft = 'None'
}
if ($LocalAgent) {
    $localId = [Environment]::MachineName
    $localBootstrap = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    $prefix = "Relay__WorkerEnrollments__${localId}__"
    $config[$prefix + 'BootstrapBearer'] = $localBootstrap
    $config[$prefix + 'MachineId'] = $localId; $config[$prefix + 'AgentId'] = 'device-agent'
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
    $null = New-Item -ItemType Directory -Path $run -Force
    foreach ($project in @('src/Relay.Server/Relay.Server.csproj') + $(if ($LocalAgent) { @('src/Relay.Agent/Relay.Agent.csproj') } else { @() })) {
        $build = Start-Owned dotnet @('build', (Join-Path $root $project), '--nologo')
        Wait-ProcessOk $build 120000
    }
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
    if ($LocalAgent) {
        $agent = Start-Owned dotnet @($agentDll, 'http://127.0.0.1:5080', $localId) @{
            RELAY_WORKER_BOOTSTRAP_BEARER = $localBootstrap
        }
        Write-Host "Local device agent PID: $($agent.Id)"
    }
    Write-Host 'Live relay: http://127.0.0.1:5080. Deck: http://localhost:4300/'
    Write-Host 'Deck proxy reads SWARM_RELAY_OPERATOR. Its value is never displayed. Ctrl+C stops owned processes.'
    Write-Host "Devices file: $($config.Relay__DevicesFile)"
    if ($Lan) { Write-Host "LAN listener: https://${Lan}:5443" }
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $agentExitReported = $false
    while ($StopAfterSeconds -eq 0 -or $watch.Elapsed.TotalSeconds -lt $StopAfterSeconds) {
        if ($relay.HasExited) { throw 'Owned relay exited.' }
        if ($LocalAgent -and -not $agentExitReported -and $agent.HasExited) {
            Write-Warning 'Local device agent exited; the relay keeps running.'
            $agentExitReported = $true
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
