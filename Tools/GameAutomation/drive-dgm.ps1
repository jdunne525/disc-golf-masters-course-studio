<#
  drive-dgm.ps1 - launch Disc Golf Masters and load a specific custom course
  directly, through the loader's autostart gate. No model reads any picture:
  screenshots are parsed offline by dialog-detect.py (pixel fractions), and
  every other decision is made from the game's own log.

  Flow (measured 2026-12-30, Knoch Knolls):
    1. Kill any running game. Set the mouse ONCE, to the top-left
       corner of the screen, BEFORE launching - the mouse is never
       moved after launch, so navigation cannot depend on where it
       was left. Back up
       the TechDisc cfg and the loader markers, then stage autostart.txt
       for the course (and debug-water-sheet.txt probe lines when
       -Probes is given).
    2. Rotate LogOutput.log, launch through Steam (never the exe
       directly), and poll the log until the game loads
       ("frame loop running"). Poll captures every second: the
       modification dialog appears a few seconds after load and can
       reappear, so press Escape whenever dialog-detect.py says it is
       up, then check once more - only then navigate.
    3. Up x5, Enter - straight, with short gaps between presses. That
       opens the course list; the custom courses take a few seconds to
       load. Wait for the green surround of the selected card
       (dialog-detect.py --green) - navigating before it lands on a
       still-building list.
    4. Up x5, Down x5, Enter. The solo controller binds and the
       autostart gate starts the named course directly instead of
       picking a card. If the dialog reappears during this wait,
       Escape it.
    5. Once the gate has started the round, press nothing. Poll the
       log for "Spawned player on hole" (up to -SpawnWaitSec, default
       300 s), then wait for the water-probe answers if probes were
       asked for. Print the evidence lines, then close the game
       (unless -KeepGame) and restore every backed-up file.

    powershell -NoProfile -ExecutionPolicy Bypass -File drive-dgm.ps1 `
      -CourseId knoch-knolls-park-disc-golf-course `
      -Probes "200 330,260 390,120 250"

  -CourseId may be a course id or name, and "course-id#layout-id" for a
  specific layout (see autostart.txt in Services/CourseRegistry.Selection.cs).
  -Probes are scene-metre "x z" pairs, comma-separated; they go into
  debug-water-sheet.txt as `probe x z` lines, so the loader answers each
  with the ground under it and the height of every water sheet reaching it.
  -DryRun prints the plan and touches nothing.

  What this proves: the course registered, the gate swapped/started it,
  the round spawned, and (with probes) the sheet heights the physics
  sees. What it does not prove: that the water looks right on screen.
  Read the probe lines; do not infer appearance from them.
#>
param(
    [string]$CourseId = '',
    [string]$DeployRoot = 'C:\Games\DiscGolfMasters_TechDiscMod',
    [int]$SpawnWaitSec = 300,
    [string]$Probes = '',
    [switch]$KeepGame,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$ProcessName = 'Disc Golf Masters'
$LogPath = Join-Path $DeployRoot 'BepInEx\LogOutput.log'
$PluginDir = Join-Path $DeployRoot 'BepInEx\plugins\CustomCourseLoader'
$CfgPath = Join-Path $DeployRoot 'BepInEx\config\com.techdisc.input.cfg'
$SendKey = Join-Path $PSScriptRoot 'send-key.ps1'
$Capture = Join-Path $PSScriptRoot 'capture.ps1'
$SetMouse = Join-Path $PSScriptRoot 'set-mouse.ps1'
$Detect = Join-Path $PSScriptRoot 'dialog-detect.py'
$Stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$TempDir = Join-Path $env:TEMP "dgm-drive-$Stamp"
$FramePath = Join-Path $TempDir 'frame.png'

function Test-GameRunning {
    return [bool](Get-Process -Name $ProcessName -ErrorAction SilentlyContinue)
}

function Stop-Game {
    if (Test-GameRunning) {
        Write-Host "stopping the game..."
        taskkill /F /IM "$ProcessName.exe" | Out-Null
        for ($i = 0; $i -lt 15; $i++) {
            if (-not (Test-GameRunning)) { return }
            Start-Sleep -Seconds 1
        }
        Write-Host "WARN: game still running after 15 s" -ForegroundColor Yellow
    }
}

function Wait-LogPattern {
    param([string[]]$Patterns, [int]$Seconds, [string]$What)
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $deadline) {
        if (Test-Path $LogPath) {
            foreach ($p in $Patterns) {
                if (Select-String -LiteralPath $LogPath -Pattern $p -SimpleMatch -ErrorAction SilentlyContinue) {
                    Write-Host "log: '$What' seen ('$p')"
                    return $true
                }
            }
        }
        Start-Sleep -Seconds 1
    }
    Write-Host "WARN: '$What' not seen in $Seconds s" -ForegroundColor Yellow
    return $false
}

