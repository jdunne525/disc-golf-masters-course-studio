# build-installer.ps1 - Course Studio's setup program, the same way the Tech Disc mod builds its own.
#
#   powershell -File Tools\build-installer.ps1 [-GameRoot <DGM install>] [-Version <ver>]
#                                             [-LoaderPackage <loader package>] [-NoBuild] [-Draft] [-Prerelease]
#   tools\build-installer.cmd
#   -> installer\DiscGolfMasters-CourseStudio-Setup-<version>.exe
#
# What it does, in order:
#   1. reads the plugin's version from Plugin.cs - the one place it is written, and the same string
#      New-ReleasePackage.ps1 puts in the release archive;
#   2. builds CustomCourseLoader.dll against the installed game's interop (unless -NoBuild);
#   3. stages _sandbox\installer-payload\package as a folder shaped like the release archive: the
#      plugin and the Course Editor beside it, the scripts that install them, the loader library, its
#      command line and its manager pinned under vendor\mod-loader, and loader-package.zip - the
#      loader's own files (BepInEx core, the .NET coreclr, the doorstop shim) for a game that has no
#      loader yet;
#   4. compiles installer\course-studio.iss with Inno Setup 6's ISCC.
#
# The manager and the loader's command line are required: this setup installs them onto the loader, so
# the person who installs Course Studio gets the window that switches every mod on the loader without
# ever seeing the loader repo. A payload missing either cannot be compiled.
#
# Player content is never staged: Courses\ and Maps\ of a live plugin folder, the generated catalog and
# generated map previews, logs and game files stay out - the same selection New-ReleasePackage.ps1 makes.

[CmdletBinding()]
param(
    [string]$Version = '',
    [string]$GameRoot = '',
    [string]$LoaderPackage = '',
    [switch]$NoBuild,
    [switch]$Draft,
    [switch]$Prerelease
)

$ErrorActionPreference = 'Stop'
$RepoDir = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$PayloadDir = Join-Path $RepoDir '_sandbox\installer-payload\package'
$OutDir = Join-Path $RepoDir 'installer'

function DgmPath([string]$Root, [string]$Tail) {
    [IO.Path]::GetFullPath((Join-Path $Root $Tail))
}

function Read-Line([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return '' }
    (Get-Content -LiteralPath $Path -Raw -ErrorAction SilentlyContinue) -split "`r?`n" |
        ForEach-Object { $_.Trim() } | Where-Object { $_ } | Select-Object -First 1
}

# Get-FileHash is missing from some Windows PowerShell installs (this machine's among them).
function Get-StagedHash([string]$Path) {
    $digest = [Security.Cryptography.SHA256]::Create().ComputeHash([IO.File]::ReadAllBytes($Path))
    $hex = New-Object Text.StringBuilder
    foreach ($b in $digest) { [void]$hex.Append($b.ToString('x2')) }
    return $hex.ToString()
}

# ---- version -----------------------------------------------------------------------------------
$pluginSource = Join-Path $RepoDir 'Plugin.cs'
$found = Select-String -LiteralPath $pluginSource -Pattern 'PluginVersion\s*=\s*"([^"]+)"' | Select-Object -First 1
if (-not $found) { throw 'no PluginVersion in Plugin.cs to name the setup program for' }
if (-not $Version) { $Version = $found.Matches[0].Groups[1].Value }
if ($Draft -and $Prerelease) { throw 'choose either -Draft or -Prerelease' }
# The numeric version Inno writes into the setup's properties: the bare x.y.z, without a -DRAFT or
# -BETA suffix, which Inno rejects in VersionInfoVersion.
$VersionNumeric = $Version -replace '-.*$', ''
if ($Draft) { $Version = $Version + '-DRAFT' } elseif ($Prerelease) { $Version = $Version + '-BETA' }
Write-Host "version: $Version"

