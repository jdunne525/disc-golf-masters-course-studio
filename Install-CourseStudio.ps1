[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$GameRoot,

    [string]$BepInExRoot,

    # The course library folder, overriding the pointer file and the default. The setup program and
    # the test fixtures pass it; a normal install leaves it empty and uses the pointer or the default.
    [string]$CourseLibrary = ''
)

$ErrorActionPreference = 'Stop'

# A folder as a prefix, with exactly one separator on the end. A drive root is the awkward case:
# [IO.Path]::GetFullPath('C:') is the current directory *on* drive C:, not C:\'s root, so a root a
# caller trimmed to 'C:' would mean a different folder in every directory the script is run from -
# and an install that reaches outside it would be refused for the machine, not for the path.
function Get-RootPrefix([string]$Path) {
    $sep = [IO.Path]::DirectorySeparatorChar
    $alt = [IO.Path]::AltDirectorySeparatorChar
    $full = [IO.Path]::GetFullPath($Path)
    $drive = [IO.Path]::GetPathRoot($full)
    $trimmed = $full.TrimEnd($sep, $alt)
    if ($trimmed.Equals($drive.TrimEnd($sep, $alt), [StringComparison]::OrdinalIgnoreCase)) { return $drive }
    return $trimmed + $sep
}

function Resolve-ChildPath([string]$Root, [string]$RelativePath, [string]$Label) {
    $rootFull = Get-RootPrefix $Root
    $full = [IO.Path]::GetFullPath((Join-Path $Root $RelativePath))
    if (-not $full.StartsWith($rootFull, [StringComparison]::OrdinalIgnoreCase)) {
        throw "$Label path escapes its allowed root: $RelativePath"
    }
    return $full
}

function Get-RelativePathUnderRoot([string]$Root, [string]$Target, [string]$Label) {
    $rootPrefix = Get-RootPrefix $Root
    $targetFull = [IO.Path]::GetFullPath($Target)
    if (-not $targetFull.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "$Label path is outside its allowed root: $Target"
    }
    return $targetFull.Substring($rootPrefix.Length)
}

$packageRoot = [IO.Path]::GetFullPath($PSScriptRoot)
$gameRootFull = (Resolve-Path -LiteralPath $GameRoot).Path
if (-not $BepInExRoot) { $BepInExRoot = Join-Path $gameRootFull 'BepInEx' }
$bepInExRootFull = (Resolve-Path -LiteralPath $BepInExRoot).Path
$packagePrefix = $packageRoot.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
$gamePrefix = $gameRootFull.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if ($packageRoot.Equals($gameRootFull, [StringComparison]::OrdinalIgnoreCase) -or
    $packageRoot.StartsWith($gamePrefix, [StringComparison]::OrdinalIgnoreCase) -or
    $gameRootFull.StartsWith($packagePrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Extract the release archive to a separate folder outside the game installation before running this installer.'
}
$bepPrefix = $bepInExRootFull.TrimEnd('\') + '\'
# A package sitting inside the active BepInEx is the accident this refuses: the release archive was
# extracted into the loader it is about to write into, and its own files would be copied onto the
# plugin folder beside itself. The other way round is the layout the setup program installs - the
# mod's folder holds the loader, so {app}\BepInEx is the loader and the package is its parent - which
# is how the Tech Disc mod's folder is laid out too, and what the loader's own install does.
if ($packageRoot.StartsWith($bepPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Extract the release archive outside the active BepInEx installation before running this installer.'
}

$manifestPath = Resolve-ChildPath $packageRoot 'package-manifest.json' 'Package manifest'
$manifest = if (Test-Path -LiteralPath $manifestPath -PathType Leaf) {
    Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
} else {
    throw 'package-manifest.json is missing. Run this installer from the extracted Course Studio release folder.'
}

if ([string]::IsNullOrWhiteSpace([string]$manifest.pluginVersion)) {
    throw 'The package manifest does not contain a plugin version.'
}

$requiredGameFiles = @(
    'core\BepInEx.Core.dll',
    'core\BepInEx.Unity.IL2CPP.dll'
)
foreach ($relativePath in $requiredGameFiles) {
    $path = Resolve-ChildPath $bepInExRootFull $relativePath 'Game dependency'
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "BepInEx 6 IL2CPP was not found at '$path'. Install BepInEx for this game before installing Course Studio."
    }
}

$activeGame = @(Get-Process -Name 'Disc Golf Masters' -ErrorAction SilentlyContinue)
if ($activeGame.Count -gt 0) {
    throw 'Close Disc Golf Masters before installing or updating Course Studio.'
}

$sourcePluginRoot = Resolve-ChildPath $packageRoot 'BepInEx\plugins\CustomCourseLoader' 'Package plugin'
$sourceDll = Resolve-ChildPath $sourcePluginRoot 'CustomCourseLoader.dll' 'Plugin DLL'
$sourceEditorRoot = Resolve-ChildPath $sourcePluginRoot 'CourseEditor' 'Course Editor'
$sourceSampleCourse = Resolve-ChildPath $sourcePluginRoot 'Data\SampleMeadowNine.json' 'Sample course'
$requiredPackageFiles = @(
    $sourceDll,
    (Resolve-ChildPath $sourceEditorRoot 'index.html' 'Course Editor page'),
    (Resolve-ChildPath $sourceEditorRoot 'Launch-Course-Editor.ps1' 'Course Editor launcher'),
    (Resolve-ChildPath $sourceEditorRoot 'catalog.js' 'Catalog placeholder'),
    $sourceSampleCourse,
    (Resolve-ChildPath $packageRoot 'package-manifest.json' 'Package manifest')
)
foreach ($path in $requiredPackageFiles) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "The release payload is incomplete; required file is missing: $path"
    }
}

