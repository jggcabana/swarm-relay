param(
    [string]$Brief,
    [string]$Base = 'HEAD',
    [string[]]$Paths,
    [switch]$NoReviewExemption
)
$ErrorActionPreference = 'Stop'

function Invoke-Git([string[]]$Arguments) {
    $start = [Diagnostics.ProcessStartInfo]::new('git')
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    $output = $process.StandardOutput.ReadToEnd()
    $errorText = $process.StandardError.ReadToEnd()
    $process.WaitForExit()
    if ($process.ExitCode -ne 0) { throw "git failed: $errorText" }
    return $output
}

function Assert-Path([string]$Value) {
    if ([string]::IsNullOrWhiteSpace($Value) -or $Value.Contains([char]0) -or
        $Value.Contains('\') -or $Value.StartsWith('/') -or $Value -match '[A-Za-z]:' -or
        @($Value.Split('/') | Where-Object { $_ -in '.', '..', '' }).Count) {
        throw "invalid repo-relative path: $Value"
    }
}

function Convert-Glob([string[]]$Segments) {
    if ($Segments.Count -eq 0) { return '' }
    $first = $Segments[0]
    $rest = @($Segments | Select-Object -Skip 1)
    while ($rest.Count -gt 1 -and $rest[0] -ceq '**' -and $rest[1] -ceq '**') {
        $rest = @($rest | Select-Object -Skip 1)
    }
    if ($first -ceq '**') {
        if ($rest.Count -eq 0) { return '(?:[^/]+(?:/[^/]+)*)?' }
        return '(?:[^/]+/)*' + (Convert-Glob $rest)
    }
    $part = [regex]::Escape($first).Replace('\*', '[^/]*').Replace('\?', '[^/]')
    if ($rest.Count -eq 1 -and $rest[0] -ceq '**') { return $part + '(?:/[^/]+)*' }
    if ($rest.Count) { return $part + '/' + (Convert-Glob $rest) }
    return $part
}

try {
    if (-not $Brief -or -not (Test-Path -LiteralPath $Brief -PathType Leaf)) { throw "missing brief: $Brief" }
    $lines = [IO.File]::ReadAllLines((Resolve-Path -LiteralPath $Brief).Path)
    if ($lines.Count -lt 2 -or $lines[0] -cne '---') { throw 'missing YAML front matter' }
    $front = @()
    foreach ($line in $lines[1..($lines.Count - 1)]) {
        if ($line -ceq '---') { break }
        $front += $line
    }
    if (-not @($front | Where-Object { $_ -cmatch '^out_of_scope\s*:' }).Count) {
        Write-Output 'scope: WARN brief has no out_of_scope'
    }
    $globs = @()
    $found = $false
    $collect = $false
    foreach ($line in $front) {
        if ($line -cmatch '^write_paths\s*:\s*(.*)$') {
            $found = $true
            $value = $Matches[1].Trim()
            $collect = $value.Length -eq 0
            if ($value.Length) {
                if (-not ($value.StartsWith('[') -and $value.EndsWith(']'))) { throw 'invalid write_paths list' }
                $body = $value.Substring(1, $value.Length - 2)
                # Split commas outside single or double quoted YAML scalars.
                $globs += @([regex]::Split($body, ',(?=(?:[^"'']|"[^"]*"|''[^'']*'')*$)') |
                    Where-Object { $_.Trim().Length })
            }
            continue
        }
        if ($collect) {
            if ($line -cmatch '^\s*-\s+(.+?)\s*$') {
                # Preserve hashes inside quoted scalars while dropping item comments.
                $globs += $Matches[1] -replace '^("[^"]*"|''[^'']*''|.*?)(?:\s+#.*)?$', '$1'
            }
            elseif ($line -match '^\S') { $collect = $false }
        }
    }
    if (-not $found -or $globs.Count -eq 0) { throw 'brief has no write_paths' }
    $reviewPattern = $null
    if (-not $NoReviewExemption) {
        foreach ($line in $front) {
            if ($line -cmatch '^id:\s*([A-Za-z0-9]+-\d+)\s*$') {
                $reviewPattern = '\Adocs/handoffs/' + [regex]::Escape($Matches[1]) + '-review(?:-\d+)?\.md\z'
                break
            }
        }
    }
    $patterns = foreach ($glob in $globs) {
        $glob = $glob.Trim()
        if (($glob.StartsWith('"') -and $glob.EndsWith('"')) -or
            ($glob.StartsWith("'") -and $glob.EndsWith("'"))) { $glob = $glob.Substring(1, $glob.Length - 2) }
        Assert-Path $glob
        [regex]::new('\A' + (Convert-Glob $glob.Split('/')) + '\z', [Text.RegularExpressions.RegexOptions]::CultureInvariant)
    }
    $changes = [Collections.Generic.List[object]]::new()
    if ($PSBoundParameters.ContainsKey('Paths')) {
        foreach ($path in $Paths) { $changes.Add(@{ Status = 'P'; Path = $path }) }
    } else {
        $root = (Invoke-Git @('rev-parse', '--show-toplevel')).Trim()
        Push-Location -LiteralPath $root
        try {
            $ancestor = (Invoke-Git @('merge-base', $Base, 'HEAD')).Trim()
            # Union all views: a staged change subsequently undone in the worktree still counts.
            foreach ($arguments in @(
                @('diff', '--name-status', '-M', '-z', $ancestor, 'HEAD', '--'),
                @('diff', '--name-status', '-M', '-z', '--cached', 'HEAD', '--'),
                @('diff', '--name-status', '-M', '-z', '--')
            )) {
                $tokens = (Invoke-Git $arguments).Split([char]0)
                for ($i = 0; $i -lt $tokens.Count - 1;) {
                    $status = $tokens[$i++]
                    $changes.Add(@{ Status = $status.Substring(0, 1); Path = $tokens[$i++] })
                    if ($status -match '^[RC]') {
                        $changes.Add(@{ Status = $status.Substring(0, 1); Path = $tokens[$i++] })
                    }
                }
            }
            foreach ($path in (Invoke-Git @('ls-files', '--others', '--exclude-standard', '-z')).Split([char]0)) {
                if ($path.Length) { $changes.Add(@{ Status = '?'; Path = $path }) }
            }
        } finally { Pop-Location }
    }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $outside = $false
    foreach ($change in $changes) {
        Assert-Path $change.Path
        if (-not $seen.Add($change.Path)) { continue }
        if ($reviewPattern -and $change.Path -cmatch $reviewPattern) {
            Write-Output "exempt: $($change.Path)"
            continue
        }
        $matched = $false
        foreach ($pattern in $patterns) { if ($pattern.IsMatch($change.Path)) { $matched = $true; break } }
        if (-not $matched) {
            Write-Output "scope: OUT $($change.Status) $($change.Path)"
            $outside = $true
        }
    }
    if ($outside) { exit 1 }
    Write-Output "scope: PASS ($($seen.Count) paths)"
    exit 0
} catch {
    [Console]::Error.WriteLine("scope: ERROR $($_.Exception.Message)")
    # A script's `exit 2` is mapped to 1 by a calling PowerShell -Command host.
    # This CLI must preserve usage-error status even through that invocation.
    [Environment]::Exit(2)
}
