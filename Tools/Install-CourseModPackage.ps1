[CmdletBinding()]
param(
    [string]$GameRoot = '',
    # The plugin folder directly, for installs that do not live under a game folder's BepInEx (a
    # shared mod loader's plugin folder, for instance). Exactly one of -GameRoot and -PluginRoot.
    [string]$PluginRoot = '',
    [switch]$Overwrite
)
if ([string]::IsNullOrWhiteSpace($GameRoot) -eq [string]::IsNullOrWhiteSpace($PluginRoot)) {
    throw 'Pass exactly one of -GameRoot <game folder> or -PluginRoot <Course Studio plugin folder>.'
}

$ErrorActionPreference = 'Stop'
$packageRoot = [IO.Path]::GetFullPath($PSScriptRoot)
# Get-FileHash is missing from some Windows PowerShell installs (this machine's among them); in the
# repo the shim sits beside this script, and in an extracted course package it is simply absent.
$hashShim = @((Join-Path $PSScriptRoot 'FileHashShim.ps1'), (Join-Path $PSScriptRoot 'Tools\FileHashShim.ps1')) |
    Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if ($hashShim) { . $hashShim }
if (-not [string]::IsNullOrWhiteSpace($GameRoot)) {
    $gameRootFull = [IO.Path]::GetFullPath((Resolve-Path -LiteralPath $GameRoot).Path).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
    $pluginRoot = [IO.Path]::GetFullPath((Join-Path $gameRootFull 'BepInEx\plugins\CustomCourseLoader')).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
} else {
    $pluginRoot = [IO.Path]::GetFullPath($PluginRoot).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
}
# The content root mirrors the plugin's course-library.txt pointer: when it names an absolute folder
# the package's Data and Maps go to that library, outside the game and mod folders; without it the
# plugin folder holds its own content, as before the library existed.
$contentRoot = $pluginRoot
$libraryPointer = Join-Path $pluginRoot 'course-library.txt'
if (Test-Path -LiteralPath $libraryPointer -PathType Leaf) {
    $pointerLine = (Get-Content -LiteralPath $libraryPointer -TotalCount 1) | ForEach-Object { $_.Trim() }
    if ($pointerLine -and [IO.Path]::IsPathRooted($pointerLine)) { $contentRoot = [IO.Path]::GetFullPath($pointerLine) }
}
$manifestPath = Join-Path $packageRoot 'manifest.json'
$payloadRoot = Join-Path $packageRoot 'Payload'
if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf) -or -not (Test-Path -LiteralPath $payloadRoot -PathType Container)) {
    throw 'Extract the course ZIP first, then run its Install-CourseModPackage.ps1 from the extracted folder.'
}
if (-not (Test-Path -LiteralPath $pluginRoot -PathType Container)) {
    throw 'Course Studio is not installed in this game folder. Install Course Studio before installing a course package.'
}
$managedRoots = @($pluginRoot, $contentRoot)
if (-not [string]::IsNullOrWhiteSpace($GameRoot)) {
    $managedRoots = @((Join-Path $gameRootFull 'BepInEx'), (Join-Path $gameRootFull 'BepInEx\plugins')) + $managedRoots
}
foreach ($managedRoot in $managedRoots) {
    if ((Test-Path -LiteralPath $managedRoot) -and ((Get-Item -LiteralPath $managedRoot -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Refusing to install through a linked game-data directory: $managedRoot"
    }
}
if (-not [string]::IsNullOrWhiteSpace($GameRoot)) {
    foreach ($dependency in @('BepInEx\core\BepInEx.Core.dll', 'BepInEx\core\BepInEx.Unity.IL2CPP.dll')) {
        if (-not (Test-Path -LiteralPath (Join-Path $gameRootFull $dependency) -PathType Leaf)) {
            throw "BepInEx 6 IL2CPP is missing from the game folder: $dependency"
        }
    }
}
if (@(Get-Process -Name 'Disc Golf Masters' -ErrorAction SilentlyContinue).Count -gt 0) {
    throw 'Close Disc Golf Masters before installing a course package.'
}

try { $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json }
catch { throw "Could not read course package manifest: $($_.Exception.Message)" }
if ($manifest.schemaVersion -ne 1 -or $manifest.packageType -cne 'DiscGolfMastersCourse') { throw 'Unsupported course package manifest.' }
if ($null -ne $manifest.mapFileFormat -and [int]$manifest.mapFileFormat -ne 1) {
    throw "Unsupported map file format version $($manifest.mapFileFormat); this Course Studio install reads map file format 1."
}
if ($manifest.id -isnot [string] -or $manifest.id -notmatch '^[A-Za-z0-9_-]{1,48}$') { throw 'Course package ID is invalid.' }
if ($manifest.version -isnot [string] -or $manifest.version -notmatch '^\d+\.\d+\.\d+$') { throw 'Course package version is invalid.' }
if ($manifest.files -isnot [array] -or $manifest.files.Count -lt 1) { throw 'Course package contains no payload files.' }
if ($manifest.importedMap -and [string]::IsNullOrWhiteSpace([string]$manifest.assetPermissionReference)) {
    throw 'Imported map package has no recorded permission reference; installation was refused.'
}

function Get-SafeCourseRelativePath([string]$Value) {
    if ([string]::IsNullOrWhiteSpace($Value) -or $Value.Contains('\') -or $Value.StartsWith('/') -or
        [IO.Path]::IsPathRooted($Value) -or $Value.Split('/') -contains '' -or
        $Value.Split('/') -contains '.' -or $Value.Split('/') -contains '..') {
        throw "Unsafe course package path: $Value"
    }
    # Current packages: Data/ holds the generated course JSONs; Maps/ holds bundles, manifests,
    # cards and the GlideLine source document. Packages written before the rename used Courses/
    # for the JSONs and cards and Studio/ for the source document; those are accepted and mapped
    # into Data/ and Maps/ below, so an old zip still installs.
    $allowedData = $Value.StartsWith('Data/', [StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetExtension($Value).ToLowerInvariant() -eq '.json'
    $allowedLegacyCourse = $Value.StartsWith('Courses/', [StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetExtension($Value).ToLowerInvariant() -in @('.json', '.png')
    $allowedLegacyStudio = $Value.StartsWith('Studio/', [StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetExtension($Value).ToLowerInvariant() -eq '.json'
    # Bundles and the manifests beside them (water outlines, surfaces, trees, hole plan):
    # the loader reads those from the bundle's folder, so a package must be able to carry them.
    $allowedMap = $Value.StartsWith('Maps/', [StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetExtension($Value).ToLowerInvariant() -in @('.bundle', '.unity3d', '.assetbundle', '.json', '.png')
    if (-not $allowedData -and -not $allowedMap -and -not $allowedLegacyCourse -and -not $allowedLegacyStudio) { throw "Package contains a file type or folder the loader does not accept: $Value" }
    return $Value
}

$manifestFiles = [System.Collections.Generic.Dictionary[string, object]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($item in $manifest.files) {
    $relative = Get-SafeCourseRelativePath ([string]$item.path)
    if ($item.sha256 -isnot [string] -or $item.sha256 -notmatch '^[A-Fa-f0-9]{64}$') { throw "Invalid SHA-256 value for $relative." }
    if ($manifestFiles.ContainsKey($relative)) { throw "Duplicate case-insensitive package path: $relative" }
    $manifestFiles.Add($relative, [string]$item.sha256)
}
$courseJsonPaths = @($manifestFiles.Keys | Where-Object { ($_.StartsWith('Data/', [StringComparison]::OrdinalIgnoreCase) -or $_.StartsWith('Courses/', [StringComparison]::OrdinalIgnoreCase)) -and [IO.Path]::GetExtension($_) -ieq '.json' })
if ($courseJsonPaths.Count -lt 1) { throw 'A course package must include at least one course JSON file.' }
if ($null -eq $manifest.mapFileFormat -and $courseJsonPaths.Count -ne 1) {
    throw 'A classic course package must include exactly one course JSON file; multi-course map files set mapFileFormat.'
}
$packageCourseIds = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($courseJsonPath in $courseJsonPaths) {
    if (-not $packageCourseIds.Add([IO.Path]::GetFileNameWithoutExtension($courseJsonPath))) {
        throw "Duplicate course ID in the package: $courseJsonPath."
    }
}
if (-not $packageCourseIds.Contains([string]$manifest.id)) { throw 'The package ID does not name one of its course JSON files.' }
# Only bundle files mark an imported map; cards and source documents under Maps/ do not.
if ([bool]$manifest.importedMap -ne (@($manifestFiles.Keys | Where-Object { $_.StartsWith('Maps/', [StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetExtension($_).ToLowerInvariant() -in @('.bundle', '.unity3d', '.assetbundle') }).Count -gt 0)) {
    throw 'The manifest imported-map flag does not match its bundle files.'
}

$temporaryRoot = Join-Path ([IO.Path]::GetTempPath()) ('dgm-course-install-' + [Guid]::NewGuid().ToString('N'))
$stagedPluginRoot = Join-Path $temporaryRoot 'CustomCourseLoader'
$backupRoot = Join-Path $temporaryRoot 'Backup'
$installedTargets = [System.Collections.Generic.List[string]]::new()
$backups = [System.Collections.Generic.Dictionary[string, string]]::new([StringComparer]::OrdinalIgnoreCase)
try {
    New-Item -ItemType Directory -Force -Path $stagedPluginRoot | Out-Null
    $payloadBase = [IO.Path]::GetFullPath($payloadRoot).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
    $payloadPrefix = $payloadBase + [IO.Path]::DirectorySeparatorChar
    foreach ($relative in ($manifestFiles.Keys | Sort-Object)) {
        $source = [IO.Path]::GetFullPath((Join-Path $payloadRoot ($relative.Replace('/', [IO.Path]::DirectorySeparatorChar))))
        if (-not $source.StartsWith($payloadPrefix, [StringComparison]::OrdinalIgnoreCase) -or -not (Test-Path -LiteralPath $source -PathType Leaf)) {
            throw "Package payload file is missing or escapes its folder: $relative"
        }
        if ((Get-Item -LiteralPath $source -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked files are not allowed in course packages: $relative" }
        $actualHash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
        if (-not [string]::Equals($actualHash, [string]$manifestFiles[$relative], [StringComparison]::OrdinalIgnoreCase)) {
            throw "SHA-256 mismatch for course package file: $relative"
        }
        $staged = Join-Path $stagedPluginRoot ($relative.Replace('/', [IO.Path]::DirectorySeparatorChar))
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $staged) | Out-Null
        Copy-Item -LiteralPath $source -Destination $staged
    }

    $stagedCourses = @()
    foreach ($courseJsonPath in $courseJsonPaths) {
        $coursePath = Join-Path $stagedPluginRoot ($courseJsonPath.Replace('/', [IO.Path]::DirectorySeparatorChar))
        try { $course = Get-Content -LiteralPath $coursePath -Raw | ConvertFrom-Json }
        catch { throw "Could not parse packaged course JSON $courseJsonPath : $($_.Exception.Message)" }
        if ($course.id -isnot [string] -or $course.id -ine [IO.Path]::GetFileNameWithoutExtension($courseJsonPath)) {
            throw "Course JSON ID does not match its package file name: $courseJsonPath"
        }
        if ($course.id -ieq [string]$manifest.id) {
            if ($course.name -isnot [string] -or $course.name -cne [string]$manifest.name) { throw 'Course JSON name does not match the package manifest.' }
        }
        if ($course.holes -isnot [array] -or $course.holes.Count -lt 1 -or $course.holes.Count -gt 18) {
            throw "Course JSON '$($course.id)' must have between 1 and 18 holes."
        }
        $stagedCourses += [pscustomobject]@{ Relative = $courseJsonPath; Course = $course }
    }

    $listedPaths = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($relative in $manifestFiles.Keys) { [void]$listedPaths.Add($relative) }
    $imageNames = @()
    foreach ($stagedCourse in $stagedCourses) {
        $imageNames += @($stagedCourse.Course.courseCardImage, $stagedCourse.Course.mapPreviewImage) + @($stagedCourse.Course.holes | ForEach-Object { $_.cardImage })
    }
    foreach ($imageName in ($imageNames | Where-Object { $_ -is [string] -and -not [string]::IsNullOrWhiteSpace($_) } | Sort-Object -Unique)) {
        if ([IO.Path]::GetFileName([string]$imageName) -cne [string]$imageName -or (-not $listedPaths.Contains('Maps/' + [string]$imageName) -and -not $listedPaths.Contains('Courses/' + [string]$imageName))) {
            throw "Course image is missing or unsafe in this package: $imageName"
        }
    }
    $bundleRefs = @()
    foreach ($stagedCourse in $stagedCourses) {
        if ($stagedCourse.Course.mapScene) { $bundleRefs += @($stagedCourse.Course.mapScene.bundlePath) + @($stagedCourse.Course.mapScene.dependencyBundlePaths) }
    }
    foreach ($bundlePath in ($bundleRefs | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) } | Sort-Object -Unique)) {
        $relative = ([string]$bundlePath).Replace('\', '/')
        if (-not $listedPaths.Contains($relative)) { throw "Imported scene dependency is missing from the package: $relative" }
        $bundlePathOnDisk = Join-Path $stagedPluginRoot ($relative.Replace('/', [IO.Path]::DirectorySeparatorChar))
        $stream = [IO.File]::OpenRead($bundlePathOnDisk)
        try {
            $header = New-Object byte[] 7
            if ($stream.Read($header, 0, 7) -ne 7 -or [Text.Encoding]::ASCII.GetString($header) -ne 'UnityFS') {
                throw "Imported dependency does not have a UnityFS header: $relative"
            }
        }
        finally { $stream.Dispose() }
    }

    $existingDataDir = Join-Path $contentRoot 'Data'
    if (-not (Test-Path -LiteralPath $existingDataDir -PathType Container)) { $existingDataDir = Join-Path $contentRoot 'Courses' }
    $existingCourseFiles = Get-ChildItem -LiteralPath $existingDataDir -Filter '*.json' -File -ErrorAction SilentlyContinue
    $otherCourseReferences = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($existingCourseFile in $existingCourseFiles) {
        if ($packageCourseIds.Contains([IO.Path]::GetFileNameWithoutExtension($existingCourseFile.Name))) { continue }
        try { $existingCourse = Get-Content -LiteralPath $existingCourseFile.FullName -Raw | ConvertFrom-Json }
        catch { throw "Could not check existing course IDs because '$($existingCourseFile.Name)' is malformed." }
        if ($existingCourse.id -is [string] -and $packageCourseIds.Contains([string]$existingCourse.id)) {
            throw "Course ID '$($existingCourse.id)' is already used by '$($existingCourseFile.Name)'. Rename one course before installing."
        }
        foreach ($imageName in @($existingCourse.courseCardImage, $existingCourse.mapPreviewImage) + @($existingCourse.holes | ForEach-Object { if ($_) { $_.cardImage } })) {
            if ($imageName -is [string] -and [IO.Path]::GetFileName($imageName) -ceq $imageName) {
                [void]$otherCourseReferences.Add('Maps/' + $imageName)
            }
        }
        if ($existingCourse.mapScene) {
            foreach ($bundleReference in @($existingCourse.mapScene.bundlePath) + @($existingCourse.mapScene.dependencyBundlePaths)) {
                if ($bundleReference -is [string] -and -not [string]::IsNullOrWhiteSpace($bundleReference)) {
                    [void]$otherCourseReferences.Add($bundleReference.Replace('\', '/'))
                }
            }
        }
    }

    $targets = [System.Collections.Generic.List[object]]::new()
    foreach ($relative in ($manifestFiles.Keys | Sort-Object)) {
        $installRelative = if ($relative.StartsWith('Courses/', [StringComparison]::OrdinalIgnoreCase)) {
            'Data/' + $relative.Substring('Courses/'.Length)
        } elseif ($relative.StartsWith('Studio/', [StringComparison]::OrdinalIgnoreCase)) {
            'Maps/' + $relative.Substring('Studio/'.Length)
        } else { $relative }
        $target = [IO.Path]::GetFullPath((Join-Path $contentRoot ($installRelative.Replace('/', [IO.Path]::DirectorySeparatorChar))))
        $contentPrefix = $contentRoot + [IO.Path]::DirectorySeparatorChar
        if (-not $target.StartsWith($contentPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw "Install path escapes the content folder: $relative" }
        if ((Test-Path -LiteralPath $target) -and -not $Overwrite) { throw "File already exists; nothing was installed: $target (pass -Overwrite to replace package files)." }
        if ((Test-Path -LiteralPath $target) -and $Overwrite -and $otherCourseReferences.Contains($installRelative)) {
            $existingHash = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
            $packageHash = (Get-FileHash -LiteralPath (Join-Path $stagedPluginRoot ($relative.Replace('/', [IO.Path]::DirectorySeparatorChar))) -Algorithm SHA256).Hash
            if (-not [string]::Equals($existingHash, $packageHash, [StringComparison]::OrdinalIgnoreCase)) {
                throw "Refusing to replace '$relative' because another installed course references it. Choose a unique bundle or image path."
            }
        }
        $targets.Add([pscustomobject]@{ Relative = $relative; Target = $target; Staged = (Join-Path $stagedPluginRoot ($relative.Replace('/', [IO.Path]::DirectorySeparatorChar))) })
    }

    foreach ($targetInfo in $targets) {
        $current = $contentRoot
        $relativeTarget = $targetInfo.Target.Substring($contentRoot.Length).TrimStart([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
        foreach ($part in $relativeTarget.Split([char[]]@([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar), [StringSplitOptions]::RemoveEmptyEntries)) {
            $current = Join-Path $current $part
            if (Test-Path -LiteralPath $current) {
                if ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Refusing to write through a linked game-data path: $current" }
            }
        }
    }

    New-Item -ItemType Directory -Force -Path $backupRoot | Out-Null
    $backupIndex = 0
    foreach ($targetInfo in $targets) {
        $parent = Split-Path -Parent $targetInfo.Target
        New-Item -ItemType Directory -Force -Path $parent | Out-Null
        if (Test-Path -LiteralPath $targetInfo.Target) {
            $backupPath = Join-Path $backupRoot ([string]$backupIndex)
            Copy-Item -LiteralPath $targetInfo.Target -Destination $backupPath
            $backups.Add($targetInfo.Target, $backupPath)
            $backupIndex++
        }
        $installedTargets.Add($targetInfo.Target)
        Copy-Item -LiteralPath $targetInfo.Staged -Destination $targetInfo.Target -Force
    }
    Write-Host "Installed '$($manifest.name)' ($($manifest.id) $($manifest.version)) into $contentRoot."
    if ($stagedCourses.Count -gt 1) { Write-Host "Layouts installed: $(@($stagedCourses | ForEach-Object { $_.Course.id }) -join ', ')." }
    Write-Host "Required Course Studio version: $($manifest.minimumCourseStudioVersion). Imported map files included: $($manifest.importedMap)."
}
catch {
    for ($index = $installedTargets.Count - 1; $index -ge 0; $index--) {
        $target = $installedTargets[$index]
        if ($backups.ContainsKey($target)) { Copy-Item -LiteralPath $backups[$target] -Destination $target -Force }
        elseif (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Force }
    }
    throw
}
finally {
    $tempBase = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    $temporaryFull = [IO.Path]::GetFullPath($temporaryRoot)
    if (-not $temporaryFull.StartsWith($tempBase, [StringComparison]::OrdinalIgnoreCase)) { throw "Refusing to clean a temporary path outside the temp directory: $temporaryFull" }
    if (Test-Path -LiteralPath $temporaryFull) { Remove-Item -LiteralPath $temporaryFull -Recurse -Force }
}
