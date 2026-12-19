<#
.SYNOPSIS
Vendors GlideLine Studio's public/ asset allowlist into a versioned Studio asset store
(plans/glideline-any-course-import.md, Phase 1).

.DESCRIPTION
The store is the creator-side, course-independent half of the import: the ground/building/sky
scans, sign graphics, tree-part atlases, looks, rock scans, ez models and the license texts Studio
publishes, copied byte for byte into <StoreRoot>\<studio-version>\public plus a manifest.json with
the source repo/commit and a SHA-256 per file. Players never download it; only the creator
toolchain builds from it. Nothing here is ever committed to the Course Studio repository - the
default store root lives under the git-ignored _sandbox folder.

The file allowlist mirrors Tools/ImportGlideLineAssets.cjs, plus the parts/trees-* atlases and the
looks/ folder the plan adds, and the AGPL text and Studio's own notices travel verbatim.

.EXAMPLE
powershell -File Tools\VendorStudioAssets.ps1 -StudioRoot 'G:\work\git\GlideLine'
#>
[CmdletBinding()]
param(
    [string]$StudioRoot = 'G:\work\git\GlideLine',
    # Store root; the version folder is created inside it. Defaults to the git-ignored sandbox so
    # a local creator run never lands next to tracked files. The creator installer passes the
    # course library's studio-assets folder instead.
    [string]$StoreRoot = '',
    [switch]$Force
)
$ErrorActionPreference = 'Stop'
$hashShim = @((Join-Path $PSScriptRoot 'FileHashShim.ps1'), (Join-Path $PSScriptRoot 'Tools\FileHashShim.ps1')) |
    Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if ($hashShim) { . $hashShim }

if ([string]::IsNullOrWhiteSpace($StoreRoot)) {
    $StoreRoot = Join-Path (Split-Path -Parent $PSScriptRoot) '_sandbox\studio-assets'
}
$studioFull = [IO.Path]::GetFullPath((Resolve-Path -LiteralPath $StudioRoot).Path)
$publicRoot = Join-Path $studioFull 'public'
if (-not (Test-Path -LiteralPath $publicRoot -PathType Container)) { throw "No public/ folder under $studioFull; pass -StudioRoot <GlideLine checkout>." }

