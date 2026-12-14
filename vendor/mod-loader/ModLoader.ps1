# ModLoader.ps1 - the loader a Disc Golf Masters mod loads through, and the record of the mods
# installed on it.
#
# This file is the single source of truth for three things both mods need and cannot agree on
# separately: where the game is, who owns the two files in the game folder, and which mods are
# installed on this loader. It is dot-sourced by tools\loader.ps1 (the command line a person
# runs) and by the copies each mod repo pins under its own vendor folder, so a mod never
# re-implements the loader and never deletes another mod's files.
#
# It holds no Disc Golf Masters mod code of either mod: no plugin, no course, no throw. It knows
# the loader's own files, the registry, and the game folder.
#
# Everything here answers rather than throws where an answer is merely missing, and every verb
# that writes takes -DryRun. Windows PowerShell 5.1 is supported: the installed panel's tools and
# a player's plain "powershell" are 5.1, and a mod install run from a setup program runs there.

$LoaderToolVersion = '1.2.2'

# The first line of every doorstop_config.ini this loader writes. Ownership of the game folder's
# two files is decided on it, and on the markers below: an ini carrying neither is somebody
# else's mod framework and nothing here touches it.
$LoaderMarker = '# Disc Golf Masters mod loader doorstop config'

# Markers written by mods that installed a loader before this repo existed. They are adopted, not
# clobbered: the ini's paths are kept, the file is rewritten with the loader's own header, and the
# mod that wrote it is registered as a mod on this loader.
$AdoptedMarkers = @('# TechDiscInput doorstop config')

$RegistryName = 'loader-mods.json'
$ShimName = 'winhttp.dll'
$IniName = 'doorstop_config.ini'
$GameExeName = 'Disc Golf Masters.exe'
$Il2CppName = 'GameAssembly.dll'
$SteamAppId = '2819400'
$ProcessName = 'Disc Golf Masters'
$LoaderDirName = 'loader'
# The Disc Golf Masters Mod Manager: the one window both mods leave to the player, which lists every
# mod on this loader and lets each be installed, switched off and on, and taken out on its own - or
# all of them taken out at once. It is the loader's file, not a mod's: a mod's setup brings it in, no
# mod ships one of its own, and it is removed with the loader. Its name names the game rather than
# either mod, because it belongs to neither.
$GuiExeName = 'DiscGolfMastersModManager.exe'
$GuiShortcutName = 'Disc Golf Masters Mod Manager.lnk'
$GuiShortcutFolderName = 'Disc Golf Masters'
$GuiCliName = 'loader.ps1'
# The manager was first named for the loader. Its files and its shortcut are named here so an install
# made under that name is replaced rather than left beside the new window: two shortcuts in one Start
# Menu folder, one of them opening a file nothing installs any more, is how a player finds an error.
$LegacyGuiExeNames = @('ModLoaderGui.exe')
$LegacyGuiShortcutNames = @('Disc Golf Masters Mod Loader.lnk')
# What each mod leaves in the loader so it can be put back without its setup program: a copy of its
# plugin dll, in a folder of its own. This is the loader's file, not the mod's - the mod's own folder
# goes when the mod is uninstalled, and a manager that could only install a mod still on disk could
# not install the one that was just taken out.
$OfferDirName = 'mods'
$OfferKeyName = 'offers'
$CoreDllTail = 'BepInEx\core\BepInEx.Unity.IL2CPP.dll'
$CoreclrTail = 'dotnet\coreclr.dll'
# The runtime's own core library: a dotnet folder with coreclr.dll and nothing beside it is a loader
# someone stopped writing half way through, and a game started under it exits at once with nothing in
# the log - which is how one machine was left after an install that copied only coreclr.dll.
$RuntimeCoreLibTail = 'dotnet\System.Private.CoreLib.dll'

# A mod's player data. Uninstall removes the files a mod recorded, file by file; a directory of
# these names is never deleted and nothing under one is deleted, because that is where a mod's
# imported courses and map bundles live - gigabytes a person put there themselves.
$ProtectedDirNames = @('Courses', 'Maps', 'CourseEditor', 'backups', 'Previews')

# ---- paths -------------------------------------------------------------------------------------

# SHA-256 of a file, without Get-FileHash: this machine's PowerShell 5.1 does not expose that
# cmdlet, and the sync check has to run here.
function Get-DgmFileHash([string]$Path) {
    $bytes = [System.IO.File]::ReadAllBytes($Path)
    $digest = [System.Security.Cryptography.SHA256]::Create().ComputeHash($bytes)
    $text = New-Object System.Text.StringBuilder
    foreach ($b in $digest) { [void]$text.Append($b.ToString('x2')) }
    return $text.ToString()
}

# The hash a mod repo pins. Line endings are folded to LF first, because a git checkout can rewrite
# them: a pin recorded against CRLF bytes would read as drift the moment the file was checked out
# with LF, and the sync check would fail a build over nothing.
function Get-DgmPinnedHash([string]$Path) {
    $text = [System.IO.File]::ReadAllText($Path)
    $normalized = $text -replace "`r`n", "`n"
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($normalized)
    $digest = [System.Security.Cryptography.SHA256]::Create().ComputeHash($bytes)
    $hex = New-Object System.Text.StringBuilder
    foreach ($b in $digest) { [void]$hex.Append($b.ToString('x2')) }
    return $hex.ToString()
}

