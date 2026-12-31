[CmdletBinding()]
param(
    # The course library (the folder a course-library.txt beside the plugin dll names): its
    # Data/ and Maps/ are the source for every package. A plugin folder with its own
    # Data/ and Maps/ works the same way.
    [Parameter(Mandatory = $true)][string]$PluginDirectory,
    # Where the three zips and their .sha256 sidecars land. dist/ by default (ignored in git).
    [string]$OutputDirectory = '',
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$PackageVersion = '1.0.0',
    [string]$Author = 'jdunne',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

# The three GlideLine-built courses this release ships, each with the Studio document in the
# repo's maps/ folder that built it. The document travels in the zip under Maps/, beside the
# card and the bundle, so a course installed from the zip can be edited and rebuilt without
# the original checkout.
$releaseCourses = @(
    [ordered]@{ Id = 'knoch-knolls-park-disc-golf-course'; Document = 'knoch-knolls-park-disc-golf-course.dgcourse.json' },
    [ordered]@{ Id = 'the-canyons-at-dellwood'; Document = 'the-canyons-at-dellwood.dgcourse.json' },
    [ordered]@{ Id = 'thunder-hollow'; Document = 'thunder-hollow.dgcourse.json' }
)

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { $OutputDirectory = Join-Path (Split-Path -Parent $PSScriptRoot) 'dist' }
$repoRoot = Split-Path -Parent $PSScriptRoot
$creator = Join-Path $PSScriptRoot 'New-CourseModPackage.ps1'
if (-not (Test-Path -LiteralPath $creator -PathType Leaf)) { throw "New-CourseModPackage.ps1 is missing from Tools." }
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null

foreach ($release in $releaseCourses) {
    $coursePath = Join-Path $PluginDirectory ("Data\" + $release.Id + '.json')
    if (-not (Test-Path -LiteralPath $coursePath -PathType Leaf)) {
        throw "Release course '$($release.Id)' is not installed at $coursePath."
    }
    $documentPath = Join-Path $repoRoot ("maps\" + $release.Document)
    if (-not (Test-Path -LiteralPath $documentPath -PathType Leaf)) {
        throw "Source document '$($release.Document)' is missing from the repo's maps/ folder."
    }
    $outputPath = Join-Path $OutputDirectory ($release.Id + '.zip')
    $permission = "Author's own GlideLine Studio course; source document: maps/$($release.Document)"
    # Named parameters written out, not splatted from an array: an array splat passes its
    # elements positionally, so '-PluginDirectory' would land as a value, not a name.
    if ($Force) {
        & $creator -CoursePath $coursePath -PluginDirectory $PluginDirectory -OutputPath $outputPath `
            -PackageVersion $PackageVersion -Author $Author -IncludeImportedAssets `
            -AssetPermissionReference $permission -SourceStudioDocument $release.Document `
            -StudioDocumentPath $documentPath -Force
    } else {
        & $creator -CoursePath $coursePath -PluginDirectory $PluginDirectory -OutputPath $outputPath `
            -PackageVersion $PackageVersion -Author $Author -IncludeImportedAssets `
            -AssetPermissionReference $permission -SourceStudioDocument $release.Document `
            -StudioDocumentPath $documentPath
    }
    if (-not (Test-Path -LiteralPath $outputPath -PathType Leaf) -or -not (Test-Path -LiteralPath ($outputPath + '.sha256') -PathType Leaf)) {
        throw "Package for '$($release.Id)' did not produce a zip and checksum sidecar at $outputPath."
    }
    Write-Host "Release zip ready: $outputPath"
}
Write-Host "Built $($releaseCourses.Count) course release zips in $OutputDirectory."
