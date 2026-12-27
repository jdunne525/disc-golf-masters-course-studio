[CmdletBinding()]
param(
    [string]$TempRoot
)

# Offline checks for Tools/Set-CourseLayouts.ps1 in a disposable folder: nothing here touches the
# player's library or the game. The script stages the new JSON and keeps a backup; these checks say what
# it refuses before staging anything, and what the staged file holds.

$ErrorActionPreference = 'Stop'
$scriptPath = Join-Path $PSScriptRoot 'Set-CourseLayouts.ps1'
$root = if ([string]::IsNullOrWhiteSpace($TempRoot)) { [IO.Path]::Combine([IO.Path]::GetTempPath(), 'dgm-set-course-layouts-test-' + [Guid]::NewGuid().ToString('N')) } else { $TempRoot }
[IO.Directory]::CreateDirectory($root) | Out-Null

function Course([string]$Name, [string]$Body) {
    $path = Join-Path $root ($Name + '.json')
    [IO.File]::WriteAllText($path, $Body)
    return $path
}

function Layouts([string]$Name, [string]$Body) {
    $path = Join-Path $root ($Name + '.layouts.json')
    [IO.File]::WriteAllText($path, $Body)
    return $path
}

function Run([string]$CoursePath, [string]$LayoutsFilePath, [string]$Extra, [string]$Tag) {
    $suffix = if ([string]::IsNullOrWhiteSpace($Tag)) { [Guid]::NewGuid().ToString('N') } else { $Tag }
    $staged = Join-Path $root ([IO.Path]::GetFileName($CoursePath) + '.staged-' + $suffix)
    $backup = Join-Path $root ([IO.Path]::GetFileName($CoursePath) + '.backup-' + $suffix)
    # Splat a hashtable, not an array: an array is bound positionally and '-StagingPath' arrives as a
    # positional argument the script has none of.
    $arguments = @{
        CoursePath = $CoursePath
        LayoutsPath = $LayoutsFilePath
        StagingPath = $staged
        BackupPath = $backup
    }
    if ($Extra -eq '-Overwrite') { $arguments.Overwrite = $true }
    $output = [System.Collections.Generic.List[string]]::new()
    $ok = $true
    try {
        # The script's own throw is the refusal; merging stderr into the pipeline would turn it into an
        # error record and report the run as clean.
        & $scriptPath @arguments | ForEach-Object { $output.Add([string]$_) }
    } catch {
        $ok = $false
        $output.Add($_.Exception.Message)
    }
    return @{ Ok = $ok; Staged = $staged; Backup = $backup; Output = ($output -join ' | ') }
}

$passes = 0
$failures = [System.Collections.Generic.List[string]]::new()
function Assert([bool]$Condition, [string]$What, [string]$Detail = '') {
    if ($Condition) { $script:passes++ } else { $script:failures.Add("$What$(if ($Detail) { ' -- ' + $Detail })") }
}

# A course with no layouts takes a list that keeps every other field.
$plain = Course 'nine' '{"schemaVersion":2,"id":"nine","name":"Nine Holes","baseCourse":"CanonPark","description":"keep me","holes":[{"par":3,"lengthMeters":60},{"par":4,"lengthMeters":120}]}'
$two = Layouts 'two' '{"layouts":[{"id":"white-a","name":"White A","default":true},{"id":"red-b","name":"Red B","holes":{"2":{"par":5,"teeVariant":"Red","pinVariant":"Black"}}}]}'
$run = Run $plain $two ''
Assert $run.Ok 'a plain course takes a layout list' $run.Output
Assert ([IO.File]::Exists($run.Staged)) 'the new JSON is staged, not written onto the course'
Assert (-not ([IO.File]::Exists($run.Staged + '.tmp'))) 'nothing else is left beside the staged file'
$stagedText = [IO.File]::ReadAllText($run.Staged)
$stagedFlat = $stagedText.Replace(' ', '').Replace("`n", '')
Assert ($stagedFlat.Contains('"description"')) 'the course keeps the fields it already had'
Assert ($stagedFlat.Contains('"teeVariant":"Red"')) 'the red tee is written in the loader spelling' $stagedText
Assert ($stagedFlat.Contains('"hole":2')) 'the override names the hole it changes' $stagedText
Assert ([IO.File]::Exists($run.Backup)) 'the original course is copied out before anything changes'
Assert (([IO.File]::ReadAllText($run.Backup)).Contains('"description":"keep me"')) 'the backup holds the course exactly as it was'
Assert (([IO.File]::ReadAllText($plain)).Contains('"holes":[{')) 'the course file itself is untouched by a staging run'

# A variant may name nothing on a hole; a row that overrides nothing is refused rather than written.
$emptyRow = Layouts 'empty-row' '{"layouts":[{"id":"blue-c","name":"Blue C","holes":{"1":{}}}]}'
$refused = Run $plain $emptyRow ''
Assert (-not $refused.Ok) 'a hole row that overrides nothing is refused' $refused.Output

