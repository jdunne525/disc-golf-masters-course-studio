[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$validator = Join-Path $PSScriptRoot 'ValidateCoursePackage.ps1'
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('dgm-course-validation-' + [Guid]::NewGuid().ToString('N'))
$pluginRoot = Join-Path $testRoot 'plugin'
$courseDirectory = Join-Path $pluginRoot 'Data'
$cardDirectory = Join-Path $pluginRoot 'Maps'
$mapDirectory = Join-Path $pluginRoot 'Maps\validation-smoke'
$coursePath = Join-Path $courseDirectory 'validation-smoke.json'
$bundlePath = Join-Path $mapDirectory 'scene.bundle'
$dependencyPath = Join-Path $mapDirectory 'dependencies\dependency.bundle'

function Write-ValidFixture {
    $document = [ordered]@{
        schemaVersion = 2
        id = 'validation-smoke'
        name = 'Validation Smoke Course'
        baseCourse = 'CanonPark'
        courseCardImage = 'course-card.png'
        holes = @(@{
            par = 3
            lengthMeters = 60
            cardImage = 'hole-card.png'
        })
        mapScene = [ordered]@{
            scenePath = 'Assets/Scenes/Validation.unity'
            bundlePath = 'Maps/validation-smoke/scene.bundle'
            dependencyBundlePaths = @('Maps/validation-smoke/dependencies/dependency.bundle')
        }
    }
    [IO.File]::WriteAllText($coursePath, ($document | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
    $document
}

function Get-ValidatorArguments([string]$TargetCourse, [string]$TargetPlugin, [hashtable]$ExtraArguments) {
    # One hashtable for the whole call: mixing named arguments with a splatted array here binds the extra
    # name as a positional argument and the validator answers "A positional parameter cannot be found".
    $arguments = @{ CoursePath = $TargetCourse; PluginDirectory = $TargetPlugin }
    foreach ($key in @($ExtraArguments.Keys)) { $arguments[$key] = $ExtraArguments[$key] }
    return $arguments
}

function Assert-ValidationFails([string]$ExpectedText, [string]$TargetCourse = $coursePath, [string]$TargetPlugin = $pluginRoot, [hashtable]$ExtraArguments = @{}) {
    $arguments = Get-ValidatorArguments $TargetCourse $TargetPlugin $ExtraArguments
    $failed = $false
    $output = @()
    try {
        $output = @(& $validator @arguments 2>&1)
    }
    catch {
        $failed = $true
        $output += $_.Exception.Message
    }
    if (-not $failed) { throw "Expected validation to fail with '$ExpectedText'." }
    $message = ($output | Out-String)
    if ($message -notmatch [regex]::Escape($ExpectedText)) {
        throw "Validation failed for an unexpected reason. Expected '$ExpectedText'; got: $message"
    }
}

function Assert-ValidationPasses([string]$TargetCourse = $coursePath, [string]$TargetPlugin = $pluginRoot, [hashtable]$ExtraArguments = @{}) {
    # The validator says what it did with Write-Host, which lives in the information stream, so every
    # stream is merged into one text here rather than reading only the success stream.
    $arguments = Get-ValidatorArguments $TargetCourse $TargetPlugin $ExtraArguments
    $output = ''
    try {
        $output = (& $validator @arguments *>&1 | Out-String)
    }
    catch {
        throw "Validation was expected to pass and failed: $($_.Exception.Message)"
    }
    if ($output -notmatch 'Course package validation passed') { throw "Validation did not report a pass: $output" }
    return $output
}

try {
    New-Item -ItemType Directory -Force -Path $courseDirectory, $cardDirectory, (Join-Path $mapDirectory 'dependencies') | Out-Null
    [IO.File]::WriteAllText($bundlePath, 'UnityFS 2021.3.16f1 synthetic test bundle', [Text.Encoding]::ASCII)
    [IO.File]::WriteAllText($dependencyPath, 'UnityFS 2021.3.16f1 synthetic dependency', [Text.Encoding]::ASCII)
    [IO.File]::WriteAllBytes((Join-Path $cardDirectory 'course-card.png'), [byte[]]@(1, 2, 3))
    [IO.File]::WriteAllBytes((Join-Path $cardDirectory 'hole-card.png'), [byte[]]@(1, 2, 3))
    $valid = Write-ValidFixture

    & $validator -CoursePath $coursePath -PluginDirectory $pluginRoot | Out-Null

    $valid.autoLayout = 'long'
    [IO.File]::WriteAllText($coursePath, ($valid | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
    & $validator -CoursePath $coursePath -PluginDirectory $pluginRoot | Out-Null
    $valid.holes[0].mapTeePosition = @{ x = 1; y = 2; z = 3 }
    [IO.File]::WriteAllText($coursePath, ($valid | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
    Assert-ValidationFails 'autoLayout cannot be combined with explicit map tee or basket positions'
    $valid = Write-ValidFixture

    # Course layouts: a valid variant set passes; the loader's rejection reasons fail the package.
    $valid.holes[0].mapTeePosition = @{ x = 1; y = 2; z = 3 }
    $valid.holes[0].mapBasketPosition = @{ x = 4; y = 2; z = 7 }
    $valid.layouts = @(
        [ordered]@{ id = 'white'; name = 'White'; default = $true },
        [ordered]@{ id = 'red'; name = 'Red'; holes = @([ordered]@{ hole = 1; lengthMeters = 45; mapTeePosition = @{ x = 0.5; y = 2; z = 1 } }) }
    )
    [IO.File]::WriteAllText($coursePath, ($valid | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
    & $validator -CoursePath $coursePath -PluginDirectory $pluginRoot | Out-Null

    # A layout may name the tee pad and basket pin its hole plays instead of moving positions.
    $valid.layouts[1].holes = @([ordered]@{ hole = 1; teeVariant = 'Red'; pinVariant = 'Yellow' })
    [IO.File]::WriteAllText($coursePath, ($valid | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
    & $validator -CoursePath $coursePath -PluginDirectory $pluginRoot | Out-Null
    $valid.layouts[1].holes = @([ordered]@{ hole = 1; teeVariant = 'Pink' })
    [IO.File]::WriteAllText($coursePath, ($valid | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
    Assert-ValidationFails 'holes[0].teeVariant must name a DGM tee variant'
    $valid.layouts[1].holes = @([ordered]@{ hole = 1; pinVariant = 'Pin 7' })
    [IO.File]::WriteAllText($coursePath, ($valid | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
    Assert-ValidationFails 'holes[0].pinVariant must name a DGM basket pin variant'
    $valid.layouts[1].holes = @([ordered]@{ hole = 1; lengthMeters = 45 })

    $valid.layouts[1].id = 'RED'
    [IO.File]::WriteAllText($coursePath, ($valid | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
    Assert-ValidationFails 'lowercase slug'
    $valid.layouts[1].id = 'white'
    [IO.File]::WriteAllText($coursePath, ($valid | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
    Assert-ValidationFails 'Duplicate course layout id'
    $valid.layouts[1].id = 'red'
    $valid.layouts[1].holes = @()
    [IO.File]::WriteAllText($coursePath, ($valid | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
    Assert-ValidationFails 'must override at least one hole'
    $valid.layouts[1].holes = @([ordered]@{ hole = 2 })
    [IO.File]::WriteAllText($coursePath, ($valid | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
    Assert-ValidationFails 'hole must be a whole hole number between 1 and 1'
    $valid.layouts[1].holes = @([ordered]@{ hole = 1; par = 9 })
    [IO.File]::WriteAllText($coursePath, ($valid | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
    Assert-ValidationFails 'par must be between 1 and 8'
    $valid = Write-ValidFixture
    $valid.autoLayout = 'long'
    $valid.layouts = @([ordered]@{ id = 'red'; name = 'Red'; holes = @([ordered]@{ hole = 1; lengthMeters = 45 }) })
    [IO.File]::WriteAllText($coursePath, ($valid | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
    Assert-ValidationFails 'autoLayout cannot be combined with layouts'
    $valid = Write-ValidFixture

    [IO.File]::WriteAllText($coursePath, '{', [Text.UTF8Encoding]::new($false))
    Assert-ValidationFails 'Could not parse course JSON'
    $valid = Write-ValidFixture

    Remove-Item -LiteralPath $bundlePath
    Assert-ValidationFails 'mapScene.bundlePath file is missing'
    [IO.File]::WriteAllText($bundlePath, 'UnityFS 2021.3.16f1 synthetic test bundle', [Text.Encoding]::ASCII)

    [IO.File]::WriteAllText($bundlePath, 'not a UnityFS scene bundle', [Text.Encoding]::ASCII)
    Assert-ValidationFails 'mapScene bundle does not have a UnityFS header'
    [IO.File]::WriteAllText($bundlePath, 'UnityFS 2021.3.16f1 synthetic test bundle', [Text.Encoding]::ASCII)

    Remove-Item -LiteralPath $dependencyPath
    Assert-ValidationFails 'mapScene.dependencyBundlePaths file is missing'
    [IO.File]::WriteAllText($dependencyPath, 'UnityFS 2021.3.16f1 synthetic dependency', [Text.Encoding]::ASCII)
    [IO.File]::WriteAllText($dependencyPath, 'not a UnityFS dependency bundle', [Text.Encoding]::ASCII)
    Assert-ValidationFails 'mapScene.dependencyBundlePaths bundle does not have a UnityFS header'
    [IO.File]::WriteAllText($dependencyPath, 'UnityFS 2021.3.16f1 synthetic dependency', [Text.Encoding]::ASCII)

    Remove-Item -LiteralPath (Join-Path $cardDirectory 'hole-card.png')
    Assert-ValidationFails 'hole-card.png'
    [IO.File]::WriteAllBytes((Join-Path $cardDirectory 'hole-card.png'), [byte[]]@(1, 2, 3))

    $valid.mapScene.scenePath = '../outside.unity'
    $valid.mapScene.bundlePath = '../outside.bundle'
    [IO.File]::WriteAllText($coursePath, ($valid | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
    Assert-ValidationFails 'safe relative .unity asset path'
    $valid = Write-ValidFixture

    $duplicate = $valid | ConvertTo-Json -Depth 12 | ConvertFrom-Json
    $duplicate.id = 'VALIDATION-SMOKE'
    $duplicatePath = Join-Path $courseDirectory 'duplicate.json'
    [IO.File]::WriteAllText($duplicatePath, ($duplicate | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
    Assert-ValidationFails 'Duplicate course id'

    # A library named by course-library.txt: the loader reads a course's mapScene.bundlePath against the
    # content root the pointer gives, not against the plugin folder, so validating a pointer library
    # against the plugin folder reported every imported map in it as a missing bundle. The validator
    # follows the same rule, and -PackageRoot names the root by hand for a package staged elsewhere.
    $libraryRoot = Join-Path $testRoot 'library'
    $libraryCourses = Join-Path $libraryRoot 'Data'
    $libraryCards = Join-Path $libraryRoot 'Maps'
    $libraryMapDirectory = Join-Path $libraryRoot 'Maps\validation-library'
    New-Item -ItemType Directory -Force -Path $libraryCourses, $libraryCards, (Join-Path $libraryMapDirectory 'dependencies') | Out-Null
    $valid = Write-ValidFixture
    # The library's course names a map folder that only exists in the library, so a resolution against the
    # plugin folder cannot pass by coincidence - the plugin folder still holds its own validation-smoke map.
    $valid.mapScene.bundlePath = 'Maps/validation-library/scene.bundle'
    $valid.mapScene.dependencyBundlePaths = @('Maps/validation-library/dependencies/dependency.bundle')
    $libraryCoursePath = Join-Path $libraryCourses 'validation-library.json'
    [IO.File]::WriteAllText($libraryCoursePath, ($valid | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText((Join-Path $libraryMapDirectory 'scene.bundle'), 'UnityFS 2021.3.16f1 synthetic test bundle', [Text.Encoding]::ASCII)
    [IO.File]::WriteAllText((Join-Path $libraryMapDirectory 'dependencies\dependency.bundle'), 'UnityFS 2021.3.16f1 synthetic dependency', [Text.Encoding]::ASCII)
    [IO.File]::WriteAllBytes((Join-Path $libraryCards 'course-card.png'), [byte[]]@(1, 2, 3))
    [IO.File]::WriteAllBytes((Join-Path $libraryCards 'hole-card.png'), [byte[]]@(1, 2, 3))

    $pointerPath = Join-Path $pluginRoot 'course-library.txt'
    [IO.File]::WriteAllText($pointerPath, $libraryRoot)
    $pointerOutput = Assert-ValidationPasses $libraryCoursePath $pluginRoot
    # The console wraps a long temp path across lines inside the captured text, so the names are compared
    # with whitespace removed rather than as literal substrings.
    if (($pointerOutput -replace '\s', '') -notmatch [regex]::Escape(($libraryRoot -replace '\s', ''))) {
        throw "The validator did not say it read the package paths against the pointed library: $pointerOutput"
    }
    # Naming the plugin folder by hand still reports the bundles missing, because they are not there:
    # the override chooses the root, it does not invent files. A hashtable literal in an argument list is
    # parsed as the splat operator here, so the overrides go through named variables.
    $pluginRootOverride = @{ PackageRoot = $pluginRoot }
    $libraryRootOverride = @{ PackageRoot = $libraryRoot }
    Assert-ValidationFails 'mapScene.bundlePath file is missing' $libraryCoursePath $pluginRoot $pluginRootOverride

    Remove-Item -LiteralPath $pointerPath
    Assert-ValidationFails 'mapScene.bundlePath file is missing' $libraryCoursePath $pluginRoot
    Assert-ValidationPasses $libraryCoursePath $pluginRoot $libraryRootOverride

    Write-Output 'Course package validation smoke checks passed: valid, malformed JSON, missing bundle/dependency, invalid scene/dependency headers, missing image, unsafe paths, duplicate ID, layout tee/pin variant names, and the course-library.txt content root.'
}
finally {
    $testFullPath = [IO.Path]::GetFullPath($testRoot)
    $tempPrefix = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if ($testFullPath.StartsWith($tempPrefix, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $testFullPath)) {
        Remove-Item -LiteralPath $testFullPath -Recurse -Force
    }
}
