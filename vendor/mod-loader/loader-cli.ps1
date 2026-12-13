# loader.ps1 - the command line for the Disc Golf Masters mod loader.
#
#   tools\loader.ps1 status
#   tools\loader.ps1 status -Json
#   tools\loader.ps1 install -Mod techdiscmod -Plugin <dll> -Files <dll>,<cfg>
#   tools\loader.ps1 disable -Mod coursestudio
#   tools\loader.ps1 enable  -Mod coursestudio
#   tools\loader.ps1 uninstall -Mod techdiscmod -DryRun
#   tools\loader.ps1 adopt
#   tools\loader.ps1 gui            -Gui <ModLoaderGui.exe>   the manager and its shortcut
#   tools\loader.ps1 audit -Plugin <dll>
#
# Whoever installs first brings the loader, the manager and its shortcut; the second finds them and
# adds only its own plugin. The player installs a mod and gets the window that switches both mods -
# the loader is never installed on its own.
# loader goes when the last mod is gone. Nothing here takes a Steam launch option or sets an
# environment variable: the ini the loader writes carries enabled = true and
# ignore_disable_switch = true.
#
# Exit codes, so a caller can tell what happened without reading prose:
#   0 did what was asked (or nothing needed doing)
#   1 an action failed - a file would not delete, a plugin is not where the record says
#   2 Disc Golf Masters is running; close it first
#   3 no Disc Golf Masters IL2CPP install found
#   4 refused: an ini that belongs to another framework, a link or junction, protected player data
#   5 no mod registry, so nothing is installed on this loader
#   6 the named mod is not registered
#   7 the interop audit found a member this build does not answer

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Verb,
    [string]$GameDir = '',
    [string]$LoaderRoot = '',
    # where the loader's own files come from: BepInEx\core\BepInEx.Unity.IL2CPP.dll,
    # dotnet\coreclr.dll and winhttp.dll
    [string]$SourceDir = '',
    [string]$Mod = '',
    [string]$Name = '',
    [string]$Version = '',
    [string]$Plugin = '',
    [string[]]$Files = @(),
    [string[]]$Keep = @(),
    [string]$Installer = '',
    [string]$RecordFile = '',
    [string]$BroughtInBy = '',
    [string[]]$RecordFiles = @(),
    # where a loader goes when there is none yet; a mod passes the folder it installs its own files in
    [string]$DefaultLoaderRoot = '',
    # a winhttp.dll to place in the game folder when adoption rewrites an adopted ini
    [string]$SourceShim = '',
    # a plugin that lives in a folder of its own under BepInEx\plugins - Course Studio does, and
    # that folder is where its courses and imported maps sit
    [string]$PluginFolder = '',
    # paths already in place that belong to this mod and its uninstall should remove - a config
    # under BepInEx\config, say. They are recorded, never copied.
    [string[]]$TrackedFiles = @(),
    # the loader's manager to install and where its shortcut goes. Empty -Gui means settle the
    # shortcut for a manager already installed, and no -ShortcutDir asks Windows where it keeps them.
    [string]$Gui = '',
    [string[]]$ShortcutDir = @(),
    [switch]$NoDesktopShortcut,
    [switch]$DryRun,
    [switch]$Force,
    [switch]$Json
)

$ErrorActionPreference = 'Stop'
$LoaderDir = Split-Path -Parent $PSScriptRoot
. (Join-Path $LoaderDir 'loader\ModLoader.ps1')

# A list handed through powershell.exe -File arrives as one string when a caller joined it; split
# it back so -Files a,b reads the same as -Files a -Files b.
function Expand-List([string[]]$In) {
    $out = @()
    foreach ($v in @($In)) {
        if (-not $v) { continue }
        if ($v -match '[;,]') { $out += @($v -split '[;,]' | ForEach-Object { $_.Trim() } | Where-Object { $_ }) }
        else { $out += $v }
    }
    return $out
}

$Files = Expand-List $Files
$Keep = Expand-List $Keep
$RecordFiles = Expand-List $RecordFiles
$TrackedFiles = Expand-List $TrackedFiles

function Write-Line([string]$Text, [string]$Color = '') {
    if ($Json) { return }
    if ($Color) { Write-Host $Text -ForegroundColor $Color } else { Write-Host $Text }
}