# Built by hand rather than with Join-Path: Join-Path throws DriveNotFoundOnPath for a drive
# letter with no drive behind it, and a Steam library on a disk someone removed is exactly that.
# It must read as "not there", not as an error. Test-Path on such a path answers False.
function DgmPath([string]$Base, [string]$Tail) {
    if ([string]::IsNullOrEmpty($Base)) { return $null }
    if ([string]::IsNullOrEmpty($Tail)) { return $Base }
    $Base.TrimEnd('\') + '\' + $Tail
}

# A folder as an absolute path, resolved against where PowerShell is standing rather than where the
# process started: Windows PowerShell keeps those two apart, so `[IO.Path]::GetFullPath('.')` answers
# the launch folder and a caller that ran `Set-Location <package>` and passed `.` means the package.
function Resolve-DgmFullPath([string]$Path) {
    if ([string]::IsNullOrEmpty($Path)) { return '' }
    try {
        if ([System.IO.Path]::IsPathRooted($Path)) { return [System.IO.Path]::GetFullPath($Path) }
        # `.Path`, not `.Provider.Path`: the provider's own path answers nothing for a plain location.
        $here = (Get-Location -PSProvider FileSystem).Path
        if (-not $here) { $here = [System.IO.Directory]::GetCurrentDirectory() }
        return [System.IO.Path]::GetFullPath((DgmPath $here $Path))
    } catch {
        return $Path
    }
}

function Get-DgmSteamInstallPaths {
    $paths = @()
    foreach ($key in @(
        'HKLM:\SOFTWARE\Valve\Steam',
        'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam',
        'HKCU:\SOFTWARE\Valve\Steam'
    )) {
        try {
            $p = (Get-ItemProperty -Path $key -ErrorAction SilentlyContinue).InstallPath
            if ($p) { $paths += $p }
        } catch { }
    }
    return $paths | Where-Object { $_ } | Select-Object -Unique
}

function Get-DgmSteamLibraryPaths([string[]]$SteamInstallPaths) {
    $libs = @()
    foreach ($steam in $SteamInstallPaths) {
        $libs += $steam
        $vdf = DgmPath $steam 'steamapps\libraryfolders.vdf'
        if (Test-Path -LiteralPath $vdf) {
            foreach ($line in (Get-Content -LiteralPath $vdf -ErrorAction SilentlyContinue)) {
                if ($line -match '"path"\s+"([^"]+)"') { $libs += $Matches[1] }
            }
        }
    }
    foreach ($guess in @('C:\SteamLibrary', 'D:\SteamLibrary', 'E:\SteamLibrary', 'F:\SteamLibrary',
                         'C:\Program Files (x86)\Steam')) {
        if (Test-Path -LiteralPath (DgmPath $guess 'steamapps')) { $libs += $guess }
    }
    return $libs | Where-Object { $_ } | Select-Object -Unique
}

# The install folders Steam's records name, each one checked for the game's exe. appmanifest's
# installdir beats the folder name, because a folder renamed after install still reads correctly.
function Get-DgmInstallDirs([string[]]$SteamLibraryPaths) {
    $dirs = @()
    foreach ($lib in $SteamLibraryPaths) {
        $common = DgmPath $lib 'steamapps\common'
        $acf = DgmPath $lib ("steamapps\appmanifest_{0}.acf" -f $SteamAppId)
        if (Test-Path -LiteralPath $acf) {
            $text = Get-Content -LiteralPath $acf -Raw -ErrorAction SilentlyContinue
            if ($text -match '"installdir"\s+"([^"]+)"') {
                $candidate = DgmPath $common $Matches[1]
                if (Test-Path -LiteralPath (DgmPath $candidate $GameExeName)) { $dirs += $candidate }
            }
        }
        $candidate = DgmPath $common 'Disc Golf Masters'
        if (Test-Path -LiteralPath (DgmPath $candidate $GameExeName)) { $dirs += $candidate }
    }
    return $dirs | Select-Object -Unique
}

function Test-DgmGameDir([string]$Dir) {
    (-not [string]::IsNullOrEmpty($Dir)) -and (Test-Path -LiteralPath (DgmPath $Dir $GameExeName))
}

# The shipped build is IL2CPP. A folder with the exe and no GameAssembly.dll is a build no BepInEx
# IL2CPP loader can start, which has to be said rather than installed into.
function Test-DgmIl2Cpp([string]$GameDir) {
    (-not [string]::IsNullOrEmpty($GameDir)) -and (Test-Path -LiteralPath (DgmPath $GameDir $Il2CppName))
}

function Test-DgmLoaderGame([string]$Dir) {
    (Test-DgmGameDir $Dir) -and (Test-DgmIl2Cpp $Dir)
}

# A record file naming a game folder: its first non-empty line, when that line is a full path.
# Pure, so it is checkable without anyone's Steam.
function Get-DgmRecordedGameDirText([string]$Text) {
    if ([string]::IsNullOrWhiteSpace($Text)) { return $null }
    $line = ($Text -split "`r?`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ }) |
        Select-Object -First 1
    if (-not $line) { return $null }
    if (-not [System.IO.Path]::IsPathRooted($line)) { return $null }
    try { return [System.IO.Path]::GetFullPath($line.TrimEnd('\', '/')) } catch { return $null }
}

# The game folder, in the order a person would guess: the folder chosen, the folder this file was
# installed inside, every record file handed to it, then Steam's own records.
function Find-DgmInstallDir {
    param([string]$Chosen, [string[]]$RecordFiles = @(), [string]$FromDir = '')

    if ($Chosen) {
        # a folder named on the command line is taken seriously: if it is not the game, say so
        # rather than quietly switching to some other install the machine happens to have
        if (Test-DgmGameDir $Chosen) {
            return ([System.IO.Path]::GetFullPath($Chosen.TrimEnd('')))
        }
        throw "$Chosen is not a Disc Golf Masters install: it needs $GameExeName and $Il2CppName in it."
    }
    $dir = if ($FromDir) { $FromDir } else { $PSScriptRoot }
    for ($i = 0; $i -lt 4; $i++) {
        $dir = Split-Path -Parent $dir
        if (-not $dir) { break }
        if (Test-DgmLoaderGame $dir) { return $dir }
    }
    foreach ($file in $RecordFiles) {
        if (-not (Test-Path -LiteralPath $file)) { continue }
        $dir = Get-DgmRecordedGameDirText (Get-Content -LiteralPath $file -Raw -ErrorAction SilentlyContinue)
        if (Test-DgmLoaderGame $dir) { return $dir }
    }
    $found = Get-DgmInstallDirs (Get-DgmSteamLibraryPaths (Get-DgmSteamInstallPaths))
    if (@($found).Count -gt 0) { return $found[0] }
    return $null
}

# ---- refusals ----------------------------------------------------------------------------------

# A running game holds the loader it loaded: winhttp.dll cannot be deleted, a plugin dll cannot be
# renamed, and an install that half-applies is worse than one that refused.
function Get-DgmGameProcess {
    try {
        $procs = @(Get-Process -Name $ProcessName -ErrorAction SilentlyContinue)
        if (@($procs).Count -gt 0) { return $procs }
    } catch { }
    return @()
}

function Test-DgmGameRunning {
    (@(Get-DgmGameProcess).Count -gt 0)
}

# A reparse point - a symlink, a junction, a directory that redirects somewhere else - is not a
# folder to write into or delete from: following it could write into, or delete, a folder the
# person never named. Refused, with the path said.
function Test-DgmReparsePath([string]$Path) {
    if ([string]::IsNullOrEmpty($Path)) { return $false }
    try {
        $item = Get-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue
        if ($null -eq $item) { return $false }
        return (($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0)
    } catch { return $true }
}

# ---- the game folder's two files ---------------------------------------------------------------

# The loader shim is a copy of doorstop's own winhttp.dll, so it carries doorstop's strings and no
# marker of its own: ownership of the pair is decided on the ini beside it, and a winhttp.dll with
# no ini beside it is claimed only on two witnesses - that the file is a doorstop loader, and that
# a mod's files are here for this game.
function Get-DgmShimContent([string]$Path) {
    if ([string]::IsNullOrEmpty($Path) -or (-not (Test-Path -LiteralPath $Path))) { return 'absent' }
    try {
        $share = [System.IO.FileShare]::Read -bor [System.IO.FileShare]::Write -bor [System.IO.FileShare]::Delete
        $fs = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, $share)
        try {
            $bytes = New-Object byte[] $fs.Length
            $read = $fs.Read($bytes, 0, $bytes.Length)
            $text = [System.Text.Encoding]::ASCII.GetString($bytes, 0, $read)
        } finally { $fs.Dispose() }
        if ($text.Contains('doorstop.dll') -or $text.Contains('Doorstop.Entrypoint')) { return 'doorstop' }
        return 'not-doorstop'
    } catch {
        return 'unreadable'
    }
}

function Get-DgmLoaderIsOurs([string]$ShimContent) {
    return ($ShimContent -eq 'doorstop') -or ($ShimContent -eq 'unreadable')
}

# 'loader'    the loader wrote this ini; 'adopted' a mod's own marker is in it, so the loader
# adopts it and its paths; 'foreign' neither, so nothing here touches it; 'none' no text.
# The marker line an ini carries, or '' when it carries none. An adoption names the install it took
# over, which is only possible when the old marker is read rather than merely matched.
function Get-DgmIniMarker([string]$Text) {
    if ([string]::IsNullOrEmpty($Text)) { return '' }
    foreach ($line in ($Text -split "`r?`n")) {
        $trimmed = $line.Trim()
        if (-not $trimmed.StartsWith('#')) { continue }
        if ($trimmed.StartsWith($LoaderMarker)) { return $trimmed }
        foreach ($marker in $AdoptedMarkers) {
            if ($trimmed.StartsWith($marker)) { return $trimmed }
        }
    }
    return ''
}

function Get-DgmIniOwnership([string]$Text) {
    if ([string]::IsNullOrEmpty($Text)) { return 'none' }
    if ($Text.Contains($LoaderMarker)) { return 'loader' }
    foreach ($marker in $AdoptedMarkers) {
        if ($Text.Contains($marker)) { return 'adopted' }
    }
    return 'foreign'
}

# An ini path written relative to the folder holding the ini - the game folder - not to whatever
# folder the tool happens to be standing in. The ini the BepInEx bootstrap unpacks says
# 'BepInEx\core\BepInEx.Unity.IL2CPP.dll', and reading that from another folder answers 'no loader
# here' for a game that has one.
function Resolve-DgmIniPath([string]$Value, [string]$GameDir) {
    if (-not $Value) { return '' }
    if ([IO.Path]::IsPathRooted($Value)) { return [IO.Path]::GetFullPath($Value) }
    if (-not $GameDir) { return [IO.Path]::GetFullPath($Value) }
    return [IO.Path]::GetFullPath((Join-Path $GameDir $Value))
}

# A plain Doorstop ini: no marker of any install in it, and the entry point it starts is the one
# this loader writes. That is the file the BepInEx bootstrap leaves beside its own shim, and it is
# the loader's to take over - backed up before the rewrite - rather than something to refuse. An
# ini that starts somebody else's assembly, or carries a marker this loader does not know, stays
# another framework's and is refused.
function Get-DgmPlainIniIsThisLoader([string]$Text, [string]$GameDir, [string]$LoaderRoot) {
    if ([string]::IsNullOrEmpty($Text)) { return $false }
    if (Get-DgmIniMarker $Text) { return $false }
    $target = ''
    $section = ''
    foreach ($line in ($Text -split "`r?`n")) {
        if ($line -match '^\s*\[([^\]]+)\]\s*$') { $section = $Matches[1]; continue }
        if (($section -ieq 'General') -and ($line -match '^\s*target_assembly\s*=\s*(.*?)\s*$')) {
            $target = $Matches[1]
            break
        }
    }
    if (-not $target) { return $false }
    $full = Resolve-DgmIniPath $target $GameDir
    if (-not $full) { return $false }
    # With no loader named, the folder holding the ini is the loader's own - the in-game layout, and
    # what a bootstrap ini starts. It cannot be settled by reading the file list, because the loader
    # is not copied in yet at the moment the status and the install plan are worked out.
    if (-not $LoaderRoot) { $LoaderRoot = $GameDir }
    if (-not $LoaderRoot) { return $false }
    $want = DgmPath $LoaderRoot $CoreDllTail
    return ($full.ToLowerInvariant() -eq $want.ToLowerInvariant())
}

function Get-DgmShimClaim {
    param([bool]$IniPresent, [bool]$IniIsOurs, [string]$ShimContent, [bool]$ModFilesSeen)
    if ($IniPresent) {
        if (-not $IniIsOurs) { return 'not-ours' }
        if (($ShimContent -ne 'absent') -and (-not (Get-DgmLoaderIsOurs $ShimContent))) { return 'ours-ini-only' }
        return 'ours'
    }
    if ($ShimContent -eq 'absent') { return 'none' }
    if ($ShimContent -eq 'not-doorstop') { return 'not-doorstop' }
    if ($ModFilesSeen) { return 'ours-leftover' }
    return 'unknown'
}

# Where the loader is, read from an ini: target_assembly names BepInEx\core\..., coreclr_path names
# dotnet\coreclr.dll, and both sit under the loader root. An ini naming a loader that is gone is
# not answered - pointing every command at a folder that does not exist is worse than answering
# nothing.
function Get-DgmLoaderRootFromIniText([string]$Text, [string]$GameDir = '') {
    if ([string]::IsNullOrEmpty($Text)) { return $null }
    if ($Text -match '(?m)^\s*target_assembly\s*=\s*(.+?)\s*$') {
        $target = Resolve-DgmIniPath $Matches[1] $GameDir
        if (Test-Path -LiteralPath $target -PathType Leaf) {
            $core = Split-Path -Parent $target
            $bep = if ($core) { Split-Path -Parent $core } else { $null }
            $root = if ($bep) { Split-Path -Parent $bep } else { $null }
            if ($root) { return $root }
        }
    }
    if ($Text -match '(?m)^\s*coreclr_path\s*=\s*(.+?)\s*$') {
        $coreclr = Resolve-DgmIniPath $Matches[1] $GameDir
        if (Test-Path -LiteralPath $coreclr -PathType Leaf) {
            $dotnet = Split-Path -Parent $coreclr
            $root = if ($dotnet) { Split-Path -Parent $dotnet } else { $null }
            if ($root) { return $root }
        }
    }
    return $null
}

function Get-DgmGameFolderState {
    param([string]$GameDir, [string[]]$RecordFiles = @(), [string]$LoaderRoot = '')

    $ini = DgmPath $GameDir $IniName
    $shim = DgmPath $GameDir $ShimName
    $iniPresent = -not [string]::IsNullOrEmpty($ini) -and (Test-Path -LiteralPath $ini)
    $iniText = $null
    if ($iniPresent) { $iniText = Get-Content -LiteralPath $ini -Raw -ErrorAction SilentlyContinue }
    $ownership = Get-DgmIniOwnership $iniText
    if (($ownership -eq 'foreign') -and (Get-DgmPlainIniIsThisLoader $iniText $GameDir $LoaderRoot)) {
        # the ini a BepInEx bootstrap unpacked in this folder, starting the entry point this loader
        # writes: it reads as an install to adopt, not as another framework's claim
        $ownership = 'adopted'
    }
    $iniIsOurs = ($ownership -eq 'loader') -or ($ownership -eq 'adopted')
    $shimPresent = -not [string]::IsNullOrEmpty($shim) -and (Test-Path -LiteralPath $shim)
    $content = if ($shimPresent) { Get-DgmShimContent $shim } else { 'absent' }
    $modFiles = @(Get-DgmPluginDlls -LoaderRoot $GameDir).Count -gt 0
    if (-not $modFiles) {
        $root = Get-DgmLoaderRootFromIniText $iniText $GameDir
        if ($root) { $modFiles = @(Get-DgmPluginDlls -LoaderRoot $root).Count -gt 0 }
    }
    $claim = Get-DgmShimClaim -IniPresent $iniPresent -IniIsOurs $iniIsOurs `
        -ShimContent $content -ModFilesSeen $modFiles

    return [pscustomobject]@{
        GameDir        = $GameDir
        IniPath        = $ini
        IniPresent     = $iniPresent
        IniOwnership   = $ownership
        IniIsOurs      = $iniIsOurs
        IniMarker      = Get-DgmIniMarker $iniText
        ShimPath       = $shim
        ShimPresent    = $shimPresent
        ShimContent    = $content
        ModFilesSeen   = $modFiles
        ShimClaim      = $claim
        LoaderIsOurs   = (Get-DgmLoaderIsOurs $content)
        Installed      = ($iniIsOurs -and (Get-DgmLoaderIsOurs $content))
        ShimLeftBehind = ($shimPresent -and ($claim -eq 'ours-leftover'))
        LoaderRoot     = Get-DgmLoaderRootFromIniText $iniText $GameDir
    }
}

# ---- what loads through a loader ---------------------------------------------------------------

# Every plugin dll BepInEx would load from a loader root: its plugin folder, subfolders included,
# plus the dll renamed aside by a disable. $OwnFiles names the dlls that belong to the mod asking,
# so "what else is on this loader" is answered by the caller rather than assumed here.
function Get-DgmPluginDlls {
    param([string]$LoaderRoot, [string[]]$OwnFiles = @())
    if ([string]::IsNullOrEmpty($LoaderRoot)) { return @() }
    $plugins = DgmPath $LoaderRoot 'BepInEx\plugins'
    if (-not (Test-Path -LiteralPath $plugins)) { return @() }
    $own = @($OwnFiles | ForEach-Object { $_.ToLowerInvariant() })
    $found = @()
    foreach ($file in @(Get-ChildItem -LiteralPath $plugins -Filter '*.dll*' -File -Recurse -ErrorAction SilentlyContinue)) {
        if ($file.Extension -ne '.dll') {
            if ($file.Extension -ne '.disabled') { continue }
        }
        if ($own -contains $file.Name.ToLowerInvariant()) { continue }
        if ($own -contains [System.IO.Path]::GetFileNameWithoutExtension($file.Name).ToLowerInvariant()) { continue }
        $pluginName = [System.IO.Path]::GetFileNameWithoutExtension($file.Name)
        if ($file.Extension -eq '.disabled') {
            # X.dll.disabled is X.dll switched off, so it is named as X
            $pluginName = [System.IO.Path]::GetFileNameWithoutExtension($pluginName)
        }
        $found += [pscustomobject]@{
            Path     = $file.FullName
            File     = $file.Name
            # The same name as File, under a name a caller can reach for: a mod's own status script
            # lists plugin dlls by name, and a dll renamed aside still carries its version.
            Name     = $file.Name
            Version  = $(try { [System.Diagnostics.FileVersionInfo]::GetVersionInfo($file.FullName).ProductVersion } catch { '' })
            Plugin   = $pluginName
            Folder   = $file.Directory.FullName
            InFolder = ($file.Directory.FullName.TrimEnd('\').ToLowerInvariant() -ne $plugins.ToLowerInvariant())
            Disabled = ($file.Extension -eq '.disabled')
        }
    }
    return $found
}

# The names a person recognizes: a plugin standing in a folder of its own is named by that folder,
# because that folder is where its data lives; a loose dll is named by its own file.
function Format-DgmPluginNames([object[]]$Dlls) {
    $names = @($Dlls | ForEach-Object { if ($_.InFolder) { Split-Path -Leaf $_.Folder } else { $_.File } }) |
        Where-Object { $_ } | Select-Object -Unique
    return ($names -join ', ')
}

# ---- where the loader is, and where it goes ----------------------------------------------------

# The loader root in the order that tells the truth: what the game folder's own ini points at,
# then a BepInEx standing in the game folder (the in-game layout), then a folder handed to it,
# then nothing. $DefaultRoot is only used when there is no loader at all yet, which is the
# install case, not the status case.
function Resolve-DgmLoaderRoot {
    param([string]$GameDir, [string]$Requested = '', [string]$DefaultRoot = '')

    if ($Requested) { return [System.IO.Path]::GetFullPath($Requested.TrimEnd('\')) }
    if ($GameDir) {
        $ini = DgmPath $GameDir $IniName
        if (Test-Path -LiteralPath $ini) {
            $root = Get-DgmLoaderRootFromIniText (Get-Content -LiteralPath $ini -Raw -ErrorAction SilentlyContinue) $GameDir
            if ($root) { return $root }
        }
        if (Test-Path -LiteralPath (DgmPath $GameDir $CoreDllTail)) { return $GameDir }
    }
    if ($DefaultRoot) { return [System.IO.Path]::GetFullPath($DefaultRoot.TrimEnd('\')) }
    return $null
}

# The ini every loader writes. enabled = true because installed means loaded: there is no switch
# left to press. ignore_disable_switch = true because a DOORSTOP_DISABLE inherited from the
# environment - what Steam hands a game started from its own process, and what a person's shell
# can carry - would otherwise start no loader at all, silently. Neither key is optional, and no
# Steam launch option and no environment variable is part of this design.
function New-DgmLoaderIniText {
    param([string]$LoaderRoot, [string]$BroughtInBy = '', [string]$Note = '')

    $root = $LoaderRoot.TrimEnd('\')
    $lines = @()
    $lines += $LoaderMarker + ' (written by the mod loader; brought in by ' +
              $(if ($BroughtInBy) { $BroughtInBy } else { 'a mod' }) + ')'
    if ($Note) { $lines += ('# ' + $Note) }
    $lines += '[General]'
    $lines += 'enabled = true'
    $lines += 'target_assembly=' + (DgmPath $root $CoreDllTail)
    $lines += 'redirect_output_log = false'
    $lines += 'boot_config_override ='
    $lines += 'ignore_disable_switch = true'
    $lines += '[UnityMono]'
    $lines += 'dll_search_path_override ='
    $lines += 'debug_enabled = false'
    $lines += 'debug_address = 127.0.0.1:10000'
    $lines += 'debug_suspend = false'
    $lines += '[Il2Cpp]'
    $lines += 'coreclr_path=' + (DgmPath $root $CoreclrTail)
    $lines += 'corlib_dir=' + (DgmPath $root 'dotnet')
    return (($lines -join "`r`n") + "`r`n")
}

# The two files the game folder is given, and nothing else. Returns the actions it took or would
# take; -DryRun writes nothing.
function Write-DgmLoaderSwitch {
    param(
        [string]$GameDir,
        [string]$LoaderRoot,
        [string]$SourceShim,
        [string]$BroughtInBy = '',
        [string]$Note = '',
        [switch]$DryRun,
        [switch]$Force
    )
    $actions = @()
    $iniPath = DgmPath $GameDir $IniName
    $shimPath = DgmPath $GameDir $ShimName
    $text = New-DgmLoaderIniText -LoaderRoot $LoaderRoot -BroughtInBy $BroughtInBy -Note $Note

    $existing = if (Test-Path -LiteralPath $iniPath) {
        Get-Content -LiteralPath $iniPath -Raw -ErrorAction SilentlyContinue
    } else { $null }
    $ownership = Get-DgmIniOwnership $existing
    # The header names who brought the loader in, which a later mod must not rewrite. What decides
    # whether the ini needs writing at all is the two paths in it.
    $pathsUnchanged = $false
    if ($ownership -eq 'loader' -and $existing) {
        $existingPaths = @(($existing -split "`r?`n" | Where-Object { $_ -match '^\s*(target_assembly|coreclr_path)\s*=' }) -join "`n")
        $newPaths = @(($text -split "`r?`n" | Where-Object { $_ -match '^\s*(target_assembly|coreclr_path)\s*=' }) -join "`n")
        $pathsUnchanged = ($existingPaths -eq $newPaths)
    }
    if (($ownership -eq 'foreign') -and (-not $Force)) {
        if (Get-DgmPlainIniIsThisLoader $existing $GameDir $LoaderRoot) {
            # The ini the BepInEx bootstrap unpacked beside its own shim: no marker of any install,
            # and the assembly it starts is the one this loader writes here. That is this loader's
            # own start, so it is taken over - with a backup of the file before it is rewritten -
            # rather than refused as another framework's.
            $ownership = 'adopted'
        } else {
            throw "$iniPath carries no marker the loader knows, so it belongs to another mod framework. Nothing here overwrites it; remove it by hand, or say what it is."
        }
    }
    if (($ownership -eq 'loader') -and $pathsUnchanged) {
        # The same ini the loader already wrote: a second install changes nothing, not even the
        # file's timestamp. The shim is still checked below, because Steam's verify can put its own
        # winhttp.dll over the loader while leaving the ini untouched.
        $actions += @{ Action = 'keep-ini'; Path = $iniPath }
    } else {
        if (($ownership -eq 'adopted') -or ($ownership -eq 'loader')) {
            if (-not $DryRun) {
                $bak = $iniPath + '.loader-backup'
                if (-not (Test-Path -LiteralPath $bak)) {
                    Copy-Item -LiteralPath $iniPath -Destination $bak -Force -ErrorAction SilentlyContinue
                }
            }
            $actions += @{ Action = 'rewrite-ini'; Path = $iniPath; Adopted = ($ownership -eq 'adopted') }
        } else {
            $actions += @{ Action = 'write-ini'; Path = $iniPath }
        }
        if (-not $DryRun) { Set-Content -LiteralPath $iniPath -Value $text -Encoding ASCII -NoNewline }
    }

    if ((Test-Path -LiteralPath $shimPath) -and (-not $Force)) {
        # A shim already there is the loader the ini beside it names; a foreign one is refused
        # above, and an identical file needs no copy.
        $actions += @{ Action = 'keep-shim'; Path = $shimPath }
    } elseif ($SourceShim -and (Test-Path -LiteralPath $SourceShim)) {
        $actions += @{ Action = 'write-shim'; Path = $shimPath }
        if (-not $DryRun) { Copy-Item -LiteralPath $SourceShim -Destination $shimPath -Force }
    }
    return $actions
}

# A loader root that can start the game's IL2CPP domain.
function Test-DgmLoaderRoot([string]$LoaderRoot) {
    (-not [string]::IsNullOrEmpty($LoaderRoot)) -and
        (Test-Path -LiteralPath (DgmPath $LoaderRoot $CoreDllTail)) -and
        (Test-Path -LiteralPath (DgmPath $LoaderRoot $CoreclrTail)) -and
        (Test-Path -LiteralPath (DgmPath $LoaderRoot $RuntimeCoreLibTail))
}

# A folder the loader can be brought FROM: the loader's files as a package, ready to be copied into
# a loader root. The shim is with it, because a package is what a setup program or a mod's deploy
# folder holds, and the shim is the loader's own file that goes into the game folder.
function Test-DgmLoaderPackage([string]$Dir) {
    (-not [string]::IsNullOrEmpty($Dir)) -and
        (Test-Path -LiteralPath (DgmPath $Dir $CoreDllTail)) -and
        (Test-Path -LiteralPath (DgmPath $Dir $CoreclrTail)) -and
        (Test-Path -LiteralPath (DgmPath $Dir $RuntimeCoreLibTail)) -and
        (Test-Path -LiteralPath (DgmPath $Dir $ShimName))
}

# Assemble a loader package from a folder that already carries a loader - a loader root, a mod's
# deploy folder, a backup of a machine that had one. The binaries are not in this repo: BepInEx and
# the .NET coreclr are third-party and hundreds of megabytes, so the package is staged beside the
# tool that reads it, and placing them is still this repo's job. A backup nests its runtime as
# dotnet\dotnet\; a package is always flat, so an install reads one shape.
function Copy-DgmLoaderPackage {
    param(
        [string]$From,
        [string]$To,
        [string]$ModulePath = '',
        # the loader's command line and manager, staged beside its library so an install can put them
        # down with the runtime
        [string]$CliPath = '',
        [string]$GuiPath = '',
        # the doorstop shim, from a folder other than $From: an external loader's own copy of the
        # shim can be missing while the game folder carries one, and a package needs that file
        [string]$Shim = '',
        [switch]$DryRun
    )
    $From = Resolve-DgmFullPath $From
    $To = Resolve-DgmFullPath $To
    if (-not (Test-Path -LiteralPath $From)) { throw "no folder to stage a loader package from: $From" }
    if (Test-DgmReparsePath $From) { throw "$From is a link or junction; staging from it would copy what it points at." }
    $coreSrc = if (Test-Path -LiteralPath (DgmPath $From $CoreDllTail)) { DgmPath $From 'BepInEx\core' } else { '' }
    $runtimeSrc = if (Test-Path -LiteralPath (DgmPath $From $RuntimeCoreLibTail)) { DgmPath $From 'dotnet' }
                  elseif (Test-Path -LiteralPath (DgmPath $From 'dotnet\dotnet\System.Private.CoreLib.dll')) { DgmPath $From 'dotnet\dotnet' }
                  else { '' }
    $shimSrc = if ($Shim -and (Test-Path -LiteralPath $Shim -PathType Leaf)) { (Resolve-DgmFullPath $Shim) }
               elseif (Test-Path -LiteralPath (DgmPath $From $ShimName)) { DgmPath $From $ShimName } else { '' }
    if ($Shim -and -not (Test-Path -LiteralPath $Shim -PathType Leaf)) {
        throw "-Shim names no doorstop shim to stage: $Shim"
    }
    if (-not $coreSrc) { throw "$From has no ${CoreDllTail}: it is neither a loader root nor a loader package." }
    if (-not $runtimeSrc) { throw "$From has no ${RuntimeCoreLibTail}: the .NET coreclr that starts the game's domain is not in it." }
    $actions = @()
    $actions += @{ Action = 'stage-core-dir'; Path = (DgmPath $To 'BepInEx\core') }
    $actions += @{ Action = 'stage-runtime-dir'; Path = (DgmPath $To 'dotnet') }
    if ($shimSrc) { $actions += @{ Action = 'stage-shim'; Path = (DgmPath $To $ShimName) } }
    else { $actions += @{ Action = 'no-shim'; Path = $From } }
    if (-not $DryRun) {
        New-Item -ItemType Directory -Force -Path (DgmPath $To 'BepInEx\core'), (DgmPath $To 'dotnet') | Out-Null
        foreach ($file in @(Get-ChildItem -LiteralPath $coreSrc -File -Recurse)) {
            $dest = DgmPath (DgmPath $To 'BepInEx\core') ($file.FullName.Substring($coreSrc.Length).TrimStart(''))
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dest) | Out-Null
            Copy-Item -LiteralPath $file.FullName -Destination $dest -Force
        }
        foreach ($file in @(Get-ChildItem -LiteralPath $runtimeSrc -File -Recurse)) {
            $dest = DgmPath (DgmPath $To 'dotnet') ($file.FullName.Substring($runtimeSrc.Length).TrimStart(''))
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dest) | Out-Null
            Copy-Item -LiteralPath $file.FullName -Destination $dest -Force
        }
        if ($shimSrc) { Copy-Item -LiteralPath $shimSrc -Destination (DgmPath $To $ShimName) -Force }
        if ($ModulePath) {
            New-Item -ItemType Directory -Force -Path (DgmPath $To 'loader') | Out-Null
            Copy-Item -LiteralPath $ModulePath -Destination (DgmPath $To 'loader\ModLoader.ps1') -Force
        }
        # The loader's verbs and its manager travel in the same folder they are installed to, so a
        # setup program carries one folder and a player gets the loader, its command line and its
        # window from one install.
        if ($CliPath -and (Test-Path -LiteralPath $CliPath -PathType Leaf)) {
            New-Item -ItemType Directory -Force -Path (DgmPath $To $LoaderDirName) | Out-Null
            Copy-Item -LiteralPath $CliPath -Destination (Get-DgmCliPath $To) -Force
        }
        if ($GuiPath -and (Test-Path -LiteralPath $GuiPath -PathType Leaf)) {
            New-Item -ItemType Directory -Force -Path (DgmPath $To $LoaderDirName) | Out-Null
            Copy-Item -LiteralPath $GuiPath -Destination (Get-DgmGuiExePath $To) -Force
        }
    }
    if ($CliPath -and (Test-Path -LiteralPath $CliPath -PathType Leaf)) {
        $actions += @{ Action = 'stage-cli'; Path = (Get-DgmCliPath $To) }
    }
    if ($GuiPath -and (Test-Path -LiteralPath $GuiPath -PathType Leaf)) {
        $actions += @{ Action = 'stage-gui'; Path = (Get-DgmGuiExePath $To) }
    }
    @{ PackageDir = $To; Actions = $actions; IsPackage = (Test-DgmLoaderPackage $To) }
}

# Put the loader where the game can find it: BepInEx core, the .NET coreclr, the shim in the game
# folder, the ini pointing at them, and this tool's own file beside them so a mod can read the
# registry the same way the command line does. Nothing is overwritten that belongs to a mod: only
# the loader's own paths are written.
function Install-DgmLoader {
    param(
        [string]$GameDir,
        [string]$LoaderRoot,
        [string]$SourceDir,
        [string]$BroughtInBy = '',
        [string]$ModulePath = '',
        # the loader's own command line and manager, installed beside the library: whoever brings the
        # loader in brings both, so the player never installs the loader as a thing of its own
        [string]$CliPath = '',
        [string]$GuiPath = '',
        [string[]]$ShortcutDirs = @(),
        [switch]$NoDesktopShortcut,
        [switch]$DryRun,
        [switch]$Force
    )
    # A package named relative to the folder the caller runs from is joined twice over: a file's own
    # full path, minus that relative prefix, names a tail that is not a tail, and the copies land
    # under a mangled path inside the loader root - which is how one install wrote
    # BepInEx\core\cMod\_sandbox\deploy-il2cpp\BepInEx\core\... into a real loader. Every folder here
    # is answered as a full path.
    if ($GameDir) { $GameDir = Resolve-DgmFullPath $GameDir }
    if ($LoaderRoot) { $LoaderRoot = Resolve-DgmFullPath $LoaderRoot }
    if ($SourceDir) { $SourceDir = Resolve-DgmFullPath $SourceDir }
    if (-not (Test-DgmLoaderGame $GameDir)) {
        throw "$GameDir is not a Disc Golf Masters IL2CPP install (it needs $GameExeName and $Il2CppName)."
    }
    if (Test-DgmGameRunning) {
        throw 'Disc Golf Masters is running. Close it first: it holds the loader it loaded.'
    }
    if (Test-DgmReparsePath $LoaderRoot) {
        throw "$LoaderRoot is a link or junction, which the loader will not write into or delete from."
    }
    foreach ($tail in @($ShimName, $CoreDllTail, $CoreclrTail)) {
        if (-not $SourceDir) { break }
        $p = DgmPath $SourceDir $tail
        if (-not (Test-Path -LiteralPath $p)) {
            throw "$SourceDir holds no $tail, so it cannot be the loader's files."
        }
    }
    # A mod installing its plugin onto a loader that is already here passes no package: there is
    # nothing to copy, only the plugin folder, the record and the two game-folder files.
    if (-not $SourceDir -and -not (Test-DgmLoaderRoot $LoaderRoot)) {
        throw "$LoaderRoot has no loader in it and no -SourceDir was given to bring one."
    }

    $actions = @()
    if ($SourceDir) {
        foreach ($tail in @($CoreDllTail, $CoreclrTail)) {
            $dest = DgmPath $LoaderRoot $tail
            $actions += @{ Action = 'copy-loader-file'; Path = $dest; Source = DgmPath $SourceDir $tail }
            if (-not $DryRun) {
                New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dest) | Out-Null
                Copy-Item -LiteralPath (DgmPath $SourceDir $tail) -Destination $dest -Force
            }
        }
        # Everything else the loader package carries: BepInEx core's other dlls and the runtime
        # files. A file already there is left as it stands, which is what makes a second run change
        # nothing.
        foreach ($sub in @('BepInEx\core', 'dotnet')) {
            $src = DgmPath $SourceDir $sub
            if (-not (Test-Path -LiteralPath $src)) { continue }
            foreach ($file in @(Get-ChildItem -LiteralPath $src -File -Recurse -ErrorAction SilentlyContinue)) {
                $tail = $file.FullName.Substring($src.Length).TrimStart('\')
                $dest = DgmPath $LoaderRoot ($sub + '\' + $tail)
                if (Test-Path -LiteralPath $dest) { continue }
                $actions += @{ Action = 'copy-loader-file'; Path = $dest; Source = $file.FullName }
                if (-not $DryRun) {
                    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dest) | Out-Null
                    Copy-Item -LiteralPath $file.FullName -Destination $dest -Force
                }
            }
        }
    }
    if (-not $DryRun) {
        New-Item -ItemType Directory -Force -Path (DgmPath $LoaderRoot 'BepInEx\plugins') | Out-Null
    }
    if (-not $SourceDir) {
        # Nothing to copy: say so rather than reporting a copy that never happened.
        $actions += @{ Action = 'loader-present'; Path = $LoaderRoot }
    }

    $tool = DgmPath $LoaderRoot (DgmPath $LoaderDirName 'ModLoader.ps1')
    if ($ModulePath -and (Test-Path -LiteralPath $ModulePath)) {
        $actions += @{ Action = 'copy-loader-tool'; Path = $tool }
        if (-not $DryRun) {
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $tool) | Out-Null
            Copy-Item -LiteralPath $ModulePath -Destination $tool -Force
        }
    }

    # The loader's verbs beside its library: a player who has no repo on the machine still gets
    # `tools\loader.ps1`-shaped answers from the loader's own copy, and the manager runs them.
    $cli = Get-DgmCliPath $LoaderRoot
    if ($CliPath -and (Test-Path -LiteralPath $CliPath -PathType Leaf)) {
        $actions += @{ Action = 'copy-loader-cli'; Path = $cli; Source = (Resolve-DgmFullPath $CliPath) }
        if (-not $DryRun) {
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $cli) | Out-Null
            Copy-Item -LiteralPath $CliPath -Destination $cli -Force
        }
    }

    # The manager and its shortcut. Whoever brings the loader in puts them down, so the mod that is
    # installed second - which writes no loader file - still leaves the player one window that names
    # both mods.
    $gui = Install-DgmLoaderGui -LoaderRoot $LoaderRoot -GuiPath $GuiPath `
        -ShortcutDirs $ShortcutDirs -NoDesktop:$NoDesktopShortcut -DryRun:$DryRun
    foreach ($a in @($gui.Actions)) { $actions += $a }

    # The shim that goes into the game folder: from the package when one was handed over, otherwise
    # from the loader folder itself, which is where a deploy folder keeps doorstop's copy. Without
    # that second source, a mod installing onto a loader that is already on disk would write the ini
    # and leave no shim, and nothing would load.
    $shimSource = if ($SourceDir -and (Test-Path -LiteralPath (DgmPath $SourceDir $ShimName) -PathType Leaf)) {
        DgmPath $SourceDir $ShimName
    }
    elseif ((DgmPath $LoaderRoot $ShimName) -ne (DgmPath $GameDir $ShimName) -and
            (Test-Path -LiteralPath (DgmPath $LoaderRoot $ShimName) -PathType Leaf)) {
        DgmPath $LoaderRoot $ShimName
    } else { '' }
    if (-not $shimSource -and (Get-DgmShimContent (DgmPath $GameDir $ShimName)) -eq 'absent') {
        throw "There is no doorstop shim to put in $GameDir and none to copy: pass -SourceDir <folder holding $($ShimName)>, or install the loader where its own $($ShimName) sits."
    }

    # An external loader keeps its own copy of the shim beside its BepInEx. That copy is what a
    # later install stages from - this mod's setup program, or a mod coming second - and what the
    # loader's own removal names; a folder holding only the ini left it to the game folder alone,
    # and a setup program pointing at that folder then had no shim to ship.
    $rootIsGame = ($LoaderRoot.TrimEnd('\').ToLowerInvariant() -eq $GameDir.TrimEnd('\').ToLowerInvariant())
    if (-not $rootIsGame -and -not (Test-Path -LiteralPath (DgmPath $LoaderRoot $ShimName) -PathType Leaf)) {
        $rootShimSource = if ($shimSource) { $shimSource } else { DgmPath $GameDir $ShimName }
        if ((Get-DgmShimContent $rootShimSource) -eq 'doorstop') {
            $actions += @{ Action = 'copy-loader-shim'; Path = (DgmPath $LoaderRoot $ShimName); Source = $rootShimSource }
            if (-not $DryRun) { Copy-Item -LiteralPath $rootShimSource -Destination (DgmPath $LoaderRoot $ShimName) -Force }
        }
    }

    $actions += Write-DgmLoaderSwitch -GameDir $GameDir -LoaderRoot $LoaderRoot `
        -SourceShim $shimSource -BroughtInBy $BroughtInBy `
        -DryRun:$DryRun -Force:$Force

    return [pscustomobject]@{
        LoaderRoot = $LoaderRoot
        GameDir    = $GameDir
        Actions    = $actions
        Gui        = @{ Exe = $gui.Exe; Shortcuts = @($gui.Shortcuts) }
    }
}

# ---- the registry ------------------------------------------------------------------------------

function Get-DgmRegistryPath([string]$LoaderRoot) { DgmPath $LoaderRoot $RegistryName }

# A JSON node as nested hashtables and arrays, so a record can be edited without depending on the
# differences between PowerShell 5.1's and 7's ConvertFrom-Json switches.
function Convert-DgmJsonNode([object]$Node) {
    if ($null -eq $Node) { return $null }
    if ($Node -is [System.Management.Automation.PSCustomObject]) {
        $hash = @{}
        foreach ($p in $Node.PSObject.Properties) { $hash[$p.Name] = Convert-DgmJsonNode $p.Value }
        return $hash
    }
    # a dictionary before an enumerable: a hashtable is enumerable, and enumerating one turns keys
    # into entries the registry never had
    if ($Node -is [System.Collections.IDictionary]) {
        $hash = @{}
        foreach ($key in $Node.Keys) { $hash[$key.ToString()] = Convert-DgmJsonNode $Node[$key] }
        return $hash
    }
    if ($Node -is [System.Collections.IEnumerable] -and $Node -isnot [string]) {
        $out = New-Object System.Collections.ArrayList
        foreach ($item in $Node) { [void]$out.Add((Convert-DgmJsonNode $item)) }
        return ,@($out)
    }
    return $Node
}

function Get-DgmModRegistry([string]$LoaderRoot) {
    $path = Get-DgmRegistryPath $LoaderRoot
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    try {
        return Convert-DgmJsonNode (Get-Content -LiteralPath $path -Raw -ErrorAction Stop | ConvertFrom-Json)
    } catch {
        return $null
    }
}

function Set-DgmModRegistry([string]$LoaderRoot, [hashtable]$Registry, [switch]$DryRun) {
    $path = Get-DgmRegistryPath $LoaderRoot
    if ($DryRun) { return @{ Action = 'write-registry'; Path = $path } }
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
    Set-Content -LiteralPath $path -Value (ConvertTo-Json -InputObject $Registry -Depth 20) -Encoding ASCII
    return @{ Action = 'wrote-registry'; Path = $path }
}

function New-DgmModRegistry {
    param([string]$GameDir, [string]$LoaderRoot, [string]$LoaderOwner = '')
    return [ordered]@{
        schema        = 1
        loaderVersion = $LoaderToolVersion
        gameDir       = $GameDir
        loaderRoot    = $LoaderRoot
        pluginDir     = DgmPath $LoaderRoot 'BepInEx\plugins'
        loaderOwner   = $LoaderOwner
        adopted       = $false
        mods          = @()
        # What each mod left here so the manager can put it back: the offers outlive a mod's own
        # uninstall, because a mod that is gone has no folder to install from. They are the loader's
        # part of the registry and go with the loader, never with a mod.
        $OfferKeyName  = @()
    }
}

function Get-DgmRegistryMods([hashtable]$Registry) {
    if (-not $Registry) { return @() }
    if (-not $Registry.Contains('mods')) { return @() }
    return @($Registry['mods'])
}

function Get-DgmRegistryMod([hashtable]$Registry, [string]$ModId) {
    foreach ($mod in (Get-DgmRegistryMods $Registry)) {
        if ($mod -is [hashtable] -and $mod.Contains('id') -and
            ($mod['id'].ToString() -eq $ModId)) { return $mod }
    }
    return $null
} 

# Add or update one mod's record. An install run twice changes nothing: the record is replaced
# with the same values and no file is touched twice.
function Register-DgmMod {
    param(
        [string]$GameDir,
        [string]$LoaderRoot,
        [string]$ModId,
        [string]$Name,
        [string]$Version = '',
        [string]$PluginPath = '',
        [string[]]$Files = @(),
        [string[]]$Keep = @(),
        [string]$Installer = '',
        [string]$RecordFile = '',
        # The mod's own control panel, where it is installed. The manager's button for a mod runs
        # this file when it is there; naming it is the mod's business, and reading it is the
        # manager's, which is why it is a field on a record rather than a name this loader knows.
        [string]$ControlPanel = '',
        [switch]$DryRun
    )
    if (-not $ModId) { throw 'A mod record needs an id.' }
    $registry = Get-DgmModRegistry $LoaderRoot
    if (-not $registry) { $registry = New-DgmModRegistry -GameDir $GameDir -LoaderRoot $LoaderRoot -LoaderOwner $Name }
    $registry['gameDir'] = $GameDir
    $registry['loaderRoot'] = $LoaderRoot
    $registry['pluginDir'] = DgmPath $LoaderRoot 'BepInEx\plugins'
    # A record is a promise about a file this loader loads. A plugin named outside this loader's own
    # plugin folder - a scratch build folder, another game's loader - is a record that cannot be
    # switched, read or uninstalled, and one run of a build script wrote exactly that onto a real
    # loader, pointing the machine's record at a temporary folder. Refuse it and say what was meant.
    if ($PluginPath) {
        $pluginFull = [System.IO.Path]::GetFullPath($PluginPath)
        $pluginDirFull = [System.IO.Path]::GetFullPath((DgmPath $LoaderRoot 'BepInEx\plugins')).TrimEnd('\', '/')
        if (-not $pluginFull.ToLowerInvariant().StartsWith($pluginDirFull.ToLowerInvariant() + [System.IO.Path]::DirectorySeparatorChar)) {
            throw "A mod record cannot name a plugin this loader does not load: $pluginFull is not under $pluginDirFull. Point the install at that loader's plugin folder, or register it on the loader that owns it."
        }
    }

    $existing = Get-DgmRegistryMod $registry $ModId
    $record = [ordered]@{
        id         = $ModId
        name       = if ($Name) { $Name } else { $ModId }
        # a reinstall that names no panel does not lose the panel the player already has
        controlPanel = $(if ($ControlPanel) { $ControlPanel }
                         elseif ($existing -and $existing.Contains('controlPanel')) { $existing['controlPanel'] }
                         else { '' })
        version    = $Version
        pluginPath = $PluginPath
        enabled    = $(if ($existing -and $existing.Contains('enabled')) { [bool]$existing['enabled'] } else { $true })
        installedAt = $(if ($existing -and $existing.Contains('installedAt')) { $existing['installedAt'] } else { (Get-Date).ToString('yyyy-MM-ddTHH:mm:ss') })
        installer  = $Installer
        recordFile = $RecordFile
        files      = @($Files)
        keep       = @($Keep)
    }
    $mods = New-Object System.Collections.ArrayList
    foreach ($m in (Get-DgmRegistryMods $registry)) {
        if ($m -is [hashtable] -and $m.Contains('id') -and ($m['id'] -eq $ModId)) { continue }
        [void]$mods.Add($m)
    }
    [void]$mods.Add($record)
    $registry['mods'] = @($mods)
    $write = Set-DgmModRegistry -LoaderRoot $LoaderRoot -Registry $registry -DryRun:$DryRun
    return [pscustomobject]@{ Mod = $record; Write = $write; Registry = $registry }
}

function Unregister-DgmMod {
    param([string]$LoaderRoot, [string]$ModId, [switch]$DryRun)
    $registry = Get-DgmModRegistry $LoaderRoot
    if (-not $registry) { return $null }
    $mods = New-Object System.Collections.ArrayList
    foreach ($m in (Get-DgmRegistryMods $registry)) {
        if ($m -is [hashtable] -and $m.Contains('id') -and ($m['id'] -eq $ModId)) { continue }
        [void]$mods.Add($m)
    }
    $registry['mods'] = @($mods)
    $write = Set-DgmModRegistry -LoaderRoot $LoaderRoot -Registry $registry -DryRun:$DryRun
    return [pscustomobject]@{ Write = $write; Registry = $registry }
}

# ---- what a mod leaves in the loader so it can be installed again --------------------------------

# A mod's setup program records here what the manager needs to put that mod back: a copy of what it
# installs, where each file goes under the loader root, the files an uninstall keeps, and where that
# mod's own control panel is. The copies live under the loader, in `mods\<id>`, because the mod's own
# folder is gone the moment the mod is uninstalled - and a manager that could only install a mod still
# on disk could not install the one that was just taken out.
#
# Nothing here names a mod. A mod that hands over a payload reads the same as the two this repo was
# written beside; a mod that hands over nothing is listed as needing its own setup program, which is
# the truth rather than a button that does nothing.

function Get-DgmOfferDir([string]$LoaderRoot, [string]$ModId) {
    DgmPath $LoaderRoot (DgmPath $OfferDirName $ModId)
}

function Get-DgmModOffers([hashtable]$Registry) {
    if (-not $Registry) { return @() }
    if (-not $Registry.Contains($OfferKeyName)) { return @() }
    return @($(foreach ($offer in @($Registry[$OfferKeyName])) { if ($offer -is [hashtable]) { $offer } }))
}

function Get-DgmModOffer([hashtable]$Registry, [string]$ModId) {
    foreach ($offer in (Get-DgmModOffers $Registry)) {
        if ($offer.Contains('id') -and ($offer['id'].ToString() -eq $ModId)) { return $offer }
    }
    return $null
}

# What an offer would put back, as it stands on disk. A copy somebody deleted by hand answers as
# missing, which is what makes an install refuse rather than place half a mod.
function Get-DgmOfferEntries([hashtable]$Offer) {
    if (-not $Offer) { return @() }
    $out = @()
    foreach ($entry in @($(if ($Offer.Contains('payload')) { @($Offer['payload']) } else { @() }))) {
        if ($entry -isnot [hashtable]) { continue }
        $file = if ($entry.Contains('file')) { [string]$entry['file'] } else { '' }
        $tail = if ($entry.Contains('dest')) { [string]$entry['dest'] } else { '' }
        if (-not $file -or -not $tail) { continue }
        $out += [pscustomobject]@{
            File    = $file
            Tail    = $tail
            Present = (Test-Path -LiteralPath $file -PathType Leaf)
        }
    }
    return $out
}

# Whether an offer can put its mod back: the copies are there and one of them is named as the plugin.
function Test-DgmOfferComplete([hashtable]$Offer) {
    if (-not $Offer) { return $false }
    $entries = @(Get-DgmOfferEntries $Offer)
    if (@($entries).Count -eq 0) { return $false }
    if (@($entries | Where-Object { -not $_.Present }).Count -gt 0) { return $false }
    if (-not $Offer.Contains('pluginDest') -or (-not $Offer['pluginDest'])) { return $false }
    return $true
}

# Record what a mod left, and copy it into the loader. The files come in pairs: the n-th payload file
# goes where the n-th tail says, under the loader root - a tail rather than a full path, because the
# loader root of the player's machine is not the folder the mod was staged in.
function Set-DgmModOffer {
    param(
        [string]$LoaderRoot,
        [string]$ModId,
        [string]$Name = '',
        [string]$Version = '',
        [string[]]$Payload = @(),
        [string[]]$PayloadDest = @(),
        # where the plugin dll goes: the file an uninstall takes out, and the one a switch renames
        [string]$PluginDest = '',
        [string[]]$Keep = @(),
        [string]$ControlPanel = '',
        [string]$Setup = '',
        [string]$RecordFile = '',
        # The registry to write the offer on. Left out, the loader reads it from its file; a dry run
        # hands over the copy its registration built in memory, because a dry run writes no file and
        # an offer cannot be recorded on a registry that is not there yet.
        [hashtable]$Registry = $null,
        [switch]$DryRun
    )
    if (-not $ModId) { throw 'An offer needs a mod id.' }
    if (-not $Registry) { $Registry = Get-DgmModRegistry $LoaderRoot }
    if (-not $Registry) { throw "No mod registry in $LoaderRoot, so there is nothing to record an offer on." }
    $dir = Get-DgmOfferDir $LoaderRoot $ModId
    $actions = @()
    $sources = @($Payload | Where-Object { $_ })
    $dests = @($PayloadDest)
    $entries = @()
    for ($i = 0; $i -lt $sources.Count; $i++) {
        $src = $sources[$i]
        if (-not (Test-Path -LiteralPath $src -PathType Leaf)) {
            throw "nothing to offer at ${src}: a payload file has to be there to be copied into the loader."
        }
        $tail = $(if ($i -lt $dests.Count -and $dests[$i]) { $dests[$i] }
                  else { DgmPath 'BepInEx\plugins' (Split-Path -Leaf $src) })
        $kept = DgmPath $dir (Split-Path -Leaf $src)
        $actions += @{ Action = 'copy-offer-file'; Path = $kept; Source = (Resolve-DgmFullPath $src) }
        if (-not $DryRun) {
            New-Item -ItemType Directory -Force -Path $dir | Out-Null
            Copy-Item -LiteralPath $src -Destination $kept -Force
        }
        $entries += [ordered]@{ file = $kept; dest = $tail }
    }
    # A payload that names no plugin is a payload that cannot be switched or uninstalled: the record
    # below says which of these files is the dll BepInEx loads.
    if (-not $PluginDest -and (@($entries).Count -gt 0)) {
        $dll = @($entries | Where-Object { $_['dest'].ToLowerInvariant().EndsWith('.dll') } | Select-Object -First 1)
        if ($dll) { $PluginDest = $dll['dest'] }
    }

    $offers = New-Object System.Collections.ArrayList
    foreach ($offer in (Get-DgmModOffers $registry)) {
        if ($offer.Contains('id') -and ($offer['id'].ToString() -eq $ModId)) { continue }
        [void]$offers.Add($offer)
    }
    $offer = [ordered]@{
        id           = $ModId
        name         = $(if ($Name) { $Name } else { $ModId })
        version      = $Version
        payload      = @($entries)
        pluginDest   = $PluginDest
        keep         = @($Keep)
        controlPanel = $ControlPanel
        setup        = $Setup
        recordFile   = $RecordFile
        offeredAt    = (Get-Date).ToString('yyyy-MM-ddTHH:mm:ss')
    }
    [void]$offers.Add($offer)
    $registry[$OfferKeyName] = @($offers)
    $write = Set-DgmModRegistry -LoaderRoot $LoaderRoot -Registry $registry -DryRun:$DryRun
    return [pscustomobject]@{ Offer = $offer; Write = $write; Actions = $actions; Registry = $registry }
}

# Put a mod back from what it left in the loader. The loader is asked to be a loader first: this puts
# a plugin on a loader that is already here, and a game with no loader at all is a setup program's
# job - that setup brings the loader, which is the only way a player installs the first mod.
function Install-DgmOfferedMod {
    param(
        [string]$LoaderRoot,
        [string]$ModId,
        [string]$GameDir = '',
        [switch]$DryRun
    )
    $registry = Get-DgmModRegistry $LoaderRoot
    if (-not $registry) { throw "No mod registry in $LoaderRoot, so nothing is installed on this loader." }
    $offer = Get-DgmModOffer $registry $ModId
    if (-not $offer) {
        throw "Nothing is recorded for '$ModId' to install it from. That mod's own setup program has to be run once; from then on the manager can put it back on its own."
    }
    if (-not (Test-DgmLoaderRoot $LoaderRoot)) {
        throw "The loader in $LoaderRoot cannot start a mod: its BepInEx core or its .NET runtime is not there. Run that mod's own setup program to bring the loader back."
    }
    if (Test-DgmGameRunning) { throw 'Disc Golf Masters is running; close it first.' }
    if (Test-DgmReparsePath $LoaderRoot) { throw "$LoaderRoot is a link or junction, which the loader will not write into." }

    $entries = @(Get-DgmOfferEntries $offer)
    $missing = @($entries | Where-Object { -not $_.Present } | ForEach-Object { $_.File })
    if (@($missing).Count -gt 0) {
        throw "what this mod left in the loader is gone: $($missing -join ', '). Run that mod's own setup program instead."
    }

    $actions = @()
    $placed = @()
    foreach ($entry in $entries) {
        $to = DgmPath $LoaderRoot $entry.Tail
        $actions += @{ Action = 'copy-offer-file'; Path = $to; Source = $entry.File }
        if (-not $DryRun) {
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $to) | Out-Null
            Copy-Item -LiteralPath $entry.File -Destination $to -Force
        }
        $placed += $to
    }
    $pluginPath = $(if ($offer.Contains('pluginDest') -and $offer['pluginDest']) {
        DgmPath $LoaderRoot $offer['pluginDest'] } else { '' })
    $keep = @($(if ($offer.Contains('keep')) { @($offer['keep']) } else { @() }))
    $files = @($placed | Where-Object { $_ } | Where-Object { $keep -notcontains $_ } | Select-Object -Unique)
    $game = $(if ($GameDir) { $GameDir } elseif ($registry.Contains('gameDir')) { $registry['gameDir'] } else { '' })

    $register = Register-DgmMod -GameDir $game -LoaderRoot $LoaderRoot -ModId $ModId `
        -Name $(if ($offer.Contains('name')) { $offer['name'] } else { $ModId }) `
        -Version $(if ($offer.Contains('version')) { $offer['version'] } else { '' }) `
        -PluginPath $pluginPath -Files $files -Keep $keep `
        -Installer 'the mod manager, from what this mod left in the loader' `
        -RecordFile $(if ($offer.Contains('recordFile')) { $offer['recordFile'] } else { '' }) `
        -ControlPanel $(if ($offer.Contains('controlPanel')) { $offer['controlPanel'] } else { '' }) `
        -DryRun:$DryRun
    # An install of a mod that was switched off leaves it switched off, the same rule a mod's own
    # install keeps: one dll, not a dll beside its own renamed copy.
    foreach ($a in @(Sync-DgmPluginSwitch -LoaderRoot $LoaderRoot -ModId $ModId -PluginPath $pluginPath -DryRun:$DryRun)) {
        $actions += $a
    }
    $failed = @()
    if (-not $DryRun) {
        foreach ($f in $files) {
            if (Test-Path -LiteralPath $f) { continue }
            if ($f.ToLowerInvariant().EndsWith('.dll') -and (Test-Path -LiteralPath ($f + '.disabled'))) { continue }
            $failed += $f
        }
    }
    return [pscustomobject]@{
        ModId      = $ModId
        Name       = $(if ($offer.Contains('name')) { $offer['name'] } else { $ModId })
        Actions    = $actions
        PluginPath = $pluginPath
        Files      = $files
        Failed     = $failed
        Registry   = $register.Registry
    }
}

