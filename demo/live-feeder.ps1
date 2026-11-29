#requires -Version 7.0
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Board, [ValidateRange(1, 3600)][int]$IntervalSeconds = 8)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$titles = @('Add CSV export to the shopping list', 'Fix rounding when converting grams to cups',
    'Paginate the recipe list', 'Add a print layout for recipes', 'Debounce ingredient search',
    'Upgrade the date library', 'Write integration tests for recipe sync', 'Refactor the recipe import pipeline',
    'Localise ingredient quantity formatting', 'Fix lint warnings in the API client')
$items = Join-Path $Board 'items'
$null = New-Item -ItemType Directory -Path $items -Force
$number = 1L
while ($true) {
    # Expand the minimum two-digit suffix after PAN-499 rather than reusing a durable task ID.
    $id = 'PAN-4' + $number.ToString('D2')
    $item = @{ id = $id; state = 'Ready'; manifest = @{
        taskId = $id.ToLowerInvariant(); title = $titles[($number - 1) % $titles.Count]
        baseCommit = ('a' * 40); workspaceId = 'synthetic'; writePaths = @("src/$id/**")
        requiredCapabilities = @('mock'); dependsOn = @(); priority = 0; maxAttempts = 3
        deadline = [DateTime]::UtcNow.AddMinutes(5).ToString('yyyy-MM-ddTHH:mm:ssZ')
    } }
    $temporary = Join-Path $items ('.' + [guid]::NewGuid().ToString('N') + '.tmp')
    try {
        $item | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $temporary -Encoding utf8NoBOM
        Move-Item -LiteralPath $temporary -Destination (Join-Path $items "$id.json")
    } finally { if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary } }
    $number++
    Start-Sleep -Seconds $IntervalSeconds
}