# A field this script does not write is refused rather than dropped, so a browser-editor layout file
# cannot lose its geometry through the window.
$mapRow = Layouts 'map-row' '{"layouts":[{"id":"blue-c","name":"Blue C","holes":{"1":{"lengthMeters":120,"mapTeePosition":{"x":1,"y":2,"z":3}}}]}'
$geometryRefused = Run $plain $mapRow ''
Assert (-not $geometryRefused.Ok) 'a hole row carrying a map position is refused' $geometryRefused.Output
Assert ($geometryRefused.Output.Contains('mapTeePosition')) 'the refusal names the field it cannot write' $geometryRefused.Output
Assert (-not ([IO.File]::Exists($refused.Staged))) 'a refusal leaves no staged file'

# Rules that stop before staging anything.
$duplicate = Layouts 'duplicate' '{"layouts":[{"id":"white-a","name":"White A"},{"id":"white-a","name":"White Again"}]}'
Assert (-not (Run $plain $duplicate '').Ok) 'a layout id named twice is refused'
$badId = Layouts 'bad-id' '{"layouts":[{"id":"White A!","name":"White A"}]}'
Assert (-not (Run $plain $badId '').Ok) 'an id the loader would refuse is refused'
$tooFar = Layouts 'too-far' '{"layouts":[{"id":"white-a","name":"White A","holes":{"9":{"par":3}}}]}'
Assert (-not (Run $plain $tooFar '').Ok) 'a hole number past the course is refused'
$badPar = Layouts 'bad-par' '{"layouts":[{"id":"white-a","name":"White A","holes":{"1":{"par":12}}}]}'
Assert (-not (Run $plain $badPar '').Ok) 'a par outside 1-8 is refused'
$badVariant = Layouts 'bad-variant' '{"layouts":[{"id":"white-a","name":"White A","holes":{"1":{"teeVariant":"Purple"}}}]}'
Assert (-not (Run $plain $badVariant '').Ok) 'a tee pad the game does not answer to is refused'
$twoDefaults = Layouts 'two-defaults' '{"layouts":[{"id":"white-a","name":"White A","default":true},{"id":"red-b","name":"Red B","default":true}]}'
Assert (-not (Run $plain $twoDefaults '').Ok) 'two default layouts are refused'
$noLayouts = Layouts 'none' '{"layouts":[]}'
Assert (-not (Run $plain $noLayouts '').Ok) 'an empty layout list is refused rather than clearing the course'

# autoLayout cannot be combined with layouts, and an existing layout list needs -Overwrite.
$auto = Course 'auto' '{"schemaVersion":2,"id":"auto","name":"Auto Nine","baseCourse":"CanonPark","autoLayout":"long","mapScene":{"bundlePath":"Maps/auto-map/scene.bundle","scenePath":"Assets/Scenes/Auto.unity"},"holes":[{"par":3,"lengthMeters":60},{"par":4,"lengthMeters":120}]}'
Assert (-not (Run $auto $two '').Ok) 'a course that uses autoLayout cannot take layouts'

$loaded = Course 'loaded' '{"schemaVersion":2,"id":"loaded","name":"Loaded Nine","baseCourse":"CanonPark","holes":[{"par":3,"lengthMeters":60},{"par":4,"lengthMeters":120}],"layouts":[{"id":"white-a","name":"White A","default":true}]}'
Assert (-not (Run $loaded $two '').Ok) 'a course that already carries layouts is refused without -Overwrite'
$overwritten = Run $loaded $two '-Overwrite'
Assert $overwritten.Ok 'a course that already carries layouts is replaced with -Overwrite' $overwritten.Output
Assert ([IO.File]::Exists($overwritten.Backup)) 'the replaced course still has its backup'
Assert (([IO.File]::ReadAllText($loaded)).Contains('"white-a"')) 'the course file is unchanged until the staged file is installed'

# Paths are refused rather than guessed: the backup file must not already exist.
$firstBackup = Join-Path $root 'loaded.json.backup-fixed'
$firstStaged = Join-Path $root 'loaded.json.staged-fixed'
$arguments = @{ CoursePath = $loaded; LayoutsPath = $two; StagingPath = $firstStaged; BackupPath = $firstBackup; Overwrite = $true }
& $scriptPath @arguments | Out-Null
$second = $false
try { & $scriptPath @arguments | Out-Null } catch { $second = $true; Write-Host ('second run refused: ' + $_.Exception.Message) }
Assert $second 'a second run with the same backup path is refused instead of overwriting the backup'

[IO.Directory]::Delete($root, $true)
foreach ($failure in $failures) { Write-Host "FAIL $failure" }
if ($failures.Count -gt 0) { throw "$($failures.Count) layout-writer check(s) failed of $($passes + $failures.Count)." }
Write-Host "Course layout writer checks passed: $($passes) checks (staging, kept fields, backup, and the refusals)."