# One plugin off and on again without disturbing the other mod or the loader. The dll is renamed
# where it stands: BepInEx loads a dll by name, and a folder rename fails while the game runs and
# would take a mod's courses and maps with it.
function Set-DgmModEnabled {
    param(
        [string]$LoaderRoot,
        [string]$ModId,
        [bool]$Enabled,
        [switch]$DryRun
    )
    $registry = Get-DgmModRegistry $LoaderRoot
    if (-not $registry) { throw "No mod registry in $LoaderRoot, so nothing is installed on this loader." }
    $mod = Get-DgmRegistryMod $registry $ModId
    if (-not $mod) { throw "No mod '$ModId' is registered in $(Get-DgmRegistryPath $LoaderRoot)." }
    $plugin = if ($mod.Contains('pluginPath')) { $mod['pluginPath'] } else { $null }
    if (-not $plugin) { throw "$ModId records no plugin dll, so it cannot be switched." }
    if (Test-DgmGameRunning) { throw 'Disc Golf Masters is running; it holds the plugin dll.' }

    $live = $plugin
    $off = $plugin + '.disabled'
    $actions = @()
    if ($Enabled) {
        if (Test-Path -LiteralPath $live) {
            $actions += @{ Action = 'already-enabled'; Path = $live }
            # A dll beside its own renamed copy is two files for one plugin: an install over a
            # switched-off mod leaves exactly that, and an uninstall then has to take both. One
            # file is kept, under the name the switch says, and it is the dll written last.
            $actions += Set-DgmOnePluginFile -Live $live -Off $off -Enabled $true -DryRun:$DryRun
        } elseif (Test-Path -LiteralPath $off) {
            $actions += @{ Action = 'rename-back'; From = $off; To = $live }
            if (-not $DryRun) { Move-Item -LiteralPath $off -Destination $live -Force }
        } else {
            throw "$live is not in the plugin folder, and neither is $off, so $ModId is not installed here."
        }
    } else {
        if (Test-Path -LiteralPath $off) {
            $actions += @{ Action = 'already-disabled'; Path = $off }
            # The same on the way off: a live dll beside the renamed one would load while the
            # record says switched off.
            $actions += Set-DgmOnePluginFile -Live $live -Off $off -Enabled $false -DryRun:$DryRun
        } elseif (Test-Path -LiteralPath $live) {
            $actions += @{ Action = 'rename-aside'; From = $live; To = $off }
            if (-not $DryRun) { Move-Item -LiteralPath $live -Destination $off -Force }
        } else {
            throw "$live is not in the plugin folder, and neither is $off, so $ModId is not installed here."
        }
    }
    $mod['enabled'] = $Enabled
    Set-DgmModRegistry -LoaderRoot $LoaderRoot -Registry $registry -DryRun:$DryRun | Out-Null
    return [pscustomobject]@{ ModId = $ModId; Enabled = $Enabled; Actions = $actions }
}

