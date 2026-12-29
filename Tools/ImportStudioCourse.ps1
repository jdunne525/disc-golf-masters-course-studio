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
    # The loader course id written into the JSON (and the Maps/<id>-map folder the bundle goes
    # to). Default: the same slug of the document name. Set it to build a second copy of a
    # document under its own id - a pipeline test that must not touch the installed course.
    [string]$Id = '',

    # A Tools/CourseLayouts.cjs layout file: per-hole tee/pin selections kept across a map
    # re-import, so a course's layout setup survives importing a newer version of its document.
    [string]$LayoutFile = '',

    # The name the game shows. The document's own name carries whatever its author typed
    # ("Dellwood Disc Golf Disc Golf Course"), so this overrides it without editing the document.
    [string]$CourseName = '',
    # The GlideLine Studio checkout (asset source and, for tree export, the dev server root).
    [string]$StudioRoot = 'G:\work\git\GlideLine',
    # Vendored Studio asset store root (VendorStudioAssets.ps1 writes <StoreRoot>\<version>).
    [string]$StoreRoot = '',
    # Unity project the scene is built in. Defaults to the existing thunder-unity sandbox project.
    [string]$UnityProject = '',
    # Unity editor used for the batch build. Default: the version the project itself names
    # (ProjectSettings/ProjectVersion.txt), looked for under C:\UnityEditors and the Unity Hub.
    [string]$UnityExe = '',
    # Where the loader course JSONs and provenance.json are written.
    [string]$OutputDir = '',
    # How far below the game's water-anchor plane hole 2's water sits (ft). The Manager's
    # Import page sets it; the default 5 ft lands the sheet at -4 ft. The same value reaches
    # the data stage, the course JSON and the hole check, so all three agree on one datum.
    [double]$WaterDrop = 5,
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
if (-not $UnityExe) {
    # The sandbox project moves with the editor it was last opened in; build with the version
    # its ProjectVersion.txt names instead of a pinned one that may not match its packages.
    $versionFile = Join-Path $UnityProject 'ProjectSettings\ProjectVersion.txt'
    $editorVersion = ''
    if (Test-Path -LiteralPath $versionFile -PathType Leaf) {
        $line = Get-Content -LiteralPath $versionFile | Select-String -Pattern 'm_EditorVersion:' | Select-Object -First 1
        if ($line) { $editorVersion = ($line.Line -split ':', 2)[1].Trim() }
    }
    foreach ($root in @('C:\UnityEditors', 'C:\Program Files\Unity\Hub\Editor')) {
        $candidate = if ($editorVersion) { Join-Path $root "$editorVersion\Editor\Unity.exe" } else { '' }
        if ($candidate -and (Test-Path -LiteralPath $candidate -PathType Leaf)) { $UnityExe = $candidate; break }
    }
}
if (-not $UnityExe) { $UnityExe = 'C:\Program Files\Unity\Hub\Editor\6000.3.27f1\Editor\Unity.exe' }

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

# The hole plan, when one is given: which Studio hole each game hole plays, with its tee, pin and par,
# and how many holes the course plays. Read here so a broken plan stops this stage with its own words
# instead of failing deeper in the generators.
$layoutFileFull = ''
if (-not [string]::IsNullOrWhiteSpace($LayoutFile)) {
    if (-not (Test-Path -LiteralPath $LayoutFile -PathType Leaf)) { throw "No hole plan file at -LayoutFile '$LayoutFile'." }
    $layoutFileFull = [IO.Path]::GetFullPath($LayoutFile)
    try { $plan = Get-Content -LiteralPath $layoutFileFull -Raw | ConvertFrom-Json } catch { throw "Could not parse the hole plan '$layoutFileFull': $($_.Exception.Message)" }
    $planLayouts = @($plan.layouts)
    if (-not $planLayouts) { throw "The hole plan '$layoutFileFull' names no layout." }
    if ([int]$plan.schemaVersion -lt 2) {
        Write-Host "The hole plan is schemaVersion $([int]$plan.schemaVersion), which names no Studio hole: the document's own hole order stays the course."
    } else {
        $planCount = [int]$planLayouts[0].holeCount
        $planCountNote = if ($planCount) { "$planCount holes" } else { "the document's own hole count" }
        Report 'validate' 'ok' "hole plan $([IO.Path]::GetFileName($layoutFileFull)): $(@($planLayouts).Count) layout(s), $planCountNote"
    }
}

