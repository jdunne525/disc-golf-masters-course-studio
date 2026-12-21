<#
.SYNOPSIS
Runs the whole GlideLine -> Course Studio chain for one .dgcourse document
(plans/glideline-any-course-import.md, Phase 5).

.DESCRIPTION
Stages, each reported as it runs:
  1. validate   the Studio document (version, holes, items, terrain, layouts)
  2. assets     vendor/resolve the Studio asset store, then copy Studio's public assets and
                regenerate the scene data into the Unity project (ImportGlideLineAssets.cjs)
  3. trees      export Studio's own tree meshes (optional; needs the GlideLine dev servers)
  4. unity      build the scene and scene.bundle with the Unity editor in batchmode
  5. course     generate the loader-format course JSON + provenance (gen-course-json.cjs)
  6. verify     run both validators against the document and the generated data

Honest boundary: a stage whose toolchain is missing prints the documented hand-off command and
continues when it can - the data files and course JSON are still produced and reported - and
stops only when the asset import itself cannot run. Unity or the tree harness being unavailable
never fails silently; the builder falls back to its classic tree look and the script prints what
to run later.

.EXAMPLE
powershell -File Tools\ImportStudioCourse.ps1 -DocumentPath 'maps\The Canyons at Dellwood-...json' -BaseCourse MinokaSprings -CourseId Dellwood
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$DocumentPath,
    # The game course whose runtime layout the imported holes are placed over (MinokaSprings, CanonPark, ...).
    [string]$BaseCourse = 'MinokaSprings',
    # Course id: the GameObject prefix, the Assets/ folder and the scene name. Default: a slug of the document name.
    [string]$CourseId = '',
    # The GlideLine Studio checkout (asset source and, for tree export, the dev server root).
    [string]$StudioRoot = 'G:\work\git\GlideLine',
    # Vendored Studio asset store root (VendorStudioAssets.ps1 writes <StoreRoot>\<version>).
    [string]$StoreRoot = '',
    # Unity project the scene is built in. Defaults to the existing thunder-unity sandbox project.
    [string]$UnityProject = '',
    # Where the loader course JSONs and provenance.json are written.
    [string]$OutputDir = '',
    # Studio tree export and the Unity build are optional; pass to force-skip them.
    [switch]$SkipTreeExport,
    [switch]$SkipUnityBuild
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if (-not $StoreRoot) { $StoreRoot = Join-Path $repo '_sandbox\studio-assets' }
if (-not $UnityProject) { $UnityProject = Join-Path $repo '_sandbox\thunder-unity' }