# Studio version: the checkout's own package version, with the commit as a fallback identity.
$studioVersion = ''
$packageJsonPath = Join-Path $studioFull 'package.json'
if (Test-Path -LiteralPath $packageJsonPath -PathType Leaf) {
    try { $studioVersion = [string](Get-Content -LiteralPath $packageJsonPath -Raw | ConvertFrom-Json).version } catch { $studioVersion = '' }
}
$sourceCommit = ''
$gitHead = Join-Path $studioFull '.git\HEAD'
if (-not $sourceCommit -and (Test-Path -LiteralPath $gitHead -PathType Leaf)) {
    $headText = (Get-Content -LiteralPath $gitHead -TotalCount 1) | ForEach-Object { $_.Trim() }
    if ($headText -match '^ref:\s+(.+)$') {
        $refPath = Join-Path $studioFull ('.git\' + $Matches[1])
        if (Test-Path -LiteralPath $refPath -PathType Leaf) { $sourceCommit = (Get-Content -LiteralPath $refPath -TotalCount 1).Trim() }
    } elseif ($headText -match '^[0-9a-fA-F]{7,40}$') { $sourceCommit = $headText }
}
if (-not $studioVersion) { $studioVersion = if ($sourceCommit) { $sourceCommit.Substring(0, [Math]::Min(12, $sourceCommit.Length)) } else { 'unknown' } }

$storeVersionRoot = [IO.Path]::GetFullPath((Join-Path $StoreRoot $studioVersion))
if ((Test-Path -LiteralPath $storeVersionRoot) -and -not $Force) {
    throw "Studio asset store $storeVersionRoot already exists; pass -Force to re-vendor it."
}

# The single-file allowlist: Studio's public/ path -> the name ImportGlideLineAssets.cjs copies
# into the Unity project. Kept in the same order and spelling as that script's FILES table.
$FileAllowlist = [ordered]@{
    'ground/color.jpg'            = 'ground-color.jpg'
    'ground/normal.jpg'           = 'ground-normal.jpg'
    'ground/color-rock.jpg'       = 'ground-color-rock.jpg'
    'ground/normal-rock.jpg'      = 'ground-normal-rock.jpg'
    'buildings/board.jpg'         = 'bld-board.jpg'
    'buildings/brick.jpg'         = 'bld-brick.jpg'
    'buildings/clay.jpg'          = 'bld-clay.jpg'
    'buildings/lap.jpg'           = 'bld-lap.jpg'
    'buildings/metal.jpg'         = 'bld-metal.jpg'
    'buildings/roofmetal.jpg'     = 'bld-roofmetal.jpg'
    'buildings/shakes.jpg'        = 'bld-shakes.jpg'
    'buildings/shingles.jpg'      = 'bld-shingles.jpg'
    'buildings/slate.jpg'         = 'bld-slate.jpg'
    'buildings/stone.jpg'         = 'bld-stone.jpg'
    'buildings/stucco.jpg'        = 'bld-stucco.jpg'
    'signs/classic.jpg'           = 'sign-classic.jpg'
    'signs/fieldguide.jpg'        = 'sign-fieldguide.jpg'
    'signs/openview.jpg'          = 'sign-openview.jpg'
    'signs/trailhead.jpg'         = 'sign-trailhead.jpg'
    'sky/midday-2k.jpg'         = 'sky-midday.jpg'
    'backdrop/forest.jpg'         = 'backdrop-forest.jpg'
    'backdrop/forest-soft.jpg'    = 'backdrop-forest-soft.jpg'
    'parts/fence/chainlink.png'   = 'fence-chainlink.png'
}

$copied = [System.Collections.Generic.List[object]]::new()
$missing = [System.Collections.Generic.List[string]]::new()
function Add-VendoredFile([string]$RelativePath) {
    $source = Join-Path $publicRoot ($RelativePath.Replace('/', [IO.Path]::DirectorySeparatorChar))
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { $script:missing.Add($RelativePath); return }
    if ((Get-Item -LiteralPath $source -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Refusing to vendor a linked file: $source" }
    $target = Join-Path $storeVersionRoot ('public\' + $RelativePath.Replace('/', [IO.Path]::DirectorySeparatorChar))
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
    Copy-Item -LiteralPath $source -Destination $target
    $script:copied.Add([ordered]@{
        path = 'public/' + $RelativePath.Replace('/', '/')
        sha256 = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant()
        bytes = (Get-Item -LiteralPath $target).Length
    })
}

foreach ($relative in $FileAllowlist.Keys) { Add-VendoredFile $relative }

# Whole folders the plan adds or that keep Studio's names: the parts/trees-* atlases, looks/,
# the rock scans with their SOURCES.md, and the ez models with their LICENSE.txt.
foreach ($folder in @('parts', 'looks', 'rocks', 'ez')) {
    $source = Join-Path $publicRoot $folder
    if (-not (Test-Path -LiteralPath $source -PathType Container)) { continue }
    Get-ChildItem -LiteralPath $source -Recurse -File | ForEach-Object {
        $relative = $_.FullName.Substring($publicRoot.Length).TrimStart([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
        if ($folder -eq 'parts' -and $_.Name -notmatch '^trees-.*\.(jpg|jpeg|png)$') { return }
        if ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Refusing to vendor a linked file: $($_.FullName)" }
        Add-VendoredFile ($relative.Replace('\', '/'))
    }
}

# License bookkeeping travels verbatim: the AGPL text and Studio's own notices.
foreach ($license in @('LICENSE', 'public/ez/LICENSE.txt', 'public/ground/SOURCES.md', 'public/rocks/SOURCES.md')) {
    $source = Join-Path $studioFull ($license.Replace('/', [IO.Path]::DirectorySeparatorChar))
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { continue }
    $target = Join-Path $storeVersionRoot ($license.Replace('/', [IO.Path]::DirectorySeparatorChar))
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
    Copy-Item -LiteralPath $source -Destination $target
}

$manifest = [ordered]@{
    schemaVersion   = 1
    studioVersion   = $studioVersion
    sourceRepo      = $studioFull
    sourceCommit    = $sourceCommit
    vendoredBy      = 'Tools/VendorStudioAssets.ps1'
    vendoredAt      = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTH:mm:ssZ')
    license         = 'AGPL-3.0 (GlideLine Studio); see LICENSE, public/ez/LICENSE.txt and the SOURCES.md files, copied verbatim beside this manifest'
    files           = $copied.ToArray()
}
[IO.File]::WriteAllText((Join-Path $storeVersionRoot 'manifest.json'), ($manifest | ConvertTo-Json -Depth 8), [Text.UTF8Encoding]::new($false))

Write-Host "Vendored Studio $studioVersion into $storeVersionRoot"
Write-Host "Files: $($copied.Count); missing from the checkout: $($missing.Count)"
if ($missing.Count) { Write-Host ('Missing: ' + ($missing -join ', ')) }