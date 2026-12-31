# Loader.ps1 - Course Studio's side of the shared Disc Golf Masters mod loader.
#
#   powershell -File Tools\Loader.ps1 status
#   powershell -File Tools\Loader.ps1 install   [-SourceDir <release folder>] [-GameRoot <install>]
#                                    [-LoaderPackage <loader repo's package>]   (only when no loader exists yet)
#   powershell -File Tools\Loader.ps1 gui      [-ShortcutDir <folder>]  the mod loader's manager and its shortcut
#   powershell -File Tools\Loader.ps1 enable|disable -Mod coursestudio
#   powershell -File Tools\Loader.ps1 uninstall -Mod coursestudio [-DryRun]
#   powershell -File Tools\Loader.ps1 adopt
#   powershell -File Tools\Loader.ps1 audit     [-Dll <built dll>]
#
# The loader itself is the DiscGolfMasters_ModLoader repo, pinned under vendor\mod-loader. Course
# Studio's plugin lives in a folder of its own - CustomCourseLoader\ - and the courses and imported
# maps beside it belong to the person playing, not to this mod: uninstall takes the dll and the
# editor, and leaves Data\ and Maps\ where they are.
#
# Exit codes are the loader's: 0 done or nothing to do, 1 an action failed, 2 the game is running,
# 3 no IL2CPP install, 4 refused (foreign ini, a link, protected data), 5 no registry, 6 that mod is
# not registered, 7 the interop audit failed.

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Verb,
    [string]$GameRoot = '',
    [string]$LoaderRoot = '',
    [string]$Mod = 'coursestudio',
    [string]$SourceDir = '',
    # where the loader's own files come from when there is no loader yet: the loader
    # repo's staged package, which tools\stage-package.ps1 assembles. This repo ships no BepInEx and
    # no .NET coreclr, so a Course Studio install that has to bring a loader reads that folder.
    [string]$LoaderPackage = '',
    # The mod loader's manager and its command line, both pinned under vendor\mod-loader beside the
    # library this script runs from. An install puts them at the loader root and writes the manager's
    # Windows shortcut, so the person who installs Course Studio gets the window that lists every mod
    # on this loader - the loader is never installed as a thing of their own. Pass -Gui '' to install
    # without the window.
    [string]$Gui = '',
    [string]$Cli = '',
    # This mod's own control panel, and the setup program a person ran. Both are recorded on the
    # loader so its manager can reach them: the panel by running the file named here - Course Studio's
    # is its editor - and the setup by naming it when this mod's copy under the loader is gone. The
    # manager runs that file and never reads it: the editor is this mod's program.
    [string]$ControlPanel = '',
    [string]$Setup = '',
    [string[]]$ShortcutDir = @(),
    [switch]$NoDesktopShortcut,
    [string]$Dll = '',
    [string]$Version = '',
    [switch]$SkipRecord,
    [switch]$DryRun,
    [switch]$Json
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$module = Join-Path $repoRoot 'vendor\mod-loader\ModLoader.ps1'
if (-not (Test-Path -LiteralPath $module)) {
    Write-Host 'vendor\mod-loader\ModLoader.ps1 is missing: pin it with tools\pin-loader.ps1 from the loader repo.'
    exit 1
}

. $module

