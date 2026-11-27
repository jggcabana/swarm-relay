$ErrorActionPreference = 'Stop'
try {
    $inputData = [Console]::In.ReadToEnd() | ConvertFrom-Json
    $root = (& git rev-parse --show-toplevel 2>$null)
    if ($LASTEXITCODE -ne 0) { throw 'cannot resolve repository' }
    $root = [IO.Path]::GetFullPath($root.Trim())
    $brief = $env:SCOPE_BRIEF
    if (-not $brief) {
        $now = Join-Path $root 'NOW.md'
        if (Test-Path -LiteralPath $now) {
            $assignment = Get-Content -LiteralPath $now | Where-Object { $_ -cmatch '^assignment:\s*' } | Select-Object -First 1
            if ($assignment -match '^assignment:\s*([A-Z]+-\d+)\b') {
                $brief = "docs/assignments/$($Matches[1]).md"
            }
        }
    }
    if (-not $brief) { exit 0 }
    if (-not [IO.Path]::IsPathRooted($brief)) { $brief = Join-Path $root $brief }
    if (-not (Test-Path -LiteralPath $brief -PathType Leaf)) { exit 0 }
    $file = $inputData.tool_input.file_path
    if (-not $file) { $file = $inputData.tool_input.notebook_path }
    if (-not $file) { throw 'tool input has no file path' }
    if (-not [IO.Path]::IsPathRooted($file)) { $file = Join-Path (Get-Location).Path $file }
    $file = [IO.Path]::GetFullPath($file)
    $relative = [IO.Path]::GetRelativePath($root, $file).Replace('\', '/')
    if ($relative -eq '..' -or $relative.StartsWith('../') -or [IO.Path]::IsPathRooted($relative)) {
        throw 'path is outside repository'
    }
    $result = & (Join-Path $PSScriptRoot 'check-scope.ps1') -Brief $brief -Paths @($relative) -NoReviewExemption 2>&1
    if ($LASTEXITCODE -ne 0) { throw 'path is outside write_paths or scope manifest is invalid' }
    exit 0
} catch {
    [Console]::Error.WriteLine(('scope hook: ' + $_.Exception.Message) -replace '[\r\n]+', ' ')
    exit 2
}
