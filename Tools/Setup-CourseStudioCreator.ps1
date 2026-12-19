<#
.SYNOPSIS
Layers the GlideLine creator capability onto a Course Studio install
(plans/glideline-any-course-import.md, Phase 5 - the creator installer).

.DESCRIPTION
Players install the normal Course Studio runtime (Setup-CourseStudio.ps1 / the release archive):
no Unity, no Node toolchain, no Studio assets. This script is the separate, creator-side layer:

  - checks the Course Studio plugin folder is installed (and refuses to touch a missing one),
  - checks Node.js, which the Course Editor server already requires,
  - checks the Unity Editor 6000.3.27f1 the scene builder runs under. Unity is not
    redistributable, so this never bundles or downloads it: when the editor is missing it prints
    the official Unity Hub route and the hand-off mode still works (Tools\ImportStudioCourse.ps1
    produces data files and course JSONs without Unity),
  - vendors the GlideLine Studio asset store once per Studio version (Tools\VendorStudioAssets.ps1)
    when a Studio checkout is given,
  - writes a creator marker (creator-marker.json) beside the plugin so creator tooling and people
    can tell this install can build courses. The player runtime ignores it.

It changes nothing about player behaviour and never writes into the game folder beyond the marker
beside the plugin folder.

.EXAMPLE
powershell -File Tools\Setup-CourseStudioCreator.ps1 -PluginRoot 'C:\Games\DiscGolfMasters_TechDiscMod\BepInEx\plugins\CustomCourseLoader' -StudioRoot 'G:\work\git\GlideLine'
#>
[CmdletBinding()]
param(
    [string]$PluginRoot = '',
    [string]$StudioRoot = 'G:\work\git\GlideLine',
    [string]$StoreRoot = '',
    [switch]$Force
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if (-not $StoreRoot) { $StoreRoot = Join-Path $repo '_sandbox\studio-assets' }

# ---- Locate the plugin folder ----
if (-not $PluginRoot) {
    $pointerFile = Join-Path $repo 'loader-root.txt'
    if (Test-Path -LiteralPath $pointerFile -PathType Leaf) {
        $recorded = (Get-Content -LiteralPath $pointerFile -TotalCount 1).Trim()
        if ($recorded) {
            $candidate = Join-Path $recorded 'BepInEx\plugins\CustomCourseLoader'
            if (Test-Path -LiteralPath $candidate -PathType Container) { $PluginRoot = $candidate }
        }
    }
}
if (-not $PluginRoot) { throw 'Pass -PluginRoot <installed CustomCourseLoader folder>; no Course Studio install was found to extend.' }
$PluginRoot = [IO.Path]::GetFullPath((Resolve-Path -LiteralPath $PluginRoot).Path)
if (-not (Test-Path -LiteralPath (Join-Path $PluginRoot 'Courses') -PathType Container)) {
    throw "$PluginRoot does not look like a CustomCourseLoader install (no Courses folder). Install Course Studio first."
}

# ---- Checks ----
$node = Get-Command node -ErrorAction SilentlyContinue
if (-not $node) { Write-Host '[check] Node.js: MISSING - the Course Editor server and the generators need it; install Node 20+ and re-run.' }
else { Write-Host "[check] Node.js: $( (& node --version) )" }

$unityExe = 'C:\Program Files\Unity\Hub\Editor\6000.3.27f1\Editor\Unity.exe'
if (Test-Path -LiteralPath $unityExe -PathType Leaf) {
    Write-Host "[check] Unity 6000.3.27f1: $unityExe"
} else {
    Write-Host '[check] Unity 6000.3.27f1: MISSING - the scene builder needs it. Install it through the official Unity Hub'
    Write-Host '      (https://unity.com/download) into the default location, or pass the editor to ImportStudioCourse.ps1 once'
    Write-Host '      present. Hand-off mode works without Unity: data files and course JSONs still generate.'
}

# ---- Studio asset store ----
$studioVersion = ''
if (Test-Path -LiteralPath (Join-Path $StudioRoot 'public') -PathType Container) {
    try { $studioVersion = [string](Get-Content -LiteralPath (Join-Path $StudioRoot 'package.json') -Raw | ConvertFrom-Json).version } catch { $studioVersion = '' }
    $storeVersionRoot = Join-Path $StoreRoot $studioVersion
    if ((Test-Path -LiteralPath (Join-Path $storeVersionRoot 'manifest.json') -PathType Leaf) -and -not $Force) {
        Write-Host "[assets] Studio $studioVersion already vendored at $storeVersionRoot (-Force to re-vendor)"
    } elseif ((Test-Path -LiteralPath $storeVersionRoot -PathType Container) -and -not $Force) {
        Write-Host "[assets] $storeVersionRoot exists without a manifest; pass -Force to re-vendor over it."
    } else {
        Write-Host "[assets] Vendoring Studio $studioVersion into $StoreRoot ..."
        & (Join-Path $PSScriptRoot 'VendorStudioAssets.ps1') -StudioRoot $StudioRoot -StoreRoot $StoreRoot -Force
    }
} else {
    Write-Host "[assets] No GlideLine checkout at $StudioRoot; the asset store stays unbuilt (pass -StudioRoot)."
}

# ---- Creator marker ----
$marker = [ordered]@{
    schemaVersion = 1
    role          = 'creator'
    createdAt     = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTH:mm:ssZ')
    studioRoot    = if (Test-Path -LiteralPath $StudioRoot -PathType Container) { $StudioRoot } else { '' }
    studioVersion = $studioVersion
    assetStore    = $StoreRoot
    unityEditor   = if (Test-Path -LiteralPath $unityExe -PathType Leaf) { $unityExe } else { '' }
}
$markerPath = Join-Path $PluginRoot 'creator-marker.json'
if ((Test-Path -LiteralPath $markerPath -PathType Leaf) -and -not $Force) {
    Write-Host "Creator marker already present at $markerPath; pass -Force to refresh it."
} else {
    [IO.File]::WriteAllText($markerPath, ($marker | ConvertTo-Json -Depth 4), [Text.UTF8Encoding]::new($false))
    Write-Host "Creator marker written: $markerPath"
}

Write-Host ''
Write-Host 'Course Studio creator layer ready.'
Write-Host 'Import a Studio course with:'
Write-Host "  powershell -File Tools\ImportStudioCourse.ps1 -DocumentPath <course.dgcourse> -BaseCourse <game course> -CourseId <id>"