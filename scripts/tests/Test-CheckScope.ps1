$ErrorActionPreference = 'Stop'
$checker = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../check-scope.ps1'))
$hook = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../scope-hook.ps1'))
$temp = Join-Path ([IO.Path]::GetTempPath()) ('scope-tests-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temp | Out-Null
$failures = 0
$cases = 0

function Run([string]$Command, [string[]]$Arguments, [string]$InputText = '') {
    $start = [Diagnostics.ProcessStartInfo]::new($Command)
    $start.WorkingDirectory = (Get-Location).Path
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.RedirectStandardInput = $true
    # Synthetic commits use the approved identity without changing Git configuration.
    $start.Environment['GIT_AUTHOR_NAME'] = 'Scope Tests'
    $start.Environment['GIT_COMMITTER_NAME'] = 'Scope Tests'
    $start.Environment['GIT_AUTHOR_EMAIL'] = '85754149+jggcabana@users.noreply.github.com'
    $start.Environment['GIT_COMMITTER_EMAIL'] = '85754149+jggcabana@users.noreply.github.com'
    $start.Environment['SCOPE_BRIEF'] = $script:hookBrief
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    $process.StandardInput.Write($InputText)
    $process.StandardInput.Close()
    $stdout = $process.StandardOutput.ReadToEnd()
    $stderr = $process.StandardError.ReadToEnd()
    $process.WaitForExit()
    return @{ Code = $process.ExitCode; Out = $stdout; Err = $stderr }
}
function Git([string[]]$Arguments) {
    $result = Run 'git' $Arguments
    if ($result.Code) { throw "git $Arguments failed: $($result.Err)" }
    return $result.Out.Trim()
}
function Put([string]$Path, [string]$Text) {
    $parent = Split-Path $Path -Parent
    if ($parent) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
    [IO.File]::WriteAllText((Join-Path (Get-Location).Path $Path), $Text)
}
function Brief([string]$List = "`n  - allowed/**", [bool]$OutOfScope = $true) {
    $text = "---`nid: TST-001`nwrite_paths: $List`n"
    if ($OutOfScope) { $text += "out_of_scope: []`n" }
    Put 'brief.md' ($text + "---`n")
}
function Check([string[]]$Extra = @()) {
    Run 'pwsh' (@('-NoProfile', '-File', $checker, '-Brief', 'brief.md', '-Base', $script:base) + $Extra)
}
function Expect($Result, [int]$Code, [string]$Pattern = '') {
    if ($Result.Code -ne $Code -or ($Pattern -and $Result.Out -cnotmatch $Pattern)) {
        throw "expected exit $Code / $Pattern; got $($Result.Code): $($Result.Out) $($Result.Err)"
    }
}
function Case([string]$Name, [scriptblock]$Body) {
    $script:cases++
    $repo = Join-Path $temp $script:cases
    New-Item -ItemType Directory -Path $repo | Out-Null
    Push-Location $repo
    try {
        $script:hookBrief = ''
        Git @('init', '-q') | Out-Null
        Brief
        Put 'allowed/item.txt' 'original allowed content'
        Put 'outside.txt' 'original outside content'
        Git @('add', '.') | Out-Null
        Git @('commit', '-qm', 'synthetic scope baseline') | Out-Null
        $script:base = Git @('rev-parse', 'HEAD')
        & $Body
        Write-Output "PASS $Name"
    } catch {
        $script:failures++
        Write-Output "FAIL $Name : $($_.Exception.Message)"
    } finally { Pop-Location }
}

Case 'in-scope unstaged pass' { Put 'allowed/item.txt' 'modified'; Expect (Check) 0 'scope: PASS \(1 paths\)' }
Case 'out-of-scope modify' { Put 'outside.txt' 'modified'; Expect (Check) 1 'scope: OUT M outside.txt' }
Case 'out-of-scope untracked add' { Put 'new.txt' 'new'; Expect (Check) 1 'scope: OUT \? new.txt' }
Case 'out-of-scope delete' { Git @('rm', 'outside.txt') | Out-Null; Expect (Check) 1 'scope: OUT D outside.txt' }
Case 'rename old outside new inside' { Git @('mv', 'outside.txt', 'allowed/moved.txt') | Out-Null; Expect (Check) 1 'scope: OUT R outside.txt' }
Case 'rename old inside new outside' { Git @('mv', 'allowed/item.txt', 'moved.txt') | Out-Null; Expect (Check) 1 'scope: OUT R moved.txt' }
Case 'committed change since base' {
    Put 'outside.txt' 'committed change'; Git @('add', '.') | Out-Null
    Git @('commit', '-qm', 'synthetic scope change') | Out-Null
    Expect (Check) 1 'scope: OUT M outside.txt'
}
Case 'staged modification undone in worktree still checked' {
    Put 'outside.txt' 'staged'; Git @('add', 'outside.txt') | Out-Null
    Put 'outside.txt' 'original outside content'; Expect (Check) 1 'scope: OUT M outside.txt'
}
Case 'ignored files excluded' {
    Put '.git/info/exclude' 'ignored.txt'; Put 'ignored.txt' 'ignored'; Expect (Check) 0 'scope: PASS \(0 paths\)'
}
Case 'double star zero segments' { Brief '[allowed/**/item.txt]'; Expect (Check @('-Paths', 'allowed/item.txt')) 0 }
Case 'double star multiple segments' { Brief '[allowed/**/item.txt]'; Expect (Check @('-Paths', 'allowed/a/b/item.txt')) 0 }
Case 'trailing double star zero segments' { Expect (Check @('-Paths', 'allowed')) 0 }
Case 'consecutive double stars zero segments' { Brief '[allowed/**/**]'; Expect (Check @('-Paths', 'allowed')) 0 }
Case 'single star cannot cross slash' { Brief '[allowed/*.txt]'; Expect (Check @('-Paths', 'allowed/deep/item.txt')) 1 }
Case 'question mark and literals' { Brief '[allowed/a?.[txt]]'; Expect (Check @('-Paths', 'allowed/ab.[txt]')) 0 }
Case 'case mismatch fails' { Expect (Check @('-Paths', 'Allowed/item.txt')) 1 }
Case 'traversal glob rejected' { Brief '[allowed/../outside.txt]'; Expect (Check @('-Paths', 'outside.txt')) 2 }
Case 'absolute glob rejected' { Brief '[/allowed/**]'; Expect (Check @('-Paths', 'allowed/item.txt')) 2 }
Case 'drive glob rejected' { Brief '[C:/allowed/**]'; Expect (Check @('-Paths', 'allowed/item.txt')) 2 }
Case 'backslash glob rejected' { Brief '[allowed\*]'; Expect (Check @('-Paths', 'allowed/item.txt')) 2 }
Case 'dot path rejected' { Expect (Check @('-Paths', 'allowed/./item.txt')) 2 }
Case 'traversal path rejected' { Expect (Check @('-Paths', '../outside.txt')) 2 }
Case 'absolute path rejected' { Expect (Check @('-Paths', '/outside.txt')) 2 }
Case 'backslash path rejected' { Expect (Check @('-Paths', 'allowed\item.txt')) 2 }
Case 'drive path rejected' { Expect (Check @('-Paths', 'C:/allowed/item.txt')) 2 }
Case 'flow list with quoted comma and spaces' {
    Brief '["allowed/a,b.txt", ''other path/*.txt'']'
    Expect (Check @('-Paths', 'allowed/a,b.txt')) 0
    Expect (Check @('-Paths', 'other path/item.txt')) 0
}
Case 'missing write_paths rejected' { Put 'brief.md' "---`nout_of_scope: []`n---`n"; Expect (Check) 2 }
Case 'unindented block list' { Brief "`n- allowed/**"; Expect (Check @('-Paths', 'allowed/item.txt')) 0 }
Case 'block list trailing comment' { Brief "`n  - allowed/** # synthetic comment"; Expect (Check @('-Paths', 'allowed/item.txt')) 0 }
Case 'quoted hash preserved before trailing comment' {
    Brief "`n  - 'allowed/hash # name.txt' # synthetic comment"
    Expect (Check @('-Paths', 'allowed/hash # name.txt')) 0
}
Case 'empty flow list rejected' { Brief '[]'; Expect (Check @('-Paths', 'outside.txt')) 2 }
Case 'empty block list rejected' { Brief ''; Expect (Check @('-Paths', 'outside.txt')) 2 }
Case 'review artifact exempt' {
    Put 'docs/handoffs/TST-001-review.md' 'synthetic review'
    Expect (Check) 0 'exempt: docs/handoffs/TST-001-review\.md'
}
Case 'numbered review artifact exempt' {
    Expect (Check @('-Paths', 'docs/handoffs/TST-001-review-2.md')) 0 'exempt: docs/handoffs/TST-001-review-2\.md'
}
foreach ($path in @('docs/handoffs/TST-002-review.md', 'docs/handoffs/TST-001-review-two.md',
    'docs/handoffs/TST-001-review.md.extra', 'docs/handoffs/TST-001-review.md/child',
    'docs/handoffs/tst-001-review.md', 'other/TST-001-review.md')) {
    Case "nonmatching review path blocked: $path" { Expect (Check @('-Paths', $path)) 1 }
}
Case 'NUL path rejected' {
    # OS argument vectors cannot contain NUL; construct the path inside the child.
    $command = '& $args[0] -Brief brief.md -Paths @("allowed/a" + [char]0 + "b.txt")'
    $command = $command.Replace('$args[0]', ("'" + $checker.Replace("'", "''") + "'"))
    Expect (Run 'pwsh' @('-NoProfile', '-Command', $command)) 2
}
Case 'missing brief rejected' { Expect (Run 'pwsh' @('-NoProfile', '-File', $checker, '-Brief', 'absent.md')) 2 }
Case 'omitted brief rejected' { Expect (Run 'pwsh' @('-NoProfile', '-File', $checker)) 2 }
Case 'unknown base rejected' { Expect (Run 'pwsh' @('-NoProfile', '-File', $checker, '-Brief', 'brief.md', '-Base', 'scope-nonexistent-ref')) 2 }
Case 'missing out_of_scope warns' { Brief '[allowed/**]' $false; Expect (Check @('-Paths', 'allowed/item.txt')) 0 'scope: WARN brief has no out_of_scope' }

function Hook([string]$Path, [string]$Key = 'file_path') {
    $json = @{ tool_input = @{ $Key = $Path } } | ConvertTo-Json -Compress
    Run 'pwsh' @('-NoProfile', '-File', $hook) $json
}
Case 'hook env brief allow' { $script:hookBrief = 'brief.md'; Expect (Hook (Join-Path (Get-Location).Path 'allowed/item.txt')) 0 }
Case 'hook lowercase drive letter allow (Windows only; no-op elsewhere)' {
    if (-not $IsWindows) { return }
    $script:hookBrief = 'brief.md'
    $path = Join-Path (Get-Location).Path 'allowed/item.txt'
    if ($path -notmatch '^[A-Z]:') { throw 'case requires a Windows drive-letter working directory' }
    Expect (Hook ($path.Substring(0, 1).ToLowerInvariant() + $path.Substring(1))) 0
}
Case 'hook review artifact blocked' { $script:hookBrief = 'brief.md'; Expect (Hook 'docs/handoffs/TST-001-review.md') 2 }
Case 'hook numbered review artifact blocked' { $script:hookBrief = 'brief.md'; Expect (Hook 'docs/handoffs/TST-001-review-2.md') 2 }
Case 'hook block' { $script:hookBrief = 'brief.md'; $r = Hook 'outside.txt'; Expect $r 2; if (-not $r.Err) { throw 'missing stderr reason' } }
Case 'hook outside repo block' { $script:hookBrief = 'brief.md'; Expect (Hook (Join-Path $temp 'outside.txt')) 2 }
Case 'hook no brief allow' { Expect (Hook 'outside.txt') 0 }
Case 'hook unresolved env brief allow' { $script:hookBrief = 'absent.md'; Expect (Hook 'outside.txt') 0 }
Case 'hook NOW brief notebook allow' {
    Put 'docs/assignments/TST-001.md' "---`nwrite_paths: [allowed/**]`nout_of_scope: []`n---`n"
    Put 'NOW.md' "assignment: TST-001 (active)`n"
    Expect (Hook 'allowed/book.ipynb' 'notebook_path') 0
    Expect (Hook 'outside.txt') 2
}
Case 'hook NOW none allow' { Put 'NOW.md' "assignment: none (orchestrator)`n"; Expect (Hook 'outside.txt') 0 }

if ($failures) {
    Write-Output "$cases cases; $failures failures. Synthetic repos retained at $temp"
    exit 1
}
# Delete only this run's generated directory after checking its resolved parent/name.
$resolvedTemp = (Resolve-Path -LiteralPath $temp).Path
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)
if ((Split-Path $resolvedTemp -Parent) -ne $tempRoot -or
    (Split-Path $resolvedTemp -Leaf) -cnotmatch '^scope-tests-[0-9a-f]{32}$') {
    throw "refusing cleanup outside the generated test directory: $resolvedTemp"
}
Remove-Item -LiteralPath $resolvedTemp -Recurse -Force
Write-Output "$cases cases; $failures failures. Synthetic repos deleted."
exit 0
