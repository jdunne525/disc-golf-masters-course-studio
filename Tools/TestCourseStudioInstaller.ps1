[CmdletBinding()]
param([string]$ArchivePath)

$ErrorActionPreference = 'Stop'
# Get-FileHash is missing from some Windows PowerShell installs (this machine's among them); the shim
# is one definition for every tool here, and it defines itself only when the cmdlet is absent.
$hashShim = @((Join-Path $PSScriptRoot 'FileHashShim.ps1'), (Join-Path $PSScriptRoot 'Tools\FileHashShim.ps1')) |
    Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if ($hashShim) { . $hashShim }
# Expand-Archive lives in a module this machine cannot load; the shim unpacks with the framework's
# zip reader instead, under the same name the calls below use.
$archiveShim = @((Join-Path $PSScriptRoot 'ArchiveShim.ps1'), (Join-Path $PSScriptRoot 'Tools\ArchiveShim.ps1')) |
    Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if ($archiveShim) { . $archiveShim }
$projectRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$buildDll = Join-Path $projectRoot 'bin\Release\net6.0\CustomCourseLoader.dll'
$installerSource = Join-Path $projectRoot 'Install-CourseStudio.ps1'
$sampleSource = Join-Path $projectRoot 'Tools\Samples\SampleMeadowNine.json'
$editorSource = Join-Path $projectRoot 'CourseEditor'
$editorPrefix = [IO.Path]::GetFullPath($editorSource).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if (-not (Test-Path -LiteralPath $buildDll -PathType Leaf)) { throw "Build output is missing: $buildDll" }

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('Dgm-CourseStudio-installer-test-' + [Guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $tempRoot) { throw "Refusing to reuse an existing temporary path: $tempRoot" }
# The course library lives beside the fixture, outside every fake game folder, so a test run never
# touches this machine's library and every install under test writes its pointer into the fixture.
$libraryRoot = Join-Path $tempRoot 'CourseLibrary'
$env:DGM_COURSE_LIBRARY = $libraryRoot
$packageRoot = Join-Path $tempRoot 'Package'
$freshGameRoot = Join-Path $tempRoot 'FreshGame'
$updateGameRoot = Join-Path $tempRoot 'UpdateGame'

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "Course Studio installer check failed: $Message" }
}

