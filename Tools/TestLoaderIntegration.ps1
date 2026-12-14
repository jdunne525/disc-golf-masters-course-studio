# TestLoaderIntegration.ps1 - Course Studio's fixture checks for the shared mod loader.
#
#   powershell -File Tools\TestLoaderIntegration.ps1 [-Scratch <dir>] [-Keep]
#
# A scratch game folder and a scratch loader package stand in for the machine, so the loader's
# promises can be checked without touching a real install: whichever mod installs first brings the
# loader, the second adds only its own plugin, each mod enables, disables and uninstalls on its own,
# the loader survives until the last mod is gone, the game folder's ini always carries
# enabled = true and ignore_disable_switch = true, an ini from another framework is refused, an
# install made before the loader existed is adopted, and the courses and imported maps are never
# deleted. The layout follows the machine: an external loader folder, the two game-folder files in
# the game.
#
# == N passed, M failed == at the end; exit 1 when anything failed.

[CmdletBinding()]
param(
    [string]$Scratch = '',
    [switch]$Keep
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
# Get-FileHash is missing from some Windows PowerShell installs (this machine's among them); the shim
# defines it only when the cmdlet is absent, which is how the manager's hash is read here.
$hashShim = Join-Path $PSScriptRoot 'FileHashShim.ps1'
if (Test-Path -LiteralPath $hashShim -PathType Leaf) { . $hashShim }
$script:pass = 0
$script:fail = 0

function Say([string]$Text) { Write-Host $Text }
function Check {
    param([string]$Name, $Ok)
    $isOk = if ($Ok -is [bool]) { $Ok } elseif ($Ok -eq $null) { $false }
           elseif ($Ok -is [string]) { $Ok.Length -gt 0 } else { [bool]$Ok }
    if ($isOk) { $script:pass++; Say "  ok   $Name" } else { $script:fail++; Say "  FAIL $Name" }
}

function Read-Text([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return '' }
    [System.IO.File]::ReadAllText($Path)
}

function Write-File([string]$Path, [string]$Text) {
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Path) | Out-Null
    Set-Content -LiteralPath $Path -Value $Text -Encoding ASCII
}

function New-GameFolder([string]$Dir) {
    New-Item -ItemType Directory -Force -Path $Dir | Out-Null
    Set-Content -LiteralPath (Join-Path $Dir 'Disc Golf Masters.exe') -Value 'scratch' -Encoding ASCII
    Set-Content -LiteralPath (Join-Path $Dir 'GameAssembly.dll') -Value 'scratch' -Encoding ASCII
    $Dir
}

# A loader package shaped like the loader repo's own files: IL2CPP core, coreclr runtime and a shim
# carrying doorstop's strings, which is how the loader tells its shim from some other dll.
function New-LoaderPackage([string]$Dir) {
    Write-File (Join-Path $Dir 'BepInEx\core\BepInEx.Unity.IL2CPP.dll') 'core'
    Write-File (Join-Path $Dir 'BepInEx\core\0Harmony.dll') 'harmony'
    Write-File (Join-Path $Dir 'dotnet\coreclr.dll') 'runtime'
    Write-File (Join-Path $Dir 'dotnet\System.Private.CoreLib.dll') 'corlib'
    [System.IO.File]::WriteAllBytes((Join-Path $Dir 'winhttp.dll'),
        [System.Text.Encoding]::ASCII.GetBytes('PE stub Doorstop.Entrypoint:Start hands the process to doorstop.dll'))
    $Dir
}

# A Course Studio release folder: the loader package plus the plugin, the editor, and one course
# that is the person's own content.
function New-CourseStudioPackage([string]$Dir) {
    New-LoaderPackage $Dir | Out-Null
    $plugin = Join-Path $Dir 'BepInEx\plugins\CustomCourseLoader'
    Write-File (Join-Path $plugin 'CustomCourseLoader.dll') 'plugin'
    Write-File (Join-Path $plugin 'CourseEditor\index.html') 'editor'
    Write-File (Join-Path $plugin 'Courses\SampleMeadowNine.json') 'sample course'
    Write-File (Join-Path $Dir 'package-manifest.json') '{"pluginVersion":"9.9.9"}'
    $Dir
}

function Run-Loader {
    param([string[]]$Arguments)
    $cli = Join-Path $PSScriptRoot 'Loader.ps1'
    # The arguments of every verb run are written beside the scratch folders: a verb that answers with
    # a parameter-binding message rather than a check failure is otherwise invisible, because PowerShell
    # puts the child's stderr into its own error text and cuts the message off.
    $call = ('{0} {1}' -f $cli, (@($Arguments) -join ' '))
    if (-not $callLog) { $script:callLog = Join-Path $scratch 'loader-calls.log' }
    Add-Content -LiteralPath $callLog -Value $call -Encoding ASCII
    $out = (& powershell.exe -NoProfile -ExecutionPolicy Bypass -File $cli @Arguments 2>&1 |
        ForEach-Object { "$_" }) -join "`n"
    [pscustomobject]@{ Text = $out; Code = $LASTEXITCODE }
}