function Send-Key {
    param([string]$Combo)
    try {
        $out = powershell -NoProfile -ExecutionPolicy Bypass -File $SendKey -ProcessName $ProcessName -Combo $Combo 2>&1 | Out-String
        Write-Host "key '$Combo' -> $out"
    } catch {
        Write-Host "WARN: key '$Combo' failed: $($_.Exception.Message)" -ForegroundColor Yellow
    }
}

# One send-key process for the whole run of keys: each separate
# invocation recompiles Add-Type, which is what made navigation slow.
function Send-Sequence {
    param([string]$Keys)
    try {
        $out = powershell -NoProfile -ExecutionPolicy Bypass -File $SendKey -ProcessName $ProcessName -Sequence $Keys -KeyGapMs 100 2>&1 | Out-String
        Write-Host "sequence '$Keys' -> $out"
    } catch {
        Write-Host "WARN: sequence '$Keys' failed: $($_.Exception.Message)" -ForegroundColor Yellow
    }
}

# Capture one frame and ask the offline pixel parser whether the dialog
# is on screen. Returns $true only when the parser says DIALOG.
function DialogPresent {
    try {
        New-Item -ItemType Directory -Force -Path $TempDir | Out-Null
        powershell -NoProfile -ExecutionPolicy Bypass -File $Capture -ProcessName $ProcessName -Out $FramePath -MaxWidth 0 | Out-Null
        $result = python $Detect $FramePath
        Write-Host "dialog check: $result"
        return ($LASTEXITCODE -eq 0)
    } catch {
        Write-Host "WARN: dialog check failed: $($_.Exception.Message)" -ForegroundColor Yellow
        return $false
    }
}

# The dialog appears a few seconds after load. Poll captures until it
# has appeared and been dismissed - the first clear check after an
# Escape ends the poll immediately, so there is no delay before
# navigating. If it never appears in 6 polls, proceed anyway.
function DismissDialogs {
    $seen = $false
    for ($i = 1; $i -le 6; $i++) {
        if (DialogPresent) {
            $seen = $true
            Write-Host "dismissing dialog with Escape"
            Send-Key 'esc'
            Start-Sleep -Milliseconds 100
            if (-not (DialogPresent)) { Write-Host "dialog confirmed clear"; return }
        } else {
            Start-Sleep -Seconds 1
        }
    }
    if ($seen) {
        Write-Host "dismissing dialog again with Escape"
        Send-Key 'esc'
        Start-Sleep -Milliseconds 100
        if (DialogPresent) { Write-Host "WARN: dialog still present after extra check" -ForegroundColor Yellow }
    }
    Write-Host "dialog confirmed clear (seen=$seen)"
}