# ---- 2. Studio tree export ----
# The export is what makes an imported course look like the Studio document it came from:
# the classic look-alikes the builder falls back to are flat crowns on bare cylinders whose
# materials point at textures the export is the one that copies into the project, and the
# measured/woods trees of a real forest area only exist in it. It runs BEFORE the data stage,
# because gen-unity-data appends the manifest's trees to trees.json one-to-one and the builder
# refuses a manifest and a trees.json that disagree. The two dev servers it needs (the GlideLine
# vite dev server on 5199 and serve-doc.cjs on 8791) are started here when nothing answers on
# their ports and stopped again afterwards when this script started them.
$stage = 2
if ($SkipTreeExport) {
    Report 'trees' 'skipped' '-SkipTreeExport; the builder uses its classic tree look-alikes, which do NOT match a course built with Studio trees'
} else {
    $exportScript = Join-Path $PSScriptRoot 'ExportStudioTrees\run-export.cjs'
    $canExport = (Test-Path -LiteralPath (Join-Path $StudioRoot 'node_modules\playwright') -PathType Container)
    if (-not $canExport) {
        Report 'trees' 'hand-off' "no Studio node_modules at $StudioRoot; run 'npm install' there, then: node Tools\ExportStudioTrees\run-export.cjs --doc `"$docFull`" --unity `"$UnityProject`""
    } else {
        # A port in LISTEN is not a server that answers: a vite shutting down keeps its socket
        # for a moment, so readiness is an HTTP answer, the way the export page reaches it.
        function Wait-Server([string]$Url, [int]$Tries) {
            for ($i = 0; $i -lt $Tries; $i++) {
                try {
                    Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 2 -ErrorAction Stop | Out-Null
                    return $true
                } catch { Start-Sleep -Milliseconds 500 }
            }
            return $false
        }
        $mine = @()
        $ready = $true
        foreach ($spec in @(
            @{ Port = 5199; Name = 'vite dev server'; Url = 'http://localhost:5199/export-trees.html' },
            @{ Port = 8791; Name = 'serve-doc'; Url = 'http://127.0.0.1:8791/__doc.json' }
        )) {
            if (-not (Get-NetTCPConnection -LocalPort $spec.Port -State Listen -ErrorAction SilentlyContinue)) {
                $proc = if ($spec.Port -eq 5199) {
                    Start-Process -FilePath 'cmd.exe' -ArgumentList '/c', 'npx', 'vite', '--port', '5199', '--strictPort' `
                        -WorkingDirectory $StudioRoot -WindowStyle Hidden -PassThru
                } else {
                    # The document path carries spaces and parentheses; quote it or node reads a
                    # truncated path and exits before the port ever listens.
                    Start-Process -FilePath 'node' -ArgumentList ('"' + (Join-Path $PSScriptRoot 'ExportStudioTrees\serve-doc.cjs') + '"'), ('"' + $docFull + '"') `
                        -WindowStyle Hidden -PassThru
                }
                $mine += $proc
            }
            if (-not (Wait-Server $spec.Url 60)) {
                $ready = $false
                Report 'trees' 'hand-off' "$($spec.Name) did not answer on port $($spec.Port) within 30 s; start it yourself and re-run"
            }
        }
        if ($ready) {
            Write-Host 'Exporting Studio tree meshes (the dev servers are up or were started here)...'
            & node $exportScript --doc $docFull --unity $UnityProject --glideline $StudioRoot
            if ($LASTEXITCODE -ne 0) {
                Report 'trees' 'hand-off' "export failed (exit $LASTEXITCODE); the servers this run started are stopped - start 'npx vite --port 5199 --strictPort' in the Studio repo and 'node Tools\ExportStudioTrees\serve-doc.cjs', then re-run"
            } else {
                Report 'trees' 'ok' 'Studio tree meshes exported'
            }
        }
        foreach ($proc in $mine) {
            # The vite entry is a cmd.exe wrapper; killing only its pid leaves npx and node
            # listening, so take the whole tree.
            try { & taskkill.exe /F /T /PID $proc.Id 2>$null | Out-Null } catch { }
            try { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue } catch { }
        }
    }
}