$destinationPluginRoot = Resolve-ChildPath $bepInExRootFull 'plugins\CustomCourseLoader' 'Installed plugin'
$destinationEditorRoot = Resolve-ChildPath $destinationPluginRoot 'CourseEditor' 'Installed editor'
$destinationDataRoot = Resolve-ChildPath $destinationPluginRoot 'Data' 'Installed course data'
$destinationMapsRoot = Resolve-ChildPath $destinationPluginRoot 'Maps' 'Installed maps'
$destinationCatalog = Resolve-ChildPath $destinationEditorRoot 'catalog.js' 'Generated course catalog'
$destinationMapPreviews = Resolve-ChildPath $destinationEditorRoot 'assets\maps' 'Generated map previews'

function Assert-NoReparsePoints([string]$Root, [string]$Target) {
    $rootFull = Get-RootPrefix $Root
    $relative = Get-RelativePathUnderRoot $Root $Target 'Install target'
    # one separator on the end, so Join-Path walks down from the root and never makes a path that
    # depends on the folder the script is standing in
    $current = $rootFull
    foreach ($part in $relative.Split([char[]]@([IO.Path]::DirectorySeparatorChar), [StringSplitOptions]::RemoveEmptyEntries)) {
        $current = Join-Path $current $part
        if (Test-Path -LiteralPath $current) {
            $item = Get-Item -LiteralPath $current -Force
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "Refusing to install through a linked game-data path: $current"
            }
        }
    }
}

foreach ($path in @($destinationPluginRoot, $destinationEditorRoot, $destinationDataRoot, $destinationMapsRoot, $destinationCatalog, $destinationMapPreviews)) {
    Assert-NoReparsePoints ([IO.Path]::GetPathRoot($bepInExRootFull)) $path
}

# A package that sits in the loader's own folder - which is what the setup program installs, with
# the mod loader at {app} and this package beside it - already holds these files where they go.
# Copying a file onto itself is an error rather than a no-op, so it is answered as 'already there'.
function Copy-StagedFile([string]$Source, [string]$Destination) {
    if ([IO.Path]::GetFullPath($Source).Equals([IO.Path]::GetFullPath($Destination), [StringComparison]::OrdinalIgnoreCase)) {
        return $false
    }
    Copy-Item -LiteralPath $Source -Destination $Destination -Force
    return $true
}

