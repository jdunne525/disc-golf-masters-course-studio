[CmdletBinding()]
param(
    [string]$GameRoot,
    [string]$PackageRoot,
    # Where the loader's files - BepInEx core, the .NET coreclr, the doorstop shim - come from when
    # this install has to bring a loader of its own: the loader repo's staged package. Named together
    # with -LoaderRoot it is what the setup program hands over, and no download is made.
    [string]$LoaderRoot,
    [string]$LoaderPackage = '',
    # The same loader's files in an archive, which is how the setup program carries them: it hands
    # over the zip rather than a folder, and this unpacks it once into the package folder. Files put
    # down by the setup program's own file list are the setup program's to remove; files unpacked
    # here belong to the loader, which is what decides when they go.
    [string]$LoaderPackageZip = '',
    # The mod loader's manager and its command line, pinned under vendor\mod-loader in this package.
    # The install puts them at the loader root and writes the manager's Windows shortcut, so the
    # player who installs Course Studio has the window that switches every mod on the loader - the
    # loader is never installed as a thing of their own. Pass -LoaderGui '' to install without it.
    [string]$LoaderGui = '',
    [string]$LoaderCli = '',
    # This mod's own control panel, and the setup program a person ran. Recorded on the loader so its
    # manager can reach them: the panel by running the file named here, the setup by naming it when
    # this mod's copy under the loader is gone. The manager runs this mod's panel and never reads it -
    # the editor is this mod's program, with this mod's courses in it.
    [string]$ControlPanel = '',
    [string]$Setup = '',
    [string[]]$ShortcutDir = @(),
    [switch]$NoDesktopShortcut,
    # The course library folder; empty leaves the installer to use the pointer file or its default.
    [string]$CourseLibrary = '',
    [switch]$AllowDraft,
    [switch]$NoShortcut,
    [string]$BepInExArchive,
    [string]$NodeBinary,
    # Where to write what this script said, for the setup program: a silent install shows nothing, and
    # the words are the only answer a person has when something refuses. The setup program passes a
    # file in its own folder, which its uninstall takes out with the rest of them.
    [string]$InstallLog = ''
)

$ErrorActionPreference = 'Stop'
# Get-FileHash is missing from some Windows PowerShell installs (this machine's among them). In the
# repo the shim sits under Tools; in an extracted release package it is absent and the machine's own
# cmdlet is what runs, so this is looked for rather than required.
$hashShim = @((Join-Path $PSScriptRoot 'FileHashShim.ps1'), (Join-Path $PSScriptRoot 'Tools\FileHashShim.ps1')) |
    Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if ($hashShim) { . $hashShim }
if ([string]::IsNullOrWhiteSpace($PackageRoot)) { $PackageRoot = $PSScriptRoot }
# What this package carries of the loader besides its library. A -LoaderGui '' says install without
# the window; a pinned file that is not in the package says the same, and the install still installs.
if (-not $PSBoundParameters.ContainsKey('LoaderGui')) {
    $pinnedGui = Join-Path $PackageRoot 'vendor\mod-loader\DiscGolfMastersModManager.exe'
    $LoaderGui = if (Test-Path -LiteralPath $pinnedGui -PathType Leaf) { $pinnedGui } else { '' }
}
if (-not $PSBoundParameters.ContainsKey('LoaderCli')) {
    $pinnedCli = Join-Path $PackageRoot 'vendor\mod-loader\loader-cli.ps1'
    $LoaderCli = if (Test-Path -LiteralPath $pinnedCli -PathType Leaf) { $pinnedCli } else { '' }
}
# -ShortcutDir arrives as one joined string from a command prompt or a setup program: the folders the
# mod loader's manager shortcut goes into. Nothing named here means the loader's own Windows folders.
$ShortcutDir = @($ShortcutDir | ForEach-Object {
    if ($_) { $_ -split '[;,]' | ForEach-Object { $_.Trim() }
} } | Where-Object { $_ })
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$bepUrl = 'https://builds.bepinex.dev/projects/bepinex_be/791/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.791%2Bb782da4.zip'
$bepHash = 'BB1C510909B69522733791F3A0817A487379A52DA6468A492F1C9C19B3EC6F9A'
$nodeUrl = 'https://nodejs.org/dist/v24.22.1/win-x64/node.exe'
$nodeHash = 'D702DAA815EABBFF763C7D3808E235CF031CF2CA70211B56847BC72F51E240E5'