$scratch = if ($Scratch) { $Scratch } else { Join-Path ([IO.Path]::GetTempPath()) ('DgmLoaderIntegration-' + [guid]::NewGuid().ToString('N')) }
New-Item -ItemType Directory -Force -Path $scratch | Out-Null
$module = Join-Path $repoRoot 'vendor\mod-loader\ModLoader.ps1'
. $module

# The mod loader's manager writes Windows shortcuts, and a fixture must not put them in the real
# Start Menu or on the real Desktop: every install here names a scratch folder instead.
$shellDir = Join-Path $scratch 'shell'
$shellDryDir = Join-Path $scratch 'shell-dry'
$shellAdoptDir = Join-Path $scratch 'shell-adopt'
$guiShortcutName = 'Disc Golf Masters Mod Manager.lnk'

Say 'Course Studio loader fixtures'

# ---------------------------------------------------------------- the scripts parse
Say '- the loader library and the tools read as PowerShell'
foreach ($file in @('vendor\mod-loader\ModLoader.ps1', 'Tools\Loader.ps1', 'Tools\Resolve-LoaderRoot.ps1',
                    'Tools\TestInteropCompatibility.ps1', 'build.ps1', 'Setup-CourseStudio.ps1',
                    'Install-CourseStudio.ps1')) {
    $path = Join-Path $repoRoot $file
    $tokens = $null; $errors = $null
    [System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$errors) | Out-Null
    Check "and $file parses" (@($errors).Count -eq 0)
    if (@($errors).Count -gt 0) { Say ("       {0}" -f $errors[0].Message) }
}

# ---------------------------------------------------------------- Course Studio first (A9)
Say '- Course Studio installs onto a game with no loader, and brings the loader with it'
$game = New-GameFolder (Join-Path $scratch 'order\game')
$root = Join-Path $scratch 'order\loader'
$package = New-CourseStudioPackage (Join-Path $scratch 'order\package')
$ini = Join-Path $game 'doorstop_config.ini'
$courseDll = Join-Path $root 'BepInEx\plugins\CustomCourseLoader\CustomCourseLoader.dll'
# This mod's own editor and setup program, as a player's machine has them. The manager runs the
# first and names the second; neither is read by the manager.
$editorCmd = Join-Path $scratch 'installed\CourseStudioEditor.cmd'
$setupExe = Join-Path $scratch 'Course-Studio-Setup.exe'
Write-File $editorCmd 'editor'
Write-File $setupExe 'setup'

$run = Run-Loader @('-Verb', 'install', '-SkipRecord', '-GameRoot', $game, '-LoaderRoot', $root, '-SourceDir', $package, '-ShortcutDir', $shellDir, '-ControlPanel', $editorCmd, '-Setup', $setupExe)
$iniText = Read-Text $ini
Check 'and the command reported success' ($run.Code -eq 0)
Check 'and the game folder got a doorstop configuration' (Test-Path -LiteralPath $ini -PathType Leaf)
Check 'and it carries the loader marker' ($iniText -match [regex]::Escape($LoaderMarker))
Check 'and it says enabled = true' ($iniText -match '(?m)^enabled\s*=\s*true\s*$')
Check 'and it says ignore_disable_switch = true' ($iniText -match '(?m)^ignore_disable_switch\s*=\s*true\s*$')
Check 'and the ini points into the loader folder, not the game folder' ($iniText -match [regex]::Escape((Join-Path $root 'BepInEx\core\BepInEx.Unity.IL2CPP.dll')))
Check 'and the shim is in the game folder' (Test-Path -LiteralPath (Join-Path $game 'winhttp.dll') -PathType Leaf)
Check 'and the loader core and runtime are in the loader folder' ((Test-Path -LiteralPath (Join-Path $root 'BepInEx\core\BepInEx.Unity.IL2CPP.dll') -PathType Leaf) -and (Test-Path -LiteralPath (Join-Path $root 'dotnet\coreclr.dll') -PathType Leaf))
Check 'and the plugin sits in a folder of its own' (Test-Path -LiteralPath $courseDll -PathType Leaf)
Check 'and the editor came with it' (Test-Path -LiteralPath (Join-Path $root 'BepInEx\plugins\CustomCourseLoader\CourseEditor\index.html') -PathType Leaf)
Check 'and the registry records Course Studio at the version it shipped' (@(Get-DgmRegistryMods (Get-DgmModRegistry $root) | Where-Object { $_['id'] -eq 'coursestudio' })[0]['version'] -eq '9.9.9')

