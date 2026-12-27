[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$CoursePath,
    [Parameter(Mandatory = $true)][string]$LayoutsPath,
    [Parameter(Mandatory = $true)][string]$StagingPath,
    [Parameter(Mandatory = $true)][string]$BackupPath,
    [switch]$Overwrite
)

# Put a layout list onto one installed course. The list is written by the Course Studio Manager's Layouts
# tab; the rules live here so a hand-written file is held to the same rules.
#
#   { "layouts": [
#       { "id": "white-a", "name": "White A", "default": true,
#         "holes": { "3": { "par": 4, "lengthMeters": 130, "teeVariant": "White", "pinVariant": "A" } } } ] }
#
# `holes` keys are 1-based hole numbers in the course's own hole order, and only the fields present
# override the base hole - a layout that overrides nothing plays the base holes. Tee and pin names are the
# game's pad and pin variants. Nothing else in the course JSON is touched: the card path, map scene,
# description and every other field travel unchanged, in the order the course file already had them.
#
# The new JSON goes to StagingPath, never onto the course. The caller validates the staged file with the
# loader's own schema before it replaces the course, and restores BackupPath if the loader rejects it.

$ErrorActionPreference = 'Stop'
# The names DGM's tee pads and basket pins answer to (BasketBehaviour.PinVariant), matched without case
# and written in the form the loader's own message lists.
$variantNames = @('Default', 'Blue', 'Red', 'Yellow', 'Black')

function Parse-Json([string]$Path) {
    if (-not [IO.File]::Exists($Path)) { throw "no file at $Path" }
    try { return ([IO.File]::ReadAllText($Path)) | ConvertFrom-Json }
    catch { throw "$Path is not readable JSON: $($_.Exception.Message)" }
}

function Assert-LayoutId([string]$Id) {
    if ($Id -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$') {
        throw "layout id '$Id' is not a safe id (letters, digits, dot, dash or underscore, 1-64 characters)"
    }
}

function Assert-Variant([object]$Value, [string]$Name) {
    if ($null -eq $Value) { return $null }
    $text = [string]$Value
    $match = $variantNames | Where-Object { $_ -ieq $text } | Select-Object -First 1
    if (-not $match) { throw "$Name must name a DGM variant ($($variantNames -join ', ')); got '$text'" }
    return $match
}

function Assert-Par([object]$Value) {
    if ($null -eq $Value) { return $null }
    $parsed = 0
    if (-not [int]::TryParse([string]$Value, [ref]$parsed) -or $parsed -lt 1 -or $parsed -gt 8) {
        throw 'par must be a whole number between 1 and 8'
    }
    return $parsed
}

function Assert-Length([object]$Value) {
    if ($null -eq $Value) { return $null }
    $parsed = 0
    if (-not [int]::TryParse([string]$Value, [ref]$parsed) -or $parsed -lt 1 -or $parsed -gt 2000) {
        throw 'lengthMeters must be a whole number between 1 and 2000'
    }
    return $parsed
}

$coursePath = (Resolve-Path -LiteralPath $CoursePath).Path
$layoutsPath = (Resolve-Path -LiteralPath $LayoutsPath).Path
$course = Parse-Json $coursePath
if (-not $course.PSObject.Properties['id'] -or -not $course.PSObject.Properties['name']) {
    throw "the course JSON at $coursePath has no id or name"
}
$holeCount = 0
if ($course.PSObject.Properties['holes']) { $holeCount = @($course.holes).Count }
if ($holeCount -lt 1) { throw 'the course has no holes, so no layout can be written onto it' }

$layouts = Parse-Json $layoutsPath
if (-not $layouts.PSObject.Properties['layouts']) { throw "the layout file at $layoutsPath has no layouts array" }
$listed = @($layouts.layouts)
if ($listed.Count -lt 1) { throw 'the layout file names no layout; drop the layouts from the window rather than writing an empty list' }
if ($listed.Count -gt 12) { throw 'a course carries at most 12 layouts' }

$seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
$defaults = 0
$built = New-Object 'System.Collections.Generic.List[object]'
foreach ($layout in $listed) {
    $id = [string]$layout.id
    Assert-LayoutId $id
    if (-not $seen.Add($id)) { throw "the layout file names '$id' twice" }
    $name = [string]$layout.name
    if ($name.Length -lt 1 -or $name.Length -gt 60) { throw "layout '$id' needs a name of 1-60 characters" }
    if ($layout.default) { $defaults += 1 }

    $holes = New-Object 'System.Collections.Generic.List[object]'
    if ($layout.PSObject.Properties['holes']) {
        foreach ($property in $layout.holes.PSObject.Properties) {
            $number = 0
            if (-not [int]::TryParse($property.Name, [ref]$number) -or $number -lt 1 -or $number -gt $holeCount) {
                throw "layout '$id' names hole $($property.Name), but the course has $holeCount hole(s)"
            }
            $row = $property.Value
            $entry = [ordered]@{ hole = $number }
            # This script writes the four fields the window offers. Anything else the loader supports -
            # map positions, yaw, offsets - is refused rather than quietly dropped, so a layout file
            # written by the browser editor cannot lose its geometry here.
            foreach ($field in @($row.PSObject.Properties.Name)) {
                if ($field -notin @('par', 'lengthMeters', 'teeVariant', 'pinVariant')) {
                    throw "layout '$id' hole $number carries '$field', which this script does not write; map positions, yaw and offsets are edited in the browser editor"
                }
            }
            $par = Assert-Par $row.par
            if ($null -ne $par) { $entry.par = $par }
            $length = Assert-Length $row.lengthMeters
            if ($null -ne $length) { $entry.lengthMeters = $length }
            $tee = Assert-Variant $row.teeVariant 'teeVariant'
            if ($null -ne $tee) { $entry.teeVariant = $tee }
            $pin = Assert-Variant $row.pinVariant 'pinVariant'
            if ($null -ne $pin) { $entry.pinVariant = $pin }
            if ($entry.Count -eq 1) { throw "layout '$id' hole $number overrides nothing; give it a par, a length, a tee or a pin, or drop the row" }
            $holes.Add($entry)
        }
    }
    $built.Add([ordered]@{ id = $id; name = $name; default = [bool]$layout.default; holes = $holes })
}
if ($defaults -gt 1) { throw 'at most one layout may be marked default' }

# The loader refuses layouts combined with autoLayout, so a course that carries one cannot take these.
if ($course.PSObject.Properties['autoLayout'] -and -not [string]::IsNullOrWhiteSpace([string]$course.autoLayout)) {
    throw "the course uses autoLayout ('$($course.autoLayout)'), which cannot be combined with layouts"
}
$hadLayouts = $course.PSObject.Properties['layouts'] -and @($course.layouts).Count -gt 0
if ($hadLayouts -and -not $Overwrite) {
    throw "the course already carries $(@($course.layouts).Count) layout(s); pass -Overwrite to replace them"
}

[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($BackupPath)) | Out-Null
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($StagingPath)) | Out-Null
if ([IO.File]::Exists($BackupPath)) { throw "the backup file already exists: $BackupPath" }
[IO.File]::Copy($coursePath, $BackupPath, $false)

$ordered = [ordered]@{}
foreach ($property in $course.PSObject.Properties) {
    if ($property.Name -eq 'layouts') { continue }
    $ordered[$property.Name] = $property.Value
}
$ordered['layouts'] = $built

$json = $ordered | ConvertTo-Json -Depth 12
# JSON paths keep '/' separators, the way the loader and the package tools read them.
$json = $json -replace '\\/', '/'
[IO.File]::WriteAllText($StagingPath, $json)

$defaultId = ($built | Where-Object { $_.default } | ForEach-Object { $_.id } | Select-Object -First 1)
Write-Host "layouts staged for '$($course.id)': $($built.Count) layout(s), default $(if ($defaultId) { $defaultId } else { 'the first layout' })"
Write-Host "staged: $StagingPath"
Write-Host "backup: $BackupPath"