# ---- 3. Assets: store + data ----
$stage = 3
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
# The scene's tee furniture and fairway grass follow the plan, so a course trimmed to nine holes gets
# nine pads and nine corridors rather than the document's eighteen.
$assetArgs = @((Join-Path $PSScriptRoot 'ImportGlideLineAssets.cjs'), $StudioRoot, $assetsDir, $docFull, '--store', $StoreRoot, $CourseId)
if ($layoutFileFull) { $assetArgs += @('--layout-file', $layoutFileFull) }
$assetArgs += @('--water-drop', $WaterDrop)
& node @assetArgs
if ($LASTEXITCODE -ne 0) { throw "Asset import failed with exit code $LASTEXITCODE." }
$planNote = if ($layoutFileFull) { ", hole plan $([IO.Path]::GetFileName($layoutFileFull))" } else { '' }
Report 'assets' 'ok' "Studio $studioVersion; data regenerated into $assetsDir\Data$planNote"


# ---- 4. Unity scene build (optional) ----
$bundlePath = ''
$stage = 4
if ($SkipUnityBuild) {
    Report 'unity' 'skipped' '-SkipUnityBuild'
} elseif (-not (Test-Path -LiteralPath $UnityExe -PathType Leaf)) {
    Report 'unity' 'hand-off' "no Unity editor at $UnityExe; run: `"$UnityExe`" -batchmode -nographics -projectPath `"$UnityProject`" -executeMethod ThunderHollowBuilder.Run -quit"
} else {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'UnitySceneBuild\ThunderHollowBuilder.cs'), (Join-Path $PSScriptRoot 'UnitySceneBuild\StudioTreeKit.cs'), (Join-Path $PSScriptRoot 'UnitySceneBuild\MagentaObjectProbe.cs') -Destination (Join-Path $UnityProject 'Assets\Editor') -Force
    $unityLog = Join-Path $env:TEMP ('dgm-studio-course-build-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.log')
    Write-Host "Building the scene with Unity (log: $unityLog)..."
    $unityProcess = Start-Process -FilePath $UnityExe -ArgumentList @('-batchmode', '-nographics', '-projectPath', $UnityProject, '-executeMethod', 'ThunderHollowBuilder.Run', '-logFile', $unityLog, '-quit') -Wait -PassThru
    if ($unityProcess.ExitCode -ne 0 -or -not (Select-String -Path $unityLog -Pattern 'BUILD COMPLETE' -Quiet -ErrorAction SilentlyContinue)) {
        throw "Unity build failed (exit $($unityProcess.ExitCode)); see $unityLog"
    }
    $bundlePath = Join-Path $UnityProject 'build\scene'
    # The water manifest is built beside the bundle: stage it into the output folder next to the
    # course JSON so the install step always copies the fresh one. A stale manifest left in the
    # library makes the loader register water OB from outlines that no longer match the bundle
    # (the river with no OB in it), so never install a leftover copy.
    $waterManifestSource = Join-Path $UnityProject 'build\water-manifest.json'
    # The pinned shader combinations are written beside the bundle too: the loader compares every
    # imported material against them and names a card Unity has to draw in magenta. Stage the fresh
    # one so a leftover list from an older build cannot cover materials the new bundle dropped.
    $shaderVariantsSource = Join-Path $UnityProject 'build\shader-variants.json'
    if (Test-Path -LiteralPath $shaderVariantsSource -PathType Leaf) {
        New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
        Copy-Item -LiteralPath $shaderVariantsSource -Destination (Join-Path $OutputDir 'shader-variants.json') -Force
    }
    if (Test-Path -LiteralPath $waterManifestSource -PathType Leaf) {
        New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
        Copy-Item -LiteralPath $waterManifestSource -Destination (Join-Path $OutputDir 'water-manifest.json') -Force
        $variantNote = if (Test-Path -LiteralPath (Join-Path $OutputDir 'shader-variants.json')) { ', shader-variants.json staged' } else { '' }
        Report 'unity' 'ok' "scene + bundle built ($([Math]::Round((Get-Item $bundlePath).Length / 1KB)) KB bundle); water-manifest.json staged in $OutputDir$variantNote"
    } else {
        Report 'unity' 'ok' "scene + bundle built ($([Math]::Round((Get-Item $bundlePath).Length / 1KB)) KB bundle) (no water-manifest.json written)"
    }
}