# One plugin dll, under the name its switch says. Two names for one dll - a live file beside a
# renamed one - is what an install leaves when it copies a dll over a mod that is switched off, and
# it reads to status as a contradiction and to an uninstall as two files. The dll written last is
# what this install brought, so that is the one kept, and it is kept under whichever name the
# switch wants: newest bytes, one file, the state the record says.
function Set-DgmOnePluginFile {
    param([string]$Live, [string]$Off, [bool]$Enabled, [switch]$DryRun)
    if (-not ((Test-Path -LiteralPath $Live) -and (Test-Path -LiteralPath $Off))) { return @() }
    $liveItem = Get-Item -LiteralPath $Live
    $offItem = Get-Item -LiteralPath $Off
    $newer = $(if ($liveItem.LastWriteTimeUtc -ge $offItem.LastWriteTimeUtc) { $liveItem } else { $offItem })
    $target = $(if ($Enabled) { $Live } else { $Off })
    $other = $(if ($Enabled) { $Off } else { $Live })
    if ($DryRun) {
        return @(@{ Action = 'would-merge-duplicate-dll'; From = $other; To = $target; Keep = $newer.FullName })
    }
    try {
        if ($newer.FullName.ToLowerInvariant() -ne $target.ToLowerInvariant()) {
            Copy-Item -LiteralPath $newer.FullName -Destination $target -Force
        }
        Remove-Item -LiteralPath $other -Force -ErrorAction Stop
        return @(@{ Action = 'merged-duplicate-dll'; From = $other; To = $target; Keep = $newer.FullName })
    } catch {
        return @(@{ Action = 'failed'; Path = $other; Reason = $_.Exception.Message })
    }
}

