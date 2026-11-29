#requires -Version 7.0
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Address, [string]$HostName = $env:COMPUTERNAME)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$certificate = $null; $temporaryPfx = $null; $temporaryCer = $null; $password = $null
try {
    [Net.IPAddress]$ip = $null
    if (-not [Net.IPAddress]::TryParse($Address, [ref]$ip) -or $ip.AddressFamily -ne [Net.Sockets.AddressFamily]::InterNetwork) { throw 'Expected IPv4.' }
    if ([string]::IsNullOrWhiteSpace($HostName) -or @($HostName.Split('.') | Where-Object { $_ -notmatch '^[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?$' }).Count) { throw 'Expected hostname.' }
    $directory = Join-Path (Split-Path $PSScriptRoot -Parent) '.certs'
    $null = New-Item -ItemType Directory -Path $directory -Force
    $pfx = Join-Path $directory 'relay.pfx'; $cer = Join-Path $directory 'relay.cer'
    if ((Test-Path -LiteralPath $pfx) -or (Test-Path -LiteralPath $cer)) { throw 'Certificate files already exist.' }
    $password = Read-Host -AsSecureString 'Password for the ignored relay PFX'
    if ($password.Length -eq 0) { throw 'A password is required.' }
    $certificate = New-SelfSignedCertificate -Type Custom -Subject "CN=$HostName" -CertStoreLocation 'Cert:\CurrentUser\My' `
        -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -KeyExportPolicy Exportable `
        -KeyUsage DigitalSignature, KeyEncipherment -NotAfter ([DateTime]::UtcNow.AddYears(1)) `
        -TextExtension @("2.5.29.17={text}IPAddress=$($ip.ToString())&DNS=$HostName", '2.5.29.37={text}1.3.6.1.5.5.7.3.1')
    $suffix = [guid]::NewGuid().ToString('N')
    $temporaryPfx = Join-Path $directory "$suffix.pfx"; $temporaryCer = Join-Path $directory "$suffix.cer"
    $null = Export-PfxCertificate -Cert $certificate -FilePath $temporaryPfx -Password $password
    $null = Export-Certificate -Cert $certificate -FilePath $temporaryCer -Type CERT
    Move-Item -LiteralPath $temporaryCer -Destination $cer
    Move-Item -LiteralPath $temporaryPfx -Destination $pfx
    Write-Host 'Created ignored .certs/relay.pfx and public .certs/relay.cer. Copy only the .cer to the laptop.'
} catch { Write-Error 'Certificate creation failed. Check Windows certificate support, address, hostname and existing output files.' -ErrorAction Continue; exit 1 }
finally {
    if ($null -ne $certificate) { Remove-Item -LiteralPath ("Cert:\CurrentUser\My\" + $certificate.Thumbprint) }
    foreach ($temporary in $temporaryPfx, $temporaryCer) { if ($temporary -and (Test-Path -LiteralPath $temporary)) { Remove-Item -LiteralPath $temporary } }
    if ($null -ne $password) { $password.Dispose() }
}