# The manager is the loader's window, and this install is what puts it down: whoever installs first
# brings it, so there is no loader to install on its own and nothing to run afterwards.
$guiExe = Join-Path $root 'loader\DiscGolfMastersModManager.exe'
$guiLnk = Join-Path $shellDir $guiShortcutName
Check 'and the mod loader's manager is installed at the loader' (Test-Path -LiteralPath $guiExe -PathType Leaf)
Check 'and the loader's own command line is installed beside it' (Test-Path -LiteralPath (Join-Path $root 'loader\loader.ps1') -PathType Leaf)
Check 'and the manager is the copy this repo pinned' `
    ((Get-FileHash -LiteralPath $guiExe -Algorithm SHA256).Hash -eq
     (Get-FileHash -LiteralPath (Join-Path $repoRoot 'vendor\mod-loader\DiscGolfMastersModManager.exe') -Algorithm SHA256).Hash)
Check 'and the manager has a Windows shortcut' (Test-Path -LiteralPath $guiLnk -PathType Leaf)
$lnkTarget = ''
try { $lnkTarget = (New-Object -ComObject WScript.Shell).CreateShortcut($guiLnk).TargetPath } catch { }
Check 'and that shortcut opens the manager at the loader' ($lnkTarget -eq $guiExe)
$registryOrder = Get-DgmModRegistry $root
Check 'and the registry records the manager with the loader, not with this mod' ($registryOrder['guiPath'] -eq $guiExe)
Check 'and it records the shortcut, so a removal finds it' (@($registryOrder['guiShortcuts']) -contains $guiLnk)
$statusGui = Get-DgmLoaderStatus -GameDir $game -LoaderRoot $root
Check 'and status names the manager a player can open' (`
    ((Get-DgmLoaderGui -LoaderRoot $root).Installed) -and
    (@(Get-DgmLoaderGui -LoaderRoot $root).Shortcuts -contains $guiLnk))

# What this mod left in the loader, which is what makes it installable after it is gone: a copy of
# its own files, where they go, and the names of its editor and its setup program. The manager runs
# the editor; it never reads it.
Say '- this mod leaves a copy of itself in the loader, and names its own editor'
$offer = Get-DgmModOffer (Get-DgmModRegistry $root) 'coursestudio'
Check 'and the copy sits in a folder of the mod''s own under the loader' `
    (Test-Path -LiteralPath (Join-Path $root 'mods\coursestudio\CustomCourseLoader.dll') -PathType Leaf)
Check 'and the offer says where that dll goes' `
    ($offer['pluginDest'] -eq 'BepInEx\plugins\CustomCourseLoader\CustomCourseLoader.dll')
Check 'and it names this mod''s editor as the panel to run' ($offer['controlPanel'] -eq $editorCmd)
Check 'and it names the setup program this install came from' ($offer['setup'] -eq $setupExe)
Check 'and the person''s courses are not part of the copy' `
    (-not (Test-Path -LiteralPath (Join-Path $root 'mods\coursestudio\HoodCornerDGC.json') -PathType Leaf))
Check 'and the mod''s own record carries the panel, which is what the manager''s button reads' `
    ((Get-DgmRegistryMod (Get-DgmModRegistry $root) 'coursestudio')['controlPanel'] -eq $editorCmd)

# the person's own content, put where a player would put it
$coursesDir = Join-Path $root 'BepInEx\plugins\CustomCourseLoader\Courses'
$mapsDir = Join-Path $root 'BepInEx\plugins\CustomCourseLoader\Maps'
Write-File (Join-Path $coursesDir 'HoodCornerDGC.json') 'imported course'
Write-File (Join-Path $mapsDir 'hood.bundle') 'imported map'
Check 'and installing did not copy the package sample course over the folder''s own content' ((Get-ChildItem -LiteralPath $coursesDir -File | ForEach-Object { $_.Name }) -contains 'HoodCornerDGC.json')

# ------------------------------------------- what brings a loader when there is none
Say '- a Course Studio release folder is not a loader package, and says so rather than half-installing'
$gameP = New-GameFolder (Join-Path $scratch 'pkg\game')
$rootP = Join-Path $scratch 'pkg\loader'
$releaseOnly = Join-Path $scratch 'pkg\release'

$pluginSrc = Join-Path $releaseOnly 'BepInEx\plugins\CustomCourseLoader'
Write-File (Join-Path $pluginSrc 'CustomCourseLoader.dll') 'plugin'
Write-File (Join-Path $pluginSrc 'Courses\SampleMeadowNine.json') 'sample course'
$noLoader = Run-Loader @('-Verb', 'install', '-SkipRecord', '-GameRoot', $gameP, '-LoaderRoot', $rootP,
                         '-SourceDir', $releaseOnly, '-LoaderPackage', (Join-Path $scratch 'pkg\absent'), '-ShortcutDir', $shellDir)
