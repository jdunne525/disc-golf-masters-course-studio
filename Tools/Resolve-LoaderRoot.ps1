# Resolve-LoaderRoot.ps1 - where this game's loader lives, asked of the loader itself.
#
#   powershell -File Tools\Resolve-LoaderRoot.ps1 [-GameRoot <install>] [-Json]
#
# Prints the loader root: the folder BepInEx's core and the .NET coreclr runtime sit in, which is
# where the plugin folder is and where the build's reference assemblies are. It may be the game
# folder itself or a deploy folder outside it; the loader's ini in the game folder says which.
#
# The answer is written to loader-root.txt in this repo (gitignored: it names this machine, not the
# source), because CustomCourseLoader.csproj reads that file for its reference assemblies. A fresh
# checkout builds once this command - or build.ps1, which calls it - has answered once.
#
# Exits 3 when no IL2CPP install is found, 5 when the game folder's ini belongs to another framework.

[CmdletBinding()]
param(
    [string]$GameRoot = '',
    [switch]$Json,
    [switch]$NoRecord
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$module = Join-Path $repoRoot 'vendor\mod-loader\ModLoader.ps1'
if (-not (Test-Path -LiteralPath $module)) {
    Write-Host 'vendor\mod-loader\ModLoader.ps1 is missing: pin the loader repo with tools\pin-loader.ps1.'
    exit 1
}
. $module

try {
    # game-root.txt is the record of the install this repo installed into; loader-root.txt records a
    # loader root, not a game folder, so it is not read as a game-folder witness.
    $game = Find-DgmInstallDir -Chosen $GameRoot -FromDir $repoRoot `
        -RecordFiles @((Join-Path $repoRoot 'game-root.txt'))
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
    Write-Host "$game\doorstop_config.ini carries a marker the loader does not know, so it belongs to another mod framework. Nothing was changed."
    exit 5
}

$root = Resolve-DgmLoaderRoot -GameDir $game
if (-not $root) {
    Write-Host "Nothing says where this game's loader is: no doorstop_config.ini pointing at one, and no BepInEx in $game."
    exit 3
}

if (-not $NoRecord) {
    $record = Join-Path $repoRoot 'loader-root.txt'
    $previous = ''
    if (Test-Path -LiteralPath $record -PathType Leaf) {
        $previous = (Get-Content -LiteralPath $record -Raw -ErrorAction SilentlyContinue).Trim()
    }
    if ($previous -ne $root) {
        Set-Content -LiteralPath $record -Value $root -Encoding ASCII
    }
}

if ($Json) {
    ConvertTo-Json [ordered]@{ gameDir = $game; loaderRoot = $root; iniOwnership = $state.IniOwnership } -Depth 3
} else {
    Write-Host $root
}
exit 0