New-Item -ItemType Directory -Force -Path $destinationPluginRoot, $destinationEditorRoot, $destinationDataRoot, $destinationMapsRoot, $destinationMapPreviews | Out-Null

[void](Copy-StagedFile $sourceDll (Resolve-ChildPath $destinationPluginRoot 'CustomCourseLoader.dll' 'Installed plugin DLL'))
$editorPrefix = [IO.Path]::GetFullPath($sourceEditorRoot).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
$editorFilesCopied = 0
$editorFilesInPlace = 0
foreach ($file in Get-ChildItem -LiteralPath $sourceEditorRoot -File -Recurse) {
    $relative = Get-RelativePathUnderRoot $sourceEditorRoot $file.FullName 'Course Editor source'
    if ($relative -ieq 'catalog.js' -or $relative -match '^assets[\\/]maps([\\/]|$)') { continue }

    $sourceFile = Resolve-ChildPath $sourceEditorRoot $relative 'Course Editor source'
    $destinationFile = Resolve-ChildPath $destinationEditorRoot $relative 'Course Editor destination'
    if (-not $sourceFile.StartsWith($editorPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Course Editor source escaped its package directory: $relative"
    }
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $destinationFile) | Out-Null
    if (Copy-StagedFile $sourceFile $destinationFile) { $editorFilesCopied++ } else { $editorFilesInPlace++ }
}

if (-not (Test-Path -LiteralPath $destinationCatalog -PathType Leaf)) {
    $sourceCatalog = Resolve-ChildPath $sourceEditorRoot 'catalog.js' 'Catalog placeholder'
    Copy-Item -LiteralPath $sourceCatalog -Destination $destinationCatalog
}

$destinationSampleCourse = Resolve-ChildPath $destinationDataRoot 'SampleMeadowNine.json' 'Installed sample course'
if (-not (Test-Path -LiteralPath $destinationSampleCourse -PathType Leaf)) {
    Copy-Item -LiteralPath $sourceSampleCourse -Destination $destinationSampleCourse
}

# --- the course library -----------------------------------------------------------
# Player content - course JSON and card images, imported map bundles - lives outside the game and
# mod folders, in a library folder named by a course-library.txt pointer beside the plugin dll. The
# setup creates the library when the pointer is new and moves content that accumulated in the plugin
# folder (older installs, or packages installed by an older package script) into it, so the plugin
# folder holds program files and the library is the single source of truth for content.
$libraryPointer = Resolve-ChildPath $destinationPluginRoot 'course-library.txt' 'Course library pointer'
$libraryRoot = $null
if (-not [string]::IsNullOrWhiteSpace($CourseLibrary)) {
    $libraryRoot = [IO.Path]::GetFullPath($CourseLibrary)
} elseif (-not [string]::IsNullOrWhiteSpace($env:DGM_COURSE_LIBRARY)) {
    $libraryRoot = [IO.Path]::GetFullPath($env:DGM_COURSE_LIBRARY)
}
if ($libraryRoot) {
    Set-Content -LiteralPath $libraryPointer -Value $libraryRoot -Encoding ASCII
    Write-Host "Course library: $libraryRoot (named by course-library.txt beside the plugin)."
} elseif (Test-Path -LiteralPath $libraryPointer -PathType Leaf) {
    $libraryRoot = (Get-Content -LiteralPath $libraryPointer -TotalCount 1).Trim()
    if (-not [IO.Path]::IsPathRooted($libraryRoot)) {
        throw "The course library pointer does not name an absolute folder: $libraryPointer"
    }
    Write-Host "Course library: $libraryRoot (from course-library.txt beside the plugin)."
} else {
    $libraryRoot = if (Test-Path -LiteralPath 'C:\Games' -PathType Container) {
        'C:\Games\DiscGolfMasters_Courses'
    } else {
        Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Disc Golf Masters Courses'
    }
    Set-Content -LiteralPath $libraryPointer -Value $libraryRoot -Encoding ASCII
    Write-Host "Course library: $libraryRoot (named by course-library.txt beside the plugin)."
}
Assert-NoReparsePoints ([IO.Path]::GetPathRoot($libraryRoot)) (Join-Path $libraryRoot 'Data')
Assert-NoReparsePoints ([IO.Path]::GetPathRoot($libraryRoot)) (Join-Path $libraryRoot 'Maps')
New-Item -ItemType Directory -Force -Path (Join-Path $libraryRoot 'Data'), (Join-Path $libraryRoot 'Maps') | Out-Null