Check 'and an install with nothing to bring a loader exits 3' ($noLoader.Code -eq 3)
Check 'and it names the loader repo's stage-package.ps1 as the way to get one' ($noLoader.Text.Contains('stage-package.ps1'))
Check 'and it left no loader behind' (-not (Test-Path -LiteralPath (Join-Path $rootP 'BepInEx\core\BepInEx.Unity.IL2CPP.dll')))
Check 'and it left no doorstop configuration in the game folder' (-not (Test-Path -LiteralPath (Join-Path $gameP 'doorstop_config.ini')))

Say '- and the same install goes through when the loader package is named'
$loaderPackage = New-LoaderPackage (Join-Path $scratch 'pkg\loader-package')
$withPackage = Run-Loader @('-Verb', 'install', '-SkipRecord', '-GameRoot', $gameP, '-LoaderRoot', $rootP,
                            '-SourceDir', $releaseOnly, '-LoaderPackage', $loaderPackage, '-ShortcutDir', $shellDir)
Check 'and the named package brings the loader' (($withPackage.Code -eq 0) -and
        (Test-Path -LiteralPath (Join-Path $rootP 'BepInEx\core\BepInEx.Unity.IL2CPP.dll')) -and
        (Test-Path -LiteralPath (Join-Path $rootP 'dotnet\coreclr.dll')))
Check 'and the plugin came from the release folder, not from the package' `
    ((Test-Path -LiteralPath (Join-Path $rootP 'BepInEx\plugins\CustomCourseLoader\CustomCourseLoader.dll')) -and
     (Test-Path -LiteralPath (Join-Path $rootP 'BepInEx\plugins\CustomCourseLoader\Courses\SampleMeadowNine.json')))
Check 'and the game folder's ini carries enabled and ignore_disable_switch' `
    ((Read-Text (Join-Path $gameP 'doorstop_config.ini')).Contains('enabled = true') -and
     (Read-Text (Join-Path $gameP 'doorstop_config.ini')).Contains('ignore_disable_switch = true'))