# One plugin off and on again: the dll renamed where it stands, the record's enabled flag moved
# with it, the loader and the other mod untouched.
function Invoke-Switch {
    param([bool]$Enabled)
    $dir = Resolve-GameDir
    if (-not $dir) { Write-Line 'no Disc Golf Masters install found'; exit 3 }
    if (Test-DgmGameRunning) { Write-Line 'Disc Golf Masters is running; it holds the plugin dll.'; exit 2 }
    if (-not $Mod) { Write-Line "$(if ($Enabled) { 'enable' } else { 'disable' }) needs -Mod <id>"; exit 1 }
    $root = Resolve-DgmLoaderRoot -GameDir $dir -Requested $LoaderRoot
    if (-not $root -or (-not (Test-Path -LiteralPath (Get-DgmRegistryPath $root)))) { exit 5 }
    if (-not (Get-DgmRegistryMod (Get-DgmModRegistry $root) $Mod)) { Write-Line "no mod '$Mod' is registered in $root"; exit 6 }
    try {
        $r = Set-DgmModEnabled -LoaderRoot $root -ModId $Mod -Enabled $Enabled -DryRun:$DryRun
    } catch {
        Write-Line $_.Exception.Message
        exit 1
    }
    foreach ($a in @($r.Actions)) {
        $verb = switch ($a.Action) {
            'rename-aside' { 'renamed aside' }
            'rename-back' { 'renamed back' }
            'already-enabled' { 'already enabled' }
            'already-disabled' { 'already disabled' }
            default { $a.Action }
        }
        Write-Line "$Mod - $verb$(if ($a.To) { " -> $($a.To)" } else { '' })"
    }
    $state = Get-DgmLoaderStatus -GameDir $dir -LoaderRoot $root
    foreach ($m in $state.Mods) {
        if ($m.Id -eq $Mod) { continue }
        Write-Line "  $($m.Id) untouched: $(if ($m.OnDisk -eq 'disabled') { 'disabled' } else { 'enabled' })"
    }
    if (@($r.Actions | Where-Object { $_.Action -like 'rename*' }).Count -eq 0 -and -not $DryRun) { exit 0 }
    exit 0
}

# A chosen folder that is not the game is an error the caller meant, not a reason to go looking for
# some other install: it exits 3 with the loader's own message.
function Resolve-GameDir {
    try {
        return Find-DgmInstallDir -Chosen $GameDir -RecordFiles $RecordFiles -FromDir $PSScriptRoot
    } catch {
        Write-Line $_.Exception.Message
        exit 3
    }
}

function Get-KnownMods {
    # The names live in the loader library, which is the one source of truth for them.
    return Get-DgmKnownMods
}