# An install that copies a dll into a plugin folder where the same mod is switched off puts the new
# dll at the live name while the record still says switched off. The switch is the player's and it
# survives an update, so the disk is made to match the record: the new dll ends up renamed aside, or
# the renamed copy goes when the record says on. One file either way, and running the install twice
# changes nothing the second time.
function Sync-DgmPluginSwitch {
    param([string]$LoaderRoot, [string]$ModId, [string]$PluginPath = '', [switch]$DryRun)
    $registry = Get-DgmModRegistry $LoaderRoot
    $mod = if ($registry) { Get-DgmRegistryMod $registry $ModId } else { $null }
    if (-not $mod) { return @() }
    $plugin = if ($PluginPath) { $PluginPath }
              elseif ($mod.Contains('pluginPath')) { $mod['pluginPath'] } else { $null }
    if (-not $plugin) { return @() }
    $enabled = $(if ($mod.Contains('enabled')) { [bool]$mod['enabled'] } else { $true })
    $off = $plugin + '.disabled'
    if ($enabled) {
        if ((Test-Path -LiteralPath $plugin) -and (Test-Path -LiteralPath $off)) {
            return Set-DgmOnePluginFile -Live $plugin -Off $off -Enabled $true -DryRun:$DryRun
        }
        if ((-not (Test-Path -LiteralPath $plugin)) -and (Test-Path -LiteralPath $off)) {
            # the dll is there, switched off, and the record says on: put it back where it loads
            if ($DryRun) { return @(@{ Action = 'would-rename-back'; From = $off; To = $plugin }) }
            try {
                Move-Item -LiteralPath $off -Destination $plugin -Force
                return @(@{ Action = 'rename-back'; From = $off; To = $plugin })
            } catch { return @(@{ Action = 'failed'; Path = $off; Reason = $_.Exception.Message }) }
        }
        return @()
    }
    if ((Test-Path -LiteralPath $plugin) -and (Test-Path -LiteralPath $off)) {
        return Set-DgmOnePluginFile -Live $plugin -Off $off -Enabled $false -DryRun:$DryRun
    }
    if ((Test-Path -LiteralPath $plugin) -and -not (Test-Path -LiteralPath $off)) {
        if ($DryRun) { return @(@{ Action = 'would-rename-aside'; From = $plugin; To = $off }) }
        try {
            Move-Item -LiteralPath $plugin -Destination $off -Force
            return @(@{ Action = 'rename-aside'; From = $plugin; To = $off })
        } catch { return @(@{ Action = 'failed'; Path = $plugin; Reason = $_.Exception.Message }) }
    }
    return @()
}

# Is a file inside a directory the person filled themselves? Uninstall never deletes under one of
# these names, and never deletes one of them, whatever a mod's record says.
function Test-DgmProtectedFile([string]$Path) {
    if ([string]::IsNullOrEmpty($Path)) { return $false }
    $full = try { [System.IO.Path]::GetFullPath($Path) } catch { return $true }
    # split on the separator character rather than a regex, where a backslash would need escaping
    $parts = $full.Split([char]92)
    foreach ($name in $ProtectedDirNames) {
        foreach ($part in $parts) {
            if ($part -eq $name) { return $true }
        }
    }
    return $false
}

# Whether a file under the loader is one the loader never shipped: a plugin's config in
# BepInEx\config, or any log. BepInEx writes the config folder and its log when the game runs, and
# a mod's own uninstall keeps its config and its log so that a reinstall comes back to the settings
# the player left - including the play token, which is pasted once. If the loader's own removal
# deleted them, uninstalling both mods would cost that token and the fix would be invisible until
# someone reinstalled. The loader takes the runtime it installed and the folders that end up empty;
# it does not answer for a mod's settings.
function Test-DgmNotLoaderFile([string]$Path) {
    if ([string]::IsNullOrEmpty($Path)) { return $false }
    $full = try { [System.IO.Path]::GetFullPath($Path) } catch { return $true }
    foreach ($part in $full.Split([char]92)) {
        if ($part -ieq 'config') { return $true }
    }
    return $full.EndsWith('.log', [System.StringComparison]::OrdinalIgnoreCase)
}

# Delete one file, reporting what happened rather than assuming it. A file another process holds,
# or a file that is not there, is said by name; the record of what remains is what the next run
# finishes.
function Remove-DgmTrackedFile {
    param([string]$Path, [string]$Label = '', [switch]$DryRun)
    if ([string]::IsNullOrEmpty($Path)) { return @{ Action = 'skip'; Reason = 'no path' } }
    if (Test-DgmProtectedFile $Path) { return @{ Action = 'kept'; Path = $Path; Reason = 'player data' } }
    if (-not (Test-Path -LiteralPath $Path)) { return @{ Action = 'absent'; Path = $Path } }
    if (Test-DgmReparsePath $Path) { return @{ Action = 'kept'; Path = $Path; Reason = 'a link' } }
    if ($DryRun) { return @{ Action = 'would-delete'; Path = $Path } }
    try {
        Remove-Item -LiteralPath $Path -Force -ErrorAction Stop
        return @{ Action = 'deleted'; Path = $Path }
    } catch {
        return @{ Action = 'failed'; Path = $Path; Reason = $_.Exception.Message }
    }
}

# A directory that the loader created and is now empty is removed; a folder with anything in it is
# left, and no folder is ever deleted by folder. When the loader root is the game folder, that rule
# is what keeps the game's own files.
function Remove-DgmEmptyDir {
    param([string]$Path, [switch]$DryRun)
    if ([string]::IsNullOrEmpty($Path) -or (-not (Test-Path -LiteralPath $Path))) {
        return @{ Action = 'absent'; Path = $Path }
    }
    if (Test-DgmProtectedFile $Path) { return @{ Action = 'kept'; Path = $Path; Reason = 'player data' } }
    if (Test-DgmReparsePath $Path) { return @{ Action = 'kept'; Path = $Path; Reason = 'a link' } }
    $left = @(Get-ChildItem -LiteralPath $Path -Force -ErrorAction SilentlyContinue)
    if (@($left).Count -gt 0) { return @{ Action = 'kept'; Path = $Path; Reason = 'not empty' } }
    if ($DryRun) { return @{ Action = 'would-remove-empty-dir'; Path = $Path } }
    try {
        Remove-Item -LiteralPath $Path -Force -ErrorAction Stop
        return @{ Action = 'removed-empty-dir'; Path = $Path }
    } catch {
        return @{ Action = 'failed'; Path = $Path; Reason = $_.Exception.Message }
    }
}