# ---------------------------------------------------------------- TechDiscMod second (A8)
Say '- the other mod installs onto that loader and adds only its own plugin'
$otherDll = Join-Path $root 'BepInEx\plugins\TechDiscInput.Il2Cpp.dll'
Write-File $otherDll 'techdisc'
Register-DgmMod -GameDir $game -LoaderRoot $root -ModId 'techdiscmod' -Name 'TechDiscMod' -Version '1.2.3' `
    -PluginPath $otherDll -Files @($otherDll) -Installer 'TechDiscMod install-mod.ps1' | Out-Null
$status = Get-DgmLoaderStatus -GameDir $game -LoaderRoot $root
$ids = @($status.Mods | ForEach-Object { $_.Id })
Check 'and status shows both mods' (($ids -contains 'coursestudio') -and ($ids -contains 'techdiscmod'))
Check 'and both are enabled on disk' (@($status.Mods | Where-Object { $_.OnDisk -eq 'present' }).Count -eq 2)
Check 'and the ini still carries both keys' ((Read-Text $ini) -match 'ignore_disable_switch' -and (Read-Text $ini) -match '(?m)^enabled\s*=\s*true\s*$')
Check 'and adding the second mod left Course Studio''s files alone' ((Test-Path -LiteralPath $courseDll -PathType Leaf) -and (Test-Path -LiteralPath (Join-Path $coursesDir 'HoodCornerDGC.json') -PathType Leaf))

# ---------------------------------------------------------------- enable/disable alone (A6)
Say '- disabling one mod leaves the other loaded, and re-enabling is one command'
$run = Run-Loader @('-Verb', 'disable', '-Mod', 'coursestudio', '-GameRoot', $game, '-LoaderRoot', $root)
Check 'and the course dll was renamed aside' (Test-Path -LiteralPath ($courseDll + '.disabled') -PathType Leaf)
Check 'and no dll was left behind under its own name' (-not (Test-Path -LiteralPath $courseDll -PathType Leaf))
Check 'and the other mod was not touched' (Test-Path -LiteralPath $otherDll -PathType Leaf)
Check 'and the loader files stayed' ((Test-Path -LiteralPath $ini -PathType Leaf) -and (Test-Path -LiteralPath (Join-Path $game 'winhttp.dll') -PathType Leaf))
Check 'and the loader core stayed' (Test-Path -LiteralPath (Join-Path $root 'BepInEx\core\BepInEx.Unity.IL2CPP.dll') -PathType Leaf)
$run = Run-Loader @('-Verb', 'enable', '-Mod', 'coursestudio', '-GameRoot', $game, '-LoaderRoot', $root)
Check 'and enabling puts the dll back under its own name' (Test-Path -LiteralPath $courseDll -PathType Leaf)
Check 'and nothing is left renamed aside' (-not (Test-Path -LiteralPath ($courseDll + '.disabled') -PathType Leaf))
Check 'and disabling twice still succeeds' ((Run-Loader @('-Verb', 'disable', '-Mod', 'coursestudio', '-GameRoot', $game, '-LoaderRoot', $root)).Code -eq 0)
Check 'and enabling twice still succeeds' ((Run-Loader @('-Verb', 'enable', '-Mod', 'coursestudio', '-GameRoot', $game, '-LoaderRoot', $root)).Code -eq 0)
Check 'and the registry keeps the enabled state' ([bool](Get-DgmRegistryMod (Get-DgmModRegistry $root) 'coursestudio')['enabled'])

# ---------------------------------------------------------------- uninstall one (A7)
Say '- uninstalling one mod leaves the other installed and loading'
$run = Run-Loader @('-Verb', 'uninstall', '-Mod', 'coursestudio', '-GameRoot', $game, '-LoaderRoot', $root)
Check 'and it reported success' ($run.Code -eq 0)
Check 'and the course plugin dll is gone' (-not (Test-Path -LiteralPath $courseDll -PathType Leaf))
Check 'and the editor stayed: it is the person''s tool, and its catalog and map assets come from their courses' (Test-Path -LiteralPath (Join-Path $root 'BepInEx\plugins\CustomCourseLoader\CourseEditor\index.html') -PathType Leaf)
Check 'and the other mod is still on disk' (Test-Path -LiteralPath $otherDll -PathType Leaf)
Check 'and the loader is still there for it' ((Test-Path -LiteralPath $ini -PathType Leaf) -and (Test-Path -LiteralPath (Join-Path $root 'BepInEx\core\BepInEx.Unity.IL2CPP.dll') -PathType Leaf))
Check 'and Courses kept its content' ((Test-Path -LiteralPath $coursesDir -PathType Container) -and (Test-Path -LiteralPath (Join-Path $coursesDir 'HoodCornerDGC.json') -PathType Leaf))
Check 'and Maps kept its imported bundle' ((Test-Path -LiteralPath $mapsDir -PathType Container) -and (Test-Path -LiteralPath (Join-Path $mapsDir 'hood.bundle') -PathType Leaf))
Check 'and the registry now lists only the other mod' (@(Get-DgmRegistryMods (Get-DgmModRegistry $root) | ForEach-Object { $_['id'] }) -contains 'techdiscmod')
Check 'and the registry no longer lists Course Studio' (-not (@(Get-DgmRegistryMods (Get-DgmModRegistry $root) | ForEach-Object { $_['id'] }) -contains 'coursestudio'))
Check 'and the copy it left is still there, because the manager installs from it' `
    (Test-Path -LiteralPath (Join-Path $root 'mods\coursestudio\CustomCourseLoader.dll') -PathType Leaf)
$putBack = Run-Loader @('-Verb', 'install-offered', '-Mod', 'coursestudio', '-GameRoot', $game, '-LoaderRoot', $root)
Check 'and the manager can put Course Studio back with no package and no setup program' `
    (($putBack.Code -eq 0) -and (Test-Path -LiteralPath $courseDll -PathType Leaf))
Check 'and putting it back names the editor again' `
    ((Get-DgmRegistryMod (Get-DgmModRegistry $root) 'coursestudio')['controlPanel'] -eq $editorCmd)
Check 'and the person''s course is still where they left it' (Test-Path -LiteralPath (Join-Path $coursesDir 'HoodCornerDGC.json') -PathType Leaf)
$null = Run-Loader @('-Verb', 'uninstall', '-Mod', 'coursestudio', '-GameRoot', $game, '-LoaderRoot', $root)

