# Small client for the bridge's MCP endpoint (http://localhost:9790/mcp), for the combat AI test runner.

$script:Endpoint = 'http://localhost:9790/mcp'

function Invoke-Bridge {
    param([Parameter(Mandatory)][string]$Name, [hashtable]$Arguments = @{}, [int]$TimeoutSec = 120)
    $body = @{ jsonrpc = '2.0'; id = [Environment]::TickCount; method = 'tools/call'; params = @{ name = $Name; arguments = $Arguments } } |
        ConvertTo-Json -Depth 20 -Compress
    $r = Invoke-RestMethod -Uri $script:Endpoint -Method Post -ContentType 'application/json' -Body ([Text.Encoding]::UTF8.GetBytes($body)) -TimeoutSec $TimeoutSec
    if ($r.error) { throw "$Name failed: $($r.error.message)" }
    $text = ($r.result.content | Where-Object { $_.type -eq 'text' } | ForEach-Object { $_.text }) -join "`n"
    if ($r.result.isError) { throw "$Name refused: $text" }
    return $text
}

# Results can end with "NEW WARNINGS:" / "GAME MESSAGES:" / "NOTE:" lines after the JSON; split them off before parsing.
function ConvertFrom-BridgeJson {
    param([string]$Text)
    $cut = [regex]::Match($Text, '(?m)^(NEW WARNINGS:|GAME MESSAGES:|NOTE: )')
    $json = if ($cut.Success) { $Text.Substring(0, $cut.Index) } else { $Text }
    try { return $json | ConvertFrom-Json } catch { return $null }
}

function Invoke-BridgeJson {
    param([Parameter(Mandatory)][string]$Name, [hashtable]$Arguments = @{})
    $t = Invoke-Bridge -Name $Name -Arguments $Arguments
    $o = ConvertFrom-BridgeJson $t
    if ($null -eq $o) { throw "$Name did not return JSON: $t" }
    return $o
}

function Test-BridgeUp {
    try {
        $body = '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}'
        $r = Invoke-RestMethod -Uri $script:Endpoint -Method Post -ContentType 'application/json' -Body $body -TimeoutSec 5
        return $r.result.serverInfo.version
    } catch { return $null }
}

Export-ModuleMember -Function Invoke-Bridge, ConvertFrom-BridgeJson, Invoke-BridgeJson, Test-BridgeUp