# The pinned loader library has to be in sync: the copy this script runs is the loader repo's file, and
# a copy that drifted from its pin - edited here, or refreshed upstream without re-pinning - means this
# repo is running loader code its own record does not describe. The check is pinned in beside the copy
# and compares it with the recorded hash and with the loader repo's current file. A verb that changes
# what loads stops on drift; a read-only verb says so and carries on with the copy in hand.
$syncCheck = Join-Path $repoRoot 'vendor\mod-loader\check-loader-sync.ps1'
if (Test-Path -LiteralPath $syncCheck -PathType Leaf) {
    $syncOut = (& powershell.exe -NoProfile -ExecutionPolicy Bypass -File $syncCheck -Quiet 2>&1 |
        ForEach-Object { "$_" }) -join "`n"
    if ($LASTEXITCODE -ne 0) {
        Write-Host "the pinned mod loader is not in sync: $syncOut"
        Write-Host 'Re-pin it with tools\pin-loader.ps1 in the mod loader repo, which writes the copy and the hash together.'
        if ($Verb -in @('install', 'uninstall', 'enable', 'disable', 'adopt')) {
            Write-Host 'refused: that verb changes what loads, and it would be changed by code this repo cannot vouch for.'
            exit 1
        }
        Write-Host "running '$Verb' on the copy in hand, because it changes nothing."
    }
}

# Where the loader's files come from when a game has no loader yet, in the order a person would
# reach them: what they named, what they pointed the environment at, the loader repo cloned beside
# this one, and this repo's release folder if it happens to carry the loader itself. The folder has
# to be a loader package - BepInEx core, a flat coreclr runtime and the doorstop shim - or it is not
# an answer.
function Resolve-LoaderPackage([string]$Chosen) {
    # A package named and not one is an error, not a hint to go looking elsewhere: the caller said
    # where the loader's files are, and quietly using another folder would install something they
    # did not ask for.
    if ($Chosen) {
        $named = [System.IO.Path]::GetFullPath($Chosen)
        if (Test-DgmLoaderPackage $named) { return $named }
        Write-Host "$named is not a loader package: it needs $CoreDllTail, $CoreclrTail, $RuntimeCoreLibTail and $ShimName. tools\stage-package.ps1 in the loader repo assembles one from a folder that already carries a loader."
        return ''
    }
    $candidates = @()
    if ($env:DGM_MOD_LOADER_PACKAGE) { $candidates += [System.IO.Path]::GetFullPath($env:DGM_MOD_LOADER_PACKAGE) }
    if ($env:DGM_MOD_LOADER_REPO) { $candidates += [System.IO.Path]::GetFullPath((Join-Path $env:DGM_MOD_LOADER_REPO 'package')) }
    $candidates += [System.IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $repoRoot) 'DiscGolfMasters_ModLoader\package'))
    $candidates += [System.IO.Path]::GetFullPath((Join-Path $repoRoot 'package'))
    if ($SourceDir) { $candidates += [System.IO.Path]::GetFullPath($SourceDir) }
    foreach ($c in $candidates) { if (Test-DgmLoaderPackage $c) { return $c } }
    return ''
}

# What this repo carries of the loader besides the library. A -Gui '' says install without the
# window; a pinned file that is not there says the same, and the install still installs.
$pinnedGui = Join-Path $repoRoot 'vendor\mod-loader\DiscGolfMastersModManager.exe'
$pinnedCli = Join-Path $repoRoot 'vendor\mod-loader\loader-cli.ps1'
if (-not $PSBoundParameters.ContainsKey('Gui')) {
    $Gui = if (Test-Path -LiteralPath $pinnedGui -PathType Leaf) { $pinnedGui } else { '' }
}
if (-not $PSBoundParameters.ContainsKey('Cli')) {
    $Cli = if (Test-Path -LiteralPath $pinnedCli -PathType Leaf) { $pinnedCli } else { '' }
}

# -ShortcutDir arrives as one joined string when it comes through a command prompt or a setup
# program: the folders the mod loader's manager shortcut goes into. Nothing named here means the
# loader's own Windows folders.
$ShortcutDir = @($ShortcutDir | ForEach-Object {
    if ($_) { $_ -split '[;,]' | ForEach-Object { $_.Trim() }
} } | Where-Object { $_ })

$modId = 'coursestudio'
$modName = 'Course Studio'
$pluginDllName = 'CustomCourseLoader.dll'
$pluginFolder = 'CustomCourseLoader'