switch ($Verb.ToLowerInvariant()) {

    'path' {
        $dir = Resolve-GameDir
        if (-not $dir) { Write-Line 'no Disc Golf Masters install found'; exit 3 }
        if (-not (Test-DgmIl2Cpp $dir)) { Write-Line "$dir has no $Il2CppName - not the IL2CPP build"; exit 3 }
        if ($Json) { Write-Output ([pscustomobject]@{ GameDir = $dir; Il2Cpp = $true } | ConvertTo-Json) }
        else { Write-Line $dir }
        exit 0
    }

    'status' {
        $dir = Resolve-GameDir
        if (-not $dir) { Write-Line 'no Disc Golf Masters install found'; exit 3 }
        $s = Get-DgmLoaderStatus -GameDir $dir -LoaderRoot $LoaderRoot
        if ($Json) { Write-Output ($s | ConvertTo-Json -Depth 8) ; exit 0 }

        Write-Line "game folder   : $($s.GameDir)$($(if ($s.GameIsIl2Cpp) { '' } else { '  (no GameAssembly.dll - not the IL2CPP build)' }))"
        Write-Line "loader root   : $(if ($s.LoaderRoot) { $s.LoaderRoot } else { 'none - no mod is installed' })"
        if ($s.LoaderRoot) {
            Write-Line "  core        : $(if ($s.LoaderUsable) { 'present' } else { 'MISSING - the loader cannot start the game' })"
            Write-Line "  owner       : $(if ($s.LoaderOwner) { $s.LoaderOwner } else { 'unknown' })$($(if ($s.Adopted) { ' (adopted from an install made before the loader repo)' } else { '' }))"
            Write-Line "  plugins load: $(if ($s.PluginDir) { $s.PluginDir } else { 'unknown' })"
            Write-Line "  registry    : $($s.RegistryPath)$($(if ($s.RegistryPresent) { '' } else { '  (no registry file)' }))"
        }
        Write-Line "game folder ini: $(switch ($s.IniOwnership) { 'loader' { 'the loader''s own' } 'adopted' { 'a mod''s, adopted' } 'foreign' { 'another mod framework''s - left alone' } default { 'none' } })"
        Write-Line "game folder shim: $(switch ($s.ShimContent) { 'doorstop' { 'the loader' } 'not-doorstop' { "the game's own winhttp.dll" } 'unreadable' { 'a loader, held by a running process' } default { 'none' } })"
        Write-Line "mod manager  : $(if ($s.GuiInstalled) { $s.GuiExe } elseif ($s.LoaderRoot) { 'not installed - tools\loader.ps1 gui installs it' } else { 'none - no loader' })"
        foreach ($lnk in @($s.GuiShortcuts)) { Write-Line "  its shortcut: $lnk" }
        Write-Line ''
        if (@($s.Mods).Count -eq 0) { Write-Line 'mods: none registered' }
        foreach ($m in $s.Mods) {
            $state = switch ($m.OnDisk) { 'present' { 'enabled' } 'disabled' { 'disabled' } 'missing' { 'not in the plugin folder' } default { 'no plugin dll' } }
            Write-Line "mod $($m.Id): $($m.Name)$(if ($m.Version) { " $($m.Version)" }) - $state"
            Write-Line "  plugin : $(if ($m.Plugin) { $m.Plugin } else { '(none)' })"
            Write-Line "  uninstall would remove $(@($m.Files).Count) file(s)$($(if (@($m.Keep).Count -gt 0) { ", keeping $(@($m.Keep).Count) data file(s)" } else { '' }))"
            if ($m.Enabled -and ($m.OnDisk -eq 'disabled')) { Write-Line '  note: the record says enabled but the dll is renamed aside, so it loads nothing' }
        }
        foreach ($d in $s.Unrecorded) {
            Write-Line "unregistered plugin dll: $($d.Path)$($(if ($d.Disabled) { ' (renamed aside)' } else { '' })) - it loads, and no record says who installed it"
        }
        if ($s.GameRunning) { Write-Line ''; Write-Line 'Disc Golf Masters is running; install, enable and uninstall are refused until it is closed.' }
        exit 0
    }

    'mods' {
        $dir = Resolve-GameDir
        $root = Resolve-DgmLoaderRoot -GameDir $dir -Requested $LoaderRoot
        if (-not $root -or (-not (Test-Path -LiteralPath (Get-DgmRegistryPath $root)))) { exit 5 }
        $reg = Get-DgmModRegistry $root
        if ($Json) { Write-Output (ConvertTo-Json -InputObject $reg -Depth 10); exit 0 }
        foreach ($m in (Get-DgmRegistryMods $reg)) {
            Write-Line "$($m['id'])  $(if ($m.Contains('enabled') -and [bool]$m['enabled']) { 'enabled' } else { 'disabled' })  $(if ($m.Contains('version')) { $m['version'] } else { '' })  $(if ($m.Contains('pluginPath')) { $m['pluginPath'] } else { '' })"
        }
        exit 0
    }

    'install' {
        $dir = Resolve-GameDir
        if (-not $dir) { Write-Line 'no Disc Golf Masters install found'; exit 3 }
        if (-not (Test-DgmIl2Cpp $dir)) { Write-Line "$dir has no $Il2CppName - not the IL2CPP build"; exit 3 }
        if (Test-DgmGameRunning) { Write-Line 'Disc Golf Masters is running; close it first.'; exit 2 }
        if (-not $Mod) { Write-Line 'install needs -Mod <id>'; exit 1 }

        $root = Resolve-DgmLoaderRoot -GameDir $dir -Requested $LoaderRoot -DefaultRoot $DefaultLoaderRoot
        if (-not $root) { Write-Line 'no loader root: pass -LoaderRoot, or -DefaultLoaderRoot for where a new loader goes'; exit 1 }
        # The ini is read against the loader this install is about to use: a plain Doorstop ini that
        # starts the assembly this loader writes here is this loader's own start, and one that starts
        # another folder's is another framework's claim.
        $state = Get-DgmGameFolderState -GameDir $dir -LoaderRoot $root
        if ($state.IniOwnership -eq 'foreign') {
            Write-Line "$($state.IniPath) belongs to another mod framework (no marker the loader knows); refusing. Remove it, or say -Force if it is this loader's."
            exit 4
        }
        if (Test-DgmReparsePath $root) { Write-Line "$root is a link or junction; refusing to write into it."; exit 4 }
        # The manager comes from wherever the loader's own files come from: the package being brought,
        # the payload a setup program staged, or this repo's staged package. Nothing was handed over
        # is a normal answer - the loader still installs, and tools\loader.ps1 gui settles the shortcut.
        if (-not $Gui) {
            foreach ($candidate in @($SourceDir, (Join-Path $LoaderDir 'package'))) {
                if (-not $candidate) { continue }
                $found = Join-Path $candidate 'loader\ModLoaderGui.exe'
                if ($found -and (Test-Path -LiteralPath $found -PathType Leaf)) { $Gui = $found; break }
            }
        }

        $who = if ($BroughtInBy) { $BroughtInBy } elseif ($Name) { $Name } else { $Mod }
        $result = $null
        $problems = @()
        if (-not (Test-DgmLoaderRoot $root)) {
            # Whoever installs first brings the loader, and what it brings are the loader's files,
            # not the mod's: this repo's staged package unless a caller names another folder.
            if (-not $SourceDir) { $SourceDir = Join-Path $LoaderDir 'package' }
            if (-not (Test-DgmLoaderPackage $SourceDir)) {
                Write-Line "no loader in $root and no loader package to bring: $SourceDir has to hold $CoreDllTail, $CoreclrTail, $RuntimeCoreLibTail and $ShimName. Stage it with tools\stage-package.ps1 -From <a folder that carries a loader>, or pass -SourceDir."
                exit 3
            }
            try {
                $result = Install-DgmLoader -GameDir $dir -LoaderRoot $root -SourceDir $SourceDir `
                    -BroughtInBy $who -ModulePath (Join-Path $LoaderDir 'loader\ModLoader.ps1') `
                    -CliPath (Join-Path $PSScriptRoot 'loader.ps1') -GuiPath $Gui `
                    -ShortcutDirs $ShortcutDir -NoDesktopShortcut:$NoDesktopShortcut `
                    -DryRun:$DryRun -Force:$Force
            } catch {
                Write-Line $_.Exception.Message
                exit 1
            }
        } else {
            # The loader is already here: the second mod adds its plugin and nothing else - but the
            # manager and its shortcut are settled either way, because the mod that brought the loader
            # may not have had a manager to bring.
            $result = Install-DgmLoader -GameDir $dir -LoaderRoot $root -SourceDir $SourceDir `
                -BroughtInBy $who -CliPath (Join-Path $PSScriptRoot 'loader.ps1') -GuiPath $Gui `
                -ShortcutDirs $ShortcutDir -NoDesktopShortcut:$NoDesktopShortcut `
                -DryRun:$DryRun -Force:$Force
        }
        foreach ($a in @($result.Actions)) {
            if ($a.Action -eq 'copy-loader-file' -and (Test-Path -LiteralPath $a.Path)) { continue }
            Write-Line "  $(if ($DryRun) { 'would ' } else { '' })$($a.Action): $($a.Path)"
        }
        $plugins = DgmPath $root 'BepInEx\plugins'
        $destDir = if ($PluginFolder) { Join-Path $plugins $PluginFolder } else { $plugins }
        $placed = @()
        if (-not $DryRun) { New-Item -ItemType Directory -Force -Path $plugins | Out-Null }
        if ($Plugin) {
            if (-not (Test-Path -LiteralPath $Plugin)) { Write-Line "no plugin dll at $Plugin"; exit 1 }
            $dest = Join-Path $destDir (Split-Path -Leaf $Plugin)
            Write-Line "  $(if ($DryRun) { 'would ' } else { '' })place plugin: $dest"
            if (-not $DryRun) {
                New-Item -ItemType Directory -Force -Path $destDir | Out-Null
                if ($dest.ToLowerInvariant() -ne $Plugin.ToLowerInvariant()) {
                    Copy-Item -LiteralPath $Plugin -Destination $dest -Force
                }
            }
            $Plugin = $dest
        }
        # files that sit beside the plugin: a tuning file, a preset. Copied to the same folder, and
        # the destination - not the staging file - is what the record says to remove later.
        foreach ($extra in @($Files)) {
            if (-not $extra) { continue }
            if (-not (Test-Path -LiteralPath $extra)) { Write-Line "no file at $extra"; exit 1 }
            $dest = Join-Path $destDir (Split-Path -Leaf $extra)
            Write-Line "  $(if ($DryRun) { 'would ' } else { '' })place file: $dest"
            if (-not $DryRun) {
                New-Item -ItemType Directory -Force -Path $destDir | Out-Null
                if ($dest.ToLowerInvariant() -ne $extra.ToLowerInvariant()) {
                    Copy-Item -LiteralPath $extra -Destination $dest -Force
                }
            }
            $placed += $dest
        }
        $listed = @($placed) + @($Plugin) + @($TrackedFiles) | Where-Object { $_ } | Select-Object -Unique
        $record = Register-DgmMod -GameDir $dir -LoaderRoot $root -ModId $Mod -Name $who `
            -Version $Version -PluginPath $Plugin -Files $listed -Keep $Keep `
            -Installer $Installer -RecordFile $RecordFile -DryRun:$DryRun
        # The plugin a mod just copied lands at its live name; a mod that was switched off is still
        # switched off, and one file is left rather than a dll beside its own renamed copy.
        foreach ($a in @(Sync-DgmPluginSwitch -LoaderRoot $root -ModId $Mod -PluginPath $Plugin -DryRun:$DryRun)) {
            Write-Line "  $(if ($DryRun) { 'would ' } else { '' })$($a.Action): $(if ($a.From) { "$($a.From) -> $($a.To)" } else { $a.Path })"
        }
        Write-Line "$(if ($DryRun) { 'would register' } else { 'registered' }) mod $Mod on the loader in $root"
        # The manager and its shortcut, named on the registry so the loader's removal finds them.
        $guiShortcuts = @($result.Gui.Shortcuts)
        if (@($guiShortcuts).Count -eq 0) { $guiShortcuts = @(Get-DgmLoaderGui -LoaderRoot $root).Shortcuts }
        if ((Test-Path -LiteralPath (Get-DgmGuiExePath $root) -PathType Leaf) -or (@($guiShortcuts).Count -gt 0)) {
            $guiWrite = Set-DgmLoaderGuiRecord -LoaderRoot $root -Registry $record.Registry `
                -Exe (Get-DgmGuiExePath $root) -Shortcuts $guiShortcuts -DryRun:$DryRun
            if ($guiWrite.Action -like '*registry') {
                Write-Line "  $(if ($DryRun) { 'would ' } else { '' })$($guiWrite.Action): $($guiWrite.Path)"
            }
            foreach ($lnk in $guiShortcuts) { Write-Line "  manager shortcut: $lnk" }
        }
        $others = @(Get-DgmRegistryMods $record.Registry | Where-Object { $_['id'] -ne $Mod })
        if (@($others).Count -gt 0) {
            Write-Line "other mods on this loader: $(($others | ForEach-Object { $_['name'] }) -join ', ') - installed and uninstalled on their own"
        }
        $failed = @()
        if (-not $DryRun) {
            foreach ($f in $listed) {
                if (Test-Path -LiteralPath $f) { continue }
                # a plugin dll the record says switched off sits under its renamed name: installed
                # and off is in place, a file that is simply gone is not
                if ($f.ToLowerInvariant().EndsWith('.dll') -and
                    (Test-Path -LiteralPath ($f + '.disabled'))) { continue }
                $failed += $f
            }
        }
        if (@($failed).Count -gt 0) {
            Write-Line "not in place: $($failed -join ', ')"
            exit 1
        }
        exit 0
    }

    'enable' { Invoke-Switch -Enabled $true }
    'disable' { Invoke-Switch -Enabled $false }

    'uninstall' {
        $dir = Resolve-GameDir
        if (-not $dir) { Write-Line 'no Disc Golf Masters install found'; exit 3 }
        if (Test-DgmGameRunning) { Write-Line 'Disc Golf Masters is running; close it first.'; exit 2 }
        if (-not $Mod) { Write-Line 'uninstall needs -Mod <id>'; exit 1 }
        $root = Resolve-DgmLoaderRoot -GameDir $dir -Requested $LoaderRoot
        if (-not $root -or (-not (Test-Path -LiteralPath (Get-DgmRegistryPath $root)))) { exit 5 }
        $reg = Get-DgmModRegistry $root
        if (-not (Get-DgmRegistryMod $reg $Mod)) { Write-Line "no mod '$Mod' is registered in $root"; exit 6 }

        # PowerShell names are case-insensitive: a local $mod would overwrite the -Mod parameter,
        # and the record is handed back as the mod id. Nothing here reuses the parameter's name.
        $record = Get-DgmRegistryMod $reg $Mod
        $files = @($(if ($record.Contains('files')) { @($record['files']) } else { @() })) +
                 @($(if ($record.Contains('pluginPath')) { @($record['pluginPath']) } else { @() }))
        $files = @($files | Where-Object { $_ } | Select-Object -Unique)
        foreach ($f in $files) {
            $kept = Test-DgmProtectedFile $f
            $state = $(if ($kept) { 'kept (player data)' } elseif (-not (Test-Path -LiteralPath $f)) { 'absent' }
                       elseif ($DryRun) { 'would delete' } else { 'delete' })
            Write-Line "  $f : $state"
        }
        # The dry run runs the same removal with nothing deleted. Answering "what happens to the
        # loader afterwards" from the state before the removal is how a dry run promises a loader
        # the real run then takes away, so the dry run asks the loader the same question.
        $r = $null
        try { $r = Remove-DgmModInstall -LoaderRoot $root -ModId $Mod -GameDir $dir -DryRun:$DryRun }
        catch { Write-Line $_.Exception.Message; exit 1 }
        foreach ($a in @($r.Actions)) {
            if ($a.Action -eq 'absent') { continue }
            Write-Line "  $($a.Action): $($a.Path)$(if ($a.Reason) { " ($($a.Reason))" } else { '' })"
        }
        Write-Line "mods still registered: $(@(Get-DgmRegistryMods $r.Registry | ForEach-Object { $_['id'] }) -join ', ' | Out-String)".Trim()
        if (@($r.Failed).Count -gt 0) {
            Write-Line 'NOT fully uninstalled: a file would not delete. Close the game and run it again.'
            exit 1
        }
        if ($r.Loader.Removed) {
            Write-Line $(if ($DryRun) { 'the loader would go with it: nothing would load through it any more.' }
                        else { 'the loader went with it: nothing loads through it any more.' })
            foreach ($a in @($r.Loader.Actions)) {
                if ($a.Action -eq 'absent' -or $a.Action -eq 'kept') { continue }
                Write-Line "  $($a.Action): $($a.Path)"
            }
            # What the loader left behind is the part a player cares about: their courses, their
            # imported maps, and the config a mod's own uninstall had kept - which holds the play
            # token a reinstall would otherwise ask for again.
            $leftBehind = @($r.Loader.Actions | Where-Object { $_.Action -eq 'kept' })
            if (@($leftBehind).Count -gt 0) {
                Write-Line "  kept: $(@($leftBehind | ForEach-Object { "$($_.Path) ($($_.Reason))" }) -join '; ')"
            }
            if (-not $DryRun) {
                $state = Get-DgmGameFolderState -GameDir $dir
                if (-not $state.IniPresent -and (-not $state.ShimPresent -or $state.ShimContent -eq 'not-doorstop')) {
                    Write-Line "$dir is back to exactly as shipped."
                }
            }
        } else {
            $stayWord = $(if ($DryRun) { 'the loader would stay: ' } else { 'the loader stays: ' })
            # Where-Object because a list that is not there at all reads as one item of no name.
            $dllCount = @(@($r.Loader.Dlls) | Where-Object { $_ }).Count
            $modCount = @(@($r.Loader.Mods) | Where-Object { $_ }).Count
            Write-Line ($stayWord + "$dllCount plugin dll(s) and $modCount record(s) still use it")
        }
        $kept = @($r.Kept)
        if (@($kept).Count -gt 0) {
            Write-Line "kept, not deleted: $(@($kept | ForEach-Object { $_.Path }) -join '; ')" 'Yellow'
        }
        if ($DryRun) { Write-Line '-DryRun: nothing deleted.' }
        exit 0
    }

    'remove-loader' {
        $dir = Resolve-GameDir
        if (-not $dir) { Write-Line 'no Disc Golf Masters install found'; exit 3 }
        if (Test-DgmGameRunning) { Write-Line 'Disc Golf Masters is running; close it first.'; exit 2 }
        $root = Resolve-DgmLoaderRoot -GameDir $dir -Requested $LoaderRoot
        if (-not $root) { Write-Line 'no loader to remove'; exit 5 }
        $r = Remove-DgmLoader -LoaderRoot $root -GameDir $dir -DryRun:$DryRun
        if (-not $r.Removed) {
            Write-Line "the loader stays: $(@($r.Mods).Count) registered mod(s), $(@($r.Dlls).Count) plugin dll(s)" 'Yellow'
            foreach ($d in $r.Dlls) { Write-Line "  $d" }
            exit 4
        }
        foreach ($a in @($r.Actions)) {
            if ($a.Action -eq 'absent') { continue }
            Write-Line "  $(if ($DryRun) { 'would ' } else { '' })$($a.Action): $($a.Path)$(if ($a.Reason) { " ($($a.Reason))" } else { '' })"
        }
        if (@($r.Failed).Count -gt 0) { Write-Line 'NOT fully removed: a file would not delete.'; exit 1 }
        Write-Line "$dir is back to exactly as shipped."
        exit 0
    }

    'adopt' {
        $dir = Resolve-GameDir
        if (-not $dir) { Write-Line 'no Disc Golf Masters install found'; exit 3 }
        if (Test-DgmGameRunning) { Write-Line 'Disc Golf Masters is running; close it first.'; exit 2 }
        try {
            $r = Initialize-DgmLoaderAdoption -GameDir $dir -LoaderRoot $LoaderRoot `
                -BroughtInBy $(if ($BroughtInBy) { $BroughtInBy } else { $Mod }) `
                -KnownMods (Get-KnownMods) -SourceShim $SourceShim -DryRun:$DryRun
        } catch {
            Write-Line $_.Exception.Message
            exit 4
        }
        Write-Line "loader root: $($r.LoaderRoot)"
        # An install adopted from before this repo gets the manager too: the player who had two mods
        # and no window gets the one window that lists both.
        if ($r.LoaderRoot) {
            if (-not $Gui) {
                foreach ($candidate in @($SourceDir, (Join-Path $LoaderDir 'package'))) {
                    if (-not $candidate) { continue }
                    $found = Join-Path $candidate 'loader\ModLoaderGui.exe'
                    if ($found -and (Test-Path -LiteralPath $found -PathType Leaf)) { $Gui = $found; break }
                }
            }
            $adoptedGui = Install-DgmLoaderGui -LoaderRoot $r.LoaderRoot -GuiPath $Gui `
                -ShortcutDirs $ShortcutDir -NoDesktop:$NoDesktopShortcut -DryRun:$DryRun
            foreach ($a in @($adoptedGui.Actions)) {
                if ($a.Action -eq 'no-loader-gui') { continue }
                Write-Line "  $(if ($DryRun) { 'would ' } else { '' })$($a.Action): $($a.Path)"
            }
            $adoptedRegistry = Get-DgmModRegistry $r.LoaderRoot
            if ($adoptedRegistry) {
                Set-DgmLoaderGuiRecord -LoaderRoot $r.LoaderRoot -Registry $adoptedRegistry `
                    -Exe $adoptedGui.Exe -Shortcuts @($adoptedGui.Shortcuts) -DryRun:$DryRun | Out-Null
            }
        }
        Write-Line "registered: $(if (@($r.Added).Count -eq 0) { 'nothing new - the records already named what loads here' } else { $r.Added -join ', ' })"
        if (@($r.Refreshed).Count -gt 0) { Write-Line "versions filled in from the dlls on disk: $($r.Refreshed -join ', ')" }
        if ($r.Switch) {
            foreach ($a in @($r.Switch)) { Write-Line "  $(if ($DryRun) { 'would ' } else { '' })$($a.Action): $($a.Path)" }
            Write-Line 'the ini now carries the loader header, enabled = true and ignore_disable_switch = true; the file it replaced is kept beside it.'
        } else {
            Write-Line 'the ini is already the loader''s; nothing rewritten.'
        }
        exit 0
    }

    'gui' {
        # The loader's manager and its shortcut, installed onto the loader that is already here. A
        # mod's setup program calls this after it registers, so a player who installed a mod the old
        # way - or whose loader predates this repo - gets the same window as one who installs fresh.
        $dir = Resolve-GameDir
        if (-not $dir) { Write-Line 'no Disc Golf Masters install found'; exit 3 }
        if (Test-DgmGameRunning) { Write-Line 'Disc Golf Masters is running; close it first.'; exit 2 }
        $root = Resolve-DgmLoaderRoot -GameDir $dir -Requested $LoaderRoot -DefaultRoot $DefaultLoaderRoot
        if (-not $root) { Write-Line 'no loader root: pass -LoaderRoot, or install a mod first'; exit 5 }
        if (Test-DgmReparsePath $root) { Write-Line "$root is a link or junction; refusing to write into it."; exit 4 }
        if ($Gui -and -not (Test-Path -LiteralPath $Gui -PathType Leaf)) {
            Write-Line "no mod loader manager at $Gui"
            exit 1
        }
        try {
            $g = Install-DgmLoaderGui -LoaderRoot $root -GuiPath $Gui -ShortcutDirs $ShortcutDir `
                -NoDesktop:$NoDesktopShortcut -DryRun:$DryRun
        } catch {
            Write-Line $_.Exception.Message
            exit 1
        }
        foreach ($a in @($g.Actions)) {
            Write-Line "  $(if ($DryRun) { 'would ' } else { '' })$($a.Action): $(if ($a.Source) { "$($a.Source) -> " } else { '' })$($a.Path)$(if ($a.Reason) { " ($($a.Reason))" } else { '' })"
        }
        $reg = Get-DgmModRegistry $root
        if ($reg) {
            $write = Set-DgmLoaderGuiRecord -LoaderRoot $root -Registry $reg -Exe $g.Exe `
                -Shortcuts @($g.Shortcuts) -DryRun:$DryRun
            Write-Line "  $(if ($DryRun) { 'would ' } else { '' })$($write.Action): $($write.Path)"
        }
        $state = Get-DgmLoaderGui -LoaderRoot $root
        Write-Line "manager: $(if ($state.Installed) { $state.Exe } else { 'not installed - nothing was handed over to install' })"
        foreach ($lnk in @($state.Shortcuts)) { Write-Line "  shortcut: $lnk" }
        exit 0
    }

    'audit' {
        if (-not $Plugin) { Write-Line 'audit needs -Plugin <dll>'; exit 1 }
        $dir = Resolve-GameDir
        $root = Resolve-DgmLoaderRoot -GameDir $dir -Requested $LoaderRoot
        $interop = if ($root) { DgmPath $root 'BepInEx\interop' } else { $null }
        if (-not $interop -or (-not (Test-Path -LiteralPath $interop))) {
            Write-Line 'no BepInEx\interop to audit against; interop assemblies are generated on the game''s first run under the loader.'
            exit 3
        }
        $script = Join-Path $LoaderDir 'loader\InteropAudit.ps1'
        $out = & pwsh.exe -NoProfile -ExecutionPolicy Bypass -File $script -PluginDll $Plugin -InteropDir $interop 2>&1
        $out | ForEach-Object { Write-Host $_ }
        if ($LASTEXITCODE -ne 0) { exit 7 }
        exit 0
    }

    default {
        Write-Line "unknown verb '$Verb'"
        exit 1
    }
}
