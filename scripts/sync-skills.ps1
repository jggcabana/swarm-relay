#Requires -Version 7
[CmdletBinding()]
param([switch]$Check)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$source = Join-Path $repoRoot '.agents/skills'
$destination = Join-Path $repoRoot '.claude/skills'

function Get-SkillFiles([string]$Root) {
    $index = [System.Collections.Generic.Dictionary[string,string]]::new(
        [System.StringComparer]::Ordinal)
    if (Test-Path -LiteralPath $Root -PathType Container) {
        foreach ($file in Get-ChildItem -LiteralPath $Root -Recurse -File -Force) {
            $relative = [IO.Path]::GetRelativePath($Root, $file.FullName)
            $index.Add($relative, (Get-FileHash -LiteralPath $file.FullName).Hash)
        }
    }
    return ,$index
}

$canonical = Get-SkillFiles $source
$mirror = Get-SkillFiles $destination
$stale = @($mirror.Keys | Where-Object { -not $canonical.ContainsKey($_) } | Sort-Object)
$changed = @($canonical.Keys | Where-Object {
    -not $mirror.ContainsKey($_) -or $canonical[$_] -ne $mirror[$_]
} | Sort-Object)

if ($Check) {
    if ($stale.Count -or $changed.Count) {
        foreach ($file in $stale) { Write-Host "Extra file: $file" }
        foreach ($file in $changed) { Write-Host "Missing or changed file: $file" }
        throw 'Skill copies differ. Run scripts/sync-skills.ps1.'
    }
    Write-Host 'Skill copies match.'
    exit 0
}

foreach ($file in $stale) {
    Remove-Item -LiteralPath (Join-Path $destination $file)
}
foreach ($file in $changed) {
    $target = Join-Path $destination $file
    [IO.Directory]::CreateDirectory((Split-Path -Parent $target)) | Out-Null
    Copy-Item -LiteralPath (Join-Path $source $file) -Destination $target -Force
}
Write-Host 'Skill copies synchronized.'
