#requires -Version 7.0
[CmdletBinding()]
param([Parameter(Mandatory)][string]$WorkerId, [Parameter(Mandatory)][string]$MachineId,
    [Parameter(Mandatory)][string]$AgentId, [ValidateRange(1, 16)][int]$Capacity = 3,
    [string[]]$Capabilities = @('mock'), [string]$DevicesFile = (Join-Path (Split-Path $PSScriptRoot -Parent) 'relay.devices.json'))
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$lock = $null; $temporary = $null; $bootstrap = $null
function Is-Label([string]$Value) { return -not [string]::IsNullOrWhiteSpace($Value) -and $Value -notin '.', '..' -and $Value -notmatch '[/\\:\p{Cc}]' }
try {
    foreach ($label in @($WorkerId, $MachineId, $AgentId) + $Capabilities) { if (-not (Is-Label $label)) { throw 'Invalid enrollment label.' } }
    if (@($Capabilities | Select-Object -Unique).Count -ne $Capabilities.Count) { throw 'Duplicate capabilities.' }
    $bootstrap = Read-Host -MaskInput 'Distinct synthetic bootstrap secret (also supply it to the laptop)'
    if ([string]::IsNullOrWhiteSpace($bootstrap)) { throw 'A bootstrap secret is required.' }
    $path = [IO.Path]::GetFullPath($DevicesFile)
    if ([IO.Path]::GetFileName($path) -cne 'relay.devices.json') { throw 'Use the ignored relay.devices.json filename.' }
    $null = New-Item -ItemType Directory -Path (Split-Path $path -Parent) -Force
    # Serialize writers; never unlink the lock file and risk two independently locked inodes.
    $lock = [IO.FileStream]::new($path + '.lock', 'OpenOrCreate', 'ReadWrite', 'None')
    $document = if (Test-Path -LiteralPath $path) { Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable } else { @{} }
    if (-not $document.Contains('Relay')) { $document['Relay'] = @{} }
    if (-not $document.Relay.Contains('WorkerEnrollments')) { $document.Relay['WorkerEnrollments'] = @{} }
    $enrollments = $document.Relay.WorkerEnrollments
    foreach ($entry in $enrollments.GetEnumerator()) {
        if ($entry.Key -eq $WorkerId) { continue }
        if ($entry.Value.BootstrapBearer -ceq $bootstrap -or ($entry.Value.MachineId -ceq $MachineId -and $entry.Value.AgentId -ceq $AgentId)) { throw 'Duplicate enrollment identity or credential.' }
    }
    $enrollments[$WorkerId] = @{ BootstrapBearer = $bootstrap; MachineId = $MachineId; AgentId = $AgentId; LeaseCapacity = $Capacity; Capabilities = $Capabilities }
    $temporary = $path + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
    $document | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $temporary -Encoding utf8NoBOM
    Move-Item -LiteralPath $temporary -Destination $path -Force
    Write-Host 'Enrollment updated atomically. The relay reloads it without a restart; no credentials are displayed.'
} catch { Write-Error 'Enrollment failed. Check labels, the device file and any concurrent enrollment writer.' -ErrorAction Continue; exit 1 }
finally {
    if ($temporary -and (Test-Path -LiteralPath $temporary)) { Remove-Item -LiteralPath $temporary }
    if ($null -ne $lock) { $lock.Dispose() }
    $bootstrap = $null
}