# ---------------------------------------------------------------- uninstall both (A11)
Say '- uninstalling the last mod removes the loader and leaves the game as Steam installed it'
$run = Run-Loader @('-Verb', 'uninstall', '-Mod', 'techdiscmod', '-GameRoot', $game, '-LoaderRoot', $root)
Check 'and it reported success' ($run.Code -eq 0)
Check 'and the other plugin dll is gone' (-not (Test-Path -LiteralPath $otherDll -PathType Leaf))
Check 'and the game folder keeps no ini' (-not (Test-Path -LiteralPath $ini -PathType Leaf))
Check 'and the game folder keeps no shim' (-not (Test-Path -LiteralPath (Join-Path $game 'winhttp.dll') -PathType Leaf))
Check 'and no loader folder is left in the game folder' (-not (Test-Path -LiteralPath (Join-Path $game 'BepInEx') -PathType Container))
Check 'and the loader''s own files left the loader folder' ((-not (Test-Path -LiteralPath (Join-Path $root 'BepInEx\core\BepInEx.Unity.IL2CPP.dll') -PathType Leaf)) -and (-not (Test-Path -LiteralPath (Join-Path $root 'dotnet\coreclr.dll') -PathType Leaf)) -and (-not (Test-Path -LiteralPath (Join-Path $root 'loader-mods.json') -PathType Leaf)))
Check 'and the courses are still there after all of it' (Test-Path -LiteralPath (Join-Path $coursesDir 'HoodCornerDGC.json') -PathType Leaf)
Check 'and the manager and its shortcut went with the loader' ((-not (Test-Path -LiteralPath $guiExe -PathType Leaf)) -and
    (-not (Test-Path -LiteralPath (Join-Path $root 'loader\loader.ps1') -PathType Leaf)) -and
    (-not (Test-Path -LiteralPath $guiLnk -PathType Leaf)))
$left = @(Get-ChildItem -LiteralPath $game -File -ErrorAction SilentlyContinue | ForEach-Object { $_.Name }) | Sort-Object
Check 'and the game folder holds only the two files Steam put there' (($left -join ',') -eq 'Disc Golf Masters.exe,GameAssembly.dll')

# ---------------------------------------------------------------- idempotent install (A10)
Say '- installing twice changes nothing'
$gameB = New-GameFolder (Join-Path $scratch 'again\game')
$rootB = Join-Path $scratch 'again\loader'
$packageB = New-CourseStudioPackage (Join-Path $scratch 'again\package')
$null = Run-Loader @('-Verb', 'install', '-SkipRecord', '-GameRoot', $gameB, '-LoaderRoot', $rootB, '-SourceDir', $packageB, '-ShortcutDir', $shellDir)
$before = @(Get-ChildItem -LiteralPath $gameB, $rootB -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName }) | Sort-Object
$iniBefore = Read-Text (Join-Path $gameB 'doorstop_config.ini')
$run = Run-Loader @('-Verb', 'install', '-SkipRecord', '-GameRoot', $gameB, '-LoaderRoot', $rootB, '-SourceDir', $packageB, '-ShortcutDir', $shellDir)
$after = @(Get-ChildItem -LiteralPath $gameB, $rootB -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName }) | Sort-Object
Check 'and the second install reported success' ($run.Code -eq 0)
Check 'and it changed no file list' (($before -join '|') -eq ($after -join '|'))
Check 'and it left the ini as it was' ((Read-Text (Join-Path $gameB 'doorstop_config.ini')) -eq $iniBefore)
Check 'and one mod record is in the registry' (@(Get-DgmRegistryMods (Get-DgmModRegistry $rootB)).Count -eq 1)

# ---------------------------------------------------------------- an update over a switched-off mod
Say '- installing again while Course Studio is switched off keeps it off and leaves one dll'
$ownDll = Join-Path $rootB 'BepInEx\plugins\CustomCourseLoader\CustomCourseLoader.dll'
$null = Run-Loader @('-Verb', 'disable', '-Mod', 'coursestudio', '-GameRoot', $gameB, '-LoaderRoot', $rootB)
$run = Run-Loader @('-Verb', 'install', '-SkipRecord', '-GameRoot', $gameB, '-LoaderRoot', $rootB, '-SourceDir', $packageB, '-ShortcutDir', $shellDir)
Check 'and the install reported success' ($run.Code -eq 0)
Check 'and the switch stayed off' ((-not (Test-Path -LiteralPath $ownDll)) -and
    (Test-Path -LiteralPath ($ownDll + '.disabled')))
Check 'and one dll is left, not a dll beside its own renamed copy' `
    (@(Get-ChildItem -LiteralPath (Join-Path $rootB 'BepInEx\plugins\CustomCourseLoader') -Filter 'CustomCourseLoader.dll*' -File).Count -eq 1)
$offState = @(Get-DgmLoaderStatus -GameDir $gameB -LoaderRoot $rootB).Mods | Where-Object { $_.Id -eq 'coursestudio' }
Check 'and status reads that mod as switched off' `
    ((@($offState).Count -eq 1) -and (@($offState)[0].OnDisk -eq 'disabled') -and (-not (@($offState)[0].Enabled)))
$run = Run-Loader @('-Verb', 'enable', '-Mod', 'coursestudio', '-GameRoot', $gameB, '-LoaderRoot', $rootB)
Check 'and one command brings it back' (($run.Code -eq 0) -and (Test-Path -LiteralPath $ownDll) -and
    (-not (Test-Path -LiteralPath ($ownDll + '.disabled'))))