# Take one mod out: the files its record names, file by file, and its record. Nothing else on the
# loader is touched - the other mod's plugin, its courses and its imported maps stay exactly where
# they are, and the loader stays so the other mod still loads.
function Remove-DgmModInstall {
    param(
        [string]$LoaderRoot,
        [string]$ModId,
        [string]$GameDir = '',
        [switch]$DryRun
    )
    $registry = Get-DgmModRegistry $LoaderRoot
    if (-not $registry) { throw "No mod registry in $LoaderRoot." }
    $mod = Get-DgmRegistryMod $registry $ModId
    if (-not $mod) { throw "No mod '$ModId' is registered here." }

    $files = @()
    if ($mod.Contains('files')) { $files += @($mod['files']) }
    if ($mod.Contains('pluginPath') -and $mod['pluginPath']) { $files += @($mod['pluginPath']) }
    $files = @($files | Where-Object { $_ } | Select-Object -Unique)

    $actions = @()
    foreach ($file in $files) {
        # a disabled plugin is the same file under its other name; both are this mod's
        $actions += Remove-DgmTrackedFile -Path $file -DryRun:$DryRun
        if (Test-Path -LiteralPath ($file + '.disabled')) {
            $actions += Remove-DgmTrackedFile -Path ($file + '.disabled') -DryRun:$DryRun
        }
    }
    # a plugin that lives in a folder of its own keeps that folder when anything is left in it: the
    # dll was this mod's, the courses and imported maps beside it are the person's.
    if ($mod.Contains('pluginPath') -and $mod['pluginPath']) {
        $folder = Split-Path -Parent $mod['pluginPath']
        $pluginsRoot = (DgmPath $LoaderRoot 'BepInEx\plugins').ToLowerInvariant()
        if ($folder -and ($folder.ToLowerInvariant() -ne $pluginsRoot) -and (Test-Path -LiteralPath $folder)) {
            $left = @(Get-ChildItem -LiteralPath $folder -Force -Recurse -ErrorAction SilentlyContinue)
            if (@($left).Count -gt 0) {
                $actions += @{ Action = 'kept'; Path = $folder; Reason = 'player data' }
            } elseif (-not $DryRun) {
                $actions += Remove-DgmEmptyDir -Path $folder -DryRun:$DryRun
            }
        }
    }
    $kept = @($actions | Where-Object { $_.Action -eq 'kept' })
    $failed = @($actions | Where-Object { $_.Action -eq 'failed' })

    $unreg = Unregister-DgmMod -LoaderRoot $LoaderRoot -ModId $ModId -DryRun:$DryRun
    $result = [pscustomobject]@{
        ModId     = $ModId
        Actions   = $actions
        Kept      = $kept
        Failed    = $failed
        Registry  = if ($unreg) { $unreg.Registry } else { $null }
        Remaining = if ($unreg) { @(Get-DgmRegistryMods $unreg.Registry) } else { @(Get-DgmRegistryMods $registry) }
    }
    $ignored = @($files) + @($files | ForEach-Object { $_ + '.disabled' })
    $loaderGone = Remove-DgmLoader -LoaderRoot $LoaderRoot -GameDir $GameDir `
        -Registry $result.Registry -Ignoring $ignored -DryRun:$DryRun
    $result | Add-Member -NotePropertyName Loader -NotePropertyValue $loaderGone
    return $result
}

# The loader is taken out only when nothing loads through it any more: no registered mod, and no
# plugin dll in the plugin folder - renamed aside included. Its own files go by name; the folders
# it made go only when empty; the game folder keeps everything but the two files the loader wrote.
function Remove-DgmLoader {
    param(
        [string]$LoaderRoot,
        [string]$GameDir = '',
        [hashtable]$Registry = $null,
        # The files whatever asked for this removal is taking out itself - a mod's own plugin dll
        # among them. A dry run deletes nothing, so without this the dll a mod's uninstall would
        # remove is still counted as a plugin holding the loader, and the dry run answers the
        # opposite question to the one the real run answers.
        [string[]]$Ignoring = @(),
        [switch]$DryRun
    )
    if (-not $Registry) { $Registry = Get-DgmModRegistry $LoaderRoot }
    $mods = @(Get-DgmRegistryMods $Registry)
    $skip = @($Ignoring | ForEach-Object { $_.ToLowerInvariant() })
    $dlls = @(Get-DgmPluginDlls -LoaderRoot $LoaderRoot |
              Where-Object { (-not ($skip -contains $_.Path.ToLowerInvariant())) -and
                             (-not ($skip -contains ($_.Path + '.disabled').ToLowerInvariant())) })
    if (@($mods).Count -gt 0 -or @($dlls).Count -gt 0) {
        return [pscustomobject]@{
            Removed = $false
            Reason  = 'still in use'
            Mods    = @($mods | ForEach-Object { if ($_ -is [hashtable]) { $_['id'] } else { $_.id } })
            Dlls    = @($dlls | ForEach-Object { $_.Path })
        }
    }
    if (Test-DgmGameRunning) { throw 'Disc Golf Masters is running; it holds the loader it loaded.' }

    $actions = @()
    $actions += Remove-DgmTrackedFile -Path (Get-DgmRegistryPath $LoaderRoot) -DryRun:$DryRun
    $actions += Remove-DgmTrackedFile -Path (DgmPath $LoaderRoot (DgmPath $LoaderDirName 'ModLoader.ps1')) -DryRun:$DryRun
    # The loader's own manager and its verbs go with the loader, and so do the shortcuts it wrote in
    # the player's Start Menu and Desktop - they name a folder this removal is emptying, and a
    # shortcut to a window that is gone is worse than no shortcut. Recorded first, because the
    # registry file above is what lists them.
    $guiRemoved = Remove-DgmLoaderGui -LoaderRoot $LoaderRoot -Registry $Registry -DryRun:$DryRun
    foreach ($a in @($guiRemoved.Actions)) { $actions += $a }
    $actions += Remove-DgmTrackedFile -Path (Get-DgmCliPath $LoaderRoot) -DryRun:$DryRun
    $actions += Remove-DgmEmptyDir -Path (DgmPath $LoaderRoot $LoaderDirName) -DryRun:$DryRun
    # An external loader's own copy of the shim goes first: the folder sweep below ends by taking
    # the loader root out when it is empty, and a file still at the root would keep that folder.
    # When the loader lives in the game folder this file is the game folder's shim, and the block
    # further down settles that one instead - once, not twice.
    $rootShim = DgmPath $LoaderRoot $ShimName
    if (Test-Path -LiteralPath $rootShim -PathType Leaf) {
        if ($GameDir -and ($GameDir.TrimEnd('\').ToLowerInvariant() -ne $LoaderRoot.TrimEnd('\').ToLowerInvariant())) {
            $actions += Remove-DgmTrackedFile -Path $rootShim -DryRun:$DryRun
        }
    }
    foreach ($tail in @('BepInEx\core', 'BepInEx\plugins', 'BepInEx\config', 'BepInEx\interop', 'BepInEx\cache',
                        'BepInEx\patchers', 'BepInEx', 'dotnet', $OfferDirName)) {
        $dir = DgmPath $LoaderRoot $tail
        if (-not (Test-Path -LiteralPath $dir)) { continue }
        foreach ($file in @(Get-ChildItem -LiteralPath $dir -File -Recurse -Force -ErrorAction SilentlyContinue)) {
            if (Test-DgmProtectedFile $file.FullName) {
                $actions += @{ Action = 'kept'; Path = $file.FullName; Reason = 'player data' }
                continue
            }
            if (Test-DgmNotLoaderFile $file.FullName) {
                $actions += @{ Action = 'kept'; Path = $file.FullName; Reason = 'a mod''s settings, not the loader''s' }
                continue
            }
            $actions += Remove-DgmTrackedFile -Path $file.FullName -DryRun:$DryRun
        }
        # deepest folders first, so a plugin's folder goes when it is empty and its parent can go
        # with it - and a folder with anything in it stays, which is the rule that protects a mod's
        # courses and imported maps.
        foreach ($sub in @(Get-ChildItem -LiteralPath $dir -Directory -Recurse -Force -ErrorAction SilentlyContinue |
                           Sort-Object { $_.FullName.Length } -Descending)) {
            $actions += Remove-DgmEmptyDir -Path $sub.FullName -DryRun:$DryRun
        }
        $actions += Remove-DgmEmptyDir -Path $dir -DryRun:$DryRun
    }
    $actions += Remove-DgmEmptyDir -Path $LoaderRoot -DryRun:$DryRun

    # The game folder's two loader files are settled whatever layout the loader lived in. An
    # in-game loader has its BepInEx and dotnet inside the game folder, and its ini and shim
    # beside them: leaving those behind would leave the game starting a loader that is gone.
    if ($GameDir) {
        $state = Get-DgmGameFolderState -GameDir $GameDir -LoaderRoot $LoaderRoot
        if ($state.IniPresent -and $state.IniIsOurs) {
            $actions += Remove-DgmTrackedFile -Path $state.IniPath -DryRun:$DryRun
            # The copy of the ini this loader replaced when it took the game folder's file
            # over. With the loader gone the game runs unmodded, and that copy is a file the
            # loader made inside a folder Steam owns - so it goes with the ini, which is what
            # leaves the game folder as Steam installed it.
            $bak = $state.IniPath + '.loader-backup'
            if (Test-Path -LiteralPath $bak -PathType Leaf) {
                $actions += Remove-DgmTrackedFile -Path $bak -DryRun:$DryRun
            }
        }
        if ($state.ShimPresent -and $state.LoaderIsOurs -and
            (($state.ShimClaim -eq 'ours') -or ($state.ShimClaim -eq 'ours-leftover'))) {
            $actions += Remove-DgmTrackedFile -Path $state.ShimPath -DryRun:$DryRun
        }
    }

    $failed = @($actions | Where-Object { $_.Action -eq 'failed' })
    # Mods and Dlls are answered here too, empty: a caller that asks "what still holds the loader"
    # of a loader that went gets an empty list, not a missing property. A missing property reads as
    # @($null) - one item, of no name - and the caller printing the names of what remains then binds
    # a null to a path.
    return [pscustomobject]@{
        Removed = (@($failed).Count -eq 0)
        Reason  = $(if (@($failed).Count -gt 0) { 'a file would not delete' } else { 'nothing loads here any more' })
        Actions = $actions
        Failed  = $failed
        Mods    = @()
        Dlls    = @()
    }
}

# ---- the Disc Golf Masters Mod Manager -----------------------------------------------------------

# The one window both mods leave the player: every mod on this loader, installed, switched off and on,
# and taken out on its own, or all of them taken out at once. It is the loader's file and the loader's
# shortcut: whoever brings the loader in installs it, so a player installs a mod and gets the manager
# without installing the loader as a thing of its own. It is named for the game rather than for either
# mod, because it is neither mod's: it holds no mod's code, reads the registry below, and calls the
# library's own verbs, which is why a mod developed on its own, under an id this repo has never heard
# of, appears in it and behaves the same.

function Get-DgmGuiExePath([string]$LoaderRoot) { DgmPath $LoaderRoot (DgmPath $LoaderDirName $GuiExeName) }

# Where the manager under its earlier name sits on this loader. An install made under that name is
# replaced, not left beside the new window: its files would hold the loader's folder open at removal
# and its shortcut would open a file nothing installs any more.
function Get-DgmLegacyGuiExePaths([string]$LoaderRoot) {
    @($LegacyGuiExeNames | ForEach-Object { DgmPath $LoaderRoot (DgmPath $LoaderDirName $_) })
}

# The manager is a framework-dependent app: `DiscGolfMastersModManager.exe` is only its launcher, which
# reads the app's own `DiscGolfMastersModManager.dll`, `.deps.json` and `.runtimeconfig.json` from the
# folder it stands in. A copy of the launcher alone installs a shortcut that answers 'the application
# to execute does not exist', so these are the files that travel with it.
function Get-DgmGuiSupportPaths([string]$ExePath) {
    if (-not $ExePath) { return @() }
    $dir = Split-Path -Parent $ExePath
    $stem = [IO.Path]::GetFileNameWithoutExtension($ExePath)
    @('dll', 'deps.json', 'runtimeconfig.json') | ForEach-Object {
        $side = DgmPath $dir "$stem.$_"
        if (Test-Path -LiteralPath $side -PathType Leaf) { $side }
    }
}

# The three names the launcher reads, under the name the manager is installed as. A build's files are
# named after its own assembly, and the loader installs the manager under the name its shortcut says,
# so the copies are renamed as they land: `ModLoaderGui.dll` copied beside
# `DiscGolfMastersModManager.exe` is a launcher that finds nothing to run.
function Get-DgmGuiSupportTargets([string]$ExePath) {
    if (-not $ExePath) { return @() }
    $dir = Split-Path -Parent $ExePath
    $stem = [IO.Path]::GetFileNameWithoutExtension($ExePath)
    @('dll', 'deps.json', 'runtimeconfig.json') | ForEach-Object { DgmPath $dir ("$stem.$_") }
}

# Whether a manager file can open: the launcher and the app's dll beside it. This is asked before a
# shortcut is written to it and before it is copied, because a window that is named but cannot open is
# worse to a player than no window at all.
function Test-DgmGuiInstall([string]$ExePath) {
    if (-not $ExePath -or -not (Test-Path -LiteralPath $ExePath -PathType Leaf)) { return $false }
    $stem = [IO.Path]::GetFileNameWithoutExtension($ExePath)
    Test-Path -LiteralPath (DgmPath (Split-Path -Parent $ExePath) "$stem.dll") -PathType Leaf
}

# The command line installed beside the manager, so a player without any repo on the machine still
# has the loader's verbs.
function Get-DgmCliPath([string]$LoaderRoot) { DgmPath $LoaderRoot (DgmPath $LoaderDirName $GuiCliName) }

# Where Windows keeps its shortcuts. A caller may name folders instead - the fixture tests do, so
# they never write into a real person's Start Menu or Desktop.
function Get-DgmDefaultShortcutDirs([switch]$Desktop) {
    $out = @()
    try {
        $start = [Environment]::GetFolderPath('StartMenu')
        if ($start) { $out += (DgmPath $start (DgmPath 'Programs' $GuiShortcutFolderName)) }
    } catch { }
    if ($Desktop) {
        try {
            $desk = [Environment]::GetFolderPath('Desktop')
            if ($desk) { $out += $desk }
        } catch { }
    }
    return $out
}

# Is this path under the machine's temp folder? A loader home down there is a fixture - a scratch
# folder a test built - and not a player's install. Such a root takes only the shortcut folders its
# caller names: a shortcut written into the real Start Menu opens a file the run deletes when it
# finishes, which leaves a window in a person's menu that opens nothing and no way to find out why.
# A real loader root is never under the temp folder, so this refuses nothing a player installs.
function Test-DgmScratchPath([string]$Path) {
    if (-not $Path) { return $false }
    $full = Resolve-DgmFullPath $Path
    if (-not $full) { return $false }
    $temp = Resolve-DgmFullPath ([System.IO.Path]::GetTempPath())
    if (-not $temp) { return $false }
    $temp = $temp.TrimEnd('\', '/')
    # Both sides lowered: StartsWith is case-sensitive, and a temp folder spelled differently than
    # the path under it is the same folder.
    return $full.ToLowerInvariant().StartsWith(
        ($temp + [IO.Path]::DirectorySeparatorChar).ToLowerInvariant())
}

# Is this folder one Windows keeps for a person - inside their Start Menu, or on their Desktop? A
# fixture may take a shortcut folder of its own, and the tests do; it has no business writing into
# these, because what such a shortcut points at is deleted when the run finishes.
function Test-DgmShellFolder([string]$Dir) {
    if (-not $Dir) { return $false }
    $full = Resolve-DgmFullPath $Dir
    if (-not $full) { return $false }
    foreach ($known in @([Environment]::GetFolderPath('StartMenu'), [Environment]::GetFolderPath('Desktop'))) {
        if (-not $known) { continue }
        $root = (Resolve-DgmFullPath $known).TrimEnd('\', '/')
        $lower = $full.ToLowerInvariant()
        if (($lower -eq $root.ToLowerInvariant()) -or
            $lower.StartsWith(($root + [IO.Path]::DirectorySeparatorChar).ToLowerInvariant())) {
            return $true
        }
    }
    return $false
}

# Every manager shortcut this machine has: the folder this loader writes its shortcut to, the
# Desktop, and any other Start Menu folder a mod's setup program put a manager shortcut in - read by
# file name, so an install finds a stray whoever wrote it.
function Get-DgmManagerShortcutPaths {
    $names = @(@($GuiShortcutName) + $LegacyGuiShortcutNames)
    $found = @()
    foreach ($dir in @(Get-DgmDefaultShortcutDirs -Desktop:$true)) {
        foreach ($name in $names) { $found += (DgmPath $dir $name) }
    }
    try {
        $start = [Environment]::GetFolderPath('StartMenu')
        $programs = if ($start) { DgmPath $start 'Programs' } else { '' }
        if ($programs -and (Test-Path -LiteralPath $programs -PathType Container)) {
            foreach ($folder in @(Get-ChildItem -LiteralPath $programs -Directory -Force -ErrorAction SilentlyContinue)) {
                foreach ($name in $names) {
                    $candidate = Join-Path $folder.FullName $name
                    if (Test-Path -LiteralPath $candidate -PathType Leaf) { $found += $candidate }
                }
            }
        }
    } catch { }
    return @($found | Where-Object { $_ })
}

# The manager shortcuts that open a manager under this machine's temp folder, which is what a scratch
# run leaves behind. Named so the install that finds one can say it is going. With folders given it
# reads only those; with none it reads the whole Start Menu tree, because a setup program writes its
# own group rather than this loader's folder.
function Get-DgmStrayShortcutPaths([string[]]$Dirs = @()) {
    $out = @()
    $candidates = if (@($Dirs | Where-Object { $_ }).Count -gt 0) {
        @(foreach ($dir in @($Dirs | Where-Object { $_ })) {
            foreach ($name in @(@($GuiShortcutName) + $LegacyGuiShortcutNames)) { (DgmPath $dir $name) }
        })
    } else { @(Get-DgmManagerShortcutPaths) }
    foreach ($lnk in @($candidates)) {
        if (-not $lnk) { continue }
        $target = Get-DgmShortcutTarget $lnk
        if ($target -and (Test-DgmScratchPath $target)) { $out += $lnk }
    }
    return $out
}

# Shortcuts carrying the manager's earlier name that open nothing: Windows cannot read their target,
# or the file they name is gone. That name is this loader's own, retired, so nothing installs it and
# nothing maintains it; a shortcut of that name that still opens a manager file on disk belongs to
# whichever loader put it down and is left to that loader. With nothing handed in it reads the folders
# a manager shortcut can sit in on this machine; a caller can hand folders or the paths a registry
# recorded, which is where a shortcut this loader wrote earlier is found.
function Get-DgmDeadLegacyShortcutPaths([string[]]$Dirs = @(), [string[]]$Records = @()) {
    $candidates = @(foreach ($dir in @($Dirs | Where-Object { $_ })) {
        foreach ($name in @($LegacyGuiShortcutNames)) { (DgmPath $dir $name) }
    }) + @(foreach ($path in @($Records | Where-Object { $_ })) { $path })
    if (@($candidates | Where-Object { $_ }).Count -eq 0) { $candidates = @(Get-DgmManagerShortcutPaths) }
    $out = @()
    foreach ($lnk in @($candidates | Where-Object { $_ })) {
        if (-not (@($LegacyGuiShortcutNames) -contains [IO.Path]::GetFileName($lnk))) { continue }
        $target = Get-DgmShortcutTarget $lnk
        if (-not $target -or -not (Test-Path -LiteralPath $target -PathType Leaf)) { $out += $lnk }
    }
    return $out
}

# What a .lnk opens. '' when there is no such file or Windows cannot read it, which is read as 'not
# this loader's' by the callers below: a shortcut is only this loader's when it opens this loader's
# window.
function Get-DgmShortcutTarget([string]$LnkPath) {
    if (-not $LnkPath -or -not (Test-Path -LiteralPath $LnkPath -PathType Leaf)) { return '' }
    try { return [string](New-Object -ComObject WScript.Shell).CreateShortcut($LnkPath).TargetPath }
    catch { return '' }
}

# Take a file out but say why: the loader's removal says 'deleted', and a file this verb is only
# clearing away because it carries an old name is said as that, so what a person reads back from an
# install matches what the install did.
function Remove-DgmManagerFile([string]$Path, [string]$Action, [switch]$DryRun) {
    $result = Remove-DgmTrackedFile -Path $Path -DryRun:$DryRun
    if ($result.Action -eq 'absent' -or $result.Action -eq 'skip' -or $result.Action -eq 'kept') {
        return $result
    }
    $out = @{ Action = $Action; Path = $result.Path }
    if ($result.Reason) { $out['Reason'] = $result.Reason }
    return $out
}

# One Windows shortcut. WScript.Shell is what writes a .lnk; a folder that will not take one is said
# rather than thrown over, because a missing shortcut costs a convenience and not the install.
function New-DgmShortcut {
    param(
        [string]$Target,
        [string]$LnkPath,
        [string]$Arguments = '',
        [string]$WorkingDir = '',
        [string]$Description = '',
        [switch]$DryRun
    )
    if (-not $Target -or -not $LnkPath) { return @{ Action = 'skip'; Reason = 'no shortcut target' } }
    if ($DryRun) { return @{ Action = 'write-shortcut'; Path = $LnkPath; Target = $Target } }
    # A shortcut that already opens this very file is not rewritten: an install run twice, or a
    # second mod installing onto the same loader, leaves the one shortcut where the player left it.
    if (Test-Path -LiteralPath $LnkPath -PathType Leaf) {
        try {
            $shell = New-Object -ComObject WScript.Shell
            $existing = $shell.CreateShortcut($LnkPath)
            if ($existing.TargetPath -and
                ($existing.TargetPath.ToLowerInvariant() -eq $Target.ToLowerInvariant()) -and
                ([string]$existing.Arguments -eq [string]$Arguments)) {
                return @{ Action = 'shortcut-present'; Path = $LnkPath; Target = $Target }
            }
        } catch { }
    }
    try {
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $LnkPath) | Out-Null
        $shell = New-Object -ComObject WScript.Shell
        $link = $shell.CreateShortcut($LnkPath)
        $link.TargetPath = $Target
        if ($Arguments) { $link.Arguments = $Arguments }
        $link.WorkingDirectory = $(if ($WorkingDir) { $WorkingDir } else { Split-Path -Parent $Target })
        if ($Description) { $link.Description = $Description }
        $link.Save()
        return @{ Action = 'wrote-shortcut'; Path = $LnkPath; Target = $Target }
    } catch {
        return @{ Action = 'failed'; Path = $LnkPath; Reason = $_.Exception.Message }
    }
}

# Which shortcuts open this loader's manager, and which still open the manager under its earlier
# name. The registry's own list is the answer when it is there; without it - a loader adopted from an
# install made before this repo, or a manager put in by hand - the folders Windows names are searched
# for a shortcut that points at this exe. A shortcut to another loader's manager is never named here,
# however it is spelled, because it is not this loader's to touch.
function Get-DgmLoaderGui {
    param(
        [string]$LoaderRoot,
        [AllowNull()][hashtable]$Registry = $null
    )
    if (-not $Registry) { $Registry = Get-DgmModRegistry $LoaderRoot }
    $exe = Get-DgmGuiExePath $LoaderRoot
    $legacyExes = @(Get-DgmLegacyGuiExePaths $LoaderRoot)
    $current = @()
    $retired = @()
    $seen = @()
    $candidates = @()
    if ($Registry -and $Registry.Contains('guiShortcuts')) {
        $candidates += @($Registry['guiShortcuts'] | Where-Object { $_ })
    }
    foreach ($dir in @(Get-DgmDefaultShortcutDirs -Desktop)) {
        foreach ($name in @(@($GuiShortcutName) + $LegacyGuiShortcutNames)) {
            $candidates += (DgmPath $dir $name)
        }
    }
    foreach ($lnk in @($candidates)) {
        if (-not $lnk) { continue }
        if ($seen -contains $lnk.ToLowerInvariant()) { continue }
        $seen += $lnk.ToLowerInvariant()
        $target = Get-DgmShortcutTarget $lnk
        if (-not $target) { continue }
        if ($target.ToLowerInvariant() -eq $exe.ToLowerInvariant()) { $current += $lnk }
        else {
            foreach ($legacy in $legacyExes) {
                if ($target.ToLowerInvariant() -eq $legacy.ToLowerInvariant()) { $retired += $lnk; break }
            }
        }
    }
    $onDisk = if (Test-Path -LiteralPath $exe -PathType Leaf) { 'present' } else { 'absent' }
    $legacyOnDisk = @(foreach ($legacy in $legacyExes) {
        if (Test-Path -LiteralPath $legacy -PathType Leaf) { $legacy }
    })
    return [pscustomobject]@{
        LoaderRoot      = $LoaderRoot
        Exe             = $exe
        OnDisk          = $onDisk
        Installed       = ($onDisk -eq 'present')
        Shortcuts       = @($current)
        LegacyExe       = $(if (@($legacyOnDisk).Count -gt 0) { $legacyOnDisk[0] } else { '' })
        LegacyOnDisk    = $(if (@($legacyOnDisk).Count -gt 0) { 'present' } else { 'absent' })
        LegacyShortcuts = @($retired)
    }
}

# Put the manager where the loader lives and give it its shortcut. The exe is the loader's file, so
# a copy is made into the loader's own folder and the shortcut points at that copy: a mod's payload
# folder can be deleted afterwards without taking the manager with it.
function Install-DgmLoaderGui {
    param(
        [string]$LoaderRoot,
        # the built manager. Empty says put nothing new down but still settle the shortcut, which is
        # what an install onto a loader that already carries one asks for.
        [string]$GuiPath = '',
        [string[]]$ShortcutDirs = @(),
        [switch]$NoDesktop,
        [switch]$DryRun
    )
    $LoaderRoot = Resolve-DgmFullPath $LoaderRoot
    if (Test-DgmReparsePath $LoaderRoot) {
        throw "$LoaderRoot is a link or junction, which the loader will not write into."
    }
    $exe = Get-DgmGuiExePath $LoaderRoot
    $actions = @()
    if ($GuiPath) {
        if (-not (Test-Path -LiteralPath $GuiPath -PathType Leaf)) {
            throw "no mod loader manager to install at $GuiPath"
        }
        if (-not (Test-DgmGuiInstall $GuiPath)) {
            # The launcher without its dll is not a manager: it opens an error, and that error would be
            # the player's first sight of the loader. Said as what to do rather than copied anyway.
            throw "$GuiPath has no $([IO.Path]::GetFileNameWithoutExtension($GuiPath)).dll beside it, which is what the launcher runs. Build the manager with tools\build-gui.ps1 and pin its files with tools\pin-loader.ps1."
        }
        $actions += @{ Action = 'copy-loader-gui'; Path = $exe; Source = (Resolve-DgmFullPath $GuiPath) }
        $sourceSides = @(Get-DgmGuiSupportPaths $GuiPath)
        $targets = @(Get-DgmGuiSupportTargets $exe)
        for ($i = 0; $i -lt $sourceSides.Count; $i++) {
            $actions += @{ Action = 'copy-loader-gui-file'; Path = $targets[$i]; Source = (Resolve-DgmFullPath $sourceSides[$i]) }
        }
        if (-not $DryRun) {
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $exe) | Out-Null
            Copy-Item -LiteralPath $GuiPath -Destination $exe -Force
            for ($i = 0; $i -lt $sourceSides.Count; $i++) {
                Copy-Item -LiteralPath $sourceSides[$i] -Destination $targets[$i] -Force
            }
        }
    } elseif (Test-DgmGuiInstall $exe) {
        $actions += @{ Action = 'loader-gui-present'; Path = $exe }
    } elseif (Test-Path -LiteralPath $exe -PathType Leaf) {
        # The launcher is here and its dll is not: nothing opens, so no shortcut is written to it.
        $actions += @{ Action = 'no-loader-gui'; Path = $exe; Reason = "$(Split-Path -Leaf $exe) is here without its own dll beside it, so it opens nothing" }
        return [pscustomobject]@{
            LoaderRoot = $LoaderRoot
            Exe        = $exe
            Shortcuts  = @()
            Actions    = $actions
        }
    } else {
        # No manager to install and none on disk: say so, and write no shortcut. A shortcut to a
        # window that is not there is worse than no shortcut, and it would be left in the player's
        # Start Menu naming a folder that may not even exist.
        $actions += @{ Action = 'no-loader-gui'; Path = $exe; Reason = 'nothing was handed over to install' }
        return [pscustomobject]@{
            LoaderRoot = $LoaderRoot
            Exe        = $exe
            Shortcuts  = @()
            Actions    = $actions
        }
    }

    # The window this loader installed under its earlier name, and the shortcut that opened it, go now:
    # a Start Menu holding 'Disc Golf Masters Mod Loader' beside 'Disc Golf Masters Mod Manager', one of
    # them opening a file nothing installs any more, reads to a player as two tools that disagree.
    $before = @(Get-DgmLoaderGui -LoaderRoot $LoaderRoot)
    if ($before.LegacyOnDisk -eq 'present') {
        foreach ($side in @((@($before.LegacyExe) + @(Get-DgmGuiSupportPaths $before.LegacyExe)))) {
            $actions += Remove-DgmManagerFile -Path $side -Action 'remove-old-manager' -DryRun:$DryRun
        }
    }
    foreach ($lnk in @($before.LegacyShortcuts)) {
        if (-not $lnk) { continue }
        $actions += Remove-DgmManagerFile -Path $lnk -Action 'remove-old-shortcut' -DryRun:$DryRun
    }

    # A shortcut in a real Start Menu or on the Desktop that opens a manager under this machine's temp
    # folder is a leftover of a scratch run: it opens a folder that is gone, or going, and nothing
    # installs it any more. Only a real install clears it - a fixture must not reach into a person's
    # menu either way - and only where the target really is under the temp folder, so a shortcut aimed
    # at any real loader, this loader's or another's, is left exactly where it stands.
    if (-not (Test-DgmScratchPath $LoaderRoot)) {
        foreach ($lnk in @(Get-DgmStrayShortcutPaths)) {
            $actions += Remove-DgmManagerFile -Path $lnk -Action 'remove-stray-shortcut' -DryRun:$DryRun
        }
        # A shortcut this loader recorded under the old name is its own to clear even where that name
        # is not read by folder - a setup program writes its own group, not this loader's.
        $registryNow = Get-DgmModRegistry $LoaderRoot
        $recorded = if ($registryNow -and $registryNow.Contains('guiShortcuts')) {
            @(foreach ($p in @($registryNow['guiShortcuts'] | Where-Object { $_ })) { $p })
        } else { @() }
        foreach ($lnk in @(Get-DgmDeadLegacyShortcutPaths -Records (@(Get-DgmManagerShortcutPaths) + $recorded))) {
            $actions += Remove-DgmManagerFile -Path $lnk -Action 'remove-old-shortcut' -DryRun:$DryRun
        }
    }

    $dirs = @($ShortcutDirs | Where-Object { $_ })
    if (@($dirs).Count -eq 0) {
        # Nothing was named to write into. Keep the shortcuts this loader already has - a second mod
        # installing over the same loader must not move them or leave a stale pair behind - and write
        # the Windows ones only when the manager has none at all, which is the loader installed before
        # this window existed, or under its earlier name, and whose player has no way to open it.
        # PowerShell gives nothing back for a property that holds an empty array, so this reads the
        # window's record into a name first and only then wraps it: `@(Get-DgmLoaderGui ...).Shortcuts`
        # is $null rather than an empty list, and @($null) counts as one shortcut that is no path.
        $guiNow = Get-DgmLoaderGui -LoaderRoot $LoaderRoot
        $already = @($guiNow.Shortcuts | Where-Object { $_ })
        if (@($already).Count -gt 0) {
            $actions += @{ Action = 'shortcuts-present'; Path = (@($already) -join ', ') }
            return [pscustomobject]@{
                LoaderRoot = $LoaderRoot
                Exe        = $exe
                Shortcuts  = $already
                Actions    = $actions
            }
        }
        $dirs = @(Get-DgmDefaultShortcutDirs -Desktop:(-not $NoDesktop))
    }

    # A fixture's loader takes no shortcut in a person's shell folders, whether those folders were
    # named by the caller or left to Windows: the manager such a shortcut opens is under the temp
    # folder, and the run deletes it. Scratch folders the caller named are its own business and are
    # written to, which is what the tests read.
    if (Test-DgmScratchPath $LoaderRoot) {
        $kept = @()
        foreach ($dir in @($dirs)) {
            if (Test-DgmShellFolder $dir) {
                $actions += @{ Action = 'skip-shortcut'; Path = (Resolve-DgmFullPath $dir); Reason = (
                    "$LoaderRoot sits under this machine's temp folder, so it is a fixture rather " +
                    "than a player's install; $dir is a real Start Menu or Desktop folder and is " +
                    'left alone. Name a scratch folder to write a shortcut for this fixture.') }
            } else {
                $kept += $dir
            }
        }
        $dirs = @($kept)
        if (@($dirs).Count -eq 0) {
            return [pscustomobject]@{
                LoaderRoot = $LoaderRoot
                Exe        = $exe
                Shortcuts  = @()
                Actions    = $actions
            }
        }
    }

    $shortcuts = @()
    foreach ($dir in $dirs) {
        $lnk = DgmPath (Resolve-DgmFullPath $dir) $GuiShortcutName
        $target = $(if (Test-DgmGuiInstall $exe) { $exe } elseif ($GuiPath) { (Resolve-DgmFullPath $GuiPath) } else { $exe })
        $actions += New-DgmShortcut -Target $target -LnkPath $lnk `
            -Description 'Install, switch and uninstall the Disc Golf Masters mods' -DryRun:$DryRun
        if ($lnk) { $shortcuts += $lnk }
    }
    return [pscustomobject]@{
        LoaderRoot = $LoaderRoot
        Exe        = $exe
        Shortcuts  = @($shortcuts)
        Actions    = $actions
    }
}

