[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$CoursePath,
    [Parameter(Mandatory = $true)][string]$PluginDirectory,
    [string]$PackageRoot
)

$ErrorActionPreference = 'Stop'
$allowedBases = @('CanonPark', 'MinokaSprings', 'BaldurDgc', 'MapleHill', 'ChampionsLanding', 'WinthropGold', 'NokiaDiscGolfPark', 'Terminalen')
$errors = [System.Collections.Generic.List[string]]::new()
$warnings = [System.Collections.Generic.List[string]]::new()
$courseFullPath = (Resolve-Path -LiteralPath $CoursePath).Path
$courseDirectory = Split-Path -Parent $courseFullPath
$pluginRoot = [IO.Path]::GetFullPath($PluginDirectory).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)

# The loader resolves a course's mapScene.bundlePath against its content root, not against the plugin
# folder: a course-library.txt pointer beside the dll moves player content into a library outside the
# game, and the plugin folder then holds program files only. Validating against the plugin folder alone
# reported every imported map in a pointer library as a missing bundle, so this follows the same rule as
# DgmCustomCourses.ContentRoots - the pointer when it names an absolute folder, else the plugin folder.
function Add-Error([string]$Message) { $script:errors.Add($Message) }
function Add-Warning([string]$Message) { $script:warnings.Add($Message) }

