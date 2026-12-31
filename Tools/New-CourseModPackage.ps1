[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$CoursePath,
    [Parameter(Mandatory = $true)][string]$PluginDirectory,
    [Parameter(Mandatory = $true)][string]$OutputPath,
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$PackageVersion = '1.0.0',
    [string]$Author = '',
    [switch]$IncludeImportedAssets,
    [string]$AssetPermissionReference,
    # Extra loader-format course JSONs from the same Data folder - the additional Studio
    # layouts of one map file. They share the package's map bundles and install together with
    # -CoursePath as a multi-layout map file (manifest mapFileFormat 1).
    [string[]]$AdditionalCoursePaths = @(),
    # Map-file provenance (plans/glideline-any-course-import.md): recorded for attribution and
    # rebuilds, never loaded by the game.
    [string]$SourceStudioDocument = '',
    # The GlideLine document itself, packed under Maps/ beside its card and bundle so a course installed from the
    # zip can be edited and rebuilt without the original checkout. A filename alone is
    # recorded either way; the file travels only when its full path is given and it exists.
    [string]$StudioDocumentPath = '',
    [string]$AssetStoreVersion = '',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
# Get-FileHash is missing from some Windows PowerShell installs (this machine's among them); the shim
# is one definition for every tool here, and it defines itself only when the cmdlet is absent.
$hashShim = @((Join-Path $PSScriptRoot 'FileHashShim.ps1'), (Join-Path $PSScriptRoot 'Tools\FileHashShim.ps1')) |
    Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if ($hashShim) { . $hashShim }
$pluginRoot = [IO.Path]::GetFullPath((Resolve-Path -LiteralPath $PluginDirectory).Path).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
$dataRoot = [IO.Path]::GetFullPath((Join-Path $pluginRoot 'Data')).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
$mapsRoot = [IO.Path]::GetFullPath((Join-Path $pluginRoot 'Maps')).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
$dataPrefix = $dataRoot + [IO.Path]::DirectorySeparatorChar

function Resolve-CourseJsonPath([string]$Path) {
    $full = [IO.Path]::GetFullPath((Resolve-Path -LiteralPath $Path).Path)
    if (-not $full.StartsWith($dataPrefix, [StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetExtension($full) -ine '.json') {
        throw 'Course paths must be JSON files directly inside the selected plugin Data folder.'
    }
    if ((Get-Item -LiteralPath $full -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'Refusing to package a linked course JSON.'
    }
    return $full
}

$courseFullPath = Resolve-CourseJsonPath $CoursePath
try { $course = Get-Content -LiteralPath $courseFullPath -Raw | ConvertFrom-Json }
catch { throw "Could not parse course JSON: $($_.Exception.Message)" }
if ($course.id -isnot [string] -or $course.id -notmatch '^[A-Za-z0-9_-]{1,48}$') { throw 'Course ID must contain 1-48 ASCII letters, digits, underscores, or hyphens.' }
if ($course.name -isnot [string] -or [string]::IsNullOrWhiteSpace($course.name)) { throw 'Course name is missing.' }
if ($course.holes -isnot [array] -or $course.holes.Count -lt 1 -or $course.holes.Count -gt 18) { throw 'Course must contain between 1 and 18 holes.' }

# The additional Studio layouts of one map file: same validation, unique IDs, each installed as
# Data/<its own id>.json next to the primary course.
$courseEntries = @([pscustomobject]@{ Path = $courseFullPath; Course = $course })
$seenIds = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
[void]$seenIds.Add([string]$course.id)
foreach ($additionalPath in @($AdditionalCoursePaths | ForEach-Object { $_ -split ',' } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })) {
    $full = Resolve-CourseJsonPath $additionalPath
    try { $extra = Get-Content -LiteralPath $full -Raw | ConvertFrom-Json }
    catch { throw "Could not parse course JSON: $($_.Exception.Message)" }
    if ($extra.id -isnot [string] -or $extra.id -notmatch '^[A-Za-z0-9_-]{1,48}$') { throw 'Additional course ID must contain 1-48 ASCII letters, digits, underscores, or hyphens.' }
    if ($extra.name -isnot [string] -or [string]::IsNullOrWhiteSpace($extra.name)) { throw "Additional course '$($extra.id)' has no name." }
    if ($extra.holes -isnot [array] -or $extra.holes.Count -lt 1 -or $extra.holes.Count -gt 18) { throw "Additional course '$($extra.id)' must contain between 1 and 18 holes." }
    if (-not $seenIds.Add($extra.id)) { throw "Duplicate course ID in the package: $($extra.id)." }
    $courseEntries += [pscustomobject]@{ Path = $full; Course = $extra }
}

$imported = @($courseEntries | Where-Object { $null -ne $_.Course.mapScene }).Count -gt 0
if ($imported -and -not $IncludeImportedAssets) {
    throw 'This course references an imported map. Pass -IncludeImportedAssets and a permission source in -AssetPermissionReference only if you are allowed to redistribute those bundles.'
}
if ($imported -and [string]::IsNullOrWhiteSpace($AssetPermissionReference)) {
    throw 'Imported scene bundles require a permission source. Set -AssetPermissionReference to the source URL or written permission record.'
}
if (-not $imported -and $IncludeImportedAssets) { throw '-IncludeImportedAssets was set, but this course has no imported scene.' }

$packageManifest = Join-Path (Split-Path -Parent $PSScriptRoot) 'package-manifest.json'
$sourcePlugin = Join-Path (Split-Path -Parent $PSScriptRoot) 'Plugin.cs'
$requiredLoaderVersion = ''
if (Test-Path -LiteralPath $packageManifest -PathType Leaf) {
    $packageData = Get-Content -LiteralPath $packageManifest -Raw | ConvertFrom-Json
    $requiredLoaderVersion = [string]$packageData.pluginVersion
}
if (-not $requiredLoaderVersion -and (Test-Path -LiteralPath $sourcePlugin -PathType Leaf)) {
    $pluginVersionMatch = [regex]::Match((Get-Content -LiteralPath $sourcePlugin -Raw), 'PluginVersion\s*=\s*"([^"]+)"')
    if ($pluginVersionMatch.Success) { $requiredLoaderVersion = $pluginVersionMatch.Groups[1].Value }
}
if (-not $requiredLoaderVersion) { throw 'Could not determine the minimum Course Studio version from the source or release package.' }

$files = [System.Collections.Generic.Dictionary[string, object]]::new([StringComparer]::OrdinalIgnoreCase)
function Add-PackageFile([string]$RelativePath, [string]$SourcePath) {
    $normalized = $RelativePath.Replace('\', '/')
    $segments = $normalized.Split('/')
    if ([string]::IsNullOrWhiteSpace($normalized) -or $normalized.StartsWith('/') -or
        $segments -contains '' -or $segments -contains '.' -or $segments -contains '..') {
        throw "Unsafe package path: $RelativePath"
    }
    $fullSource = [IO.Path]::GetFullPath((Resolve-Path -LiteralPath $SourcePath).Path)
    if ((Get-Item -LiteralPath $fullSource -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Refusing to package a linked source file: $fullSource"
    }
    if (-not $files.ContainsKey($normalized)) { $files.Add($normalized, $fullSource) }
}
foreach ($entry in $courseEntries) {
    Add-PackageFile ("Data/" + [string]$entry.Course.id + '.json') $entry.Path
}
if (-not [string]::IsNullOrWhiteSpace($StudioDocumentPath) -and (Test-Path -LiteralPath $StudioDocumentPath -PathType Leaf)) {
    if ([IO.Path]::GetExtension($StudioDocumentPath).ToLowerInvariant() -ne '.json') { throw 'Studio document must be a .json file.' }
    Add-PackageFile ("Maps/" + [IO.Path]::GetFileName($StudioDocumentPath)) $StudioDocumentPath
}

$imageNames = [System.Collections.Generic.List[string]]::new()
foreach ($entry in $courseEntries) {
    foreach ($candidate in @($entry.Course.courseCardImage, $entry.Course.mapPreviewImage)) {
        if ($candidate -is [string] -and -not [string]::IsNullOrWhiteSpace($candidate)) { $imageNames.Add($candidate) }
    }
    # A course built from a document can hold its card beside the JSON as '<id>-card.png' without
    # naming it in courseCardImage (the preview/card step names it only when it runs). Ship that
    # conventional card when the JSON names no card, so a release zip does not drop the artwork
    # the library already holds.
    if ($entry.Course.courseCardImage -isnot [string] -or [string]::IsNullOrWhiteSpace([string]$entry.Course.courseCardImage)) {
        $conventional = [string]$entry.Course.id + '-card.png'
        if (Test-Path -LiteralPath (Join-Path $mapsRoot $conventional) -PathType Leaf) { $imageNames.Add($conventional) }
    }
    foreach ($hole in @($entry.Course.holes)) {
        if ($null -ne $hole -and $hole.cardImage -is [string] -and -not [string]::IsNullOrWhiteSpace($hole.cardImage)) { $imageNames.Add($hole.cardImage) }
    }
}
foreach ($imageName in ($imageNames | Sort-Object -Unique)) {
    if ([IO.Path]::GetFileName($imageName) -cne $imageName -or [IO.Path]::GetExtension($imageName) -ine '.png') {
        throw "Course image references must be safe PNG file names: $imageName"
    }
    $imagePath = Join-Path $mapsRoot $imageName
    if (-not (Test-Path -LiteralPath $imagePath -PathType Leaf)) { throw "Course image is missing: $imagePath" }
    Add-PackageFile ("Maps/" + $imageName) $imagePath
}

if ($imported) {
    $bundlePaths = @()
    foreach ($entry in $courseEntries) {
        if ($null -eq $entry.Course.mapScene) { continue }
        $bundlePaths += @($entry.Course.mapScene.bundlePath) + @($entry.Course.mapScene.dependencyBundlePaths)
    }
    foreach ($entry in $courseEntries) {
        $scene = $entry.Course.mapScene
        if ($null -eq $scene) { continue }
        if ([string]::IsNullOrWhiteSpace([string]$scene.scenePath) -or
            [IO.Path]::IsPathRooted([string]$scene.scenePath) -or
            -not ([string]$scene.scenePath).Replace('\', '/').EndsWith('.unity', [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Imported map scenePath must be a relative .unity asset path.'
        }
    }
    foreach ($bundlePath in ($bundlePaths | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) } | Sort-Object -Unique)) {
        $relative = ([string]$bundlePath).Replace('\', '/')
        $segments = $relative.Split('/')
        if (-not $relative.StartsWith('Maps/', [StringComparison]::OrdinalIgnoreCase) -or
            $segments -contains '' -or $segments -contains '.' -or $segments -contains '..' -or
            [IO.Path]::IsPathRooted($relative) -or
            [IO.Path]::GetExtension($relative).ToLowerInvariant() -notin @('.bundle', '.unity3d', '.assetbundle')) {
            throw "Imported bundle path is not a safe supported Maps path: $bundlePath"
        }
        $bundleFile = [IO.Path]::GetFullPath((Join-Path $pluginRoot ($relative.Replace('/', [IO.Path]::DirectorySeparatorChar))))
        $pluginPrefix = $pluginRoot + [IO.Path]::DirectorySeparatorChar
        if (-not $bundleFile.StartsWith($pluginPrefix, [StringComparison]::OrdinalIgnoreCase) -or
            -not (Test-Path -LiteralPath $bundleFile -PathType Leaf)) {
            throw "Imported bundle is missing or outside the plugin folder: $bundlePath"
        }
        $bundleItem = Get-Item -LiteralPath $bundleFile -Force
        if ($bundleItem.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Refusing to package a linked bundle: $bundleFile" }
        $bundleStream = [IO.File]::OpenRead($bundleFile)
        try {
            $header = New-Object byte[] 7
            if ($bundleStream.Read($header, 0, 7) -ne 7 -or [Text.Encoding]::ASCII.GetString($header) -ne 'UnityFS') {
                throw "Imported bundle does not have a UnityFS header: $bundlePath"
            }
        }
        finally { $bundleStream.Dispose() }
        Add-PackageFile $relative $bundleFile
    }
    if ($bundlePaths.Count -lt 1 -or @($bundlePaths | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) }).Count -lt 1) {
        throw 'Imported course does not declare its scene bundle.'
    }
    # The manifests beside the bundle travel with it: the loader reads water outlines,
    # surface classifications, tree ellipsoids and the hole plan from the bundle's folder,
    # and a package that ships only the bundle would install a course those fallbacks miss.
    $manifestNames = @('water-manifest.json', 'trees-manifest.json', 'surfaces-manifest.json', 'shader-variants.json', 'hole-plan.json')
    $manifestFolders = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($bundlePath in ($bundlePaths | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) } | Sort-Object -Unique)) {
        [void]$manifestFolders.Add(([string]$bundlePath).Replace('\', '/').Substring(0, ([string]$bundlePath).LastIndexOf('/')))
    }
    foreach ($folder in $manifestFolders) {
        foreach ($name in $manifestNames) {
            $relative = $folder + '/' + $name
            $file = [IO.Path]::GetFullPath((Join-Path $pluginRoot ($relative.Replace('/', [IO.Path]::DirectorySeparatorChar))))
            if (-not $file.StartsWith($pluginPrefix, [StringComparison]::OrdinalIgnoreCase) -or -not (Test-Path -LiteralPath $file -PathType Leaf)) { continue }
            if ((Get-Item -LiteralPath $file -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Refusing to package a linked manifest: $file" }
            Add-PackageFile $relative $file
        }
    }
}

$validator = Join-Path $PSScriptRoot 'ValidateCoursePackage.ps1'
foreach ($entry in $courseEntries) {
    & $validator -CoursePath $entry.Path -PluginDirectory $pluginRoot
}

$outputFull = [IO.Path]::GetFullPath($OutputPath)
$outputDirectory = Split-Path -Parent $outputFull
if ([string]::IsNullOrWhiteSpace($outputDirectory)) { throw 'OutputPath must include a parent directory.' }
New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null
if ((Test-Path -LiteralPath $outputFull) -and -not $Force) { throw "Output already exists: $outputFull (pass -Force to replace it)." }
if ((Test-Path -LiteralPath ($outputFull + '.sha256')) -and -not $Force) { throw "Checksum sidecar already exists: $outputFull.sha256 (pass -Force to replace it)." }
$outputPrefix = $pluginRoot + [IO.Path]::DirectorySeparatorChar
if ($outputFull.StartsWith($outputPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'OutputPath must be outside the live plugin folder.' }

$temporaryRoot = Join-Path ([IO.Path]::GetTempPath()) ('dgm-course-mod-' + [Guid]::NewGuid().ToString('N'))
$stagingToken = [Guid]::NewGuid().ToString('N')
$stagedArchive = Join-Path $outputDirectory ('.' + [IO.Path]::GetFileName($outputFull) + '.' + $stagingToken + '.staging.zip')
$stagedSidecar = $stagedArchive + '.sha256'
$payloadRoot = Join-Path $temporaryRoot 'Payload'
$manifestPath = Join-Path $temporaryRoot 'manifest.json'
$installerSource = Join-Path $PSScriptRoot 'Install-CourseModPackage.ps1'
if (-not (Test-Path -LiteralPath $installerSource -PathType Leaf)) { throw 'Install-CourseModPackage.ps1 is missing from Tools.' }
try {
    New-Item -ItemType Directory -Force -Path $payloadRoot | Out-Null
    $manifestFiles = [System.Collections.Generic.List[object]]::new()
    foreach ($relativePath in ($files.Keys | Sort-Object)) {
        $sourcePath = [string]$files[$relativePath]
        $targetPath = Join-Path $payloadRoot ($relativePath.Replace('/', [IO.Path]::DirectorySeparatorChar))
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $targetPath) | Out-Null
        Copy-Item -LiteralPath $sourcePath -Destination $targetPath
        $manifestFiles.Add([ordered]@{ path = $relativePath; sha256 = (Get-FileHash -LiteralPath $targetPath -Algorithm SHA256).Hash.ToLowerInvariant() })
    }

    $manifest = [ordered]@{
        schemaVersion = 1
        packageType = 'DiscGolfMastersCourse'
        id = [string]$course.id
        name = [string]$course.name
        version = $PackageVersion
        minimumCourseStudioVersion = $requiredLoaderVersion
        importedMap = [bool]$imported
        assetPermissionReference = if ($imported) { $AssetPermissionReference.Trim() } else { '' }
        files = $manifestFiles.ToArray()
    }
    if ($courseEntries.Count -gt 1 -or -not [string]::IsNullOrWhiteSpace($SourceStudioDocument) -or -not [string]::IsNullOrWhiteSpace($AssetStoreVersion)) {
        # Map-file format (plans/glideline-any-course-import.md): the manifest stays schemaVersion 1
        # so old runtimes keep their checks; mapFileFormat marks the multi-course/provenance
        # extensions and an old runtime that meets an unknown value refuses the file.
        $manifest.mapFileFormat = 1
        $manifest.courseIds = @($courseEntries | ForEach-Object { [string]$_.Course.id })
        if (-not [string]::IsNullOrWhiteSpace($SourceStudioDocument)) { $manifest.sourceStudioDocument = $SourceStudioDocument.Trim() }
        if (-not [string]::IsNullOrWhiteSpace($AssetStoreVersion)) { $manifest.assetStoreVersion = $AssetStoreVersion.Trim() }
    }
    [IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
    Copy-Item -LiteralPath $installerSource -Destination (Join-Path $temporaryRoot 'Install-CourseModPackage.ps1')
    # Windows PowerShell 5.1 has no Get-FileHash of its own, and the installer reads a shim beside
    # itself: without this copy a package cannot be verified on a machine that lacks the cmdlet.
    $packageShim = Join-Path $PSScriptRoot 'FileHashShim.ps1'
    if (Test-Path -LiteralPath $packageShim -PathType Leaf) {
        Copy-Item -LiteralPath $packageShim -Destination (Join-Path $temporaryRoot 'FileHashShim.ps1')
    }
    $readme = @"
# $($course.name)

Disc Golf Masters course package **$($course.id) $PackageVersion**.
Required Course Studio version: $requiredLoaderVersion.
Author: $Author

Close Disc Golf Masters and extract this archive. Install Course Studio $requiredLoaderVersion or newer first. In PowerShell, from the extracted folder, run:

~~~powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install-CourseModPackage.ps1 -GameRoot 'C:\Games\Disc Golf Masters'
~~~

or, when Course Studio loads through a shared mod loader whose plugin folder lives outside the game folder:

~~~powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install-CourseModPackage.ps1 -PluginRoot 'C:\Games\DiscGolfMasters_TechDiscMod\BepInEx\plugins\CustomCourseLoader'
~~~

When Course Studio's course library is configured (a course-library.txt beside the plugin), the course and map files are installed into that library folder, outside the game and mod folders; without a library they install into the plugin folder. Back up custom course data before replacing an existing layout. Existing files are kept unless `-Overwrite` is passed.

Imported map bundles are included only when the package author has recorded a redistribution permission/source reference in the manifest. That reference is an author-provided record, not a legal determination by Course Studio.
"@
    [IO.File]::WriteAllText((Join-Path $temporaryRoot 'README.md'), $readme, [Text.UTF8Encoding]::new($false))

    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    # Entry names must use '/', the shape every ZIP reader expects: ZipFile.CreateFromDirectory writes
    # Windows separators on .NET Framework, which Tools/Install-CourseModPackage.ps1 and the Course
    # Editor's Install page read as one long name under Payload/. Compress-Archive would also leave
    # Windows PowerShell 5.1 unable to expand the archive later in the same session.
    $zipRoot = [IO.Path]::GetFullPath($temporaryRoot).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    $archive = [IO.Compression.ZipFile]::Open($stagedArchive, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($packageFile in Get-ChildItem -LiteralPath $temporaryRoot -File -Recurse) {
            $entryName = $packageFile.FullName.Substring($zipRoot.Length).Replace('\', '/')
            $entry = $archive.CreateEntry($entryName, [IO.Compression.CompressionLevel]::Optimal)
            $entryStream = $entry.Open()
            try {
                $sourceStream = $packageFile.OpenRead()
                try { $sourceStream.CopyTo($entryStream) } finally { $sourceStream.Dispose() }
            } finally { $entryStream.Dispose() }
        }
    } finally { $archive.Dispose() }
    $hash = (Get-FileHash -LiteralPath $stagedArchive -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText($stagedSidecar, "$hash  $([IO.Path]::GetFileName($outputFull))`n", [Text.UTF8Encoding]::new($false))
    if ((Test-Path -LiteralPath $outputFull) -and -not $Force) { throw "Output appeared while the package was being built: $outputFull (pass -Force to replace it)." }
    Copy-Item -LiteralPath $stagedArchive -Destination $outputFull -Force
    Copy-Item -LiteralPath $stagedSidecar -Destination ($outputFull + '.sha256') -Force
    Write-Host "Created course mod package: $outputFull"
    Write-Host "SHA-256: $hash"
    Write-Host "Files: $($manifestFiles.Count); courses: $($courseEntries.Count); imported map assets included: $imported"
}
finally {
    $tempBase = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    $temporaryFull = [IO.Path]::GetFullPath($temporaryRoot)
    if (-not $temporaryFull.StartsWith($tempBase, [StringComparison]::OrdinalIgnoreCase)) { throw "Refusing to clean a temporary path outside the temp directory: $temporaryFull" }
    if (Test-Path -LiteralPath $temporaryFull) { Remove-Item -LiteralPath $temporaryFull -Recurse -Force }
    $outputDirectoryFull = [IO.Path]::GetFullPath($outputDirectory).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
    $outputDirectoryPrefix = $outputDirectoryFull + [IO.Path]::DirectorySeparatorChar
    foreach ($stagingFile in @($stagedArchive, $stagedSidecar)) {
        $stagingFull = [IO.Path]::GetFullPath($stagingFile)
        if (-not $stagingFull.StartsWith($outputDirectoryPrefix, [StringComparison]::OrdinalIgnoreCase) -or
            [IO.Path]::GetFileName($stagingFull) -notlike ('.' + [IO.Path]::GetFileName($outputFull) + '.*.staging.zip*')) {
            throw "Refusing to clean an unexpected staging file: $stagingFull"
        }
        if (Test-Path -LiteralPath $stagingFull) { Remove-Item -LiteralPath $stagingFull -Force }
    }
}