$docFull = [IO.Path]::GetFullPath((Resolve-Path -LiteralPath $DocumentPath).Path)
if (-not $CourseId) {
    $base = [IO.Path]::GetFileNameWithoutExtension($docFull)
    $CourseId = ($base.ToLower() -replace '[^a-z0-9]+', '').Substring(0, [Math]::Min(24, ($base.ToLower() -replace '[^a-z0-9]+', '').Length))
    if (-not $CourseId) { $CourseId = 'ImportedCourse' }
}
if (-not $OutputDir) { $OutputDir = Join-Path $repo ('_sandbox\' + $CourseId.ToLower() + '-courses') }
if (-not (Test-Path -LiteralPath $UnityProject -PathType Container)) {
    throw "Unity project $UnityProject not found; create one with the Unity scene-build setup or pass -UnityProject."
}
$UnityExe = 'C:\Program Files\Unity\Hub\Editor\6000.3.27f1\Editor\Unity.exe'

$stage = 0
function Report([string]$Name, [string]$State, [string]$Detail) {
    Write-Host ("[{0}/6] {1,-8} {2} {3}" -f $script:stage, $Name, $State, $Detail)
}

# ---- 1. Validate the document ----
$stage = 1
try { $doc = Get-Content -LiteralPath $docFull -Raw | ConvertFrom-Json }
catch { throw "The document is not readable JSON: $($_.Exception.Message)" }
$problems = @()
if ([int]$doc.version -ne 1) { $problems += "unsupported Studio document version '$($doc.version)' (this toolchain reads version 1)" }
if (-not $doc.holes -or @($doc.holes).Count -lt 1) { $problems += 'the document has no holes' }
if (-not $doc.items) { $problems += 'the document has no items' }
if (-not $doc.terrainHeights) { $problems += 'the document has no terrainHeights' }
if (-not $doc.canvas -or -not $doc.gridSize) { $problems += 'the document has no canvas/gridSize' }
if (-not $doc.layouts -or @($doc.layouts).Count -lt 1) { $problems += 'the document has no layouts' }
if ($problems.Count) { throw ("Document probe failed: " + ($problems -join '; ') + ".") }
Report 'validate' 'ok' "$([IO.Path]::GetFileName($docFull)): $(@($doc.holes).Count) holes, $(@($doc.layouts).Count) layouts, course id '$CourseId'"

# ---- 2. Assets: store + data ----
$stage = 2
$studioVersion = ''
try { $studioVersion = [string](Get-Content -LiteralPath (Join-Path $StudioRoot 'package.json') -Raw | ConvertFrom-Json).version } catch { $studioVersion = '' }
if (-not (Test-Path -LiteralPath (Join-Path $StudioRoot 'public') -PathType Container)) {
    throw "No GlideLine checkout at $StudioRoot; the asset stage needs one (pass -StudioRoot)."
}
$storeVersionRoot = Join-Path $StoreRoot $studioVersion
if (-not (Test-Path -LiteralPath (Join-Path $storeVersionRoot 'manifest.json') -PathType Leaf)) {
    Write-Host "Vendoring the Studio asset store (version '$studioVersion')..."
    & (Join-Path $PSScriptRoot 'VendorStudioAssets.ps1') -StudioRoot $StudioRoot -StoreRoot $StoreRoot
}
$assetsDir = Join-Path $UnityProject 'Assets'
& node (Join-Path $PSScriptRoot 'ImportGlideLineAssets.cjs') $StudioRoot $assetsDir $docFull --store $StoreRoot $CourseId
if ($LASTEXITCODE -ne 0) { throw "Asset import failed with exit code $LASTEXITCODE." }
Report 'assets' 'ok' "Studio $studioVersion; data regenerated into $assetsDir\Data"

# ---- 3. Studio tree export (optional) ----
$stage = 3
if ($SkipTreeExport) {
    Report 'trees' 'skipped' '-SkipTreeExport; the builder uses its classic tree look-alikes'
} else {
    $exportScript = Join-Path $PSScriptRoot 'ExportStudioTrees\run-export.cjs'
    $canExport = (Test-Path -LiteralPath (Join-Path $StudioRoot 'node_modules\playwright') -PathType Container)
    if ($canExport) {
        Write-Host 'Exporting Studio tree meshes (needs the GlideLine vite dev server on 5199 and serve-doc on 8791)...'
        & node $exportScript --doc $docFull --unity $UnityProject --glideline $StudioRoot
        if ($LASTEXITCODE -ne 0) {
            Report 'trees' 'hand-off' "export failed (exit $LASTEXITCODE); start 'npx vite --port 5199 --strictPort' in the Studio repo and 'node Tools\ExportStudioTrees\serve-doc.cjs', then re-run"
        } else {
            Report 'trees' 'ok' 'Studio tree meshes exported'
        }
    } else {
        Report 'trees' 'hand-off' "no Studio node_modules at $StudioRoot; run 'npm install' there, then: node Tools\ExportStudioTrees\run-export.cjs --doc `"$docFull`" --unity `"$UnityProject`""
    }
}

# ---- 4. Unity scene build (optional) ----
$bundlePath = ''
$stage = 4
if ($SkipUnityBuild) {
    Report 'unity' 'skipped' '-SkipUnityBuild'
} elseif (-not (Test-Path -LiteralPath $UnityExe -PathType Leaf)) {
    Report 'unity' 'hand-off' "no Unity 6000.3.27f1 at $UnityExe; run: `"$UnityExe`" -batchmode -nographics -projectPath `"$UnityProject`" -executeMethod ThunderHollowBuilder.Run -quit"
} else {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'UnitySceneBuild\ThunderHollowBuilder.cs'), (Join-Path $PSScriptRoot 'UnitySceneBuild\StudioTreeKit.cs') -Destination (Join-Path $UnityProject 'Assets\Editor') -Force
    $unityLog = Join-Path $env:TEMP ('dgm-studio-course-build-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.log')
    Write-Host "Building the scene with Unity (log: $unityLog)..."
    $unityProcess = Start-Process -FilePath $UnityExe -ArgumentList @('-batchmode', '-nographics', '-projectPath', $UnityProject, '-executeMethod', 'ThunderHollowBuilder.Run', '-logFile', $unityLog, '-quit') -Wait -PassThru
    if ($unityProcess.ExitCode -ne 0 -or -not (Select-String -Path $unityLog -Pattern 'BUILD COMPLETE' -Quiet -ErrorAction SilentlyContinue)) {
        throw "Unity build failed (exit $($unityProcess.ExitCode)); see $unityLog"
    }
    $bundlePath = Join-Path $UnityProject 'build\scene'
    Report 'unity' 'ok' "scene + bundle built ($([Math]::Round((Get-Item $bundlePath).Length / 1KB)) KB bundle)"
}

# ---- 5. Course JSONs ----
$stage = 5
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$courseArgs = @((Join-Path $PSScriptRoot 'UnitySceneBuild\gen-course-json.cjs'), $docFull, '--base-course', $BaseCourse, '--out', $OutputDir, '--scene-id', $CourseId)
& node @courseArgs
if ($LASTEXITCODE -ne 0) { throw "Course JSON generation failed with exit code $LASTEXITCODE." }
$provenance = Get-Content -LiteralPath (Join-Path $OutputDir 'provenance.json') -Raw | ConvertFrom-Json
# The runtime surface plan ships beside the scene bundle: the map's painted areas and path/road
# lines in world metres, which the loader's surface bridge classifies ground contacts with
# (Runtime/ImportedSurfaceSupport.cs).
$surfacesManifest = Join-Path $OutputDir 'surfaces-manifest.json'
$surfacesDetail = 'not written (no generated scene data)'
$groundJson = Join-Path $assetsDir 'Data\ground.json'
if (Test-Path -LiteralPath $groundJson) {
    & node (Join-Path $PSScriptRoot 'ExportSurfacesManifest.cjs') $groundJson $surfacesManifest
    if ($LASTEXITCODE -ne 0) { throw "Surface manifest export failed with exit code $LASTEXITCODE." }
    $surfacesDetail = "surfaces-manifest.json in $OutputDir"
}
Report 'course' 'ok' "$(@($provenance.files).Count) course JSON file(s) in $OutputDir; $surfacesDetail"

# ---- 6. Validators ----
$stage = 6
$dataDir = Join-Path $assetsDir 'Data'
foreach ($entry in @($provenance.files)) {
    $courseFile = Join-Path $OutputDir $entry.file
    # The layout each record was generated from decides its tee/pin pairing (Dellwood's Blue
    # layout places one pad, White eighteen); the validator checks exactly that set.
    $holesCheck = & node (Join-Path $PSScriptRoot 'VerifyGlideLineHoles.cjs') $docFull $courseFile (Join-Path $dataDir 'trees.json') --layout $entry.layoutId
    if ($LASTEXITCODE -ne 0) { throw "Hole validation failed for $($entry.courseId): `n$holesCheck" }
    Report 'verify' 'ok' "$($entry.courseId) (layout $($entry.layoutId)) holes match the document"
    if ($bundlePath) {
        $treeDump = Join-Path $UnityProject 'build\tree-dump.json'
        $worldCheck = & node (Join-Path $PSScriptRoot 'VerifyWorldMapping.cjs') $docFull (Join-Path $dataDir 'trees.json') (Join-Path $dataDir 'holes.json') (Join-Path $dataDir 'scenery.json') $courseFile 'x'
        if ($LASTEXITCODE -ne 0) { throw "World-mapping validation failed for $($entry.courseId): `n$worldCheck" }
        Report 'verify' 'ok' "$($entry.courseId) world mapping matches (mirror x)"
    }
}

Write-Host ''
Write-Host "Import complete for '$CourseId' (base course $BaseCourse)."
if ($bundlePath) {
    Write-Host "Next: copy $bundlePath to <plugin-data-folder>\Maps\<course-id>-map\scene.bundle (beside it, the trees manifest and, when it was written, $surfacesManifest), then package with"
    Write-Host "  Tools\New-CourseModPackage.ps1 -CoursePath <course>.json -PluginDirectory <plugin-data-folder> -IncludeImportedAssets -AssetPermissionReference <url>"
} else {
    Write-Host "Next: build the scene bundle (Unity stage), then place it under <plugin-data-folder>\Maps (with the trees manifest and $surfacesManifest when present) and package with Tools\New-CourseModPackage.ps1."
}