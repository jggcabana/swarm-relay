#requires -Version 7.0
param([string]$BaseUrl, [string]$Receipt)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
# A separate reader principal; never interpret message summaries as commands.
$headers = @{ Authorization = "Bearer $env:RELAY_FLEET_OPERATOR" }
$after = 0L
$stream = $null
$acks = @{}
$until = [DateTime]::UtcNow.AddSeconds(150)
try {
    while ([DateTime]::UtcNow -lt $until) {
        try {
            $page = Invoke-RestMethod "$BaseUrl/messages/inbox?after=$after" -Headers $headers -TimeoutSec 2
            if ($null -ne $stream -and $stream -ne $page.streamId) { $after = 0L; $acks = @{}; $stream = $page.streamId; continue }
            $stream = $page.streamId
            foreach ($message in $page.messages) {
                $ack = Invoke-RestMethod "$BaseUrl/messages/$($message.messageId)/ack" -Method Post -Headers $headers -TimeoutSec 2
                if ($ack.recipientId -ne 'commander') { throw 'Wrong recipient.' }
                $acks[$message.messageId] = @{ messageId = $message.messageId; type = $message.type; senderId = $message.senderId; acknowledgement = $ack }
            }
            $after = $page.nextAfter
            $temporary = $Receipt + '.tmp'
            @{ principal = 'fleetReader'; processId = $PID; streamId = $stream; after = $after; acknowledgements = @($acks.Values) } |
                ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $temporary -Encoding utf8NoBOM
            Move-Item -LiteralPath $temporary -Destination $Receipt -Force
        } catch { Start-Sleep -Milliseconds 200 } # Relay restart is expected; never print HTTP bodies.
        Start-Sleep -Milliseconds 200
    }
} catch { Write-Error 'Commander reader failed.'; exit 1 }