# Say on the registry which file and which shortcuts are the loader's manager, so the loader's own
# removal can take them out again without hunting for them.
function Set-DgmLoaderGuiRecord {
    param(
        [string]$LoaderRoot,
        [hashtable]$Registry,
        [string]$Exe = '',
        [string[]]$Shortcuts = @(),
        [switch]$DryRun
    )
    if (-not $Registry) { return @{ Action = 'skip'; Reason = 'no registry to record on' } }
    if ($Exe) { $Registry['guiPath'] = $Exe }
    $kept = @($Shortcuts | Where-Object { $_ })
    if (@($kept).Count -gt 0) { $Registry['guiShortcuts'] = @($kept) }
    return Set-DgmModRegistry -LoaderRoot $LoaderRoot -Registry $Registry -DryRun:$DryRun
}

# Take the manager out: its exe and the shortcuts it recorded. Called by Remove-DgmLoader, which is
# the only place the loader goes; a mod's uninstall never touches it, because the other mod still
# needs it.
function Remove-DgmLoaderGui {
    param(
        [string]$LoaderRoot,
        [hashtable]$Registry = $null,
        # leave the keys in the file when the caller is about to delete the file itself, which is
        # what Remove-DgmLoader does; writing them back would only rewrite a record about to go
        [switch]$WriteRegistry,
        [switch]$DryRun
    )
    if (-not $Registry) { $Registry = Get-DgmModRegistry $LoaderRoot }
    $gui = Get-DgmLoaderGui -LoaderRoot $LoaderRoot -Registry $Registry
    $actions = @()
    foreach ($lnk in @(@($gui.Shortcuts) + @($gui.LegacyShortcuts))) {
        if (-not $lnk) { continue }
        $actions += Remove-DgmTrackedFile -Path $lnk -DryRun:$DryRun
    }
    $actions += Remove-DgmTrackedFile -Path $gui.Exe -DryRun:$DryRun
    # The app's own files beside the launcher go with it: `Remove-DgmLoader` ends by taking the loader's
    # folder out only once it is empty, and a dll left in it would keep the folder standing.
    foreach ($side in @(Get-DgmGuiSupportPaths $gui.Exe)) {
        $actions += Remove-DgmTrackedFile -Path $side -DryRun:$DryRun
    }
    # And the manager under its earlier name goes with it, by the same rule: a dll left in the loader's
    # own folder keeps that folder standing after the last mod is gone, which reads as a loader that
    # would not leave.
    if ($gui.LegacyOnDisk -eq 'present') {
        foreach ($side in @((@($gui.LegacyExe) + @(Get-DgmGuiSupportPaths $gui.LegacyExe)))) {
            $actions += Remove-DgmTrackedFile -Path $side -DryRun:$DryRun
        }
    }
    $cleared = $false
    if ($Registry) {
        foreach ($key in @('guiPath', 'guiShortcuts')) {
            if ($Registry.Contains($key)) { $Registry.Remove($key); $cleared = $true }
        }
        if ($cleared -and $WriteRegistry) {
            $actions += Set-DgmModRegistry -LoaderRoot $LoaderRoot -Registry $Registry -DryRun:$DryRun
        }
    }
    return [pscustomobject]@{
        Exe       = $gui.Exe
        Shortcuts = @($gui.Shortcuts)
        Actions   = $actions
        Cleared   = $cleared
    }
}

# ---- taking over an install made before this repo ----------------------------------------------

# What adoption answers, without changing anything: the loader root an existing ini points at,
# whether that ini is one the loader adopts, and which plugin dlls are already loading through it.
function Get-DgmAdoptionPlan {
    param([string]$GameDir, [string]$LoaderRoot = '')

    $state = Get-DgmGameFolderState -GameDir $GameDir -LoaderRoot $LoaderRoot
    $root = if ($LoaderRoot) { $LoaderRoot } elseif ($state.LoaderRoot) { $state.LoaderRoot }
           elseif (Test-Path -LiteralPath (DgmPath $GameDir $CoreDllTail)) { $GameDir } else { $null }
    $dlls = @(Get-DgmPluginDlls -LoaderRoot $root)
    $registry = if ($root) { Get-DgmModRegistry $root } else { $null }
    return [pscustomobject]@{
        GameDir    = $GameDir
        LoaderRoot = $root
        IniOwnership = $state.IniOwnership
        IniMarker  = $state.IniMarker
        Adopted    = ($state.IniOwnership -eq 'adopted')
        Foreign    = ($state.IniOwnership -eq 'foreign')
        PluginDlls = $dlls
        Registry   = $registry
        Registered = @(Get-DgmRegistryMods $registry | ForEach-Object { if ($_ -is [hashtable]) { $_['id'] } else { $_.id } })
        Unregistered = @(foreach ($d in $dlls) {
            $seen = $false
            foreach ($m in @(Get-DgmRegistryMods $registry)) {
                if ($m -is [hashtable] -and $m.Contains('pluginPath') -and
                    ($m['pluginPath'] -eq $d.Path)) { $seen = $true; break }
            }
            if (-not $seen) { $d.Path }
        })
    }
}