function Read-Line([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return '' }
    $first = (Get-Content -LiteralPath $Path -Raw -ErrorAction SilentlyContinue) -split "`r?`n" |
        ForEach-Object { $_.Trim() } | Where-Object { $_ } | Select-Object -First 1
    return $first
}

function Assert-Loader([string]$Root) {
    # enable/disable/uninstall act on a loader that exists; they never bring one
    if (-not $Root) { Write-Host 'no loader root for this game folder'; exit 3 }
    $registry = Get-DgmRegistryPath $Root
    if (-not (Test-Path -LiteralPath $registry -PathType Leaf)) {
        Write-Host "no mod registry at ${registry}: nothing is installed through the loader here"
        exit 5
    }
}

function Assert-Mod([string]$Root, [string]$Id) {
    if (-not (Get-DgmRegistryMod (Get-DgmModRegistry $Root) $Id)) {
        Write-Host "no mod '$Id' is registered in $Root; nothing to do"
        exit 6
    }
}

function Assert-GameStopped([string]$What) {
    if (Test-DgmGameRunning) {
        Write-Host "Disc Golf Masters is running; close it before you $What."
        exit 2
    }
}

function Resolve-Game {
    param([string]$Chosen)
    $game = $null
    try {
        $game = Find-DgmInstallDir -Chosen $Chosen -FromDir $repoRoot `
            -RecordFiles @((Join-Path $repoRoot 'game-root.txt'), (Join-Path $repoRoot 'loader-root.txt'))
    } catch {
        Write-Host $_.Exception.Message
        exit 3
    }
    if (-not $game) {
        Write-Host 'No Disc Golf Masters IL2CPP install found: pass -GameRoot <folder holding Disc Golf Masters.exe and GameAssembly.dll>.'
        exit 3
    }
    $state = Get-DgmGameFolderState -GameDir $game
    if ($state.IniOwnership -eq 'foreign') {
        Write-Host "$(DgmPath $game 'doorstop_config.ini') carries a marker the loader does not know, so it belongs to another mod framework. Nothing was changed."
        exit 4
    }
    return $game
}

function Show-Actions($Result) {
    # 'kept' is said after the actions, with the reason the caller gives it: printing it here too
    # said the same file twice, and an uninstall's reader could not count what actually stayed.
    foreach ($a in @(@($Result.Actions) | Where-Object { $_.Action -ne 'kept' })) {
        Write-Host ('  {0,-10} {1}{2}' -f $a.Action, $a.Path, $(if ($a.Reason) { " ($($a.Reason))" } else { '' }))
    }
}

function Show-Status([string]$Game, [string]$Root) {
    $status = Get-DgmLoaderStatus -GameDir $Game -LoaderRoot $Root
    if ($Json) { ConvertTo-Json $status -Depth 6; return }
    Write-Host "game folder    : $($status.GameDir)"
    Write-Host "loader root    : $($status.LoaderRoot)"
    Write-Host "ini ownership  : $($status.IniOwnership)"
    Write-Host "loader adopted : $($status.Adopted)"
    Write-Host "plugin folder  : $($status.PluginDir)"
    Write-Host "mods on this loader:"
    foreach ($m in @($status.Mods)) {
        $state = if ($m.Enabled) { 'enabled' } else { 'disabled' }
        Write-Host ("  {0,-14} {1,-22} {2,-9} v{3,-9} {4}" -f $m.Id, $m.Name, $state, $m.Version, $m.Plugin)
        if ($m.OnDisk -ne 'present') { Write-Host ("                   (on disk: {0})" -f $m.OnDisk) }
    }
    $gui = Get-DgmLoaderGui -LoaderRoot $Root
    Write-Host ("mod manager    : {0}  {1}" -f $gui.OnDisk, $gui.Exe)
    if (@($gui.Shortcuts).Count -gt 0) {
        Write-Host ('  its shortcut : ' + (@($gui.Shortcuts) -join ', '))
    } else {
        Write-Host '  its shortcut : none - Tools\Loader.ps1 gui writes one'
    }
    $others = @($status.Unrecorded | ForEach-Object { $_.Name })
    Write-Host ("plugins in that folder this loader has no record of: {0}" -f $(if (@($others).Count) { $others -join ", " } else { "none" }))
    Write-Host "the game is running: $($status.GameRunning)"
}

switch ($Verb.ToLowerInvariant()) {
    'path' {
        $game = Resolve-Game $GameRoot
        $root = Resolve-DgmLoaderRoot -GameDir $game -Requested $LoaderRoot
        Write-Host $root
        exit 0
    }

    'status' {
        $game = Resolve-Game $GameRoot
        $root = Resolve-DgmLoaderRoot -GameDir $game -Requested $LoaderRoot
        Show-Status $game $root
        exit 0
    }

    'mods' {
        $game = Resolve-Game $GameRoot
        $root = Resolve-DgmLoaderRoot -GameDir $game -Requested $LoaderRoot
        $registry = Get-DgmModRegistry $root
        if (-not $registry) { Write-Host "no mod registry in $root"; exit 5 }
        foreach ($m in @(Get-DgmRegistryMods $registry)) {
            Write-Host ("{0}  {1}  v{2}  {3}" -f $m['id'], $m['name'], $m['version'], $m['pluginPath'])
        }
        exit 0
    }

    'install' {
        $game = Resolve-Game $GameRoot
        Assert-GameStopped 'install'
        $root = Resolve-DgmLoaderRoot -GameDir $game -Requested $LoaderRoot
        if (-not $root) {
            # nothing loads yet: Course Studio brings the loader, in the game folder or beside it.
            # -LoaderRoot picks the other layout; without it the loader goes in the game folder.
            $root = if ($LoaderRoot) { [System.IO.Path]::GetFullPath($LoaderRoot.TrimEnd('\')) } else { $game }
        }
        $root = [System.IO.Path]::GetFullPath($root.TrimEnd('\'))

        if (-not $SourceDir) { $SourceDir = $repoRoot }
        $sourcePlugin = if (Test-Path -LiteralPath (Join-Path $SourceDir 'BepInEx\plugins\CustomCourseLoader\CustomCourseLoader.dll')) {
            Join-Path $SourceDir 'BepInEx\plugins\CustomCourseLoader'
        } else {
            $built = Join-Path $repoRoot 'bin\Release\net6.0\CustomCourseLoader.dll'
            if (-not (Test-Path -LiteralPath $built -PathType Leaf)) {
                Write-Host 'Nothing to install: build with build.ps1, or pass -SourceDir <extracted release folder>.'
                exit 1
            }
            $built
        }

        $pluginDir = DgmPath $root "BepInEx\plugins\$pluginFolder"
        $targetDll = DgmPath $pluginDir $pluginDllName
        $tracked = @($targetDll)
        # The pairs that make this mod's offer: each file this install copies onto the loader, and
        # where it goes under the loader root. A person's Data and Maps are left out - an install
        # must not carry anyone's content into the loader - and the tails are tails rather than full
        # paths, because the loader root of a player's machine is not this folder.
        $offerSrc = @()
        $offerTail = @()

        if ($DryRun) {
            Write-Host "would bring the loader at $root and install $targetDll"
            if ($Gui) {
                Write-Host ("would install the mod loader's manager at {0}, with its shortcut {1}" -f `
                    (Get-DgmGuiExePath $root),
                    $(if (@($ShortcutDir).Count) { (@($ShortcutDir) -join ', ') } else { 'in the Windows Start Menu and on the Desktop' }))
            }
            exit 0
        }

        # the loader first: whichever mod installs first owns bringing it, and the ini it writes
        # carries enabled = true and ignore_disable_switch = true. The package is handed over only
        # when there is no loader yet - a mod installing onto a loader that exists copies its own
        # plugin and nothing else. This repo's folder is not a loader package: it ships no BepInEx
        # core and no .NET coreclr, so what brings a loader is the loader repo's staged package.
        # (the local is not spelled like the parameter: PowerShell names are not case-sensitive,
        # and a variable that answers to both would read back as empty on its own first line.)
        $bringFrom = ''
        if (-not (Test-DgmLoaderRoot $root)) {
            $bringFrom = Resolve-LoaderPackage $LoaderPackage
            if (-not $bringFrom) {
                Write-Host "no loader at $root and no loader package to bring one from: stage the loader repo's package with its tools\stage-package.ps1 -From <a folder that carries a loader>, clone that repo beside this one, or pass -LoaderPackage <folder>. Nothing was changed."
                exit 3
            }
        }
        $loaderResult = Install-DgmLoader -GameDir $game -LoaderRoot $root -SourceDir $bringFrom `
            -BroughtInBy $modName -ModulePath $module -CliPath $Cli -GuiPath $Gui `
            -ShortcutDirs $ShortcutDir -NoDesktop:$NoDesktopShortcut
        foreach ($a in @($loaderResult.Actions)) {
            Write-Host "  $($_.Action) $($_.Path)$(if ($_.Reason) { " ($($_.Reason))" } else { '' })"
        }

        New-Item -ItemType Directory -Force -Path $pluginDir | Out-Null
        if ($sourcePlugin -eq $built) {
            Copy-Item -LiteralPath $built -Destination $targetDll -Force
            $offerSrc += $built
            $offerTail += (DgmPath 'BepInEx\plugins\CustomCourseLoader' $pluginDllName)
        } else {
            foreach ($file in @(Get-ChildItem -LiteralPath $sourcePlugin -File -Recurse -ErrorAction SilentlyContinue)) {
                if ($file.FullName -match '\\(Data|Courses|Maps)\\') { continue }   # the person's own content
                $relative = $file.FullName.Substring($sourcePlugin.Length).TrimStart('\', '/')
                $destination = DgmPath $pluginDir $relative
                New-Item -ItemType Directory -Force -Path (Split-Path -Parent $destination) | Out-Null
                Copy-Item -LiteralPath $file.FullName -Destination $destination -Force
                $tracked += $destination
                $offerSrc += $file.FullName
                $offerTail += (DgmPath ("BepInEx\plugins\$pluginFolder") $relative)
            }
        }

        if (-not $Version) {
            $manifest = Join-Path $SourceDir 'package-manifest.json'
            if (Test-Path -LiteralPath $manifest -PathType Leaf) {
                $Version = [string]((Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json).pluginVersion)
            }
        }
        if (-not $Version) {
            # the version this plugin is released under, read from the same Plugin.cs the release
            # packager reads: a player sees this in the loader's status, and an assembly stamp of
            # 1.0.0+<commit> says nothing about which Course Studio is installed
            $pluginSource = Join-Path $repoRoot 'Plugin.cs'
            if (Test-Path -LiteralPath $pluginSource -PathType Leaf) {
                $found = Select-String -LiteralPath $pluginSource -Pattern 'PluginVersion\s*=\s*"([^"]+)"' |
                         Select-Object -First 1
                if ($found) { $Version = $found.Matches[0].Groups[1].Value }
            }
        }
        if (-not $Version) { $Version = (Get-DgmPluginDlls -LoaderRoot $root | Where-Object { $_.Name -eq $pluginDllName }).Version }

        $recordFile = if ($SkipRecord) { '' } else { Join-Path $repoRoot 'game-root.txt' }
        $recordResult = Register-DgmMod -GameDir $game -LoaderRoot $root -ModId $modId -Name $modName -Version $Version `
            -PluginPath $targetDll -Files $tracked -Keep @((DgmPath $pluginDir 'Data'), (DgmPath $pluginDir 'Courses'), (DgmPath $pluginDir 'Maps'), (DgmPath $pluginDir 'CourseEditor')) `
            -Installer 'Course Studio' -RecordFile $recordFile -ControlPanel $ControlPanel
        Write-Host "  registered $($recordResult.Mod['id']) v$($recordResult.Mod['version'])"
        Write-Host "  $($recordResult.Write['Action']) $($recordResult.Write['Path'])"
        # The manager is the loader's file, so it is recorded with the loader rather than with this
        # mod: an uninstall of Course Studio leaves it for the mod that stays, and the loader's own
        # removal - the last mod's uninstall - takes the exe, its command line and its recorded
        # shortcuts out.
        if ($recordResult.Registry) {
            Set-DgmLoaderGuiRecord -LoaderRoot $root -Registry (Get-DgmModRegistry $root) `
                -Exe $loaderResult.Gui.Exe -Shortcuts @($loaderResult.Gui.Shortcuts) | Out-Null
        }
        # What this mod leaves in the loader: the files this install put down, where they go, and the
        # names of this mod's editor and setup program. The manager installs from that copy later - a
        # mod that was uninstalled has no folder of its own to install from, and the manager is the
        # loader's file, which stays - and it opens this mod's editor by running it, never reading it.
        if (@($offerSrc).Count -gt 0) {
            $offer = Set-DgmModOffer -LoaderRoot $root -ModId $modId -Name $modName -Version $Version `
                -Payload $offerSrc -PayloadDest $offerTail `
                -PluginDest (DgmPath 'BepInEx\plugins\CustomCourseLoader' $pluginDllName) `
                -Keep @((DgmPath $pluginDir 'Data'), (DgmPath $pluginDir 'Courses'), (DgmPath $pluginDir 'Maps'), (DgmPath $pluginDir 'CourseEditor')) `
                -ControlPanel $ControlPanel -Setup $Setup -RecordFile $recordFile -DryRun:$DryRun
            foreach ($a in @($offer.Actions)) { Write-Host "  $($a.Action) $($a.Path)" }
        }
        if (-not $SkipRecord) {
            Set-Content -LiteralPath (Join-Path $repoRoot 'game-root.txt') -Value $game -Encoding ASCII
            Set-Content -LiteralPath (Join-Path $repoRoot 'loader-root.txt') -Value $root -Encoding ASCII
        }

        # A dll copied over a mod that is switched off lands at the live name while the record still
        # says switched off. The switch is the player's and it survives an update, so the disk is
        # made to match the record and one dll is left, not a dll beside its own renamed copy.
        foreach ($a in @(Sync-DgmPluginSwitch -LoaderRoot $root -ModId $modId -PluginPath $targetDll -DryRun:$DryRun)) {
            Write-Host "  $(if ($DryRun) { 'would ' } else { '' })$($a.Action): $(if ($a.From) { "$($a.From) -> $($a.To)" } else { $a.Path })"
        }
        $auditDll = if (Test-Path -LiteralPath $targetDll) { $targetDll }
                    elseif (Test-Path -LiteralPath ($targetDll + '.disabled')) { $targetDll + '.disabled' }
                    else { $targetDll }

        # the release gate on the dll that is now sitting in the plugin folder; 3 means there is no
        # generated interop to check against yet, which is true on a fresh install and not a failure
        $audit = Join-Path $PSScriptRoot 'TestInteropCompatibility.ps1'
        if (Test-Path -LiteralPath $audit -PathType Leaf) {
            & $audit -Dll $auditDll -LoaderRoot $root -Quiet | Out-Host
            if ($LASTEXITCODE -eq 7) {
                Write-Host 'The plugin installed here asks this build for a member its interop does not answer. Uninstall it, or fix the call site, before starting the game.'
                exit 7
            }
        }
        Show-Status $game $root
        exit 0
    }

    'install-offered' {
        # Put Course Studio back from what it left in the loader - the manager's Install button, from
        # the command line. No build, no package and no setup program: a mod uninstalled from the
        # manager has no folder of its own to install from, and what it left is the loader's.
        $game = Resolve-Game $GameRoot
        Assert-GameStopped 'install'
        $root = Resolve-DgmLoaderRoot -GameDir $game -Requested $LoaderRoot
        try {
            $result = Install-DgmOfferedMod -LoaderRoot $root -ModId $Mod -GameDir $game -DryRun:$DryRun
        } catch {
            Write-Host $_.Exception.Message
            exit 1
        }
        foreach ($a in @($result.Actions)) {
            Write-Host "  $(if ($DryRun) { 'would ' } else { '' })$($a.Action): $($a.Path)"
        }
        if (@($result.Failed).Count -gt 0) {
            Write-Host "  failed: $(@($result.Failed) -join ', ')"
            exit 1
        }
        Write-Host "  installed $($result.ModId) as $($result.Name)"
        exit 0
    }

    'gui' {
        $game = Resolve-Game $GameRoot
        Assert-GameStopped 'install the mod loader manager'
        $root = Resolve-DgmLoaderRoot -GameDir $game -Requested $LoaderRoot
        if (-not (Test-DgmLoaderRoot $root)) {
            Write-Host "no mod loader at ${root}: install Course Studio first - it brings the loader, and the manager comes with it."
            exit 3
        }
        $guiResult = Install-DgmLoaderGui -LoaderRoot $root -GuiPath $Gui -ShortcutDirs $ShortcutDir `
            -NoDesktop:$NoDesktopShortcut -DryRun:$DryRun
        foreach ($a in @($guiResult.Actions)) {
            Write-Host ('  {0,-16} {1}' -f $(if ($DryRun) { 'would ' + $a.Action } else { $a.Action }), $a.Path)
        }
        $registry = Get-DgmModRegistry $root
        if ($registry) {
            Set-DgmLoaderGuiRecord -LoaderRoot $root -Registry $registry -Exe $guiResult.Exe `
                -Shortcuts @($guiResult.Shortcuts) -DryRun:$DryRun | Out-Null
        }
        Show-Status $game $root
        exit 0
    }

    'enable' {
        $game = Resolve-Game $GameRoot
        Assert-GameStopped 'enable or disable a mod'
        $root = Resolve-DgmLoaderRoot -GameDir $game -Requested $LoaderRoot
        Assert-Loader $root
        Assert-Mod $root $Mod
        $result = Set-DgmModEnabled -LoaderRoot $root -ModId $Mod -Enabled $true -DryRun:$DryRun
        Show-Actions $result
        Show-Status $game $root
        exit 0
    }

    'disable' {
        $game = Resolve-Game $GameRoot
        Assert-GameStopped 'enable or disable a mod'
        $root = Resolve-DgmLoaderRoot -GameDir $game -Requested $LoaderRoot
        Assert-Loader $root
        Assert-Mod $root $Mod
        $result = Set-DgmModEnabled -LoaderRoot $root -ModId $Mod -Enabled $false -DryRun:$DryRun
        Show-Actions $result
        Show-Status $game $root
        exit 0
    }

    'uninstall' {
        $game = Resolve-Game $GameRoot
        Assert-GameStopped 'uninstall a mod'
        $root = Resolve-DgmLoaderRoot -GameDir $game -Requested $LoaderRoot
        Assert-Loader $root
        Assert-Mod $root $Mod
        # Read before the removal: a real uninstall unregisters the mod, so the record is gone by the
        # time the answer is printed, and reading it afterwards would throw or describe the wrong run.
        $record = Get-DgmRegistryMod (Get-DgmModRegistry $root) $Mod
        $keepList = @($(if ($record.Contains('keep')) { @($record['keep']) } else { @() }))
        $result = Remove-DgmModInstall -LoaderRoot $root -ModId $Mod -GameDir $game -DryRun:$DryRun
        Show-Actions $result
        foreach ($k in @($result.Kept)) { Write-Host ("  kept     {0}{1}" -f $k.Path, $(if ($k.Reason) { " ($($k.Reason))" } else { '' })) }
        # What this mod's own record says is not its files, where those files still are: the courses,
        # imported maps and editor a person made. A path that is gone is not named - saying it stayed
        # would be a story about a file that does not exist.
        $stayed = @(@($keepList) | Where-Object { $_ -and (Test-Path -LiteralPath $_) })
        if (@($stayed).Count -gt 0) {
            Write-Host ('  not this mod''s files: ' + ($stayed -join '; '))
        }
        # The loader's own answer about itself, said the same way in a dry run and in the real
        # thing: what is still registered on it and what plugin dll is still in its folder. A dry
        # run that promised a loader the real run then removes would be the sort of lie that leaves
        # a person with no loader and no note saying why.
        $loader = $result.Loader
        # Where-Object on each list: a loader that has gone answers nothing at all, and @($null)
        # counts as one item with no name - that miscounts what remains and binds a null to a path.
        $modsLeft = @(@($loader.Mods) | Where-Object { $_ })
        $dllsLeft = @(@($loader.Dlls) | Where-Object { $_ })
        $holds = @(
            $(if ($modsLeft.Count -gt 0) { 'still registered: ' + ($modsLeft -join ', ') } else { '' }),
            $(if ($dllsLeft.Count -gt 0) {
                  'still a plugin dll here: ' + (@($dllsLeft | ForEach-Object { Split-Path -Leaf $_ }) -join ', ')
               } else { '' })
        ) | Where-Object { $_ }
        if ($DryRun) {
            if ($loader.Removed) {
                Write-Host 'loader afterwards: it would go - this mod is the last one registered and the last plugin dll here'
            } else {
                Write-Host ('loader afterwards: it would stay - ' + ($holds -join '; '))
            }
        } else {
            if ($loader.Removed) {
                Write-Host 'loader afterwards: gone - this mod was the last one registered and the last plugin dll here'
            } else {
                Write-Host ('loader afterwards: still there - ' + ($holds -join '; '))
            }
        }
        exit 0
    }

    'adopt' {
        $game = Resolve-Game $GameRoot
        Assert-GameStopped 'adopt this install'
        # the loader names the mods it recognises by dll; Course Studio adds only what it knows:
        # its own version, and the course and map folders that belong to the person playing
        $adoptRoot = Resolve-DgmLoaderRoot -GameDir $game -Requested $LoaderRoot
        $courseFolder = DgmPath $adoptRoot 'BepInEx\plugins\CustomCourseLoader'
        $result = Initialize-DgmLoaderAdoption -GameDir $game -LoaderRoot $LoaderRoot -BroughtInBy $modName `
            -KnownMods @{ $pluginDllName = @{ id = $modId; name = $modName; version = $Version;
                                             keep = @((DgmPath $courseFolder 'Data'), (DgmPath $courseFolder 'Courses'), (DgmPath $courseFolder 'Maps')) } } `
            -DryRun:$DryRun
        Show-Actions $result
        Show-Status $game (Resolve-DgmLoaderRoot -GameDir $game -Requested $LoaderRoot)
        exit 0
    }

    'audit' {
        $audit = Join-Path $PSScriptRoot 'TestInteropCompatibility.ps1'
        $args = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $audit)
        if ($Dll) { $args += @('-Dll', $Dll) }
        if ($LoaderRoot) { $args += @('-LoaderRoot', $LoaderRoot) }
        & powershell.exe @args
        exit $LASTEXITCODE
    }

    default {
        Write-Host "unknown verb '$Verb': use path, status, mods, install, gui, enable, disable, uninstall, adopt or audit"
        exit 1
    }
}
