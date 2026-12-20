# Combat AI test runner. Needs RimWorld running with the bridge in debug mode (Development mode on and the mod setting
# "Allow debug tools" on), and the test colony save named in scenarios.json.
#
#   .\Run-CombatTests.ps1                       # every scenario
#   .\Run-CombatTests.ps1 -Only melee_rush,manhunters -Repeat 3
#
# Each scenario: load the base save, reset the combat AI settings, run the setup calls, start the recorder, let the game
# run in short steps until the fight is over (or the time limit), then check the report against the scenario's rules.
# Results go to results/<timestamp>/ (one JSON per run plus summary.md).

param(
    [string[]]$Only,
    [int]$Repeat = 1,
    [string]$ScenarioFile = (Join-Path $PSScriptRoot 'scenarios.json'),
    [string]$OutDir = (Join-Path $PSScriptRoot ('results\' + (Get-Date -Format 'yyyy-MM-dd_HHmm')))
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'Bridge.psm1') -Force

$spec = Get-Content $ScenarioFile -Raw | ConvertFrom-Json
$version = Test-BridgeUp
if (-not $version) { throw 'The bridge is not answering on localhost:9790. Start RimWorld first.' }
New-Item -ItemType Directory -Force $OutDir | Out-Null
Write-Host "Bridge $version. Results in $OutDir"

function Wait-Playing {
    param([int]$TimeoutSec = 180)
    $t0 = Get-Date
    while (((Get-Date) - $t0).TotalSeconds -lt $TimeoutSec) {
        Start-Sleep -Seconds 3
        try { $s = Invoke-BridgeJson get_game_state } catch { continue }
        if ($s.program_state -eq 'Playing') { Start-Sleep -Seconds 2; return $s }
    }
    throw "The game did not reach Playing within $TimeoutSec s."
}

# Colonists in a fixed order (by id), with their positions, for {{pawnN}} placeholders.
function Get-Pawns {
    $r = Invoke-BridgeJson find_things @{ kind = 'pawns'; faction = 'colony'; limit = 50 }
    $rows = @($r.results | Where-Object { $_.status -eq 'colonist' } | Sort-Object { [int]$_.id })
    # Labels read "Name, Title"; the bridge's pawn arguments want the name.
    foreach ($row in $rows) { $row | Add-Member -NotePropertyName name -NotePropertyValue (($row.label -split ',')[0].Trim()) -Force }
    return $rows
}

# {{pawn1}} -> name, {{pawn1.x}} / {{pawn1.z}} -> position, {{pawn1.x+30}} -> position plus an offset (clamped to the map).
function Expand-Value {
    param($Value, $Pawns, $MapSize)
    if ($Value -isnot [string]) { return $Value }
    $whole = [regex]::Match($Value, '^\{\{pawn(\d+)\.(x|z)([+-]\d+)?\}\}$')
    if ($whole.Success) {
        $p = $Pawns[[int]$whole.Groups[1].Value - 1]
        $v = [int]$p.($whole.Groups[2].Value)
        if ($whole.Groups[3].Success) { $v += [int]$whole.Groups[3].Value }
        $max = if ($whole.Groups[2].Value -eq 'x') { $MapSize[0] } else { $MapSize[1] }
        return [Math]::Max(1, [Math]::Min($max - 2, $v))
    }
    return [regex]::Replace($Value, '\{\{pawn(\d+)\}\}', { param($m) $Pawns[[int]$m.Groups[1].Value - 1].name })
}

function Expand-Args {
    param($ArgObj, $Pawns, $MapSize)
    $h = @{}
    if ($null -eq $ArgObj) { return $h }
    foreach ($prop in $ArgObj.PSObject.Properties) { $h[$prop.Name] = Expand-Value $prop.Value $Pawns $MapSize }
    return $h
}

# Path like "ours_summary.dead", "postures", "ours[name={{pawn1}}].roles_seen", "ours[*].actions_seen".
function Get-PathValues {
    param($Obj, [string]$Path)
    $cur = @($Obj)
    foreach ($seg in $Path.Split('.')) {
        $m = [regex]::Match($seg, '^(\w+)(?:\[(.+)\])?$')
        $name = $m.Groups[1].Value
        $next = @()
        foreach ($c in $cur) {
            if ($null -eq $c) { continue }
            $v = $c.$name
            if ($m.Groups[2].Success) {
                $f = $m.Groups[2].Value
                if ($f -eq '*') { $next += @($v) }
                else { $k, $want = $f.Split('=', 2); $next += @($v | Where-Object { "$($_.$k)" -eq $want }) }
            } else { $next += , $v }
        }
        $cur = $next
    }
    return $cur
}

function Test-Check {
    param($Report, $Check, $Pawns, $MapSize)
    $path = Expand-Value $Check.path $Pawns $MapSize
    $want = Expand-Value $Check.value $Pawns $MapSize
    $vals = @(Get-PathValues $Report $path)
    $flat = @($vals | ForEach-Object { $_ })
    switch ($Check.op) {
        'eq'       { $ok = ($flat.Count -gt 0 -and "$($flat[0])" -eq "$want") }
        'ne'       { $ok = ($flat.Count -gt 0 -and "$($flat[0])" -ne "$want") }
        'le'       { $ok = ($flat.Count -gt 0 -and [double]$flat[0] -le [double]$want) }
        'ge'       { $ok = ($flat.Count -gt 0 -and [double]$flat[0] -ge [double]$want) }
        'lt'       { $ok = ($flat.Count -gt 0 -and [double]$flat[0] -lt [double]$want) }
        'gt'       { $ok = ($flat.Count -gt 0 -and [double]$flat[0] -gt [double]$want) }
        'contains' { $ok = [bool]($flat | Where-Object { "$_" -like "*$want*" }) }
        'not_contains' { $ok = -not [bool]($flat | Where-Object { "$_" -like "*$want*" }) }
        'any_of'   { $ok = [bool]($flat | Where-Object { $v = "$_"; @($want -split '\|') | Where-Object { $v -like "*$_*" } }) }
        default    { throw "Unknown check op $($Check.op)" }
    }
    $shown = ($flat | Select-Object -First 6) -join ', '
    return [pscustomobject]@{ ok = $ok; desc = $Check.desc; detail = "$path $($Check.op) $want (got: $shown)" }
}

$defaults = $spec.defaults
$scenarios = @($spec.scenarios | Where-Object { -not $Only -or $Only -contains $_.name })
if ($scenarios.Count -eq 0) { throw "No scenario matches: $($Only -join ', ')" }
$summary = @()

foreach ($sc in $scenarios) {
    for ($run = 1; $run -le $Repeat; $run++) {
        $label = if ($Repeat -gt 1) { "$($sc.name)#$run" } else { $sc.name }
        Write-Host "`n=== $label : $($sc.description)"
        $save = if ($sc.base_save) { $sc.base_save } else { $defaults.base_save }
        $errorText = $null; $report = $null; $checks = @(); $during = @()
        try {
            Invoke-Bridge load_game @{ name = $save } | Out-Null
            $state = Wait-Playing
            Invoke-Bridge set_time @{ speed = 'paused' } | Out-Null
            $mapSize = @(250, 250)
            if ($state.map_size) { $mapSize = @($state.map_size -split '\D+' | Where-Object { $_ } | ForEach-Object { [int]$_ }) }
            $pawns = Get-Pawns

            # Reset the AI to known settings, then the scenario's own.
            $cfg = Expand-Args $defaults.config $pawns $mapSize
            foreach ($p in (Expand-Args $sc.config $pawns $mapSize).GetEnumerator()) { $cfg[$p.Key] = $p.Value }
            Invoke-Bridge combat_config $cfg | Out-Null

            foreach ($step in @($sc.setup)) {
                if ($null -eq $step) { continue }
                $out = Invoke-Bridge $step.tool (Expand-Args $step.args $pawns $mapSize)
                Write-Host "  setup $($step.tool): $(($out -split "`n")[0].Substring(0, [Math]::Min(160, ($out -split "`n")[0].Length)))"
            }
            Invoke-Bridge combat_test_record @{ action = 'start'; label = $label } | Out-Null

            $limit = if ($sc.max_game_seconds) { [double]$sc.max_game_seconds } else { [double]$defaults.max_game_seconds }
            $speed = if ($sc.speed) { $sc.speed } else { $defaults.speed }
            $step = if ($sc.step_hours) { [double]$sc.step_hours } else { [double]$defaults.step_hours }
            $pending = [System.Collections.ArrayList]@($sc.during | Where-Object { $_ })
            $doneSince = $null
            while ($true) {
                Invoke-Bridge play_for @{ hours = $step; speed = $speed; stop_on_events = $false; max_real_seconds = 60 } -TimeoutSec 90 | Out-Null
                $report = Invoke-BridgeJson combat_test_record @{ action = 'report' }
                foreach ($d in @($pending)) {
                    if ([double]$report.elapsed_s -ge [double]$d.at_s) {
                        $out = Invoke-Bridge $d.tool (Expand-Args $d.args $pawns $mapSize)
                        $during += "$($report.elapsed_s)s $($d.tool): $out"
                        Write-Host "  at $($report.elapsed_s)s $($d.tool): $(($out -split "`n")[0])"
                        $pending.Remove($d)
                    }
                }
                Write-Host ("  {0,6}s  {1,-10} hostiles {2,2}  ours down {3} dead {4}  worst {5} ms" -f $report.elapsed_s, $report.engagement,
                    $report.active_hostiles, $report.ours_summary.downed, $report.ours_summary.dead, $report.perf.worst_ms)
                # Keep running a little after the fight so rescue and release can finish.
                if ($report.done -and $null -eq $doneSince) { $doneSince = [double]$report.elapsed_s }
                $tail = if ($sc.after_done_seconds) { [double]$sc.after_done_seconds } else { [double]$defaults.after_done_seconds }
                if ($null -ne $doneSince -and [double]$report.elapsed_s -ge $doneSince + $tail) { break }
                if ([double]$report.elapsed_s -ge $limit) { break }
            }
            $report = Invoke-BridgeJson combat_test_record @{ action = 'stop' }
            try { $status = Invoke-BridgeJson get_combat_status @{ detail = $true } } catch { $status = $null }

            $all = @($defaults.checks) + @($sc.checks) | Where-Object { $_ }
            foreach ($c in $all) { $checks += Test-Check $report $c $pawns $mapSize }
        } catch {
            $errorText = $_.Exception.Message
            Write-Host "  ERROR: $errorText" -ForegroundColor Red
        }

        $passed = (-not $errorText) -and ($checks.Count -gt 0) -and -not ($checks | Where-Object { -not $_.ok })
        foreach ($c in $checks) { Write-Host ("  [{0}] {1}  -- {2}" -f ($(if ($c.ok) { 'ok' } else { 'FAIL' })), $c.desc, $c.detail) -ForegroundColor $(if ($c.ok) { 'Green' } else { 'Yellow' }) }
        $file = Join-Path $OutDir (($label -replace '[^\w#-]', '_') + '.json')
        [ordered]@{ scenario = $sc.name; run = $run; passed = $passed; error = $errorText; checks = $checks; during = $during; report = $report; final_status = $status } |
            ConvertTo-Json -Depth 12 | Set-Content -Encoding utf8 $file
        $summary += [pscustomobject]@{
            scenario = $label; passed = $passed
            time_s = $report.elapsed_s; postures = (@($report.postures) | ForEach-Object { ($_ -split ' ')[1] } | Select-Object -Unique) -join '>'
            ours = "dead $($report.ours_summary.dead), down $($report.ours_summary.downed)"
            enemies = "dead $($report.enemies.dead), down $($report.enemies.downed), fled $($report.enemies.fleeing + $report.enemies.left_map), left $($report.enemies.still_fighting)"
            worst_ms = $report.perf.worst_ms; failed = (($checks | Where-Object { -not $_.ok } | ForEach-Object { $_.desc }) + @($errorText) | Where-Object { $_ }) -join '; '
        }
    }
}

$md = @("# Combat AI test run $(Split-Path $OutDir -Leaf) (bridge $version)", '',
    '| Scenario | Result | Game s | Postures | Ours | Enemies | Worst ms | Failed checks |', '|---|---|---|---|---|---|---|---|')
foreach ($s in $summary) {
    $md += "| $($s.scenario) | $(if ($s.passed) { 'pass' } else { '**FAIL**' }) | $($s.time_s) | $($s.postures) | $($s.ours) | $($s.enemies) | $($s.worst_ms) | $($s.failed) |"
}
$md | Set-Content -Encoding utf8 (Join-Path $OutDir 'summary.md')
$summary | Format-Table -AutoSize
