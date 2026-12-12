param(
    [string]$GameRoot,
    [string]$Configuration = 'Release',
    [switch]$SkipInteropGate
)

# Get-FileHash is missing from some Windows PowerShell installs (this machine's among them); the shim
# is one definition for every tool here (Tools\FileHashShim.ps1), and it defines itself only when the
# cmdlet is absent.
$hashShim = @((Join-Path $PSScriptRoot 'FileHashShim.ps1'), (Join-Path $PSScriptRoot 'Tools\FileHashShim.ps1')) |
    Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if ($hashShim) { . $hashShim }

# The mod loader library this repo runs is pinned by hash, and the copy is checked against that pin and
# against the loader repo's current file before anything is compiled: a build on a copy that drifted
# would install against loader code this repo cannot vouch for. The check is pinned in beside the copy
# (vendor\mod-loader\check-loader-sync.ps1), and tools\pin-loader.ps1 in the loader repo writes the
# copy and the recorded hash together.
$syncCheck = Join-Path $PSScriptRoot 'vendor\mod-loader\check-loader-sync.ps1'
if (Test-Path -LiteralPath $syncCheck -PathType Leaf) {
    $syncOut = (& powershell.exe -NoProfile -ExecutionPolicy Bypass -File $syncCheck 2>&1 |
        ForEach-Object { "$_" }) -join "`n"
    if ($LASTEXITCODE -ne 0) {
        throw "the pinned mod loader is not in sync, so this build stops: `n$syncOut`nRe-pin it with tools\pin-loader.ps1 in the mod loader repo."
    }
}