# Register what already loads here, then rewrite the ini as the loader's own. Nothing is copied,
# moved or deleted: the paths in the ini are kept, a backup of the file it replaces is kept, and
# every plugin found here becomes a record a mod can switch off and on.
# The plugin dll names that name a mod, for an install made before this repo existed. One source of
# truth: a mod that knows more about its own dll (its version, the files it owns) merges its entry
# over this one rather than replacing it.
function Get-DgmKnownMods {
    # The two mods this loader is written for. What belongs to each is named here so an adopt of an
    # install made before the loader repo existed records it: the dll uninstall would remove, and the
    # data no uninstall may remove. The tails are read against the loader root, which an adopt knows
    # and a mod repo does not have to.
    return @{
        'techdiscinput.il2cpp' = @{
            id   = 'techdiscmod'
            name = 'TechDiscMod'
            keep = @('BepInEx\config\com.techdisc.input.cfg', 'BepInEx\LogOutput.log')
        }
        'customcourseloader' = @{
            id   = 'coursestudio'
            name = 'Course Studio'
            # 2.2 GB of imported map bundles, the player's courses and the editor: a player's own
            # things, never this loader's to delete.
            keep = @('BepInEx\plugins\CustomCourseLoader\Courses',
                     'BepInEx\plugins\CustomCourseLoader\Maps',
                     'BepInEx\plugins\CustomCourseLoader\CourseEditor')
        }
    }
}

function Merge-DgmKnownMods([hashtable]$Over) {
    $known = Get-DgmKnownMods
    foreach ($key in @($Over.Keys)) {
        $normalized = $key.ToLowerInvariant()
        if ($normalized.EndsWith('.dll')) { $normalized = $normalized.Substring(0, $normalized.Length - 4) }
        if (-not $known.ContainsKey($normalized)) { $known[$normalized] = @{} }
        foreach ($field in @($Over[$key].Keys)) { $known[$normalized][$field] = $Over[$key][$field] }
    }
    return $known
}

function Initialize-DgmLoaderAdoption {
    param(
        [string]$GameDir,
        [string]$LoaderRoot = '',
        [string]$BroughtInBy = '',
        # plugin dll name -> mod record, for the dlls a repo knows the names of
        [hashtable]$KnownMods = @{},
        [string]$SourceShim = '',
        [switch]$DryRun
    )
    $plan = Get-DgmAdoptionPlan -GameDir $GameDir -LoaderRoot $LoaderRoot
    if (-not $plan.LoaderRoot) { throw "Nothing says where the loader for $GameDir is: no doorstop_config.ini pointing at one, and no BepInEx in the game folder." }
    if ($plan.Foreign) { throw "$(DgmPath $GameDir $IniName) carries a marker the loader does not know, so it is another mod framework's and adoption refuses it." }
    if (Test-DgmGameRunning) { throw 'Disc Golf Masters is running; the loader cannot be rewritten under it.' }

    $root = $plan.LoaderRoot
    $registry = $plan.Registry
    if (-not $registry) { $registry = New-DgmModRegistry -GameDir $GameDir -LoaderRoot $root -LoaderOwner $BroughtInBy }
    $registry['gameDir'] = $GameDir
    $registry['loaderRoot'] = $root
    $registry['pluginDir'] = DgmPath $root 'BepInEx\plugins'
    $registry['adopted'] = $true

    $knownMods = Merge-DgmKnownMods $KnownMods
    $added = @()
    $refreshed = @()
    foreach ($dll in $plan.PluginDlls) {
        $key = $dll.Plugin.ToLowerInvariant()
        if ($key.EndsWith('.dll')) { $key = $key.Substring(0, $key.Length - 4) }
        $known = if ($knownMods.ContainsKey($key)) { $knownMods[$key] } else { $null }
        $id = if ($known) { $known['id'] } else { $key }
        $existing = Get-DgmRegistryMod $registry $id
        if ($existing) {
            # A record that was written before this dll carried a version, or by an adopt that could
            # not read one, is filled in here: status and the panel show a version, and an adopt that
            # is run again after a rebuild is the natural moment to say what is installed.
            if (-not $existing.Contains('version') -or (-not $existing['version']) -and $dll.Version) {
                $existing['version'] = $dll.Version
                $refreshed += $id
            }
            # The same for data: a record that names nothing it must keep is a record an uninstall
            # would read as "remove everything under this plugin's folder".
            if ((-not $existing.Contains('keep')) -or (@($existing['keep']).Count -eq 0)) {
                if ($known -and $known.Contains('keep')) {
                    $existing['keep'] = @($(foreach ($tail in @($known['keep'])) { DgmPath $root $tail }))
                    if (-not ($refreshed -contains $id)) { $refreshed += $id }
                }
            }
            # A record whose plugin is not where it says is a record no switch, no status and no
            # uninstall can act on: one build run wrote this machine's Course Studio record with a
            # plugin path under a temporary folder, and the dll that actually loads sat beside it with
            # no record. Adoption is the moment the disk is the truth, so the record moves onto the dll
            # this loader loads - by name, because a record that names a different file of the same
            # name is the same mistake.
            $recorded = [string]$existing['pluginPath']
            if ($recorded -and (-not (Test-Path -LiteralPath $recorded)) -and
                (-not (Test-Path -LiteralPath ($recorded + '.disabled')))) {
                $leaf = [System.IO.Path]::GetFileName($recorded)
                $found = @(foreach ($d in $plan.PluginDlls) {
                    $name = [System.IO.Path]::GetFileName($d.Path)
                    if ($name.ToLowerInvariant().EndsWith('.disabled')) {
                        $name = $name.Substring(0, $name.Length - '.disabled'.Length)
                    }
                    if ($name.ToLowerInvariant() -eq $leaf.ToLowerInvariant()) { $d }
                }) | Select-Object -First 1
                if ($found) {
                    $livePath = $(if ($found.Disabled) {
                        $found.Path.Substring(0, $found.Path.Length - '.disabled'.Length) } else { $found.Path })
                    $existing['pluginPath'] = $livePath
                    $existing['enabled'] = (-not $found.Disabled)
                    $existing['files'] = @($(foreach ($f in @($existing['files'])) {
                        if (([System.IO.Path]::GetFileName($f)).ToLowerInvariant() -eq $leaf.ToLowerInvariant()) {
                            $livePath
                        } else { $f }
                    }) | Select-Object -Unique)
                    if (-not ($refreshed -contains $id)) { $refreshed += $id }
                }
            }
            continue
        }
        $record = [ordered]@{
            id          = $id
            name        = $(if ($known -and $known.Contains('name')) { $known['name'] } else { $dll.Plugin })
            version     = $(if ($known -and $known.Contains('version') -and $known['version']) { $known['version'] }
                            else { $dll.Version })
            pluginPath  = $(if ($dll.Disabled) { $dll.Path.Substring(0, $dll.Path.Length - '.disabled'.Length) } else { $dll.Path })
            enabled     = (-not $dll.Disabled)
            installedAt = (Get-Date).ToString('yyyy-MM-ddTHH:mm:ss')
            installer   = 'adopted'
            recordFile  = $(if ($known -and $known.Contains('recordFile')) { $known['recordFile'] } else { '' })
            files       = @($(if ($known -and $known.Contains('files')) { @($known['files']) } else { @($dll.Path) }))
            keep        = @($(if ($known -and $known.Contains('keep')) {
                            foreach ($tail in @($known['keep'])) { DgmPath $root $tail }
                         } else { @() }))
        }
        $mods = New-Object System.Collections.ArrayList
        foreach ($m in (Get-DgmRegistryMods $registry)) { [void]$mods.Add($m) }
        [void]$mods.Add($record)
        $registry['mods'] = @($mods)
        $added += $id
    }
    Set-DgmModRegistry -LoaderRoot $root -Registry $registry -DryRun:$DryRun | Out-Null

    $switch = $null
    if ($plan.IniOwnership -eq 'adopted') {
        $switch = Write-DgmLoaderSwitch -GameDir $GameDir -LoaderRoot $root -BroughtInBy $BroughtInBy `
            -Note $(if ($plan.IniMarker) { "adopted from an install made before the mod loader repo existed; that install wrote: $($plan.IniMarker)" }
                    else { 'adopted from an install made before the mod loader repo existed' }) `
            -SourceShim $SourceShim -DryRun:$DryRun
    }
    # An external loader keeps its own copy of the shim beside its BepInEx, the same rule install
    # keeps: it is what a later install or a re-adopt has to put back in the game folder when Steam's
    # verify replaced the game's own winhttp.dll. An adopt that only rewrote the ini left an adopted
    # loader without it, and the mod's setup program then had no shim to carry.
    $rootShim = DgmPath $root $ShimName
    if (($root -ne $GameDir) -and (-not (Test-Path -LiteralPath $rootShim -PathType Leaf))) {
        $rootShimSource = if ($SourceShim -and (Test-Path -LiteralPath $SourceShim -PathType Leaf)) { $SourceShim }
                         elseif (Test-Path -LiteralPath (DgmPath $GameDir $ShimName) -PathType Leaf) { DgmPath $GameDir $ShimName }
                         else { '' }
        if ($rootShimSource) {
            if (-not $DryRun) { Copy-Item -LiteralPath $rootShimSource -Destination $rootShim -Force }
            $switch = @($switch) + @{ Action = 'copy-loader-shim'; Path = $rootShim; Source = $rootShimSource }
        }
    }
    return [pscustomobject]@{
        LoaderRoot = $root
        Added      = $added
        Refreshed  = $refreshed
        Registry   = $registry
        Switch     = $switch
    }
}

# ---- what a person sees ------------------------------------------------------------------------

# Everything R5 asks for in one object: the game folder and what is in it, the loader root and who
# brought it in, every mod with its version and enabled state, where plugins load from, the plugin
# dlls that no record names (a mod installed by hand, or a record that was lost), and what each
# mod's uninstall would remove.
function Get-DgmLoaderStatus {
    param([string]$GameDir, [string]$LoaderRoot = '')

    $state = Get-DgmGameFolderState -GameDir $GameDir -LoaderRoot $LoaderRoot
    $root = Resolve-DgmLoaderRoot -GameDir $GameDir -Requested $LoaderRoot
    $registry = if ($root) { Get-DgmModRegistry $root } else { $null }
    $mods = @(foreach ($m in (Get-DgmRegistryMods $registry)) {
        if ($m -isnot [hashtable]) { continue }
        $plugin = if ($m.Contains('pluginPath')) { $m['pluginPath'] } else { $null }
        [pscustomobject]@{
            Id       = if ($m.Contains('id')) { $m['id'] } else { '' }
            Name     = if ($m.Contains('name')) { $m['name'] } else { '' }
            Version  = if ($m.Contains('version')) { $m['version'] } else { '' }
            Enabled  = $(if ($m.Contains('enabled')) { [bool]$m['enabled'] } else { $true })
            Plugin   = $plugin
            # the state on disk, read rather than trusted: a record can say enabled and the file
            # can be renamed aside, and it is the file that decides what loads
            OnDisk   = $(if (-not $plugin) { 'none' }
                        elseif (Test-Path -LiteralPath $plugin) { 'present' }
                        elseif (Test-Path -LiteralPath ($plugin + '.disabled')) { 'disabled' }
                        else { 'missing' })
            Installer = if ($m.Contains('installer')) { $m['installer'] } else { '' }
            ControlPanel = if ($m.Contains('controlPanel')) { $m['controlPanel'] } else { '' }
            # the mod's own control panel, as it stands: the manager's button for a mod runs it when
            # it is there, and says nothing about it when the mod that wrote it is gone
            PanelOnDisk = $(if ($m.Contains('controlPanel') -and $m['controlPanel']) {
                            Test-Path -LiteralPath $m['controlPanel'] -PathType Leaf } else { $false })
            Files    = @($(if ($m.Contains('files')) { @($m['files']) } else { @() }))
            Keep     = @($(if ($m.Contains('keep')) { @($m['keep']) } else { @() }))
        }
    })
    # What each mod left in the loader so it can be put back without its setup program. An offer out-
    # lives its mod's uninstall - that is what makes 'install this mod' mean something for the mod that
    # is not installed - and goes with the loader itself.
    $offers = @(foreach ($o in (Get-DgmModOffers $registry)) {
        $entries = @(Get-DgmOfferEntries $o)
        [pscustomobject]@{
            Id           = if ($o.Contains('id')) { $o['id'] } else { '' }
            Name         = if ($o.Contains('name')) { $o['name'] } else { '' }
            Version      = if ($o.Contains('version')) { $o['version'] } else { '' }
            PluginDest   = $(if ($o.Contains('pluginDest')) { DgmPath $root $o['pluginDest'] } else { '' })
            PayloadCount = @($entries).Count
            PayloadReady = (Test-DgmOfferComplete $o)
            ControlPanel = if ($o.Contains('controlPanel')) { $o['controlPanel'] } else { '' }
            PanelOnDisk  = $(if ($o.Contains('controlPanel') -and $o['controlPanel']) {
                            Test-Path -LiteralPath $o['controlPanel'] -PathType Leaf } else { $false })
            Setup        = if ($o.Contains('setup')) { $o['setup'] } else { '' }
            SetupOnDisk  = $(if ($o.Contains('setup') -and $o['setup']) {
                            Test-Path -LiteralPath $o['setup'] -PathType Leaf } else { $false })
        }
    })
    $dlls = @(Get-DgmPluginDlls -LoaderRoot $root)
    $guiState = $(if ($root) { Get-DgmLoaderGui -LoaderRoot $root -Registry $registry } else { $null })
    $registryPath = if ($root) { Get-DgmRegistryPath $root } else { $null }
    $registryPresent = $(if ($registryPath) { Test-Path -LiteralPath $registryPath } else { $false })
    $named = @($mods | ForEach-Object { $_.Plugin })
    $unrecorded = @(foreach ($d in $dlls) {
        $live = if ($d.Disabled) { $d.Path.Substring(0, $d.Path.Length - '.disabled'.Length) } else { $d.Path }
        if ($named -notcontains $live) { $d }
    })

    return [pscustomobject]@{
        GameDir      = $GameDir
        GameIsIl2Cpp = Test-DgmIl2Cpp $GameDir
        IniPath      = $state.IniPath
        IniPresent   = $state.IniPresent
        IniOwnership = $state.IniOwnership
        ShimPath     = $state.ShimPath
        ShimPresent  = $state.ShimPresent
        ShimContent  = $state.ShimContent
        ShimClaim    = $state.ShimClaim
        LoaderRoot   = $root
        LoaderUsable = Test-DgmLoaderRoot $root
        LoaderOwner  = $(if ($registry -and $registry.Contains('loaderOwner')) { $registry['loaderOwner'] } else { '' })
        Adopted      = $(if ($registry -and $registry.Contains('adopted')) { [bool]$registry['adopted'] } else { $false })
        LoaderVersion = $(if ($registry -and $registry.Contains('loaderVersion')) { $registry['loaderVersion'] } else { '' })
        PluginDir    = if ($root) { DgmPath $root 'BepInEx\plugins' } else { $null }
        Mods         = $mods
        Offers       = $offers
        PluginDlls   = $dlls
        Unrecorded   = $unrecorded
        RegistryPath = $registryPath
        RegistryPresent = $registryPresent
        GameRunning  = Test-DgmGameRunning
        # the loader's own manager: the window a player opens, and the shortcuts that open it
        GuiExe       = $(if ($guiState) { $guiState.Exe } else { '' })
        GuiInstalled = $(if ($guiState) { $guiState.Installed } else { $false })
        GuiShortcuts = $(if ($guiState) { @($guiState.Shortcuts) } else { @() })
    }
}
