[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$ArchivePath,
    [Parameter(Mandatory=$true)][string]$BepInExArchive,
    [Parameter(Mandatory=$true)][string]$NodeBinary,
    [string]$SetupScriptPath
)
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
$root = Join-Path ([IO.Path]::GetTempPath()) ('DgmOneClickTest-' + [Guid]::NewGuid().ToString('N'))
$game = Join-Path $root 'Game'
$package = Join-Path $root 'Package'
# The course library lives beside the fixture so the fixture run never touches the machine's library.
$env:DGM_COURSE_LIBRARY = Join-Path $root 'CourseLibrary'
function Assert-Test([bool]$condition, [string]$message) { if (-not $condition) { throw "One-click setup test failed: $message" } }
try {
    New-Item -ItemType Directory -Path $game -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $game 'Disc Golf Masters.exe'), 'fixture')
    Expand-Archive -LiteralPath (Resolve-Path -LiteralPath $ArchivePath).Path -DestinationPath $package
    $setup = Join-Path $package 'Setup-CourseStudio.ps1'
    if ($SetupScriptPath) {
        $sourceSetup = (Resolve-Path -LiteralPath $SetupScriptPath).Path
        Copy-Item -LiteralPath $sourceSetup -Destination $setup -Force
        Copy-Item -LiteralPath (Join-Path (Split-Path -Parent $sourceSetup) 'Install-CourseStudio.ps1') -Destination (Join-Path $package 'Install-CourseStudio.ps1') -Force
    }
    & $setup -GameRoot $game -PackageRoot $package -AllowDraft -NoShortcut -BepInExArchive $BepInExArchive -NodeBinary $NodeBinary
    $plugin = Join-Path $game 'BepInEx\plugins\CustomCourseLoader'
    Assert-Test (Test-Path -LiteralPath (Join-Path $game 'winhttp.dll')) 'BepInEx bootstrap was not installed'
    Assert-Test (Test-Path -LiteralPath (Join-Path $game 'BepInEx\core\BepInEx.Unity.IL2CPP.dll')) 'BepInEx IL2CPP was not installed'
    Assert-Test (Test-Path -LiteralPath (Join-Path $plugin 'CustomCourseLoader.dll')) 'map loader was not installed'
    Assert-Test (Test-Path -LiteralPath (Join-Path $plugin 'CourseEditor\runtime\node.exe')) 'portable runtime was not installed'
    $course = Join-Path $plugin 'Courses\player-course.json'
    $map = Join-Path $plugin 'Maps\keep\scene.bundle'
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $map) | Out-Null
    [IO.File]::WriteAllText($course, 'preserve-course')
    [IO.File]::WriteAllText($map, 'preserve-map')
    $otherPlugin = Join-Path $game 'BepInEx\plugins\OtherMod\OtherMod.dll'
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $otherPlugin) | Out-Null
    [IO.File]::WriteAllText($otherPlugin, 'preserve-other-plugin')
    $doorstop = Join-Path $game 'doorstop_config.ini'
    [IO.File]::AppendAllText($doorstop, "`r`n# Other mod installer settings must survive Course Studio setup.`r`n")
    $oldConfig = (Get-FileHash -LiteralPath $doorstop).Hash
    $oldCore = (Get-FileHash -LiteralPath (Join-Path $game 'BepInEx\core\BepInEx.Core.dll')).Hash
    & $setup -GameRoot $game -PackageRoot $package -AllowDraft -NoShortcut
    # The update moved the plugin folder's course and map content into the course library; the bytes
    # must survive the move, and the plugin folder must not keep a second copy.
    $libraryCourse = Join-Path $env:DGM_COURSE_LIBRARY 'Courses\player-course.json'
    $libraryMap = Join-Path $env:DGM_COURSE_LIBRARY 'Maps\keep\scene.bundle'
    Assert-Test ((Get-Content -LiteralPath $libraryCourse -Raw) -eq 'preserve-course') 'player course was changed or lost in the move to the course library'
    Assert-Test ((Get-Content -LiteralPath $libraryMap -Raw) -eq 'preserve-map') 'player map was changed or lost in the move to the course library'
    Assert-Test (-not (Test-Path -LiteralPath $course)) 'player course was left behind in the plugin folder after the move to the course library'
    Assert-Test (-not (Test-Path -LiteralPath $map)) 'player map was left behind in the plugin folder after the move to the course library'
    Assert-Test ((Get-FileHash -LiteralPath (Join-Path $game 'BepInEx\core\BepInEx.Core.dll')).Hash -eq $oldCore) 'existing BepInEx was changed'
    Assert-Test ((Get-FileHash -LiteralPath $doorstop).Hash -eq $oldConfig) 'existing Doorstop configuration was changed'
    Assert-Test ((Get-Content -LiteralPath $otherPlugin -Raw) -eq 'preserve-other-plugin') 'other plugin was changed'

    # A second mod installer can leave a valid Doorstop config/bootstrap/runtime
    # before Course Studio supplies the BepInEx core. Preserve all shared bytes.
    $sharedGame = Join-Path $root 'SharedLoaderGame'
    New-Item -ItemType Directory -Path $sharedGame | Out-Null
    [IO.File]::WriteAllText((Join-Path $sharedGame 'Disc Golf Masters.exe'), 'fixture')
    foreach ($relative in @('doorstop_config.ini', 'winhttp.dll', '.doorstop_version', 'dotnet\coreclr.dll')) {
        $destination = Join-Path $sharedGame $relative
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $destination) | Out-Null
        Copy-Item -LiteralPath (Join-Path $game $relative) -Destination $destination
    }
    $sharedPlugin = Join-Path $sharedGame 'BepInEx\plugins\OtherMod.dll'
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $sharedPlugin) | Out-Null
    [IO.File]::WriteAllText($sharedPlugin, 'preserve-other-plugin')
    # The ini copied from the first game names that game's folders. What this fixture models is an
    # installer that left an ini naming THIS game - the loader writes absolute paths, so the copy has
    # to be rewritten the way an installer standing here would write it.
    $sharedIni = Join-Path $sharedGame 'doorstop_config.ini'
    [IO.File]::WriteAllText($sharedIni, (Get-Content -LiteralPath $sharedIni -Raw).Replace($game, $sharedGame))
    $sharedConfigHash = (Get-FileHash -LiteralPath $sharedIni).Hash
    & $setup -GameRoot $sharedGame -PackageRoot $package -AllowDraft -NoShortcut -BepInExArchive $BepInExArchive -NodeBinary $NodeBinary
    Assert-Test ((Get-FileHash -LiteralPath $sharedIni).Hash -eq $sharedConfigHash) 'shared Doorstop config was not preserved'
    Assert-Test ((Get-Content -LiteralPath $sharedPlugin -Raw) -eq 'preserve-other-plugin') 'shared other plugin was changed'
    Assert-Test (Test-Path -LiteralPath (Join-Path $sharedGame 'BepInEx\core\BepInEx.Unity.IL2CPP.dll')) 'BepInEx was not installed beside compatible shared files'
    Assert-Test (Test-Path -LiteralPath (Join-Path $sharedGame 'BepInEx\plugins\CustomCourseLoader\CustomCourseLoader.dll')) 'Course Studio was not installed beside the other mod'

    # TechDiscMod's old install keeps its entire BepInEx deployment outside the game, uses absolute
    # Doorstop paths, and carries the marker the loader adopts. Course Studio installs into that
    # active host, not a second one, and the paths that host was written with are kept.
    $externalGame = Join-Path $root 'ExternalLoaderGame'
    $externalDeploy = Join-Path $root 'Tech Disc Mod'
    New-Item -ItemType Directory -Path $externalGame, $externalDeploy | Out-Null
    [IO.File]::WriteAllText((Join-Path $externalGame 'Disc Golf Masters.exe'), 'fixture')
    Copy-Item -LiteralPath (Join-Path $game 'BepInEx') -Destination $externalDeploy -Recurse
    Copy-Item -LiteralPath (Join-Path $game 'winhttp.dll') -Destination $externalGame
    $externalBep = Join-Path $externalDeploy 'BepInEx'
    $externalTarget = Join-Path $externalBep 'core\BepInEx.Unity.IL2CPP.dll'
    $externalConfig = "# TechDiscInput doorstop config`r`n[General]`r`nenabled = true`r`ntarget_assembly=$externalTarget`r`n[Il2Cpp]`r`ncoreclr_path=$externalDeploy\dotnet\coreclr.dll`r`ncorlib_dir=$externalDeploy\dotnet`r`n"
    [IO.File]::WriteAllText((Join-Path $externalGame 'doorstop_config.ini'), $externalConfig)
    $externalCoreHash = (Get-FileHash -LiteralPath $externalTarget).Hash
    # This phase gets its own library, and an existing course in the external plugin folder: the
    # install must move that content into the library instead of leaving it behind the active host.
    $externalLibrary = Join-Path $root 'ExternalLibrary'
    $env:DGM_COURSE_LIBRARY = $externalLibrary
    $externalCourseDir = Join-Path $externalBep 'plugins\CustomCourseLoader\Courses'
    New-Item -ItemType Directory -Force -Path $externalCourseDir | Out-Null
    [IO.File]::WriteAllText((Join-Path $externalCourseDir 'player-course.json'), 'preserve-course')
    & $setup -GameRoot $externalGame -PackageRoot $package -AllowDraft -NoShortcut
    Assert-Test (Test-Path -LiteralPath (Join-Path $externalBep 'plugins\CustomCourseLoader\CustomCourseLoader.dll')) 'external active host did not receive Course Studio'
    Assert-Test (-not (Test-Path -LiteralPath (Join-Path $externalGame 'BepInEx'))) 'a second inactive BepInEx was created in the game'
    Assert-Test ((Get-Content -LiteralPath (Join-Path $externalGame 'doorstop_config.ini') -Raw) -eq $externalConfig) 'TechDiscMod configuration was changed'
    Assert-Test ((Get-FileHash -LiteralPath $externalTarget).Hash -eq $externalCoreHash) 'external core was changed'
    Assert-Test ((Get-Content -LiteralPath (Join-Path $externalBep 'plugins\OtherMod\OtherMod.dll') -Raw) -eq 'preserve-other-plugin') 'external other plugin was changed'
    Assert-Test ((Get-Content -LiteralPath (Join-Path $externalLibrary 'Courses\player-course.json') -Raw) -eq 'preserve-course') 'external course was changed or lost in the move to the course library'
    Assert-Test (-not (Test-Path -LiteralPath (Join-Path $externalCourseDir 'player-course.json'))) 'external course was left behind in the plugin folder after the move to the course library'

    foreach ($case in @('ForeignTarget', 'Disabled', 'DuplicateTarget', 'ForeignTargetWithCore', 'MissingHook')) {
        $conflictGame = Join-Path $root $case
        New-Item -ItemType Directory -Path $conflictGame | Out-Null
        [IO.File]::WriteAllText((Join-Path $conflictGame 'Disc Golf Masters.exe'), 'fixture')
        $configText = "[General]`r`nenabled = true`r`ntarget_assembly = BepInEx\core\BepInEx.Unity.IL2CPP.dll`r`n"
        $expectedError = switch ($case) {
            'Disabled' { $configText = $configText.Replace('enabled = true', 'enabled = false'); 'Doorstop is disabled' }
            'DuplicateTarget' { $configText += "target_assembly = OtherMod\Loader.dll`r`n"; 'Duplicate target_assembly' }
            'MissingHook' { 'startup file is missing' }
            default { $configText = $configText.Replace('BepInEx\core\BepInEx.Unity.IL2CPP.dll', 'OtherMod\Loader.dll'); 'cannot automatically combine different Doorstop entry points' }
        }
        $conflictConfig = Join-Path $conflictGame 'doorstop_config.ini'
        [IO.File]::WriteAllText($conflictConfig, $configText)
        if ($case -in @('ForeignTargetWithCore', 'MissingHook')) {
            $coreRoot = Join-Path $conflictGame 'BepInEx\core'
            New-Item -ItemType Directory -Force -Path $coreRoot | Out-Null
            foreach ($name in @('BepInEx.Core.dll','BepInEx.Unity.IL2CPP.dll')) { [IO.File]::WriteAllText((Join-Path $coreRoot $name), 'existing core') }
        }
        $fileCount = @(Get-ChildItem -LiteralPath $conflictGame -File -Recurse).Count
        $rejected = $false
        try { & $setup -GameRoot $conflictGame -PackageRoot $package -AllowDraft -NoShortcut -BepInExArchive $BepInExArchive }
        catch { $rejected = $_.Exception.Message -match $expectedError }
        Assert-Test $rejected "$case was not diagnosed before installation"
        Assert-Test ((Get-Content -LiteralPath $conflictConfig -Raw) -eq $configText) "$case configuration was changed"
        Assert-Test (@(Get-ChildItem -LiteralPath $conflictGame -File -Recurse).Count -eq $fileCount) "$case wrote loader files before rejection"
    }
    $badGame = Join-Path $root 'ConflictingGame'
    New-Item -ItemType Directory -Path $badGame | Out-Null
    [IO.File]::WriteAllText((Join-Path $badGame 'Disc Golf Masters.exe'), 'fixture')
    [IO.File]::WriteAllText((Join-Path $badGame 'winhttp.dll'), 'existing')
    $rejected = $false
    try { & $setup -GameRoot $badGame -PackageRoot $package -AllowDraft -NoShortcut -BepInExArchive $BepInExArchive }
    catch { $rejected = $_.Exception.Message -match 'overwritten' }
    Assert-Test $rejected 'setup did not reject an existing winhttp.dll'
    Assert-Test ((Get-Content -LiteralPath (Join-Path $badGame 'winhttp.dll') -Raw) -eq 'existing') 'conflicting file was changed'
    Write-Host 'One-click setup fixture passed: fresh install, portable Node, update/other-plugin preservation, compatible shared files, external TechDiscMod-style BepInEx, and preflight refusal of foreign/disabled/duplicate configs, missing startup files, and conflicting files. No game was run.'
} finally {
    $tempPrefix = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    $full = [IO.Path]::GetFullPath($root)
    if (-not $full.StartsWith($tempPrefix, [StringComparison]::OrdinalIgnoreCase) -or -not [IO.Path]::GetFileName($full).StartsWith('DgmOneClickTest-')) { throw 'Refusing to clean an unexpected test path.' }
    if (Test-Path -LiteralPath $full) { Remove-Item -LiteralPath $full -Recurse -Force }
}