# ---- 5. Course JSONs ----
$stage = 5
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$courseArgs = @((Join-Path $PSScriptRoot 'UnitySceneBuild\gen-course-json.cjs'), $docFull, '--base-course', $BaseCourse, '--out', $OutputDir, '--scene-id', $CourseId, '--water-drop', $WaterDrop)
if ($Id) { $courseArgs += @('--id', $Id) }
if ($layoutFileFull) { $courseArgs += @('--layout-file', $layoutFileFull) }
if ($CourseName) { $courseArgs += @('--name', $CourseName) }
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
    # A merged multi-layout course carries a `layouts` array over its base (active-layout) holes;
    # the validator checks the base and every variant. A --split-layouts record is checked for the
    # one layout it was generated from (Dellwood's Blue layout places one pad, White eighteen).
    $verifyArgs = @((Join-Path $PSScriptRoot 'VerifyGlideLineHoles.cjs'), $docFull, $courseFile, (Join-Path $dataDir 'trees.json'), '--water-drop', $WaterDrop)
    if (-not $entry.baseLayoutId) { $verifyArgs += @('--layout', $entry.layoutId) }
    # The plan is part of what is checked: the played hole set and its order, and each game hole's tee,
    # basket and par against the Studio hole the plan names.
    if ($layoutFileFull) { $verifyArgs += @('--layout-file', $layoutFileFull) }
    $holesCheck = & node @verifyArgs
    if ($LASTEXITCODE -ne 0) { throw "Hole validation failed for $($entry.courseId): `n$holesCheck" }
    $layoutNote = if ($entry.baseLayoutId) { "layouts $(@($entry.layouts).Count)" } else { "layout $($entry.layoutId)" }
    Report 'verify' 'ok' "$($entry.courseId) ($layoutNote) holes match the document"
    # The plan travels with the built output: it is what a rebuild of the same document lands on, and
    # provenance.json names the file it came from.
    if ($layoutFileFull) { Copy-Item -LiteralPath $layoutFileFull -Destination (Join-Path $OutputDir 'hole-plan.json') -Force }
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
    Write-Host "Next: copy $bundlePath to <plugin-data-folder>\Maps\<course-id>-map\scene.bundle (beside it, the trees manifest, $surfacesManifest and the fresh water-manifest.json and shader-variants.json staged in $OutputDir), then package with"
    Write-Host "  Tools\New-CourseModPackage.ps1 -CoursePath <course>.json -PluginDirectory <plugin-data-folder> -IncludeImportedAssets -AssetPermissionReference <url>"
} else {
    Write-Host "Next: build the scene bundle (Unity stage), then place it under <plugin-data-folder>\Maps (with the trees manifest, $surfacesManifest and the fresh water-manifest.json and shader-variants.json when present) and package with Tools\New-CourseModPackage.ps1."
}