# Layout migration from the pre-rename folders: a plugin-folder or library Courses\ folder
# splits into Data\ (generated course JSONs) and Maps\ (cards, source documents, bundles);
# a library Studio\ folder's .dgcourse.json documents move into Maps\. Files that differ are
# left in place and reported, exactly like the content move below.
foreach ($legacyFolder in @((Join-Path $destinationPluginRoot 'Courses'), (Join-Path $libraryRoot 'Courses'))) {
    if (-not (Test-Path -LiteralPath $legacyFolder -PathType Container)) { continue }
    foreach ($legacyFile in (Get-ChildItem -LiteralPath $legacyFolder -File -Recurse)) {
        $legacyRelative = Get-RelativePathUnderRoot $legacyFolder $legacyFile.FullName 'Course content'
        $destFolder = if ([IO.Path]::GetExtension($legacyFile.Name) -ieq '.json' -and $legacyFile.Name -notlike '*.dgcourse.json') { 'Data' } else { 'Maps' }
        $legacyTarget = Join-Path $libraryRoot (Join-Path $destFolder $legacyRelative)
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $legacyTarget) | Out-Null
        if (-not (Test-Path -LiteralPath $legacyTarget)) {
            Move-Item -LiteralPath $legacyFile.FullName -Destination $legacyTarget
            Write-Host "  migrated legacy content: $legacyFolder\$legacyRelative -> $destFolder\$legacyRelative"
        } elseif ((Get-FileHash -LiteralPath $legacyFile.FullName -Algorithm SHA256).Hash -eq
                  (Get-FileHash -LiteralPath $legacyTarget -Algorithm SHA256).Hash) {
            Remove-Item -LiteralPath $legacyFile.FullName
        } else {
            Write-Warning "Legacy content stayed because the library holds a different '$destFolder\$legacyRelative': $($legacyFile.FullName)"
        }
    }
}
$legacyStudio = Join-Path $libraryRoot 'Studio'
if (Test-Path -LiteralPath $legacyStudio -PathType Container) {
    foreach ($doc in (Get-ChildItem -LiteralPath $legacyStudio -File -Filter '*.dgcourse.json')) {
        $docTarget = Join-Path $libraryRoot (Join-Path 'Maps' $doc.Name)
        if (-not (Test-Path -LiteralPath $docTarget)) { Move-Item -LiteralPath $doc.FullName -Destination $docTarget; Write-Host "  migrated source document: Studio\$($doc.Name) -> Maps\$($doc.Name)" }
        elseif ((Get-FileHash -LiteralPath $doc.FullName -Algorithm SHA256).Hash -eq (Get-FileHash -LiteralPath $docTarget -Algorithm SHA256).Hash) { Remove-Item -LiteralPath $doc.FullName }
        else { Write-Warning "Source document stayed because the library holds a different 'Maps\$($doc.Name)': $($doc.FullName)" }
    }
}