# Build against the interop the installed game generated, which is the only reference set that
# means anything: a member Unity's own assemblies carry but this build's interop does not compiles
# here and throws MissingMethodException in the game. The mod loader says where that interop is.
if ([string]::IsNullOrWhiteSpace($GameRoot)) {
    $resolveLoader = Join-Path $PSScriptRoot 'Tools\Resolve-LoaderRoot.ps1'
    if (Test-Path -LiteralPath $resolveLoader -PathType Leaf) {
        $found = (& powershell.exe -NoProfile -ExecutionPolicy Bypass -File $resolveLoader 2>&1 |
            ForEach-Object { "$_" }) -join "`n"
        if ($LASTEXITCODE -eq 0) {
            $GameRoot = ($found -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -Last 1).Trim()
        }
        else {
            Write-Warning "the mod loader did not answer where this game's loader is: $($found.Trim())"
        }
    }
}
if ([string]::IsNullOrWhiteSpace($GameRoot)) { $GameRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path }
$interopMarker = Join-Path $GameRoot 'BepInEx\interop\Assembly-CSharp.dll'
if (-not (Test-Path -LiteralPath $interopMarker -PathType Leaf)) {
    throw "No generated interop at $interopMarker. Build against the installed game's BepInEx\interop (the mod loader reports it with Tools\Resolve-LoaderRoot.ps1), not Unity's own reference assemblies; pass -GameRoot <loader root> when the loader is elsewhere."
}
$project = Join-Path $PSScriptRoot 'CustomCourseLoader.csproj'
$pluginDir = Join-Path $GameRoot 'BepInEx\plugins\CustomCourseLoader'
$coursesDir = Join-Path $pluginDir 'Courses'
$editorDir = Join-Path $pluginDir 'CourseEditor'
$gameRootPath = (Resolve-Path -LiteralPath $GameRoot).Path.TrimEnd('\')
$localDotnet = Join-Path $PSScriptRoot '.tools\dotnet\dotnet.exe'
$pathDotnet = Get-Command dotnet.exe -ErrorAction SilentlyContinue
$pathHasCurrentSdk = $false
if ($null -ne $pathDotnet) {
    $pathSdkList = @(& $pathDotnet.Source --list-sdks)
    $pathHasCurrentSdk = @($pathSdkList | Where-Object { $_ -match '^(10|[1-9]\d)\.\d+\.\d+\s' }).Count -gt 0
}
$dotnetCommand = if ($pathHasCurrentSdk) { $pathDotnet.Source } elseif (Test-Path -LiteralPath $localDotnet) { $localDotnet } elseif ($null -ne $pathDotnet) { $pathDotnet.Source } else { throw 'Install the .NET 10 SDK or place the legacy .NET 6 SDK under .tools\dotnet.' }
$taskDotnetCliHome = Join-Path $PSScriptRoot '.tools\cli-home'
New-Item -ItemType Directory -Force -Path $taskDotnetCliHome | Out-Null
$previousDotnetCliHome = $env:DOTNET_CLI_HOME
$previousSkipFirstTime = $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE
$previousTelemetryOptOut = $env:DOTNET_CLI_TELEMETRY_OPTOUT
try {
    $env:DOTNET_CLI_HOME = $taskDotnetCliHome
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

    & $dotnetCommand build $project --configuration $Configuration "-p:GameRoot=$gameRootPath" '-p:CheckEolTargetFramework=false'
    if ($LASTEXITCODE -ne 0) {
        throw "CustomCourseLoader build failed with exit code $LASTEXITCODE."
    }
}
finally {
    $env:DOTNET_CLI_HOME = $previousDotnetCliHome
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = $previousSkipFirstTime
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = $previousTelemetryOptOut
}

New-Item -ItemType Directory -Force -Path $coursesDir | Out-Null
$builtDll = Join-Path $PSScriptRoot "bin\$Configuration\net6.0\CustomCourseLoader.dll"
$installedDll = Join-Path $pluginDir 'CustomCourseLoader.dll'
$builtHash = (Get-FileHash -LiteralPath $builtDll -Algorithm SHA256).Hash
# the release gate: nothing that asks this build for a member it does not answer leaves this folder
$interopGate = Join-Path $PSScriptRoot 'Tools\TestInteropCompatibility.ps1'
if (-not $SkipInteropGate -and (Test-Path -LiteralPath $interopGate -PathType Leaf)) {
    & $interopGate -Dll $builtDll -LoaderRoot $GameRoot -Quiet
    if ($LASTEXITCODE -ne 0) {
        throw "The interop compatibility gate failed with exit code ${LASTEXITCODE}: this build asks the installed game for a member its interop does not answer."
    }
}
$deferredInstall = $false
try {
    Copy-Item -LiteralPath $builtDll -Destination $installedDll -Force -ErrorAction Stop
}
catch {
    if ($_.Exception.Message -notmatch 'used by another process|being used') {
        throw
    }
    $deferredInstall = $true
    $installer = Join-Path $PSScriptRoot 'InstallUpdateAfterExit.ps1'
    $arguments = '-NoProfile -ExecutionPolicy Bypass -File "' + $installer + '"'
    Start-Process -FilePath 'powershell.exe' -ArgumentList $arguments -WindowStyle Hidden | Out-Null
    Write-Warning "The game currently has the plugin DLL open. The update is staged and will install when Windows releases it."
}
if (-not $deferredInstall) {
    $installedHash = (Get-FileHash -LiteralPath $installedDll -Algorithm SHA256).Hash
    if ($builtHash -ne $installedHash) {
        throw "Installed plugin hash does not match the build output ($builtHash != $installedHash)."
    }
}
$sampleCourseSource = Join-Path $PSScriptRoot 'Tools\Samples\SampleMeadowNine.json'
if (Test-Path -LiteralPath $sampleCourseSource -PathType Leaf) {
    $sampleCourseDestination = Join-Path $coursesDir 'SampleMeadowNine.json'
    if (Test-Path -LiteralPath $sampleCourseDestination) {
        Write-Host "Keeping existing course file: $sampleCourseDestination"
    }
    else {
        Copy-Item -LiteralPath $sampleCourseSource -Destination $sampleCourseDestination
    }
}
New-Item -ItemType Directory -Force -Path $editorDir | Out-Null
$editorSource = Join-Path $PSScriptRoot 'CourseEditor'
$editorSourcePrefix = [IO.Path]::GetFullPath($editorSource).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
Get-ChildItem -LiteralPath $editorSource -File -Recurse | ForEach-Object {
    $relativePath = $_.FullName.Substring($editorSourcePrefix.Length)
    $editorDestination = Join-Path $editorDir $relativePath
    if ((Test-Path -LiteralPath $editorDestination) -and
        ($relativePath -ieq 'catalog.js' -or $relativePath -match '^assets[\\/]maps[\\/]')) {
        Write-Host "Keeping generated editor asset: $editorDestination"
    }
    else {
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $editorDestination) | Out-Null
        Copy-Item -LiteralPath $_.FullName -Destination $editorDestination -Force
    }
}
Write-Host "Installed CustomCourseLoader and Course Editor to $pluginDir"
if ($deferredInstall) {
    Write-Host "The game can keep running; the updated loader DLL will be installed after it releases the file."
}

