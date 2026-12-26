<#
DisableDebugSettings.ps1 - put the loader and the TechDisc harness back to normal play.

Debug sessions are marker-driven: a small .txt file beside the loader dll switches a diagnostic on, and
the TechDisc cfg holds the harness keys that press the menus and ask for a throw. Nothing about a
round changes while those files are absent, so clearing them is how a debugging run ends. This script
removes the debug markers and restores the harness keys; it never deletes `course-library.txt` (that is
the course library selector, not a debug switch) and never touches Courses/, Maps/ or CourseEditor/.

  powershell -ExecutionPolicy Bypass -File Tools/DisableDebugSettings.ps1
  powershell -ExecutionPolicy Bypass -File Tools/DisableDebugSettings.ps1 -PluginDirectory "C:\Games\DiscGolfMasters_TechDiscMod\BepInEx\plugins\CustomCourseLoader"
  powershell -ExecutionPolicy Bypass -File Tools/DisableDebugSettings.ps1 -DryRun

The game rewrites its cfg on exit, so the config keys are refused while Disc Golf Masters is running;
close it first (by name, `taskkill /IM "Disc Golf Masters.exe"`, never by a wildcard image name), or
pass -ForceKeys to write them anyway.
#>
param(
    [string] $GameRoot = 'C:\Games\DiscGolfMasters_TechDiscMod',
    [string] $PluginDirectory = '',
    [string] $ConfigPath = '',
    [switch] $DryRun,
    [switch] $ForceKeys
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot

if (-not $PluginDirectory) { $PluginDirectory = Join-Path $GameRoot 'BepInEx\plugins\CustomCourseLoader' }
if (-not $ConfigPath) { $ConfigPath = Join-Path $GameRoot 'BepInEx\config\com.techdisc.input.cfg' }
if (-not (Test-Path -LiteralPath $PluginDirectory)) { throw "no loader folder at $PluginDirectory" }

# Every marker beside the loader that turns a diagnostic on. `course-library.txt` is deliberately absent:
# it names the course library and is what normal play reads.
$debugMarkers = @(
    'autostart.txt',
    'debug-view.txt',
    'debug-teleport.txt',
    'debug-water-sheet.txt',
    'debug-water-lit.txt',
    'debug-no-water-render.txt',
    'debug-flight-profile.txt',
    'debug-no-tree-colliders.txt'
)

# The harness keys the debug driver sets; these are the values normal play uses.
$normalKeys = @{
    EnableUIDriver      = 'false'
    EnableDebugControls = 'false'
    MeasurementAutoRun  = 'false'
    AutoRunCourseCard   = '"Driving Range"'
    AutoThrow           = 'true'
}

function Test-GameRunning {
    return [bool](Get-Process -Name 'Disc Golf Masters' -ErrorAction SilentlyContinue)
}

$removed = 0
foreach ($name in $debugMarkers) {
    $path = Join-Path $PluginDirectory $name
    if (-not (Test-Path -LiteralPath $path)) { continue }
    if ($DryRun) { Write-Host "would remove $path"; continue }
    Remove-Item -LiteralPath $path -Force
    Write-Host "removed $path"
    $removed = $removed + 1
}
$kept = Get-ChildItem -LiteralPath $PluginDirectory -Filter '*.txt' -ErrorAction SilentlyContinue | ForEach-Object { $_.Name }
Write-Host ("debug markers removed: $removed; left beside the loader: " + $(if ($kept) { ($kept -join ', ') } else { 'none' }))

if (-not (Test-Path -LiteralPath $ConfigPath)) { Write-Host "no TechDisc cfg at $ConfigPath; nothing to restore there"; exit 0 }
if ((Test-GameRunning) -and -not $ForceKeys) {
    throw "Disc Golf Masters is running and rewrites its cfg on exit; close the game first, or pass -ForceKeys."
}

$lines = [IO.File]::ReadAllLines($ConfigPath)
$changed = 0
for ($i = 0; $i -lt $lines.Count; $i++) {
    foreach ($key in $normalKeys.Keys) {
        $prefix = $key + ' = '
        if ($lines[$i].StartsWith($prefix)) {
            $next = $prefix + $normalKeys[$key]
            if ($lines[$i] -ne $next) { $lines[$i] = $next; $changed = $changed + 1; Write-Host ("set " + $next) }
        }
    }
}
if (-not $DryRun) { [IO.File]::WriteAllLines($ConfigPath, $lines) }
Write-Host ("TechDisc harness keys restored to normal play: $changed written in $ConfigPath")
Write-Host "Normal play state: no autostart, no debug markers, no UI driver, no debug controls, no auto-run."