# ---------------------------------------------------------------- DryRun
Say '- a dry run says what it would do and does none of it'
$gameC = New-GameFolder (Join-Path $scratch 'dryrun\game')
$rootC = Join-Path $scratch 'dryrun\loader'
$packageC = New-CourseStudioPackage (Join-Path $scratch 'dryrun\package')
$run = Run-Loader @('-Verb', 'install', '-SkipRecord', '-GameRoot', $gameC, '-LoaderRoot', $rootC, '-SourceDir', $packageC, '-DryRun', '-ShortcutDir', $shellDryDir)
Check 'and the game folder holds only what it held' (@(Get-ChildItem -LiteralPath $gameC -File | ForEach-Object { $_.Name }).Count -eq 2)
Check 'and no ini appeared' (-not (Test-Path -LiteralPath (Join-Path $gameC 'doorstop_config.ini') -PathType Leaf))
Check 'and no loader folder appeared' (-not (Test-Path -LiteralPath $rootC -PathType Container))
Check 'and no manager and no shortcut appeared' ((-not (Test-Path -LiteralPath $shellDryDir -PathType Container)) -and
    (-not (Test-Path -LiteralPath (Join-Path $rootC 'loader\DiscGolfMastersModManager.exe'))))
Check 'and it still reported success' ($run.Code -eq 0)

# ---------------------------------------------------------------- a foreign ini is refused
Say '- a doorstop configuration from another framework is refused, not overwritten'
$gameD = New-GameFolder (Join-Path $scratch 'foreign\game')
$rootD = Join-Path $scratch 'foreign\loader'
$packageD = New-CourseStudioPackage (Join-Path $scratch 'foreign\package')
$iniD = Join-Path $gameD 'doorstop_config.ini'
Write-File $iniD "[General]`r`nenabled = true`r`ntarget_assembly = D:\Other\BepInEx\core\BepInEx.Unity.IL2CPP.dll`r`n"
$iniBeforeD = Read-Text $iniD
$run = Run-Loader @('-Verb', 'install', '-SkipRecord', '-GameRoot', $gameD, '-LoaderRoot', $rootD, '-SourceDir', $packageD, '-ShortcutDir', $shellDir)
Check 'and the command refused with exit 4' ($run.Code -eq 4)
Check 'and the ini is exactly as it was' ((Read-Text $iniD) -eq $iniBeforeD)
Check 'and no plugin was written for that game folder' (-not (Test-Path -LiteralPath (Join-Path $rootD 'BepInEx\plugins\CustomCourseLoader\CustomCourseLoader.dll') -PathType Leaf))
Check 'and the refusal says so' ($run.Text -match 'another mod framework')

# ---------------------------------------------------------------- an install made the old way (A12)
Say '- an install made before the loader existed is adopted without breaking'
$gameE = New-GameFolder (Join-Path $scratch 'adopt\game')
$rootE = Join-Path $scratch 'adopt\loader'
Write-File (Join-Path $rootE 'BepInEx\core\BepInEx.Unity.IL2CPP.dll') 'core'
Write-File (Join-Path $rootE 'dotnet\coreclr.dll') 'runtime'
Write-File (Join-Path $rootE 'dotnet\System.Private.CoreLib.dll') 'corlib'
Write-File (Join-Path $rootE 'BepInEx\plugins\TechDiscInput.Il2Cpp.dll') 'techdisc'
Write-File (Join-Path $rootE 'BepInEx\plugins\CustomCourseLoader\CustomCourseLoader.dll') 'plugin'
Write-File (Join-Path $rootE 'BepInEx\plugins\CustomCourseLoader\Courses\HoodCornerDGC.json') 'course'
[System.IO.File]::WriteAllBytes((Join-Path $gameE 'winhttp.dll'),
    [System.Text.Encoding]::ASCII.GetBytes('PE stub Doorstop.Entrypoint:Start hands the process to doorstop.dll'))
