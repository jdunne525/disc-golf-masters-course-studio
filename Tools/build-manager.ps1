# Builds the Course Studio Manager window (Tools/CourseStudioManager) with the project-local CLI.
# Compile-only: it installs nothing. The installer payload and the release archive pick the exe and
# its runtime dll up from bin\Release, so a build that has not run here leaves the payload short.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File Tools\build-manager.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File Tools\build-manager.ps1 -Configuration Debug
#
# See docs/AI_PROJECT_GUIDE.md for why the CLI is chosen this way: a runtime-only dotnet on PATH
# cannot run SDK commands, and first-use data stays under .tools\cli-home.
param(
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [string]$OutputDirectory = ''
)
$ErrorActionPreference = 'Stop'
$RepoDir = Split-Path -Parent $PSScriptRoot

$dotnetCliDataRoot = Join-Path $RepoDir '.tools\cli-home'
New-Item -ItemType Directory -Path $dotnetCliDataRoot -Force | Out-Null
$env:DOTNET_CLI_HOME = $dotnetCliDataRoot
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'

$localDotnet = Join-Path $RepoDir '.tools\dotnet\dotnet.exe'
$pathDotnet = Get-Command dotnet.exe -ErrorAction SilentlyContinue
$pathHasCurrentSdk = $false
if ($null -ne $pathDotnet) {
  $pathSdkList = @(& $pathDotnet.Source --list-sdks)
  $pathHasCurrentSdk = @($pathSdkList | Where-Object { $_ -match '^(10|[1-9]\d)\.\d+\.\d+\s' }).Count -gt 0
}
$dotnetCommand = if ($pathHasCurrentSdk) { $pathDotnet.Source } elseif (Test-Path -LiteralPath $localDotnet) { $localDotnet } elseif ($null -ne $pathDotnet) { $pathDotnet.Source } else {
  throw 'Install the .NET SDK or place the legacy .NET 6 SDK under .tools\dotnet.'
}

$project = Join-Path $RepoDir 'Tools\CourseStudioManager\CourseStudioManager.csproj'
if (-not (Test-Path -LiteralPath $project -PathType Leaf)) { throw "No manager project at $project." }

& $dotnetCommand build $project -c $Configuration -v q --no-incremental
if ($LASTEXITCODE -ne 0) { throw "The Course Studio Manager build failed (exit $LASTEXITCODE)." }

$built = Join-Path $RepoDir ('Tools\CourseStudioManager\bin\' + $Configuration + '\net8.0-windows')
foreach ($need in @('CourseStudioManager.exe', 'CourseStudioManager.dll', 'CourseStudioManager.runtimeconfig.json', 'CourseStudioManager.deps.json')) {
  $path = Join-Path $built $need
  if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "The build wrote no $need under $built." }
}

# The app.manifest the SDK would emit stays out: the release archive audit forbids .manifest files,
# so DPI awareness is carried by ApplicationHighDpiMode in the exe instead.
foreach ($stray in Get-ChildItem -LiteralPath $built -File -Recurse | Where-Object { $_.Extension -eq '.manifest' }) {
  Remove-Item -LiteralPath $stray.FullName -Force
}

if (-not [string]::IsNullOrWhiteSpace($OutputDirectory)) {
  $dest = Join-Path $RepoDir $OutputDirectory
  New-Item -ItemType Directory -Force -Path $dest | Out-Null
  foreach ($need in @('CourseStudioManager.exe', 'CourseStudioManager.dll', 'CourseStudioManager.runtimeconfig.json', 'CourseStudioManager.deps.json')) {
    Copy-Item -LiteralPath (Join-Path $built $need) -Destination (Join-Path $dest $need) -Force
  }
  Write-Host ("Course Studio Manager copied to $dest")
}

Write-Host ("Course Studio Manager built ($Configuration): $built")