$contentRoot = $pluginRoot
$contentRootSource = 'the plugin folder'
# The root is named $PackageRoot, not $ContentRoot: PowerShell variable names are not case sensitive, so
# a parameter called $ContentRoot would be the same variable as $contentRoot below and read back the value
# this block had just written into it.
if ($PackageRoot)
{
    $contentRoot = [IO.Path]::GetFullPath($PackageRoot).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
    $contentRootSource = 'the -PackageRoot given'
}
else
{
    $pointer = Join-Path $pluginRoot 'course-library.txt'
    if (Test-Path -LiteralPath $pointer -PathType Leaf)
    {
        $pointed = ((Get-Content -LiteralPath $pointer -Raw) -split "`n")[0].Trim()
        if ($pointed -and [IO.Path]::IsPathRooted($pointed))
        {
            $contentRoot = [IO.Path]::GetFullPath($pointed).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
            $contentRootSource = 'the course-library.txt pointer beside the dll'
        }
        else
        {
            Add-Warning "course-library.txt at '$pointer' names no absolute folder; package paths are read against the plugin folder."
        }
    }
}
function Test-Number($Value) {
    if ($null -eq $Value -or $Value -is [bool]) { return $false }
    [double]$parsed = 0
    $invariant = [Globalization.CultureInfo]::InvariantCulture
    $text = [System.Convert]::ToString($Value, $invariant)
    return ([double]::TryParse($text, [Globalization.NumberStyles]::Float, $invariant, [ref]$parsed) -and
        -not [double]::IsNaN($parsed) -and -not [double]::IsInfinity($parsed))
}
function Test-RelativePackagePath([string]$Value) {
    if ([string]::IsNullOrWhiteSpace($Value) -or [IO.Path]::IsPathRooted($Value) -or $Value.StartsWith('/') -or $Value.StartsWith('\')) { return $false }
    $segments = $Value.Replace('\', '/').Split('/')
    return -not ($segments -contains '' -or $segments -contains '.' -or $segments -contains '..')
}
function Resolve-PackageFile([string]$RelativePath, [string]$Label) {
    if (-not (Test-RelativePackagePath $RelativePath)) {
        Add-Error "$Label must be a safe relative path: $RelativePath"
        return $null
    }
    $candidate = [IO.Path]::GetFullPath((Join-Path $contentRoot ($RelativePath.Replace('/', [IO.Path]::DirectorySeparatorChar))))
    $prefix = $contentRoot + [IO.Path]::DirectorySeparatorChar
    if (-not $candidate.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        Add-Error "$Label escapes the Course Studio content folder ($contentRoot): $RelativePath"
        return $null
    }
    if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) {
        Add-Error "$Label file is missing: $candidate"
        return $null
    }
    return $candidate
}
function Test-UnityFsBundle([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    try {
        $header = New-Object byte[] 7
        $read = $stream.Read($header, 0, $header.Length)
        return $read -eq 7 -and [Text.Encoding]::ASCII.GetString($header, 0, $read) -eq 'UnityFS'
    }
    finally { $stream.Dispose() }
}

try {
    $course = Get-Content -LiteralPath $courseFullPath -Raw | ConvertFrom-Json
}
catch {
    throw "Could not parse course JSON '$courseFullPath': $($_.Exception.Message)"
}

if ($course.schemaVersion -notin @(1, 2)) { Add-Error 'schemaVersion must be 1 or 2.' }
if ($null -ne $course.mapLighting -and $null -ne $course.mapLighting.suppressedEmissionTextures) {
    $names = $course.mapLighting.suppressedEmissionTextures
    if ($names -isnot [array] -or $names.Count -gt 32) { Add-Error 'mapLighting.suppressedEmissionTextures must be an array of at most 32 texture names.' }
    else {
        foreach ($name in $names) {
            if ($name -isnot [string] -or [string]::IsNullOrWhiteSpace($name) -or $name.Length -gt 128) { Add-Error 'Invalid suppressed emission texture name.' }
        }
    }
}
if ($null -ne $course.mapLighting -and $null -ne $course.mapLighting.hiddenLightFixtureTextures) {
    $names = $course.mapLighting.hiddenLightFixtureTextures
    if ($names -isnot [array] -or $names.Count -gt 32) { Add-Error 'mapLighting.hiddenLightFixtureTextures must be an array of at most 32 texture names.' }
    else {
        foreach ($name in $names) {
            if ($name -isnot [string] -or [string]::IsNullOrWhiteSpace($name) -or $name.Length -gt 128) { Add-Error 'Invalid light fixture texture name.' }
        }
    }
}
if ($null -ne $course.mapLighting -and $null -ne $course.mapLighting.suppressedLightRoots) {
    $roots = $course.mapLighting.suppressedLightRoots
    if ($roots -isnot [array] -or $roots.Count -gt 32) { Add-Error 'mapLighting.suppressedLightRoots must be an array of at most 32 hierarchy paths.' }
    else {
        foreach ($root in $roots) {
            if ($root -isnot [string] -or [string]::IsNullOrWhiteSpace($root) -or $root.Length -gt 256) { Add-Error 'Invalid suppressed light root path.' }
        }
    }
}
if ($course.id -isnot [string] -or $course.id -notmatch '^[A-Za-z0-9_-]{1,48}$') {
    Add-Error 'id must contain 1-48 ASCII letters, digits, underscores, or hyphens.'
}
else {
    foreach ($otherCourseFile in Get-ChildItem -LiteralPath $courseDirectory -Filter '*.json' -File) {
        if ([string]::Equals($otherCourseFile.FullName, $courseFullPath, [StringComparison]::OrdinalIgnoreCase)) { continue }
        try {
            $otherCourse = Get-Content -LiteralPath $otherCourseFile.FullName -Raw | ConvertFrom-Json
            if ($otherCourse.id -is [string] -and
                [string]::Equals($otherCourse.id, $course.id, [StringComparison]::OrdinalIgnoreCase)) {
                Add-Error "Duplicate course id '$($course.id)' also appears in '$($otherCourseFile.Name)'."
            }
        }
        catch {
            # A malformed unrelated file is reported when that course is validated directly.
        }
    }
}
if ([string]::IsNullOrWhiteSpace([string]$course.name) -or $course.name.Length -gt 64) { Add-Error 'name must contain 1-64 characters.' }
if ($course.baseCourse -notin $allowedBases) { Add-Error "baseCourse '$($course.baseCourse)' is not a known DGM built-in ID." }
$holes = @()
if ($null -ne $course.holes) { $holes = @($course.holes) }
if ($holes.Count -lt 1 -or $holes.Count -gt 18) { Add-Error 'holes must contain 1-18 entries.' }
if (-not [string]::IsNullOrWhiteSpace([string]$course.autoLayout)) {
    if ($course.autoLayout -ne 'long') { Add-Error "autoLayout must be empty or 'long'." }
    if ($null -eq $course.mapScene) { Add-Error 'autoLayout requires an imported mapScene.' }
    if (@($holes | Where-Object { $null -ne $_.mapTeePosition -or $null -ne $_.mapBasketPosition }).Count -gt 0) {
        Add-Error 'autoLayout cannot be combined with explicit map tee or basket positions.'
    }
}

# Course layouts: selectable tee/basket variants over the same holes. Mirrors the loader's
# Domain/CourseDefinition.cs validation so a package cannot ship a layout the loader rejects.
$variantNames = @('Default', 'Blue', 'Red', 'Yellow', 'Black')
$layoutList = @()
if ($null -ne $course.layouts) {
    $layoutList = @($course.layouts)
    if ($layoutList.Count -gt 12) { Add-Error 'layouts may contain at most 12 entries.' }
    if (-not [string]::IsNullOrWhiteSpace([string]$course.autoLayout)) { Add-Error 'autoLayout cannot be combined with layouts; automatic placement produces one layout.' }
    $layoutIds = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $declaredDefault = 0
    $layoutIndex = 0
    foreach ($layout in $layoutList) {
        if ($null -eq $layout -or $layout.id -isnot [string] -or $layout.id -cnotmatch '^[a-z0-9][a-z0-9_-]{0,31}$') {
            Add-Error "layouts[$layoutIndex].id must be a 1-32 character lowercase slug of ASCII letters, digits, hyphens, or underscores."
        }
        elseif (-not $layoutIds.Add($layout.id)) {
            Add-Error "Duplicate course layout id '$($layout.id)'."
        }
        if ($null -eq $layout -or $layout.name -isnot [string] -or [string]::IsNullOrWhiteSpace([string]$layout.name) -or $layout.name.Length -gt 64) {
            Add-Error "layouts[$layoutIndex].name must contain 1-64 characters."
        }
        if ($null -ne $layout -and $layout.PSObject.Properties.Name -contains 'default' -and $layout.default) { $declaredDefault++ }
        $layoutHoles = @()
        if ($null -ne $layout.holes) { $layoutHoles = @($layout.holes) }
        $isDefault = $declaredDefault -eq 1 -and $null -ne $layout -and $layout.PSObject.Properties.Name -contains 'default' -and $layout.default
        $isFirst = $layoutIndex -eq 0
        if ($layoutHoles.Count -eq 0 -and -not $isDefault -and -not ($isFirst -and $declaredDefault -eq 0)) {
            Add-Error "Layout '$($layout.id)' overrides no holes; a non-default layout must override at least one hole."
        }
        $seenHoleNumbers = @{}
        $holeIndexInLayout = 0
        foreach ($overrideHole in $layoutHoles) {
            if ($null -eq $overrideHole) { Add-Error "layouts[$layoutIndex].holes[$holeIndexInLayout] is null."; $holeIndexInLayout++; continue }
            if (-not (Test-Number $overrideHole.hole) -or [double]$overrideHole.hole -lt 1 -or [double]$overrideHole.hole -gt $holes.Count -or [double]$overrideHole.hole -ne [math]::Truncate([double]$overrideHole.hole)) {
                Add-Error "layouts[$layoutIndex].holes[$holeIndexInLayout].hole must be a whole hole number between 1 and $($holes.Count)."
            }
            elseif ($seenHoleNumbers.ContainsKey([int]$overrideHole.hole)) {
                Add-Error "Layout '$($layout.id)' overrides hole $($overrideHole.hole) more than once."
            }
            else { $seenHoleNumbers[[int]$overrideHole.hole] = $true }
            if ($null -ne $overrideHole.par -and (-not (Test-Number $overrideHole.par) -or [double]$overrideHole.par -lt 1 -or [double]$overrideHole.par -gt 8)) {
                Add-Error "layouts[$layoutIndex].holes[$holeIndexInLayout].par must be between 1 and 8."
            }
            if ($null -ne $overrideHole.lengthMeters -and (-not (Test-Number $overrideHole.lengthMeters) -or [double]$overrideHole.lengthMeters -lt 1 -or [double]$overrideHole.lengthMeters -gt 2000)) {
                Add-Error "layouts[$layoutIndex].holes[$holeIndexInLayout].lengthMeters must be between 1 and 2000."
            }
            foreach ($variantName in @('teeVariant', 'pinVariant')) {
                $variant = $overrideHole.$variantName
                if ($null -ne $variant -and ($variant -isnot [string] -or $variant -notin $variantNames)) {
                    $variantKind = if ($variantName -eq 'teeVariant') { 'tee variant' } else { 'basket pin variant' }
                    Add-Error "layouts[$layoutIndex].holes[$holeIndexInLayout].$variantName must name a DGM ${variantKind}: Default, Blue, Red, Yellow, Black."
                }
            }
            foreach ($positionName in @('mapTeePosition', 'mapBasketPosition')) {
                $position = $overrideHole.$positionName
                if ($null -ne $position) {
                    foreach ($axis in @('x', 'y', 'z')) {
                        if (-not (Test-Number $position.$axis) -or [math]::Abs([double]$position.$axis) -gt 10000) {
                            Add-Error "layouts[$layoutIndex].holes[$holeIndexInLayout].$positionName.$axis is outside the supported range."
                        }
                    }
                }
            }
            foreach ($offsetName in @('teeOffset', 'basketOffset')) {
                $offset = $overrideHole.$offsetName
                if ($null -ne $offset) {
                    foreach ($axis in @('right', 'up', 'forward')) {
                        if ($null -ne $offset.$axis -and (-not (Test-Number $offset.$axis))) {
                            Add-Error "layouts[$layoutIndex].holes[$holeIndexInLayout].$offsetName.$axis must be a number."
                        }
                    }
                }
            }
            $holeIndexInLayout++
        }
        $layoutIndex++
    }
    if ($declaredDefault -gt 1) { Add-Error 'At most one layout may be marked default.' }
}

# Cards live in Maps\ beside the source document and the bundle, not beside the JSON; an older
# install may still hold them beside the JSON, so both places are accepted.
$cardDirectory = Join-Path (Split-Path -Parent $courseDirectory) 'Maps'
if (-not (Test-Path -LiteralPath $cardDirectory -PathType Container)) { $cardDirectory = $courseDirectory }
if (-not [string]::IsNullOrWhiteSpace([string]$course.courseCardImage)) {
    if ([IO.Path]::GetFileName([string]$course.courseCardImage) -cne [string]$course.courseCardImage -or $course.courseCardImage -notmatch '\.png$') {
        Add-Error 'courseCardImage must be a PNG filename in Maps\.'
    }
    elseif (-not (Test-Path -LiteralPath (Join-Path $cardDirectory $course.courseCardImage) -PathType Leaf) -and
            -not (Test-Path -LiteralPath (Join-Path $courseDirectory $course.courseCardImage) -PathType Leaf)) {
        Add-Error "Course card image is missing: $($course.courseCardImage)"
    }
}

$holeIndex = 0
foreach ($hole in $holes) {
    if ($null -eq $hole) { Add-Error "holes[$holeIndex] is null."; $holeIndex++; continue }
    if (-not (Test-Number $hole.par) -or [double]$hole.par -lt 1 -or [double]$hole.par -gt 8 -or [double]$hole.par -ne [math]::Truncate([double]$hole.par)) {
        Add-Error "holes[$holeIndex].par must be an integer from 1 to 8."
    }
    if (-not (Test-Number $hole.lengthMeters) -or [double]$hole.lengthMeters -lt 1 -or [double]$hole.lengthMeters -gt 2000 -or [double]$hole.lengthMeters -ne [math]::Truncate([double]$hole.lengthMeters)) {
        Add-Error "holes[$holeIndex].lengthMeters must be an integer from 1 to 2000."
    }
    if ($null -ne $hole.shotLimit -and (-not (Test-Number $hole.shotLimit) -or [double]$hole.shotLimit -lt 0 -or [double]$hole.shotLimit -gt 20 -or [double]$hole.shotLimit -ne [math]::Truncate([double]$hole.shotLimit))) {
        Add-Error "holes[$holeIndex].shotLimit must be an integer from 0 to 20."
    }
    foreach ($visibility in @('teeEnabled', 'cardEnabled', 'basketEnabled')) {
        $value = $hole.$visibility
        if ($null -ne $value -and $value -isnot [bool]) { Add-Error "holes[$holeIndex].$visibility must be true or false." }
    }
    $zones = @()
    if ($null -ne $hole.obZones) { $zones = @($hole.obZones) }
    if ($zones.Count -gt 12) { Add-Error "holes[$holeIndex].obZones may contain at most 12 zones." }
    $zoneIndex = 0
    foreach ($zone in $zones) {
        $points = @()
        if ($null -ne $zone.points) { $points = @($zone.points) }
        if ($points.Count -lt 3 -or $points.Count -gt 64) { Add-Error "holes[$holeIndex].obZones[$zoneIndex].points must contain 3-64 points." }
        foreach ($point in $points) {
            if (-not (Test-Number $point.right) -or -not (Test-Number $point.forward) -or [math]::Abs([double]$point.right) -gt 1000 -or [math]::Abs([double]$point.forward) -gt 1000) {
                Add-Error "holes[$holeIndex].obZones[$zoneIndex] has invalid right/forward coordinates."
            }
        }
        $zoneIndex++
    }
    if (-not [string]::IsNullOrWhiteSpace([string]$hole.cardImage)) {
        if ([IO.Path]::GetFileName([string]$hole.cardImage) -cne [string]$hole.cardImage -or $hole.cardImage -notmatch '\.png$') {
            Add-Error "holes[$holeIndex].cardImage must be a PNG filename in Maps\."
        }
        elseif (-not (Test-Path -LiteralPath (Join-Path $cardDirectory $hole.cardImage) -PathType Leaf) -and
                -not (Test-Path -LiteralPath (Join-Path $courseDirectory $hole.cardImage) -PathType Leaf)) {
            Add-Error "holes[$holeIndex].cardImage is missing: $($hole.cardImage)"
        }
    }
    $hasTee = $null -ne $hole.mapTeePosition
    $hasBasket = $null -ne $hole.mapBasketPosition
    if ($hasTee -ne $hasBasket) { Add-Error "holes[$holeIndex] must include both mapTeePosition and mapBasketPosition, or neither." }
    foreach ($positionName in @('mapTeePosition', 'mapBasketPosition')) {
        $position = $hole.$positionName
        if ($null -ne $position) {
            foreach ($axis in @('x', 'y', 'z')) {
                if (-not (Test-Number $position.$axis) -or [math]::Abs([double]$position.$axis) -gt 10000) {
                    Add-Error "holes[$holeIndex].$positionName.$axis is outside the supported range."
                }
            }
        }
    }
    $holeIndex++
}

if ($null -ne $course.mapScene) {
    if ([string]::IsNullOrWhiteSpace([string]$course.mapScene.scenePath) -or $course.mapScene.scenePath -notmatch '\.unity$' -or
        -not (Test-RelativePackagePath ([string]$course.mapScene.scenePath))) {
        Add-Error 'mapScene.scenePath must be a safe relative .unity asset path inside the bundle.'
    }
    $sceneBundle = Resolve-PackageFile ([string]$course.mapScene.bundlePath) 'mapScene.bundlePath'
    if ($sceneBundle -and -not (Test-UnityFsBundle $sceneBundle)) {
        Add-Error 'mapScene bundle does not have a UnityFS header.'
    }
    $dependencies = @()
    if ($null -ne $course.mapScene.dependencyBundlePaths) { $dependencies = @($course.mapScene.dependencyBundlePaths) }
    foreach ($dependency in $dependencies) {
        $dependencyBundle = Resolve-PackageFile ([string]$dependency) 'mapScene.dependencyBundlePaths'
        if ($dependencyBundle -and -not (Test-UnityFsBundle $dependencyBundle)) {
            Add-Error "mapScene.dependencyBundlePaths bundle does not have a UnityFS header: $dependency"
        }
    }
    $hasMapPositions = @($holes | Where-Object { $null -ne $_.mapTeePosition }).Count
    if ($hasMapPositions -gt 0 -and $hasMapPositions -ne $holes.Count) { Add-Error 'Supply imported-map positions for every hole or omit them from every hole.' }
    if ($null -ne $course.mapWorldBounds) {
        if (-not (Test-Number $course.mapWorldBounds.minX) -or -not (Test-Number $course.mapWorldBounds.maxX) -or
            -not (Test-Number $course.mapWorldBounds.minZ) -or -not (Test-Number $course.mapWorldBounds.maxZ) -or
            -not (Test-Number $course.mapWorldBounds.groundY) -or
            [double]$course.mapWorldBounds.maxX -le [double]$course.mapWorldBounds.minX -or
            [double]$course.mapWorldBounds.maxZ -le [double]$course.mapWorldBounds.minZ) {
            Add-Error 'mapWorldBounds must contain finite values with maxX > minX and maxZ > minZ.'
        }
    }
}
elseif (@($holes | Where-Object { $null -ne $_.mapTeePosition -or $null -ne $_.mapBasketPosition }).Count -gt 0) {
    Add-Error 'Imported map positions require mapScene.'
}

Write-Host "Course: $($course.name) [$($course.id)]"
Write-Host "Holes: $($holes.Count)"
Write-Host "Package paths read against $contentRoot ($contentRootSource)."
foreach ($warning in $warnings) { Write-Warning $warning }
foreach ($message in $errors) { Write-Error $message -ErrorAction Continue }
if ($errors.Count -gt 0) { throw "Course validation failed with $($errors.Count) error(s): $($errors -join ' | ')" }
Write-Host 'Course package validation passed.'