foreach ($contentFolder in @('Data', 'Maps')) {
    $sourceFolder = Join-Path $destinationPluginRoot $contentFolder
    if (-not (Test-Path -LiteralPath $sourceFolder -PathType Container)) { continue }
    foreach ($contentFile in (Get-ChildItem -LiteralPath $sourceFolder -File -Recurse)) {
        $contentRelative = Get-RelativePathUnderRoot $sourceFolder $contentFile.FullName 'Course content'
        $libraryTarget = Join-Path $libraryRoot (Join-Path $contentFolder $contentRelative)
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $libraryTarget) | Out-Null
        if (-not (Test-Path -LiteralPath $libraryTarget)) {
            Move-Item -LiteralPath $contentFile.FullName -Destination $libraryTarget
            Write-Host "  moved content to the library: $contentFolder\$contentRelative"
        } elseif ((Get-FileHash -LiteralPath $contentFile.FullName -Algorithm SHA256).Hash -eq
                  (Get-FileHash -LiteralPath $libraryTarget -Algorithm SHA256).Hash) {
            # The library already holds the exact same bytes; the plugin-side copy is a duplicate.
            Remove-Item -LiteralPath $contentFile.FullName
        } else {
            Write-Warning "Course content stayed in the plugin folder because the library holds a different '$contentFolder\$contentRelative': $($contentFile.FullName)"
        }
    }
}

# The shared mod loader keeps the record of which files belong to which mod. Register with it when
# this game folder has a loader, so uninstalling Course Studio later removes only these files and
# leaves the loader, the other mod, and everything under Data\ and Maps\ alone.
$loaderModule = Join-Path $packageRoot 'vendor\mod-loader\ModLoader.ps1'
if (Test-Path -LiteralPath $loaderModule -PathType Leaf) {
    . $loaderModule
    $loaderState = Get-DgmGameFolderState -GameDir $gameRootFull
    if ($loaderState.IniOwnership -eq 'foreign') {
        Write-Warning 'doorstop_config.ini carries a marker the Disc Golf Masters mod loader does not know; Course Studio installed its plugin but changed no loader file.'
    }
    $loaderRoot = if ($loaderState.IniOwnership -eq 'loader' -or $loaderState.IniOwnership -eq 'adopted') {
        Resolve-DgmLoaderRoot -GameDir $gameRootFull
    } else { $null }
    if ($loaderRoot) {
        $installedDll = Resolve-ChildPath $destinationPluginRoot 'CustomCourseLoader.dll' 'Installed plugin DLL'
        Register-DgmMod -GameDir $gameRootFull -LoaderRoot $loaderRoot -ModId 'coursestudio' -Name 'Course Studio' `
            -Version ([string]$manifest.pluginVersion) -PluginPath $installedDll -Files @($installedDll) `
            -Keep @((Join-Path $libraryRoot 'Data'), (Join-Path $libraryRoot 'Maps'), $destinationDataRoot, $destinationMapsRoot, $destinationEditorRoot) `
            -Installer 'Install-CourseStudio.ps1' -RecordFile (Join-Path $packageRoot 'game-root.txt') | ForEach-Object {
                Write-Host "  registered $($_.Mod['id']) v$($_.Mod['version'])"
                Write-Host "  $($_.Write['Action']) $($_.Write['Path'])"
            }
        # The switch is the player's: a dll copied over a Course Studio that is switched off stays
        # switched off, and one file is left rather than a dll beside its own renamed copy.
        foreach ($switchAction in @(Sync-DgmPluginSwitch -LoaderRoot $loaderRoot -ModId 'coursestudio' -PluginPath $installedDll)) {
            Write-Host "  $($switchAction.Action): $(if ($switchAction.From) { "$($switchAction.From) -> $($switchAction.To)" } else { $switchAction.Path })"
        }
        Set-Content -LiteralPath (Join-Path $packageRoot 'game-root.txt') -Value $gameRootFull -Encoding ASCII
        Set-Content -LiteralPath (Join-Path $packageRoot 'loader-root.txt') -Value $loaderRoot -Encoding ASCII
        Write-Host "Registered in the mod loader registry: $loaderRoot\loader-mods.json"
    }
}

Write-Host "Installed Course Studio $($manifest.pluginVersion) to $gameRootFull."
Write-Host "Active plugin folder: $destinationPluginRoot"
Write-Host "Updated $editorFilesCopied editor files; preserved existing course, map, card, generated catalog, map preview, and personal-best data."
if ($editorFilesInPlace) {
    Write-Host "  $editorFilesInPlace editor files were already in the folder this package sits in, which is the loader's plugin folder: nothing was copied over itself."
}