# The loader keeps the record of which files belong to which mod, so a contributor's build - which
# installs straight into the plugin folder - registers with it too. A plugin that is in the folder
# with no record is a file the loader's status cannot account for and its uninstall cannot take out,
# and the other mod's status would read it as a stranger.
#
# What decides the record is the folder this build installed into, not whatever install this checkout
# happens to have a record of: a build aimed at a scratch game folder must not write a record onto a
# real loader, which is how one run of TestBuildInstall once pointed the machine's Course Studio
# record at a temporary folder. The folder built into is a loader root when it holds BepInEx\plugins,
# and when it is also a game folder its own ini says where its loader is.
$loaderModule = Join-Path $PSScriptRoot 'vendor\mod-loader\ModLoader.ps1'
if (Test-Path -LiteralPath $loaderModule -PathType Leaf) {
    . $loaderModule
    $loaderRoot = ''
    $buildFolderIni = Join-Path $GameRoot 'doorstop_config.ini'
    if (Test-Path -LiteralPath $buildFolderIni -PathType Leaf) {
        $folderState = Get-DgmGameFolderState -GameDir $GameRoot
        if ($folderState.IniOwnership -eq 'foreign') {
            Write-Warning "$GameRoot\doorstop_config.ini carries a marker the mod loader does not know; this build installed its plugin and registered nothing."
        }
        else {
            $loaderRoot = Resolve-DgmLoaderRoot -GameDir $GameRoot
        }
    }
    elseif (Test-Path -LiteralPath (Join-Path $GameRoot 'BepInEx\plugins') -PathType Container) {
        # $GameRoot is a loader root of its own - an external deploy folder, which is where
        # Tools\Resolve-LoaderRoot.ps1 points a build when the loader sits outside the game
        $loaderRoot = $GameRoot
    }
    if ($loaderRoot) {
        $loaderPluginDir = [IO.Path]::GetFullPath((Join-Path $loaderRoot 'BepInEx\plugins')).TrimEnd('\', '/')
        $installedPluginDir = [IO.Path]::GetFullPath($pluginDir).TrimEnd('\', '/')
        # the plugin sits in a folder of its own under the loader's plugin folder, so the test is
        # "under it", not "equal to it": Course Studio's dll lives in CustomCourseLoader\, and its
        # courses and imported maps sit beside that dll
        if ($installedPluginDir -ieq $loaderPluginDir -or
            $installedPluginDir.ToLowerInvariant().StartsWith($loaderPluginDir.ToLowerInvariant() + '\')) {
            $registry = Get-DgmModRegistry $loaderRoot
            $recordedGame = $GameRoot
            if (-not (Test-Path -LiteralPath (Join-Path $GameRoot 'Disc Golf Masters.exe') -PathType Leaf)) {
                # an external loader root names no game of its own: the registry it already holds does
                $recordedGame = $(if ($registry -and $registry.Contains('gameDir')) { [string]$registry['gameDir'] } else { '' })
                if (-not $recordedGame) {
                    try {
                        $recordedGame = Find-DgmInstallDir -Chosen '' -FromDir $PSScriptRoot `
                            -RecordFiles @((Join-Path $PSScriptRoot 'game-root.txt'))
                    } catch {
                        $recordedGame = ''
                    }
                }
            }
            if ($recordedGame) {
                # the version the plugin is released under, read from the same Plugin.cs the release
                # packager reads: a player sees this line in the loader's status, and an assembly's
                # default file version of 1.0.0.0 says nothing about which Course Studio is installed.
                $pluginVersionSource = Join-Path $PSScriptRoot 'Plugin.cs'
                $versionMatch = if (Test-Path -LiteralPath $pluginVersionSource -PathType Leaf) {
                    Select-String -LiteralPath $pluginVersionSource -Pattern 'PluginVersion\s*=\s*"([^"]+)"' | Select-Object -First 1
                } else { $null }
                $builtVersion = if ($versionMatch) { $versionMatch.Matches[0].Groups[1].Value }
                                 else { [string](Get-Item -LiteralPath $builtDll).VersionInfo.FileVersion }
                if ([string]::IsNullOrWhiteSpace($builtVersion)) {
                    $builtVersion = [string](Get-DgmPluginDlls -LoaderRoot $loaderRoot | Where-Object { $_.Name -eq 'CustomCourseLoader.dll' }).Version
                }
                if ([string]::IsNullOrWhiteSpace($builtVersion)) { $builtVersion = '0.0.0' }
                Register-DgmMod -GameDir $recordedGame -LoaderRoot $loaderRoot -ModId 'coursestudio' -Name 'Course Studio' `
                    -Version $builtVersion `
                    -PluginPath $installedDll -Files @($installedDll) `
                    -Keep @($coursesDir, $editorDir, (Join-Path $pluginDir 'Maps')) `
                    -Installer 'build.ps1' -RecordFile (Join-Path $PSScriptRoot 'game-root.txt') | ForEach-Object {
                        Write-Host "  registered $($_.Mod['id']) v$($_.Mod['version']) on the loader at $loaderRoot"
                        Write-Host "  $($_.Write['Action']) $($_.Write['Path'])"
                    }
                # the switch is the player's: a build over a switched-off Course Studio leaves one dll,
                # under the name the record says
                foreach ($switchAction in @(Sync-DgmPluginSwitch -LoaderRoot $loaderRoot -ModId 'coursestudio' -PluginPath $installedDll)) {
                    Write-Host "  $($switchAction.Action): $(if ($switchAction.From) { "$($switchAction.From) -> $($switchAction.To)" } else { $switchAction.Path })"
                }
            }
            else {
                Write-Host "Nothing names which game the loader at $loaderRoot belongs to, so this build's plugin is installed unrecorded; Tools\Loader.ps1 adopt reads the plugin folder and writes the record."
            }
        }
        else {
            Write-Host "  $pluginDir is not that loader's plugin folder ($loaderPluginDir), so nothing was registered on it."
        }
    }
    else {
        Write-Host "No mod loader is at $GameRoot, so this build's plugin is installed with no loader record; installing either mod through the loader brings one, and Tools\Loader.ps1 adopt then records what is here."
    }
}