# the old TechDiscMod ini: its own marker, no ignore_disable_switch
Write-File (Join-Path $gameE 'doorstop_config.ini') ("[General]`r`n{0} (generated by tools\install-mod.ps1)`r`nenabled = true`r`ntarget_assembly={1}\BepInEx\core\BepInEx.Unity.IL2CPP.dll`r`n[Il2Cpp]`r`ncoreclr_path={1}\dotnet\coreclr.dll`r`n" -f '# TechDiscInput doorstop config', $rootE)
$iniE = Join-Path $gameE 'doorstop_config.ini'
$run = Run-Loader @('-Verb', 'adopt', '-GameRoot', $gameE, '-LoaderRoot', $rootE)
$iniTextE = Read-Text $iniE
Check 'and the adoption reported success' ($run.Code -eq 0)
Check 'and our old marker became the loader marker' ($iniTextE -match [regex]::Escape($LoaderMarker))
Check 'and the old marker is kept as a note that this install was adopted' ($iniTextE -match '# TechDiscInput doorstop config')
Check 'and ignore_disable_switch = true was added' ($iniTextE -match '(?m)^ignore_disable_switch\s*=\s*true\s*$')
Check 'and the loader root the old ini pointed at is still the loader root' ($iniTextE -match [regex]::Escape((Join-Path $rootE 'BepInEx\core\BepInEx.Unity.IL2CPP.dll')))
$registryE = Get-DgmModRegistry $rootE
$idsE = @(Get-DgmRegistryMods $registryE | ForEach-Object { $_['id'] })
Check 'and both mods found in that folder are registered' (($idsE -contains 'coursestudio') -and ($idsE -contains 'techdiscmod'))
Check 'and the registry says this loader was adopted' ([bool]$registryE['adopted'])
Check 'and the adopted course file is where it was' (Test-Path -LiteralPath (Join-Path $rootE 'BepInEx\plugins\CustomCourseLoader\Courses\HoodCornerDGC.json') -PathType Leaf)
$statusE = Get-DgmLoaderStatus -GameDir $gameE -LoaderRoot $rootE
Check 'and status after adoption reads both mods as loading' (@($statusE.Mods | Where-Object { $_.OnDisk -eq 'present' }).Count -eq 2)
Say '- a loader that carries no manager still answers, and the gui verb puts one down'
$guiE = Get-DgmLoaderGui -LoaderRoot $rootE
Check 'and status says the manager is absent on an adopted loader' (-not $guiE.Installed)
$run = Run-Loader @('-Verb', 'gui', '-GameRoot', $gameE, '-LoaderRoot', $rootE, '-ShortcutDir', $shellAdoptDir)
Check 'and the gui verb installs the manager and its shortcut' (($run.Code -eq 0) -and
    (Test-Path -LiteralPath (Join-Path $rootE 'loader\DiscGolfMastersModManager.exe') -PathType Leaf) -and
    (Test-Path -LiteralPath (Join-Path $shellAdoptDir $guiShortcutName) -PathType Leaf))
$guiAgain = Install-DgmLoaderGui -LoaderRoot $rootE -ShortcutDirs @($shellAdoptDir)
Check 'and the manager verb run again says the manager is already there' `
    (@(@($guiAgain.Actions) | Where-Object { $_.Action -eq 'loader-gui-present' }).Count -eq 1)
Check 'and it wrote no second shortcut, so the one shortcut is still there' `
    (@(Get-ChildItem -LiteralPath $shellAdoptDir -File).Count -eq 1)
Check 'and the registry now names the manager and its shortcut' `
    ((Get-DgmModRegistry $rootE)['guiPath'] -eq (Join-Path $rootE 'loader\DiscGolfMastersModManager.exe'))
$run = Run-Loader @('-Verb', 'uninstall', '-Mod', 'coursestudio', '-GameRoot', $gameE, '-LoaderRoot', $rootE)
Check 'and uninstalling an adopted mod reports success' ($run.Code -eq 0)
Check 'and it kept the courses' (Test-Path -LiteralPath (Join-Path $rootE 'BepInEx\plugins\CustomCourseLoader\Courses\HoodCornerDGC.json') -PathType Leaf)
Check 'and the other adopted mod still loads' ((Get-DgmLoaderStatus -GameDir $gameE -LoaderRoot $rootE).Mods | Where-Object { $_.Id -eq 'techdiscmod' -and $_.OnDisk -eq 'present' })

# ---------------------------------------------------------------- meaningful exit codes
Say '- the verbs answer with codes a script can branch on'
Check 'and status on a game folder that is not there exits 3' ((Run-Loader @('-Verb', 'status', '-GameRoot', (Join-Path $scratch 'nothing'))).Code -eq 3)
Check 'and an unknown mod exits 6' ((Run-Loader @('-Verb', 'disable', '-Mod', 'nosuchmod', '-GameRoot', $gameB, '-LoaderRoot', $rootB)).Code -eq 6)
Check 'and an unknown verb exits 1' ((Run-Loader @('-Verb', 'wobble', '-GameRoot', $gameB)).Code -eq 1)
Check 'and uninstalling a mod that is not registered exits 6' ((Run-Loader @('-Verb', 'uninstall', '-Mod', 'nosuchmod', '-GameRoot', $gameB, '-LoaderRoot', $rootB)).Code -eq 6)

if ($Keep) { Say "scratch kept at $scratch" }
else {
    try { Remove-Item -LiteralPath $scratch -Recurse -Force -ErrorAction Stop } catch { Say "scratch left behind: $scratch" }
}

Say "== $script:pass passed, $script:fail failed =="
if ($script:fail -gt 0) { exit 1 } else { exit 0 }