# ---- the plugin -------------------------------------------------------------------------------
# The reference assemblies live with the loader, not necessarily in the game folder: this machine's
# loader is a deploy folder outside the game, and the game folder's doorstop ini names it. Building
# against Unity's own assemblies is the bug this repo's release gate exists for - a member the
# installed interop does not carry compiles and throws MissingMethodException in the game - so the
# folder is asked of the loader rather than guessed.
$builtDll = Join-Path $RepoDir 'bin\Release\net6.0\CustomCourseLoader.dll'
if (-not $NoBuild) {
    if (-not $GameRoot) { $GameRoot = Read-Line (Join-Path $RepoDir 'game-root.txt') }
    if (-not $GameRoot) {
        throw 'no Disc Golf Masters install to build against: pass -GameRoot <folder>, or -NoBuild to package the dll already built'
    }
    if (-not (Test-Path -LiteralPath (Join-Path $GameRoot 'GameAssembly.dll') -PathType Leaf)) {
        throw "$GameRoot is not an IL2CPP Disc Golf Masters install (no GameAssembly.dll)"
    }
    $interopRoot = Read-Line (Join-Path $RepoDir 'loader-root.txt')
    $resolver = Join-Path $RepoDir 'Tools\Resolve-LoaderRoot.ps1'
    if (-not $interopRoot) {
        if (-not (Test-Path -LiteralPath $resolver -PathType Leaf)) {
            throw "no ${resolver}: the loader's folder is where the reference assemblies are"
        }
        # asked of the loader, and recorded in loader-root.txt for the csproj to read on the next build
        $interopRoot = @(& powershell.exe -NoProfile -ExecutionPolicy Bypass -File $resolver -GameRoot $GameRoot 2>&1 |
            ForEach-Object { "$_" } | Where-Object { $_ -and ($_ -notmatch '^\s*$') }) | Select-Object -Last 1
    }
    if ($interopRoot) {
        $answers = @(Get-ChildItem -LiteralPath (DgmPath $interopRoot 'BepInEx\interop') -Filter '*.dll' -File -ErrorAction SilentlyContinue).Count
        if ($answers -eq 0) { $interopRoot = '' }
    }
    if (-not $interopRoot) {
        throw "no generated interop to build against: neither ${GameRoot}\BepInEx\interop nor the loader this game answers with carries one. Run Tools\Resolve-LoaderRoot.ps1 -GameRoot <install>, or pass -LoaderPackage/-GameRoot for a game that has a loader."
    }
    $localDotnet = Join-Path $RepoDir '.tools\dotnet\dotnet.exe'
    $pathDotnet = Get-Command dotnet.exe -ErrorAction SilentlyContinue
    $dotnet = if (Test-Path -LiteralPath $localDotnet) { $localDotnet }
              elseif ($pathDotnet) { $pathDotnet.Source }
              else { throw 'no dotnet: install the SDK or place one under .tools\dotnet' }
    $cliHome = Join-Path $RepoDir '.tools\cli-home'
    New-Item -ItemType Directory -Force -Path $cliHome | Out-Null
    $previousHome = $env:DOTNET_CLI_HOME
    $env:DOTNET_CLI_HOME = $cliHome
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    try {
        Write-Host "building the plugin against the interop in $interopRoot ..."
        & $dotnet build (Join-Path $RepoDir 'CustomCourseLoader.csproj') --configuration Release `
            "-p:GameRoot=$interopRoot" '-p:CheckEolTargetFramework=false'
        if ($LASTEXITCODE -ne 0) { throw "the plugin build failed ($LASTEXITCODE)" }
    } finally { $env:DOTNET_CLI_HOME = $previousHome }
}
if (-not (Test-Path -LiteralPath $builtDll -PathType Leaf)) {
    throw "no built plugin at ${builtDll}: build with build.ps1, or drop -NoBuild"
}

# ---- the loader's own files ---------------------------------------------------------------------
# Where a loader package comes from when this repo has none of its own: what was named, the loader
# repo this repo records, that repo beside this one, the loader of the install recorded here. The
# folder has to carry IL2CPP core, a coreclr runtime and the doorstop shim, or it is not an answer.
function Resolve-LoaderPackage([string]$Chosen) {
    $candidates = @()
    if ($Chosen) { $candidates += [IO.Path]::GetFullPath($Chosen) }
    $loaderRepo = Read-Line (Join-Path $RepoDir 'loader-repo.txt')
    if ($loaderRepo) { $candidates += (DgmPath $loaderRepo 'package') }
    $candidates += (DgmPath (Split-Path -Parent $RepoDir) 'DiscGolfMasters_ModLoader\package')
    $recordedLoader = Read-Line (Join-Path $RepoDir 'loader-root.txt')
    if ($recordedLoader) { $candidates += $recordedLoader }
    foreach ($c in $candidates) {
        if (-not $c) { continue }
        $ok = (Test-Path -LiteralPath (DgmPath $c 'BepInEx\core\BepInEx.Unity.IL2CPP.dll') -PathType Leaf) -and
              (Test-Path -LiteralPath (DgmPath $c 'dotnet\coreclr.dll') -PathType Leaf) -and
              (Test-Path -LiteralPath (DgmPath $c 'winhttp.dll') -PathType Leaf) -and
              (Test-Path -LiteralPath (DgmPath $c 'dotnet\System.Private.CoreLib.dll') -PathType Leaf)
        if ($ok) { return $c }
    }
    return ''
}

$packageSource = Resolve-LoaderPackage $LoaderPackage
if (-not $packageSource) {
    throw @'
no loader package to put in the setup: the payload needs a folder holding BepInEx\core\BepInEx.Unity.IL2CPP.dll,
dotnet\coreclr.dll, dotnet\System.Private.CoreLib.dll and winhttp.dll. Point -LoaderPackage at one, or
stage one in the mod loader repo with its tools\stage-package.ps1 -From <a folder that carries a loader>.
'@
}

# ---- staging ------------------------------------------------------------------------------------
if (Test-Path -LiteralPath $PayloadDir) { Remove-Item -LiteralPath $PayloadDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $PayloadDir | Out-Null

function Copy-Into([string]$Source, [string]$Tail) {
    $dest = DgmPath $PayloadDir $Tail
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dest) | Out-Null
    Copy-Item -LiteralPath $Source -Destination $dest -Force
}

$pluginOut = 'BepInEx\plugins\CustomCourseLoader'
Copy-Into $builtDll ($pluginOut + '\CustomCourseLoader.dll')

$editorSource = Join-Path $RepoDir 'CourseEditor'
foreach ($file in @(Get-ChildItem -LiteralPath $editorSource -File -Recurse)) {
    $relative = $file.FullName.Substring((DgmPath $editorSource '').TrimEnd('\').Length).TrimStart('\', '/')
    # the generated catalog and the generated map previews are a player's, not a package's
    if ($relative -ieq 'catalog.js' -or $relative -match '^assets[\\/]maps[\\/]') { continue }
    Copy-Into $file.FullName ($pluginOut + '\CourseEditor\' + $relative)
}
[IO.File]::WriteAllText((DgmPath $PayloadDir ($pluginOut + '\CourseEditor\catalog.js')),
    'window.DGM_BUILTIN_COURSES = { version: 1, courses: [] };', [Text.UTF8Encoding]::new($false))
Copy-Into (Join-Path $RepoDir 'Tools\Samples\SampleMeadowNine.json') ($pluginOut + '\Courses\SampleMeadowNine.json')

foreach ($item in @('Setup-CourseStudio.ps1', 'Install-CourseStudio.ps1', 'FileHashShim.ps1',
                    'README.md', 'CHANGELOG.md', 'THIRD_PARTY_NOTICES.md')) {
    $path = Join-Path $RepoDir $item
    if (Test-Path -LiteralPath $path -PathType Leaf) { Copy-Into $path $item }
}
if (Test-Path -LiteralPath (Join-Path $RepoDir 'LICENSE') -PathType Leaf) {
    Copy-Into (Join-Path $RepoDir 'LICENSE') 'LICENSE'
}
foreach ($doc in @('docs\PLAYER_GUIDE.md', 'docs\MOD_LOADER.md', 'docs\TROUBLESHOOTING.md')) {
    $path = Join-Path $RepoDir $doc
    if (Test-Path -LiteralPath $path -PathType Leaf) { Copy-Into $path $doc }
}
Copy-Into (Join-Path $RepoDir 'installer\README-installed.txt') 'README-installed.txt'
# The shortcut's target: a cmd the setup program installs, which reads loader-root.txt to open the
# editor the game actually loads - this folder's plugin or the one in the loader of the mod that came
# first. [Icons] and the finish page both point at it, so it must be in the payload.
Copy-Into (Join-Path $RepoDir 'installer\CourseStudioEditor.cmd') 'CourseStudioEditor.cmd'

# The Course Studio Manager window: the exe and its runtime dll at the payload root, and the scripts
# it runs - listed one by one, because the payload must not collect a player's maps or the creator
# chain (Unity builder, tree export, asset vendoring), which stays in the source tree.
$managerOut = Join-Path $RepoDir 'Tools\CourseStudioManager\bin\Release\net8.0-windows'
foreach ($need in @('CourseStudioManager.exe', 'CourseStudioManager.dll', 'CourseStudioManager.runtimeconfig.json', 'CourseStudioManager.deps.json')) {
  $path = Join-Path $managerOut $need
  if (Test-Path -LiteralPath $path -PathType Leaf) { Copy-Into $path $need }
}
foreach ($tool in @('Tools\ConvertGlideLineCourse.ps1', 'Tools\ConvertCourseLayoutJson.ps1',
                    'Tools\ConvertBonelabPallet.ps1', 'Tools\New-CourseModPackage.ps1',
                    'Tools\ValidateCoursePackage.ps1', 'Tools\CourseLayouts.cjs',
                    'Tools\RenderGlideLineTopDown.cjs', 'Tools\Resolve-LoaderRoot.ps1')) {
  $path = Join-Path $RepoDir $tool
  if (Test-Path -LiteralPath $path -PathType Leaf) { Copy-Into $path $tool }
}

foreach ($tool in @('Tools\Loader.ps1', 'Tools\Loader.cmd', 'Tools\FileHashShim.ps1', 'Tools\Resolve-LoaderRoot.ps1',
                    'Tools\TestInteropCompatibility.ps1', 'Tools\Install-CourseModPackage.ps1',
                    'Tools\Modules\CoursePackage.psm1', 'Tools\Modules\ReleaseArchivePolicy.psm1')) {
    $path = Join-Path $RepoDir $tool
    if (Test-Path -LiteralPath $path -PathType Leaf) { Copy-Into $path $tool }
}

# The pinned mod loader: its library, its command line and its manager. All three are required,
# because the setup installs them onto the loader. The manager's own dll is named beside its launcher
# because the launcher is only a launcher - it runs that dll - so a payload with the launcher alone
# would give the player a shortcut that opens an error.
$vendorSrc = Join-Path $RepoDir 'vendor\mod-loader'
foreach ($need in @('ModLoader.ps1', 'loader-cli.ps1', 'DiscGolfMastersModManager.exe', 'DiscGolfMastersModManager.dll', 'check-loader-sync.ps1')) {
    if (-not (Test-Path -LiteralPath (Join-Path $vendorSrc $need) -PathType Leaf)) {
        throw "vendor\mod-loader is missing $need. Pin it in the mod loader repo with tools\pin-loader.ps1 -RepoDir this repo (the manager is built there by tools\build-gui.ps1): this setup installs the mod loader's manager with the mod, so it cannot ship without it."
    }
}
foreach ($file in @(Get-ChildItem -LiteralPath $vendorSrc -File -Force)) {
    Copy-Into $file.FullName ('vendor\mod-loader\' + $file.Name)
}

# The loader's own files, in an archive: unpacked at install time by Setup-CourseStudio.ps1, so the
# setup program's own uninstall list holds only the zip and not the loader. Whether the loader's files
# go is the loader's answer at uninstall time - a mod installing onto a loader that stays keeps it.
$zipPath = DgmPath $PayloadDir 'loader-package.zip'
$tmpZipRoot = Join-Path $RepoDir ('_sandbox\loader-package-zip-' + [guid]::NewGuid().ToString('N'))
try {
    foreach ($tail in @('winhttp.dll', 'changelog.txt', 'BepInEx\core', 'dotnet')) {
        $src = DgmPath $packageSource $tail
        if (-not (Test-Path -LiteralPath $src)) { continue }
        $dest = DgmPath $tmpZipRoot $tail
        if (Test-Path -LiteralPath $src -PathType Leaf) {
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dest) | Out-Null
            Copy-Item -LiteralPath $src -Destination $dest -Force
        } else {
            foreach ($file in @(Get-ChildItem -LiteralPath $src -File -Recurse)) {
                $relative = $file.FullName.Substring((DgmPath $src '').TrimEnd('\').Length).TrimStart('\', '/')
                $target = DgmPath $dest $relative
                New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
                Copy-Item -LiteralPath $file.FullName -Destination $target -Force
            }
        }
    }
    Compress-Archive -Path (Join-Path $tmpZipRoot '*') -DestinationPath $zipPath -CompressionLevel Optimal
} finally {
    if (Test-Path -LiteralPath $tmpZipRoot) { Remove-Item -LiteralPath $tmpZipRoot -Recurse -Force }
}
Write-Host "loader package in the payload: $packageSource -> loader-package.zip ($([math]::Round((Get-Item $zipPath).Length / 1MB, 1)) MB)"

$manifest = [ordered]@{
    package = "DiscGolfMasters-CourseStudio-Setup-$Version"
    pluginVersion = (Select-String -LiteralPath $pluginSource -Pattern 'PluginVersion\s*=\s*"([^"]+)"').Matches[0].Groups[1].Value
    courseEditorVersion = (Select-String -LiteralPath $pluginSource -Pattern 'PluginVersion\s*=\s*"([^"]+)"').Matches[0].Groups[1].Value
    draft = [bool]$Draft
    prerelease = [bool]$Prerelease
    generatedUtc = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ')
    target = 'Windows PC - Disc Golf Masters - BepInEx 6 IL2CPP'
    modLoader = (Get-Content -LiteralPath (Join-Path $vendorSrc 'pin.json') -Raw | ConvertFrom-Json).version
    modLoaderSha256 = (Get-StagedHash (Join-Path $vendorSrc 'ModLoader.ps1'))
    modManagerSha256 = (Get-StagedHash (Join-Path $vendorSrc 'DiscGolfMastersModManager.exe'))
    modManagerDllSha256 = (Get-StagedHash (Join-Path $vendorSrc 'DiscGolfMastersModManager.dll'))
    bundledUserMapAssets = $false
    bundledOriginalGameAssets = $false
}
[IO.File]::WriteAllText((DgmPath $PayloadDir 'package-manifest.json'),
    ($manifest | ConvertTo-Json -Depth 5), [Text.UTF8Encoding]::new($false))
Write-Host "staged payload: $PayloadDir"

# ---- compile ------------------------------------------------------------------------------------
$Iscc = $null
foreach ($c in @(
    (DgmPath $RepoDir '_sandbox\innosetup\ISCC.exe'),
    (DgmPath $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
    'C:\Program Files\Inno Setup 6\ISCC.exe'
)) {
    if (Test-Path $c) { $Iscc = $c; break }
}
if (-not $Iscc) {
    $found = Get-Command iscc -ErrorAction SilentlyContinue
    if ($found) { $Iscc = $found.Source }
}
if (-not $Iscc) {
    throw @'
Inno Setup 6 is not installed, so there is no ISCC to compile installer\course-studio.iss with.
Get it from https://jrsoftware.org/ and install it where this repo's tools can find it, e.g.

  innosetup-6.7.4.exe /CURRENTUSER /VERYSILENT /NORESTART /DIR="<repo>\_sandbox\innosetup"

Then run Tools\build-installer.cmd again.
'@
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
Write-Host "compiling with $Iscc ..."
& $Iscc "/DAppVersion=$Version" "/DAppVersionNumeric=$VersionNumeric" "/O$OutDir" (Join-Path $RepoDir 'installer\course-studio.iss')
if ($LASTEXITCODE -ne 0) { throw "ISCC failed ($LASTEXITCODE)" }

$Setup = DgmPath $OutDir "DiscGolfMasters-CourseStudio-Setup-$Version.exe"
if (-not (Test-Path -LiteralPath $Setup)) { throw "ISCC reported success but no $Setup" }
Write-Host ''
Write-Host "installer: $Setup  ($([math]::Round((Get-Item $Setup).Length / 1MB, 1)) MB)"
Write-Host '  it finds the game through Steam, puts Course Studio in C:\Games\DiscGolfMasters_CourseStudio by'
Write-Host '  default (or wherever is chosen), brings the mod loader onto a game that has none, hands the'
Write-Host '  loader its manager and gives that manager a Windows shortcut of its own, leaves a shortcut to'
Write-Host '  the Course Editor, and its Uninstall removes exactly what it added - the loader last, when no'
Write-Host '  other mod loads through it.'
