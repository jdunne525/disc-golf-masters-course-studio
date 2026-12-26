<#
InstallImportedMapFiles.ps1 - put a Unity scene build and its manifests beside an already-installed
imported course, backing up what is there first.

The live course library (C:\Games\DiscGolfMasters_Courses by default) is player data. This script never
touches Courses/ and never removes a file: every file it replaces is copied to -BackupDirectory first,
and a file whose source is missing or empty is refused rather than written.

  powershell -ExecutionPolicy Bypass -File Tools/InstallImportedMapFiles.ps1 `
    -CourseId dellwood-disc-golf-disc-golf-course `
    -UnityBuildDir _sandbox\thunder-unity\build `
    -DataDir _sandbox\thunder-unity\Assets\Data `
    -BackupDirectory C:\Games\DiscGolfMasters_Courses\_debug-backups-2026-12-26-shorepad
#>
param(
    [Parameter(Mandatory = $true)][string] $CourseId,
    [string] $Library = 'C:\Games\DiscGolfMasters_Courses',
    [string] $UnityBuildDir = '_sandbox\thunder-unity\build',
    [string] $DataDir = '_sandbox\thunder-unity\Assets\Data',
    [string] $BackupDirectory = '',
    [string[]] $Files = @('scene.bundle', 'water-manifest.json', 'shader-variants.json', 'trees-manifest.json')
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot

$mapDir = Join-Path $Library ('Maps\' + $CourseId + '-map')
if (-not (Test-Path -LiteralPath $mapDir)) { throw "no map folder for '$CourseId' at $mapDir; import the course first" }

if ($BackupDirectory) {
    New-Item -ItemType Directory -Force -Path $BackupDirectory | Out-Null
    foreach ($name in $Files) {
        $live = Join-Path $mapDir $name
        if (Test-Path -LiteralPath $live) {
            Copy-Item -LiteralPath $live -Destination (Join-Path $BackupDirectory $name) -Force
        }
    }
    Write-Host "backed up $($Files.Count) file(s) to $BackupDirectory"
}

foreach ($name in $Files) {
    $source = Join-Path $UnityBuildDir $name
    # Unity writes the built scene as build/scene; the library names it scene.bundle.
    if (-not (Test-Path -LiteralPath $source) -and $name -eq 'scene.bundle') { $source = Join-Path $UnityBuildDir 'scene' }
    if (-not (Test-Path -LiteralPath $source)) { $source = Join-Path $DataDir $name }
    if (-not (Test-Path -LiteralPath $source)) { throw "no source for $name under $UnityBuildDir or $DataDir" }
    $item = Get-Item -LiteralPath $source
    if ($item.Length -le 0) { throw "$name is empty ($source); refusing to install" }
    $temp = Join-Path $mapDir ($name + '.tmp')
    Copy-Item -LiteralPath $source -Destination $temp -Force
    Move-Item -LiteralPath $temp -Destination (Join-Path $mapDir $name) -Force
    Write-Host ("installed " + $name + " " + (Get-Item -LiteralPath (Join-Path $mapDir $name)).Length + " bytes")
}