function Get-Hash([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function New-FakeGameRoot([string]$Path) {
    $core = Join-Path $Path 'BepInEx\core'
    New-Item -ItemType Directory -Force -Path $core | Out-Null
    [IO.File]::WriteAllText((Join-Path $core 'BepInEx.Core.dll'), 'fake BepInEx core')
    [IO.File]::WriteAllText((Join-Path $core 'BepInEx.Unity.IL2CPP.dll'), 'fake BepInEx IL2CPP')
    [IO.File]::WriteAllText((Join-Path $Path 'winhttp.dll'), 'fake Doorstop')
    [IO.File]::WriteAllText((Join-Path $Path 'doorstop_config.ini'), "[General]`r`nenabled = true`r`ntarget_assembly = BepInEx\core\BepInEx.Unity.IL2CPP.dll`r`n")
}

try {
    $packagePluginRoot = Join-Path $packageRoot 'BepInEx\plugins\CustomCourseLoader'
    $packageEditorRoot = Join-Path $packagePluginRoot 'CourseEditor'
    New-Item -ItemType Directory -Force -Path $packageEditorRoot, (Join-Path $packagePluginRoot 'Courses') | Out-Null
    Copy-Item -LiteralPath $installerSource -Destination (Join-Path $packageRoot 'Install-CourseStudio.ps1')
    Copy-Item -LiteralPath $buildDll -Destination (Join-Path $packagePluginRoot 'CustomCourseLoader.dll')
    Copy-Item -LiteralPath $sampleSource -Destination (Join-Path $packagePluginRoot 'Courses\SampleMeadowNine.json')

    foreach ($file in Get-ChildItem -LiteralPath $editorSource -File -Recurse) {
        $relative = [IO.Path]::GetFullPath($file.FullName).Substring($editorPrefix.Length)
        if ($relative -ieq 'catalog.js' -or $relative -match '^assets[\\/]maps([\\/]|$)') { continue }
        $destination = Join-Path $packageEditorRoot $relative
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $destination) | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $destination
    }
    [IO.File]::WriteAllText((Join-Path $packageEditorRoot 'catalog.js'), 'window.DGM_BUILTIN_COURSES = { version: 1, courses: [] };')

    $versionLine = Select-String -LiteralPath (Join-Path $projectRoot 'Plugin.cs') -Pattern 'PluginVersion\s*=\s*"([^"]+)"' | Select-Object -First 1
    $version = $versionLine.Matches[0].Groups[1].Value
    $manifest = [ordered]@{ pluginVersion = $version; draft = $true }
    [IO.File]::WriteAllText((Join-Path $packageRoot 'package-manifest.json'), ($manifest | ConvertTo-Json), [Text.UTF8Encoding]::new($false))

    New-FakeGameRoot $freshGameRoot
    & (Join-Path $packageRoot 'Install-CourseStudio.ps1') -GameRoot $freshGameRoot -AllowDraft
    $freshPluginRoot = Join-Path $freshGameRoot 'BepInEx\plugins\CustomCourseLoader'
    Assert-True ((Get-Hash (Join-Path $freshPluginRoot 'CustomCourseLoader.dll')) -eq (Get-Hash $buildDll)) 'fresh install did not copy the plugin DLL.'
    Assert-True (Test-Path -LiteralPath (Join-Path $freshPluginRoot 'course-library.txt') -PathType Leaf) 'fresh install did not write the course library pointer.'
    Assert-True ((Get-Hash (Join-Path $libraryRoot 'Courses\SampleMeadowNine.json')) -eq (Get-Hash $sampleSource)) 'fresh install did not place the sample course in the course library.'
    Assert-True (Test-Path -LiteralPath (Join-Path $freshPluginRoot 'CourseEditor\catalog.js') -PathType Leaf) 'fresh install did not create the generated-catalog placeholder.'
    Assert-True (Test-Path -LiteralPath (Join-Path $freshPluginRoot 'CourseEditor\assets\maps') -PathType Container) 'fresh install did not create the map-preview folder.'
    Assert-True (Test-Path -LiteralPath (Join-Path $freshPluginRoot 'Maps') -PathType Container) 'fresh install did not create the Maps folder.'

    New-FakeGameRoot $updateGameRoot
    $updatePluginRoot = Join-Path $updateGameRoot 'BepInEx\plugins\CustomCourseLoader'
    $updateCoursesRoot = Join-Path $updatePluginRoot 'Courses'
    $updateMapsRoot = Join-Path $updatePluginRoot 'Maps\ExistingMap'
    $updateEditorRoot = Join-Path $updatePluginRoot 'CourseEditor'
    $updateMapPreview = Join-Path $updateEditorRoot 'assets\maps\player-preview.png'
    $personalBestPath = Join-Path $updateGameRoot 'BepInEx\config\CustomCourseLoader.personal-bests.json'
    New-Item -ItemType Directory -Force -Path $updateCoursesRoot, $updateMapsRoot, (Split-Path -Parent $updateMapPreview), (Split-Path -Parent $personalBestPath) | Out-Null

    $existingSample = Join-Path $updateCoursesRoot 'SampleMeadowNine.json'
    $existingCourse = Join-Path $updateCoursesRoot 'player-course.json'
    $existingCard = Join-Path $updateCoursesRoot 'player-course-card.png'
    $existingMap = Join-Path $updateMapsRoot 'scene.bundle'
    $existingCatalog = Join-Path $updateEditorRoot 'catalog.js'
    $existingEditorIndex = Join-Path $updateEditorRoot 'index.html'
    $existingEditorCore = Join-Path $updateEditorRoot 'app-core.js'
    $oldPlugin = Join-Path $updatePluginRoot 'CustomCourseLoader.dll'
    [IO.File]::WriteAllText($existingSample, '{"user":"customized sample"}')
    [IO.File]::WriteAllText($existingCourse, '{"user":"course"}')
    [IO.File]::WriteAllBytes($existingCard, [byte[]]@(67, 65, 82, 68, 1))
    [IO.File]::WriteAllBytes($existingMap, [byte[]]@(77, 65, 80, 1))
    [IO.File]::WriteAllText($existingCatalog, 'window.DGM_BUILTIN_COURSES = { sentinel: "keep" };')
    [IO.File]::WriteAllBytes($updateMapPreview, [byte[]]@(80, 82, 69, 86, 1))
    [IO.File]::WriteAllText($personalBestPath, '{"player-layout":4}')
    [IO.File]::WriteAllBytes($oldPlugin, [byte[]]@(79, 76, 68, 1))
    [IO.File]::WriteAllText($existingEditorIndex, '<html>old</html>')
    [IO.File]::WriteAllText($existingEditorCore, '/* old editor */')

    # Course and map content migrates to the library on the update; the editor catalog, the generated
    # previews and the personal-best file stay where they are. Both locations must keep the bytes.
    $inPlacePreserved = @($existingCatalog, $updateMapPreview, $personalBestPath)
    $inPlaceHashes = @($inPlacePreserved | ForEach-Object { Get-Hash $_ })
    # This phase gets its own library: the fresh install above already filled the first one, and a
    # second library holding a different file of the same name is the conflict case the installer
    # must not silently overwrite.
    $updateLibrary = Join-Path $tempRoot 'UpdateLibrary'
    $env:DGM_COURSE_LIBRARY = $updateLibrary
    $movedPreserved = @(
        @{ Source = $existingSample; Target = (Join-Path $updateLibrary 'Courses\SampleMeadowNine.json') },
        @{ Source = $existingCourse; Target = (Join-Path $updateLibrary 'Courses\player-course.json') },
        @{ Source = $existingCard; Target = (Join-Path $updateLibrary 'Courses\player-course-card.png') },
        @{ Source = $existingMap; Target = (Join-Path $updateLibrary 'Maps\ExistingMap\scene.bundle') }
    )
    $movedHashes = @($movedPreserved | ForEach-Object { Get-Hash $_.Source })
    & (Join-Path $packageRoot 'Install-CourseStudio.ps1') -GameRoot $updateGameRoot -AllowDraft

    Assert-True ((Get-Hash $oldPlugin) -eq (Get-Hash $buildDll)) 'update did not replace the plugin DLL.'
    Assert-True ((Get-Hash $existingEditorIndex) -eq (Get-Hash (Join-Path $editorSource 'index.html'))) 'update did not refresh the editor page.'
    Assert-True ((Get-Hash $existingEditorCore) -eq (Get-Hash (Join-Path $editorSource 'app-core.js'))) 'update did not refresh the editor scripts.'
    for ($i = 0; $i -lt $inPlacePreserved.Count; $i++) {
        Assert-True ((Get-Hash $inPlacePreserved[$i]) -eq $inPlaceHashes[$i]) "update changed player data: $($inPlacePreserved[$i])"
    }
    for ($i = 0; $i -lt $movedPreserved.Count; $i++) {
        Assert-True ((Get-Hash $movedPreserved[$i].Target) -eq $movedHashes[$i]) "update changed or lost player data migrated to the library: $($movedPreserved[$i].Source)"
        Assert-True (-not (Test-Path -LiteralPath $movedPreserved[$i].Source)) "update left migrated player data behind in the plugin folder: $($movedPreserved[$i].Source)"
    }

    $releaseGameRoot = Join-Path $tempRoot 'BlockedDraftGame'
    New-FakeGameRoot $releaseGameRoot
    $blocked = $false
    try { & (Join-Path $packageRoot 'Install-CourseStudio.ps1') -GameRoot $releaseGameRoot }
    catch { $blocked = $_.Exception.Message -match 'DRAFT' }
    Assert-True $blocked 'the installer must refuse a DRAFT archive unless -AllowDraft is passed.'

    if (-not [string]::IsNullOrWhiteSpace($ArchivePath)) {
        $archiveFullPath = (Resolve-Path -LiteralPath $ArchivePath).Path
        if ([IO.Path]::GetExtension($archiveFullPath) -ine '.zip') { throw 'ArchivePath must point to a Course Studio .zip archive.' }

        $extractedPackageRoot = Join-Path $tempRoot 'ExtractedArchive'
        $archiveGameRoot = Join-Path $tempRoot 'ArchiveInstallGame'
        Expand-Archive -LiteralPath $archiveFullPath -DestinationPath $extractedPackageRoot
        New-FakeGameRoot $archiveGameRoot

        $archivePluginRoot = Join-Path $archiveGameRoot 'BepInEx\plugins\CustomCourseLoader'
        $archiveEditorRoot = Join-Path $archivePluginRoot 'CourseEditor'
        $archiveData = @(
            @{ Path = (Join-Path $archivePluginRoot 'Courses\player-course.json'); Content = '{"preserve":"course"}' },
            @{ Path = (Join-Path $archivePluginRoot 'Maps\existing-map\scene.bundle'); Content = 'map-data' },
            @{ Path = (Join-Path $archivePluginRoot 'Courses\player-course-card.png'); Content = 'card-data' },
            @{ Path = (Join-Path $archiveEditorRoot 'catalog.js'); Content = 'window.DGM_BUILTIN_COURSES = { sentinel: "preserve" };' },
            @{ Path = (Join-Path $archiveEditorRoot 'assets\maps\player-preview.png'); Content = 'preview-data' },
            @{ Path = (Join-Path $archiveGameRoot 'BepInEx\config\CustomCourseLoader.personal-bests.json'); Content = '{"preserve":"best"}' }
        )
        foreach ($item in $archiveData) {
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $item.Path) | Out-Null
            [IO.File]::WriteAllText($item.Path, $item.Content)
        }
        $archiveDataHashes = @($archiveData | ForEach-Object { Get-Hash $_.Path })

        $archiveLibrary = Join-Path $tempRoot 'ArchiveLibrary'
        $env:DGM_COURSE_LIBRARY = $archiveLibrary
        $extractedManifest = Get-Content -LiteralPath (Join-Path $extractedPackageRoot 'package-manifest.json') -Raw | ConvertFrom-Json
        $extractedInstaller = Join-Path $extractedPackageRoot 'Install-CourseStudio.ps1'
        if ($extractedManifest.draft) {
            & $extractedInstaller -GameRoot $archiveGameRoot -AllowDraft
        }
        else {
            & $extractedInstaller -GameRoot $archiveGameRoot
        }

        $archiveInstalledDll = Join-Path $archivePluginRoot 'CustomCourseLoader.dll'
        $archivePackagedDll = Join-Path $extractedPackageRoot 'BepInEx\plugins\CustomCourseLoader\CustomCourseLoader.dll'
        Assert-True ((Get-Hash $archiveInstalledDll) -eq (Get-Hash $archivePackagedDll)) 'the archive installer did not copy its packaged plugin DLL.'
        Assert-True (Test-Path -LiteralPath (Join-Path $archiveLibrary 'Courses\SampleMeadowNine.json') -PathType Leaf) 'the archive installer did not place the bundled sample course in the course library.'
        for ($i = 0; $i -lt $archiveData.Count; $i++) {
            $checkPath = $archiveData[$i].Path
            $archiveRelative = $archiveData[$i].Path.Substring($archivePluginRoot.Length + 1)
            $archiveTop = $archiveRelative.Split([char[]]@([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar), [StringSplitOptions]::RemoveEmptyEntries)[0]
            if ($archiveTop -ieq 'Courses' -or $archiveTop -ieq 'Maps') {
                $checkPath = Join-Path $archiveLibrary $archiveRelative
                Assert-True (-not (Test-Path -LiteralPath $archiveData[$i].Path)) "the archive installer left migrated player data behind in the plugin folder: $($archiveData[$i].Path)"
            }
            Assert-True ((Get-Hash $checkPath) -eq $archiveDataHashes[$i]) "the archive installer changed existing player data: $($archiveData[$i].Path)"
        }

        # The one-click bootstrap launches setup with Windows PowerShell -File.
        # In Windows PowerShell 5.1, $PSScriptRoot can be empty in an advanced
        # script's parameter defaults even though it is set in the script body.
        $setupScript = Join-Path $extractedPackageRoot 'Setup-CourseStudio.ps1'
        $directGameRoot = Join-Path $tempRoot 'DirectSetupGame'
        New-FakeGameRoot $directGameRoot
        [IO.File]::WriteAllText((Join-Path $directGameRoot 'Disc Golf Masters.exe'), '')
        $portableNode = Join-Path $directGameRoot 'BepInEx\plugins\CustomCourseLoader\CourseEditor\runtime\node.exe'
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $portableNode) | Out-Null
        [IO.File]::WriteAllText($portableNode, 'fake portable node')
        $windowsPowerShell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
        $setupArguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $setupScript, '-GameRoot', $directGameRoot, '-NoShortcut')
        if ($extractedManifest.draft) { $setupArguments += '-AllowDraft' }
        & $windowsPowerShell @setupArguments
        Assert-True ($LASTEXITCODE -eq 0) 'direct Windows PowerShell -File setup failed.'
        Assert-True ((Get-Hash (Join-Path $directGameRoot 'BepInEx\plugins\CustomCourseLoader\CustomCourseLoader.dll')) -eq (Get-Hash $archivePackagedDll)) 'direct setup did not install the packaged plugin.'

        # The desktop window ships in the package, and the loader registry names it as the panel to run,
        # which is what the mod loader's manager button opens.
        foreach ($guiFile in @('CourseStudioManager.exe', 'CourseStudioManager.dll', 'CourseStudioManager.runtimeconfig.json', 'CourseStudioManager.deps.json')) {
            Assert-True (Test-Path -LiteralPath (Join-Path $extractedPackageRoot $guiFile) -PathType Leaf) "the archive does not carry $guiFile at its root."
        }
        $guiExe = Join-Path $extractedPackageRoot 'CourseStudioManager.exe'
        # Only Setup-CourseStudio.ps1 names a control panel; Install-CourseStudio.ps1 puts the plugin
        # and editor down and leaves the panel to the setup program.
        $registryJson = Get-Content -LiteralPath (Join-Path $directGameRoot 'loader-mods.json') -Raw | ConvertFrom-Json
        $modPanel = @( $registryJson.mods | Where-Object { $_.id -eq 'coursestudio' } )[0].controlPanel
        Assert-True ($modPanel -eq $guiExe) "the registry names '$modPanel', not the Course Studio Manager."
        $offerPanel = @( $registryJson.offers | Where-Object { $_.id -eq 'coursestudio' } )[0].controlPanel
        Assert-True ($offerPanel -eq $guiExe) "the offer names '$offerPanel', not the Course Studio Manager."

        # A package built without the window still installs, and its panel falls back to the editor.
        $noGuiPackage = Join-Path $tempRoot 'PackageWithoutGui'
        Expand-Archive -LiteralPath $archiveFullPath -DestinationPath $noGuiPackage
        Remove-Item -LiteralPath (Join-Path $noGuiPackage 'CourseStudioManager.exe') -Force
        $noGuiGameRoot = Join-Path $tempRoot 'NoGuiGame'
        New-FakeGameRoot $noGuiGameRoot
        [IO.File]::WriteAllText((Join-Path $noGuiGameRoot 'Disc Golf Masters.exe'), '')
        $noGuiArguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $noGuiPackage 'Setup-CourseStudio.ps1'), '-GameRoot', $noGuiGameRoot, '-NoShortcut')
        if ($extractedManifest.draft) { $noGuiArguments += '-AllowDraft' }
        & $windowsPowerShell @noGuiArguments
        Assert-True ($LASTEXITCODE -eq 0) 'setup of a package without the manager failed.'
        $noGuiRegistry = Get-Content -LiteralPath (Join-Path $noGuiGameRoot 'loader-mods.json') -Raw | ConvertFrom-Json
        $fallbackPanel = @( $noGuiRegistry.mods | Where-Object { $_.id -eq 'coursestudio' } )[0].controlPanel
        Assert-True ($fallbackPanel -eq (Join-Path $noGuiPackage 'CourseStudioEditor.cmd')) "without the manager the panel should be the editor, not '$fallbackPanel'."
    }

    $result = 'fresh install, update preservation, and default DRAFT refusal'
    if (-not [string]::IsNullOrWhiteSpace($ArchivePath)) { $result += ', plus extracted archive install, preservation, and direct Windows PowerShell setup' }
    Write-Host "Course Studio package installer checks passed: $result."
}
finally {
    $fullTarget = [IO.Path]::GetFullPath($tempRoot)
    $tempBasePrefix = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if (-not $fullTarget.StartsWith($tempBasePrefix, [StringComparison]::OrdinalIgnoreCase) -or
        -not [IO.Path]::GetFileName($fullTarget).StartsWith('Dgm-CourseStudio-installer-test-', [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to remove an unexpected temporary path: $fullTarget"
    }
    if ((Test-Path -LiteralPath $fullTarget) -and ((Get-Item -LiteralPath $fullTarget -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Refusing to remove a linked temporary path: $fullTarget"
    }
    if (Test-Path -LiteralPath $fullTarget) { Remove-Item -LiteralPath $fullTarget -Recurse -Force }
    if (Test-Path -LiteralPath $fullTarget) { throw "Temporary installer test files remain: $fullTarget" }
}