# Wait for the green surround of the selected card: the course list
# has finished loading. Poll captures every second; Escape any dialog
# that pops up meanwhile. Returns $true when the surround appears.
function Wait-GreenSurround {
    param([int]$Seconds)
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $deadline) {
        if (DialogPresent) {
            Write-Host "dismissing dialog during green wait with Escape"
            Send-Key 'esc'
            Start-Sleep -Milliseconds 100
            continue
        }
        $green = python $Detect $FramePath --green
        Write-Host "green check: $green"
        if ($LASTEXITCODE -eq 0) { Write-Host "green surround present - course list finished loading"; return $true }
        Start-Sleep -Seconds 1
    }
    Write-Host "WARN: green surround not seen in $Seconds s" -ForegroundColor Yellow
    return $false
}

# ---- validate before touching anything -----------------------------------------
if (-not (Test-Path $DeployRoot)) { throw "deploy root not found: $DeployRoot" }
if (-not (Test-Path $PluginDir)) { throw "loader folder not found: $PluginDir" }
foreach ($f in @($SendKey, $Capture, $SetMouse, $Detect)) {
    if (-not (Test-Path $f)) { throw "automation script not found: $f" }
}
if (-not $DryRun -and -not $CourseId) { throw "-CourseId is required (or use -DryRun)" }

$probeLines = @()
if ($Probes) {
    foreach ($pair in $Probes.Split(',')) {
        $pair = $pair.Trim()
        if ($pair) { $probeLines += "probe $pair" }
    }
}

Write-Host "plan: course='$CourseId' deploy='$DeployRoot' log='$LogPath'"
Write-Host "plan: mouse top-left once, before launch; dialog poll+Escape; Up x5, Enter; wait green surround; Up x5, Down x5, Enter; spawn wait ${SpawnWaitSec}s; probes=$($probeLines.Count); KeepGame=$KeepGame; DryRun=$DryRun"
if ($DryRun) { exit 0 }

# ---- back up, then stage --------------------------------------------------------
$backup = @{ }
$backup.cfg = $null; $backup.autostart = $null; $backup.waterSheet = $null
New-Item -ItemType Directory -Force -Path $TempDir | Out-Null
if (Test-Path $CfgPath) {
    $backup.cfg = Join-Path $TempDir 'com.techdisc.input.cfg'
    Copy-Item $CfgPath $backup.cfg
}
$autostartPath = Join-Path $PluginDir 'autostart.txt'
if (Test-Path $autostartPath) {
    $backup.autostart = Join-Path $TempDir 'autostart.txt'
    Copy-Item $autostartPath $backup.autostart
}
$waterSheetPath = Join-Path $PluginDir 'debug-water-sheet.txt'
if (Test-Path $waterSheetPath) {
    $backup.waterSheet = Join-Path $TempDir 'debug-water-sheet.txt'
    Copy-Item $waterSheetPath $backup.waterSheet
}

$restored = $false
function Restore-Backups {
    if ($restored) { return }
    $script:restored = $true
    try {
        if ($backup.cfg) { Copy-Item $backup.cfg $CfgPath -Force }
        if ($backup.autostart) { Copy-Item $backup.autostart $autostartPath -Force }
        elseif (Test-Path $autostartPath) { Remove-Item $autostartPath -Force }
        if ($backup.waterSheet) { Copy-Item $backup.waterSheet $waterSheetPath -Force }
        elseif (Test-Path $waterSheetPath) { Remove-Item $waterSheetPath -Force }
        Write-Host "backups restored"
    } catch {
        Write-Host "WARN: restoring backups failed: $($_.Exception.Message)" -ForegroundColor Yellow
    }
}