function Find-SteamGame {
    $steam = (Get-ItemProperty -Path 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
    if ([string]::IsNullOrWhiteSpace($steam) -and ${env:ProgramFiles(x86)}) {
        $steam = Join-Path ${env:ProgramFiles(x86)} 'Steam'
    }
    if ([string]::IsNullOrWhiteSpace($steam)) { return $null }
    $libraries = @($steam)
    $vdf = Join-Path $steam 'steamapps\libraryfolders.vdf'
    if (Test-Path -LiteralPath $vdf -PathType Leaf) {
        $contents = Get-Content -LiteralPath $vdf -Raw
        foreach ($match in [regex]::Matches($contents, '(?m)"path"\s*"((?:\\\\|[^"\\])*)"')) {
            $libraries += $match.Groups[1].Value.Replace('\\', '\')
        }
    }
    foreach ($library in ($libraries | Select-Object -Unique)) {
        $manifest = Join-Path $library 'steamapps\appmanifest_2819400.acf'
        if (-not (Test-Path -LiteralPath $manifest -PathType Leaf)) { continue }
        $content = Get-Content -LiteralPath $manifest -Raw
        $match = [regex]::Match($content, '"installdir"\s*"([^"\\/]+)"')
        if (-not $match.Success) { continue }
        $candidate = Join-Path (Join-Path $library 'steamapps\common') $match.Groups[1].Value
        if (Test-Path -LiteralPath (Join-Path $candidate 'Disc Golf Masters.exe') -PathType Leaf) { return $candidate }
    }
    return $null
}

function Get-VerifiedFile([string]$Provided, [string]$Url, [string]$Target, [string]$Hash, [string]$Label) {
    if ($Provided) { Copy-Item -LiteralPath (Resolve-Path -LiteralPath $Provided).Path -Destination $Target }
    else { Write-Host "Downloading $Label..."; Invoke-WebRequest -Uri $Url -OutFile $Target -UseBasicParsing -TimeoutSec 180 }
    if ((Get-FileHash -LiteralPath $Target -Algorithm SHA256).Hash -ne $Hash) { throw "$Label checksum verification failed. Installation stopped." }
}

function Assert-UnlinkedPath([string]$Root, [string]$Target) {
    $rootFull = [IO.Path]::GetFullPath($Root).TrimEnd('\')
    $targetFull = [IO.Path]::GetFullPath($Target)
    if (-not $targetFull.StartsWith($rootFull + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Setup path escapes the game folder.' }
    $current = $targetFull
    while ($current -and ($current -ieq $rootFull -or $current.StartsWith($rootFull + '\', [StringComparison]::OrdinalIgnoreCase))) {
        if ((Test-Path -LiteralPath $current) -and ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "A linked installation path was found: $current. No loader files were changed." }
        $current = Split-Path -Parent $current
    }
}

function Get-BepInExRoot([string]$Root) {
    $config = Join-Path $Root 'doorstop_config.ini'
    Assert-UnlinkedPath $Root $config
    if (-not (Test-Path -LiteralPath $config)) { return (Join-Path $Root 'BepInEx') }
    if (-not (Test-Path -LiteralPath $config -PathType Leaf)) { throw 'doorstop_config.ini is not a file. No loader files were changed.' }
    $section = ''
    $settings = @{}
    foreach ($line in Get-Content -LiteralPath $config) {
        if ($line -match '^\s*\[([^\]]+)\]\s*$') { $section = $Matches[1]; continue }
        if ($section -ieq 'General' -and $line -match '^\s*(enabled|target_assembly)\s*=\s*(.*?)\s*$') {
            $key = $Matches[1]; $value = $Matches[2]
            if ($settings.ContainsKey($key)) { throw "Duplicate $key in doorstop_config.ini. No loader files were changed." }
            $settings[$key] = $value
        }
    }
    $target = [string]$settings['target_assembly']
    $resolvedTarget = if (-not $target) { '' } elseif ([IO.Path]::IsPathRooted($target)) { [IO.Path]::GetFullPath($target) } else { [IO.Path]::GetFullPath((Join-Path $Root $target)) }
    if ($resolvedTarget -notmatch '[\\/]BepInEx[\\/]core[\\/]BepInEx\.Unity\.IL2CPP\.dll$') { throw "doorstop_config.ini starts '$target', not BepInEx 6 IL2CPP. Its configuration was preserved. Course Studio cannot automatically combine different Doorstop entry points; use a compatible BepInEx version of the other mod or contact its author. No loader files were changed." }
    if ($settings['enabled'] -ine 'true') { throw 'Doorstop is disabled in doorstop_config.ini. Re-enable your existing loader before running setup. Its configuration was preserved; no loader files were changed.' }
    $loaderRoot = Split-Path -Parent (Split-Path -Parent $resolvedTarget)
    Assert-UnlinkedPath ([IO.Path]::GetPathRoot($loaderRoot)) $resolvedTarget
    return $loaderRoot
}

if (-not $GameRoot) { $GameRoot = Find-SteamGame }
if (-not $GameRoot) {
    Add-Type -AssemblyName System.Windows.Forms
    $picker = [Windows.Forms.FolderBrowserDialog]::new()
    $picker.Description = 'Select the Disc Golf Masters game folder'
    if ($picker.ShowDialog() -ne [Windows.Forms.DialogResult]::OK) { throw 'No game folder was selected.' }
    $GameRoot = $picker.SelectedPath
}
$GameRoot = (Resolve-Path -LiteralPath $GameRoot).Path
$PackageRoot = (Resolve-Path -LiteralPath $PackageRoot).Path
if (-not (Test-Path -LiteralPath (Join-Path $GameRoot 'Disc Golf Masters.exe') -PathType Leaf)) { throw 'The selected folder does not contain Disc Golf Masters.exe.' }
if (@(Get-Process -Name 'Disc Golf Masters' -ErrorAction SilentlyContinue).Count) { throw 'Close Disc Golf Masters and run setup again.' }
$manifest = Get-Content -LiteralPath (Join-Path $PackageRoot 'package-manifest.json') -Raw | ConvertFrom-Json
if ($manifest.draft -and -not $AllowDraft) {
    Add-Type -AssemblyName System.Windows.Forms
    $answer = [Windows.Forms.MessageBox]::Show('This is a local review build. Continue with the test installation?', 'Course Studio test build', 'OKCancel', 'Warning')
    if ($answer -ne [Windows.Forms.DialogResult]::OK) { throw 'Test installation cancelled.' }
    $AllowDraft = $true
}

$temp = Join-Path ([IO.Path]::GetTempPath()) ('DgmCourseSetup-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temp | Out-Null
if ($InstallLog) {
    # A transcript, not a redirect: what the script writes and what it throws both land in one file,
    # and the setup program's own log then names only the exit code.
    try { Start-Transcript -Path $InstallLog -Force | Out-Null } catch { }
}
try {
    # The shared Disc Golf Masters mod loader owns the game folder's doorstop configuration when it
    # is installed: Course Studio then adds its plugin to that loader and writes no loader file and
    # no BepInEx of its own. An ini with a marker neither the loader nor our marker covers belongs to
    # another framework and is refused rather than overwritten.
    $loaderModule = Join-Path $PackageRoot 'vendor\mod-loader\ModLoader.ps1'
    $activeLoaderRoot = $null
    $loaderLoaded = $false
    $broughtBepInEx = $false
    if (Test-Path -LiteralPath $loaderModule -PathType Leaf) {
        . $loaderModule
        $loaderLoaded = $true
        $loaderState = Get-DgmGameFolderState -GameDir $GameRoot
        if ($loaderState.IniOwnership -eq 'foreign') {
            # Name what the file actually shows, in the words this repo has always used, before the
            # loader's own refusal: a disabled switch, a repeated key, an entry point that is not
            # BepInEx IL2CPP each say more than 'a marker I do not know'.
            $diagnosis = $null
            try { Get-BepInExRoot $GameRoot | Out-Null } catch { $diagnosis = $_.Exception.Message }
            if ($diagnosis) { throw $diagnosis }
            throw "doorstop_config.ini carries a marker the Disc Golf Masters mod loader does not know, so it belongs to another mod framework. Course Studio will not overwrite it; no loader files were changed."
        }
        if ($loaderState.IniOwnership -eq 'loader' -or $loaderState.IniOwnership -eq 'adopted') {
            $activeLoaderRoot = Resolve-DgmLoaderRoot -GameDir $GameRoot
            if ($activeLoaderRoot) {
                Write-Host "The Disc Golf Masters mod loader owns this game's startup hook; its loader is at $activeLoaderRoot, and Course Studio adds only its own plugin to it."
            } else {
                # The ini says a loader wrote it, but nothing on disk says where: its BepInEx is not
                # there yet. Course Studio still treats the file as the loader's, and the loader is
                # settled below from the game folder rather than from a root the ini cannot name.
                Write-Host "This game's startup hook was written by the Disc Golf Masters mod loader; its loader folder is not on disk yet, so it is settled from the game folder."
            }
        }
    }

    # Course Studio asked for a loader of its own, at a folder of its own, with the loader's files
    # handed over - which is what the setup program does: no BepInEx download, no loader in the game
    # folder, and the game folder left holding only the two files the loader owns. When the game
    # already has a loader, this is skipped and Course Studio adds only its plugin to it.
    $loaderWasInstalled = $false
    if (-not $activeLoaderRoot -and $loaderLoaded -and $LoaderRoot) {
        $wantedRoot = [IO.Path]::GetFullPath($LoaderRoot.TrimEnd('\'))
        $package = ''
        if ($LoaderPackageZip) {
            $zip = [IO.Path]::GetFullPath($LoaderPackageZip)
            if (-not (Test-Path -LiteralPath $zip -PathType Leaf)) {
                throw "No loader package archive at $zip. Nothing was changed."
            }
            $unzipped = [IO.Path]::GetFullPath((Join-Path $PackageRoot 'loader-package'))
            if (-not (Test-DgmLoaderPackage $unzipped)) {
                Add-Type -AssemblyName System.IO.Compression.FileSystem
                [IO.Compression.ZipFile]::ExtractToDirectory($zip, $unzipped)
                Write-Host "Unpacked the loader's own files from $zip into $unzipped."
            }
            if (-not (Test-DgmLoaderPackage $unzipped)) {
                throw "$unzipped, unpacked from $zip, is not a loader package: it needs BepInEx\core\BepInEx.Unity.IL2CPP.dll, a dotnet coreclr and the doorstop shim. Nothing was changed."
            }
            $package = $unzipped
        }
        if (-not $package -and $LoaderPackage) {
            $named = [IO.Path]::GetFullPath($LoaderPackage)
            if (-not (Test-DgmLoaderPackage $named)) {
                throw "$named is not a loader package: it needs BepInEx\core\BepInEx.Unity.IL2CPP.dll, a dotnet coreclr and the doorstop shim. Nothing was changed."
            }
            $package = $named
        }
        if (-not $package) {
            foreach ($candidate in @((Join-Path $PackageRoot 'loader-package'),
                                    (Join-Path $PSScriptRoot 'loader-package'),
                                    (Join-Path (Split-Path -Parent $PackageRoot) 'DiscGolfMasters_ModLoader\package'))) {
                if (Test-DgmLoaderPackage $candidate) { $package = [IO.Path]::GetFullPath($candidate); break }
            }
        }
        if (-not $package) {
            throw "No loader package to bring a loader at $wantedRoot from: pass -LoaderPackage <folder holding BepInEx core, dotnet and winhttp.dll>. Nothing was changed."
        }
        $installed = Install-DgmLoader -GameDir $GameRoot -LoaderRoot $wantedRoot -SourceDir $package `
            -BroughtInBy 'Course Studio' -ModulePath $loaderModule -CliPath $LoaderCli -GuiPath $LoaderGui `
            -ShortcutDirs $ShortcutDir -NoDesktop:$NoDesktopShortcut
        foreach ($action in @($installed.Actions)) {
            Write-Host ("  {0,-14} {1}{2}" -f $action.Action, $action.Path,
                $(if ($action.Reason) { " ($($action.Reason))" } else { '' }))
        }
        $activeLoaderRoot = $wantedRoot
        $loaderWasInstalled = $true
        Write-Host "Course Studio brought the mod loader in at $wantedRoot; the game folder holds only the loader's two files, and its ini carries enabled = true and ignore_disable_switch = true."
    }

    $bepInExRoot = if ($activeLoaderRoot) { Join-Path $activeLoaderRoot 'BepInEx' } else { Get-BepInExRoot $GameRoot }
    $core = Join-Path $bepInExRoot 'core\BepInEx.Core.dll'
    $il2cpp = Join-Path $bepInExRoot 'core\BepInEx.Unity.IL2CPP.dll'
    $hasCore = Test-Path -LiteralPath $core -PathType Leaf
    $hasIl2cpp = Test-Path -LiteralPath $il2cpp -PathType Leaf
    Assert-UnlinkedPath ([IO.Path]::GetPathRoot($bepInExRoot)) $core
    Assert-UnlinkedPath ([IO.Path]::GetPathRoot($bepInExRoot)) $il2cpp
    if ($hasCore -xor $hasIl2cpp) { throw 'An incomplete BepInEx installation was found. Please repair it before running setup.' }
    if (-not $hasCore -and $bepInExRoot -ine (Join-Path $GameRoot 'BepInEx')) { throw "Doorstop points to a missing external BepInEx installation at $bepInExRoot. Repair that mod's loader first. No loader files were changed." }
    if (-not $hasCore -and ($bepInExRoot -ieq (Join-Path $GameRoot 'BepInEx'))) {
        # The loader lives in the game folder and its core is not there: this setup brought the
        # loader, or another installer left the bootstrap and the ini beside a core that is missing.
        # Either way the core goes down here, beside those files, which are left byte for byte.
        $broughtBepInEx = $true
        $archive = Join-Path $temp 'bepinex.zip'
        Get-VerifiedFile $BepInExArchive $bepUrl $archive $bepHash 'BepInEx'
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zip = [IO.Compression.ZipFile]::OpenRead($archive)
        try {
            $gamePrefix = [IO.Path]::GetFullPath($GameRoot).TrimEnd('\') + '\'
            $files = @($zip.Entries | Where-Object { $_.Name -and $_.FullName -ne 'changelog.txt' })
            $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
            $installFiles = [Collections.Generic.List[object]]::new()
            foreach ($entry in $files) {
                $relative = $entry.FullName.Replace('/', '\')
                if ([IO.Path]::IsPathRooted($relative) -or $relative.Split('\') -contains '..' -or -not $seen.Add($relative)) { throw 'Unsafe or duplicate path in BepInEx archive.' }
                $target = [IO.Path]::GetFullPath((Join-Path $GameRoot $relative))
                if (-not $target.StartsWith($gamePrefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'BepInEx archive path escapes the game folder.' }
                Assert-UnlinkedPath $GameRoot $target
                if (Test-Path -LiteralPath $target) {
                    # Preserve a compatible configuration and byte-identical shared
                    # bootstrap/runtime files left by another BepInEx mod installer.
                    if ($relative -ieq 'doorstop_config.ini') { continue }
                    if (Test-Path -LiteralPath $target -PathType Leaf) {
                        $stream = $entry.Open()
                        $sha = [Security.Cryptography.SHA256]::Create()
                        try { $expectedHash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
                        finally { $sha.Dispose(); $stream.Dispose() }
                        if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -eq $expectedHash) { continue }
                    }
                    throw "An existing file would be overwritten: $target. It differs from the required BepInEx file. Install or repair BepInEx separately; no loader files were changed."
                }
                $installFiles.Add($entry)
            }
            Write-Host 'Installing BepInEx...'
            foreach ($entry in $installFiles) {
                $target = Join-Path $GameRoot ($entry.FullName.Replace('/', '\'))
                New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $false)
            }
        } finally { $zip.Dispose() }
    } else {
        foreach ($relative in @('doorstop_config.ini', 'winhttp.dll')) {
            $target = Join-Path $GameRoot $relative
            Assert-UnlinkedPath $GameRoot $target
            if (-not (Test-Path -LiteralPath $target -PathType Leaf)) { throw "BepInEx startup file is missing: $relative. Restore or re-enable your existing loader before running setup. No loader files were changed." }
        }
        Write-Host 'Existing BepInEx installation found; preserving its loader, configuration, and other plugins.'
    }

    $existingNode = Get-Command node.exe -ErrorAction SilentlyContinue
    $portable = Join-Path $bepInExRoot 'plugins\CustomCourseLoader\CourseEditor\runtime\node.exe'
    $newNode = $null
    if ($NodeBinary -or (-not $existingNode -and -not (Test-Path -LiteralPath $portable -PathType Leaf))) {
        $newNode = Join-Path $temp 'node.exe'
        Get-VerifiedFile $NodeBinary $nodeUrl $newNode $nodeHash 'Node.js'
    }
    Write-Host 'Installing Course Studio and the custom map loader...'
    $studioVersion = ''
    $packageManifest = Join-Path $PackageRoot 'package-manifest.json'
    if (Test-Path -LiteralPath $packageManifest -PathType Leaf) {
        $studioVersion = [string]((Get-Content -LiteralPath $packageManifest -Raw | ConvertFrom-Json).pluginVersion)
    }
    $installArgs = @{ GameRoot = $GameRoot; BepInExRoot = $bepInExRoot; AllowDraft = $AllowDraft }
    if (-not [string]::IsNullOrWhiteSpace($CourseLibrary)) { $installArgs.CourseLibrary = $CourseLibrary }
    & (Join-Path $PackageRoot 'Install-CourseStudio.ps1') @installArgs
    # This setup put BepInEx into the game folder itself, so this folder is now a loader. The mod
    # loader owns those two game-folder files, and the ini it writes says enabled = true and
    # ignore_disable_switch = true - a DOORSTOP_DISABLE inherited from Steam would otherwise start
    # no loader and the plugin would never load. Adoption is the loader's own verb: it registers
    # every plugin found here and marks the ini as the loader's, copying and deleting nothing.
    if (-not $activeLoaderRoot -and $loaderLoaded -and $broughtBepInEx -and (Test-Path -LiteralPath $il2cpp -PathType Leaf)) {
        $adoption = Initialize-DgmLoaderAdoption -GameDir $GameRoot -LoaderRoot $GameRoot -BroughtInBy 'Course Studio'
        $switchActions = @(Write-DgmLoaderSwitch -GameDir $GameRoot -LoaderRoot $GameRoot `
            -SourceShim (Join-Path $GameRoot 'winhttp.dll') -BroughtInBy 'Course Studio')
        foreach ($action in $switchActions) { Write-Host "  $($action.Action): $($action.Path)" }
        $activeLoaderRoot = $GameRoot
        Write-Host "Course Studio brought the mod loader in at $GameRoot; its ini carries enabled = true and ignore_disable_switch = true."
    }
    if ($activeLoaderRoot) {
        $pluginDll = Join-Path $bepInExRoot 'plugins\CustomCourseLoader\CustomCourseLoader.dll'
        $pluginFolder = Split-Path -Parent $pluginDll
        Register-DgmMod -GameDir $GameRoot -LoaderRoot $activeLoaderRoot -ModId 'coursestudio' -Name 'Course Studio' `
            -Version $studioVersion -PluginPath $pluginDll -Files @($pluginDll) `
            -Keep @((Join-Path $pluginFolder 'Courses'), (Join-Path $pluginFolder 'Maps'), (Join-Path $pluginFolder 'CourseEditor')) `
            -Installer 'Course Studio setup' -RecordFile (Join-Path $PackageRoot 'game-root.txt') `
            -ControlPanel $(if ($ControlPanel) { $ControlPanel } elseif (Test-Path -LiteralPath (Join-Path $PackageRoot 'CourseStudioManager.exe') -PathType Leaf) { Join-Path $PackageRoot 'CourseStudioManager.exe' } else { Join-Path $PackageRoot 'CourseStudioEditor.cmd' }) | ForEach-Object {
                Write-Host "  registered $($_.Mod['id']) v$($_.Mod['version'])"
                Write-Host "  $($_.Write['Action']) $($_.Write['Path'])"
            }
        # The switch is the player's: a dll copied over a Course Studio that is switched off stays
        # switched off, and one file is left rather than a dll beside its own renamed copy.
        foreach ($switchAction in @(Sync-DgmPluginSwitch -LoaderRoot $activeLoaderRoot -ModId 'coursestudio' -PluginPath $pluginDll)) {
            Write-Host "  $($switchAction.Action): $(if ($switchAction.From) { "$($switchAction.From) -> $($switchAction.To)" } else { $switchAction.Path })"
        }
        Set-Content -LiteralPath (Join-Path $PackageRoot 'game-root.txt') -Value $GameRoot -Encoding ASCII
        Set-Content -LiteralPath (Join-Path $PackageRoot 'loader-root.txt') -Value $activeLoaderRoot -Encoding ASCII
        Write-Host "Course Studio is registered in the mod loader's registry at $activeLoaderRoot\loader-mods.json; the other mod on that loader is untouched."
        # The manager is the loader's window, not Course Studio's: whoever installed first put it
        # down, and an install onto a loader that already carries one only settles its shortcut. It
        # is recorded with the loader, so an uninstall of this mod leaves it for the mod that stays
        # and the loader's own removal - the last mod's uninstall - takes it and its shortcuts out.
        if ($loaderLoaded) {
            $guiExe = ''
            $guiShortcuts = @()
            if ($loaderWasInstalled -and $installed.Gui) {
                # Install-DgmLoader put the manager down with the loader and wrote its shortcut; the
                # answer it gives names both, so the registry is written from that rather than read
                # back from a registry that has not been written yet.
                $guiExe = [string]$installed.Gui.Exe
                $guiShortcuts = @($installed.Gui.Shortcuts)
            } else {
                # A loader that was already here: settle the shortcut, or read back what this loader
                # already carries when nothing was handed over to install.
                $guiResult = if ($LoaderGui) {
                    Install-DgmLoaderGui -LoaderRoot $activeLoaderRoot -GuiPath $LoaderGui `
                        -ShortcutDirs $ShortcutDir -NoDesktop:$NoDesktopShortcut
                } else { Get-DgmLoaderGui -LoaderRoot $activeLoaderRoot }
                foreach ($action in @($guiResult.Actions)) {
                    Write-Host ("  {0,-14} {1}" -f $action.Action, $action.Path)
                }
                $guiExe = [string]$guiResult.Exe
                $guiShortcuts = @($guiResult.Shortcuts)
            }
            Set-DgmLoaderGuiRecord -LoaderRoot $activeLoaderRoot -Registry (Get-DgmModRegistry $activeLoaderRoot) `
                -Exe $guiExe -Shortcuts $guiShortcuts | Out-Null
            if ($guiExe -and (Test-Path -LiteralPath $guiExe -PathType Leaf)) {
                Write-Host "The mod loader's manager is at $guiExe; its shortcut opens it, and it lists every mod on this loader."
            } else {
                Write-Host 'No mod loader manager came with this package, so none was installed: Tools\Loader.ps1 gui installs one.'
            }
        }
        # What this mod leaves in the loader, so its manager can put Course Studio back after it is
        # uninstalled: by then this package's folder may be gone, and a manager that could only
        # install a mod still on disk could not install the one just taken out. The copy is this
        # mod's dll alone - a person's Courses, Maps and editor data are never part of it, because an
        # install must not carry anyone's content into the loader.
        $panelPath = $(if ($ControlPanel) { $ControlPanel } elseif (Test-Path -LiteralPath (Join-Path $PackageRoot 'CourseStudioManager.exe') -PathType Leaf) { Join-Path $PackageRoot 'CourseStudioManager.exe' } else { Join-Path $PackageRoot 'CourseStudioEditor.cmd' })
        $payloadDll = $(if (Test-Path -LiteralPath $pluginDll -PathType Leaf) { $pluginDll }
                        elseif (Test-Path -LiteralPath ($pluginDll + '.disabled') -PathType Leaf) { $pluginDll + '.disabled' }
                        else { '' })
        if ($payloadDll) {
            $offer = Set-DgmModOffer -LoaderRoot $activeLoaderRoot -ModId 'coursestudio' -Name 'Course Studio' `
                -Version $studioVersion -Payload @($payloadDll) `
                -PayloadDest @((DgmPath 'BepInEx\plugins\CustomCourseLoader' 'CustomCourseLoader.dll')) `
                -PluginDest (DgmPath 'BepInEx\plugins\CustomCourseLoader' 'CustomCourseLoader.dll') `
                -Keep @((Join-Path $pluginFolder 'Courses'), (Join-Path $pluginFolder 'Maps'), (Join-Path $pluginFolder 'CourseEditor')) `
                -ControlPanel $panelPath -Setup $Setup `
                -RecordFile (Join-Path $PackageRoot 'game-root.txt')
            foreach ($offerAction in @($offer.Actions)) { Write-Host "  $($offerAction.Action) $($offerAction.Path)" }
            Write-Host "Course Studio left a copy of its plugin in $activeLoaderRoot\mods\coursestudio, which is what the manager installs from; its editor opens from that manager as its own program."
        }
    }

    $previousPlugin = Join-Path $GameRoot 'BepInEx\plugins\CustomCourseLoader'
    if ($bepInExRoot -ine (Join-Path $GameRoot 'BepInEx') -and (Test-Path -LiteralPath $previousPlugin -PathType Container)) {
        Write-Warning "An inactive Course Studio folder was preserved at $previousPlugin. Use the new desktop shortcut and import any courses/maps from that folder into the active plugin folder printed above."
    }
    if ($newNode) {
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $portable) | Out-Null
        Copy-Item -LiteralPath $newNode -Destination $portable
    }
    if (-not $NoShortcut) {
        $desktop = [Environment]::GetFolderPath('DesktopDirectory')
        # The window is the entry point now: it finds the library, installs a map file, imports a
        # GlideLine course and opens the web editor from inside. A package built without the manager
        # still gets a shortcut, to the editor's launcher, and the old shortcut name is removed so a
        # person does not find two entries.
        Remove-Item -LiteralPath (Join-Path $desktop 'Disc Golf Course Studio.lnk') -Force -ErrorAction SilentlyContinue
        $managerExe = Join-Path $PackageRoot 'CourseStudioManager.exe'
        $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path $desktop 'Course Studio.lnk'))
        if (Test-Path -LiteralPath $managerExe -PathType Leaf) {
            $shortcut.TargetPath = $managerExe
            $shortcut.WorkingDirectory = $PackageRoot
            $shortcut.Description = 'Open Course Studio'
        } else {
            $launcher = Join-Path $bepInExRoot 'plugins\CustomCourseLoader\CourseEditor\Launch-Course-Editor.ps1'
            $shortcut.TargetPath = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
            $shortcut.Arguments = '-NoProfile -ExecutionPolicy Bypass -File "' + $launcher + '"'
            $shortcut.WorkingDirectory = Split-Path -Parent $launcher
            $shortcut.Description = 'Open Disc Golf Course Studio'
        }
        $shortcut.Save()
    }
    Write-Host 'Setup complete. Start the game once, open the offline course selector, then use the Course Studio desktop shortcut.'
} finally {
    if ($InstallLog) { try { Stop-Transcript | Out-Null } catch { } }
    $tempPrefix = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    $tempFull = [IO.Path]::GetFullPath($temp)
    if (-not $tempFull.StartsWith($tempPrefix, [StringComparison]::OrdinalIgnoreCase) -or -not [IO.Path]::GetFileName($tempFull).StartsWith('DgmCourseSetup-')) { throw 'Refusing to clean an unexpected temporary path.' }
    if (Test-Path -LiteralPath $tempFull) { Remove-Item -LiteralPath $tempFull -Recurse -Force }
}