try {
    Stop-Game
    # The one mouse move of the run: top-left corner, before launch.
    # The mouse is never moved after launch.
    powershell -NoProfile -ExecutionPolicy Bypass -File $SetMouse -TopLeft | Out-Host
    Set-Content -LiteralPath $autostartPath -Value $CourseId -Encoding ascii
    if ($probeLines.Count -gt 0) {
        Set-Content -LiteralPath $waterSheetPath -Value ($probeLines -join "`n") -Encoding ascii
    } elseif (Test-Path $waterSheetPath) {
        Remove-Item $waterSheetPath -Force
    }
    Write-Host "staged autostart.txt='$CourseId'"
    if ($probeLines.Count -gt 0) { Write-Host "staged $($probeLines.Count) water probes" }

    if (Test-Path $LogPath) {
        $rotated = Join-Path (Split-Path $LogPath) "LogOutput-$Stamp.log"
        Move-Item $LogPath $rotated
        Write-Host "rotated old log to $rotated"
    }

    Start-Process 'steam://run/2819400'
    Write-Host "launched through Steam..."

    $loaded = Wait-LogPattern @('frame loop running', 'Chainloader startup complete') 120 'game load'
    if (-not $loaded) { throw "game did not load within 120 s" }
    DismissDialogs

    # Straight into solo: Up x5, Enter, then wait for the course list
    # to finish loading (custom courses take a few seconds).
    Send-Sequence 'up,up,up,up,up,enter'
    $listReady = Wait-GreenSurround 20
    if (-not $listReady) { Write-Host "WARN: green surround not seen; continuing to Up/Down/Enter anyway" -ForegroundColor Yellow }

    # Up x5, Down x5, Enter: the solo controller binds and the
    # autostart gate starts the named course directly.
    Send-Sequence 'up,up,up,up,up,down,down,down,down,down,enter'
    $started = Wait-LogPattern @('Autostart gate: starting', 'Spawned player on hole') 20 'autostart'
    if (-not $started) {
        Write-Host "retrying Up/Down/Enter once"
        Send-Sequence 'up,up,up,up,up,down,down,down,down,down,enter'
        $started = Wait-LogPattern @('Autostart gate: starting', 'Spawned player on hole') 20 'autostart (retry)'
    }
    if (-not $started) { Write-Host "WARN: no autostart after Up/Down/Enter; waiting for a spawn anyway" -ForegroundColor Yellow }

    # The round load is long: poll the log, press nothing.
    $spawned = Wait-LogPattern @('Spawned player on hole') $SpawnWaitSec 'player spawn'
    if ($probeLines.Count -gt 0) {
        $need = $probeLines.Count
        $count = 0
        $deadline = (Get-Date).AddSeconds(30)
        while ((Get-Date) -lt $deadline) {
            if (Test-Path $LogPath) {
                $count = @(Select-String -LiteralPath $LogPath -Pattern 'debug-water-sheet: probe' -SimpleMatch -ErrorAction SilentlyContinue).Count
            }
            if ($count -ge $need) { Write-Host "log: $count/$need water probe answers"; break }
            Start-Sleep -Seconds 1
        }
        if ($count -lt $need) { Write-Host "WARN: only $count/$need water probe answers" -ForegroundColor Yellow }
    }
    if (-not $spawned) { Write-Host "WARN: no spawn line; evidence below may be a menu-only run" -ForegroundColor Yellow }
} catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
}

# ---- evidence, then close --------------------------------------------------------
if (Test-Path $LogPath) {
    Write-Host "--- evidence from LogOutput.log ---"
    Select-String -LiteralPath $LogPath -Pattern @(
        'Registered custom course', 'Parsed .* custom course', 'Autostart gate',
        'Placed hole', 'Spawned player', 'debug-water-sheet', 'water tiles',
        'game-water', 'Installed custom course patches', 'Chainloader startup complete'
    ) -SimpleMatch -ErrorAction SilentlyContinue |
        Select-Object -Last 40 |
        ForEach-Object { Write-Host $_.Line }
    Write-Host "--- errors ---"
    Select-String -LiteralPath $LogPath -Pattern @('Exception', 'Could not', 'Error') -SimpleMatch -ErrorAction SilentlyContinue |
        Select-Object -Last 10 |
        ForEach-Object { Write-Host $_.Line }
}

if (-not $KeepGame) {
    Stop-Game
    Restore-Backups
} else {
    Write-Host "leaving the game running (-KeepGame); markers left staged"
}
Write-Host "done"
