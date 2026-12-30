<#
  TestGameAutomation.ps1 - offline checks for Tools/GameAutomation:
  every PowerShell script parses, the driver dry-runs without touching
  the game, and dialog-detect.py classifies captured frames by pixel
  fraction (dialog sample -> exit 0, dismissed/menu samples -> exit 1).
  The samples are the captures taken on this machine; if they are
  absent the parser check is skipped with a note, not a failure.
  This never launches the game.
#>
$ErrorActionPreference = 'Stop'
$fail = 0

foreach ($f in @('send-key.ps1', 'capture.ps1', 'set-mouse.ps1', 'drive-dgm.ps1')) {
    $path = Join-Path $PSScriptRoot "GameAutomation\$f"
    $tokens = $null; $errors = $null
    [System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$errors) | Out-Null
    if ($errors -and $errors.Count -gt 0) {
        Write-Host "FAIL parse ${f}: $($errors[0].Message)"; $fail++
    } else { Write-Host "ok parse $f" }
}

$dry = powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'GameAutomation\drive-dgm.ps1') -CourseId 'test-course' -DryRun 2>&1 | Out-String
if ($LASTEXITCODE -eq 0 -and $dry -match 'plan: course') {
    Write-Host "ok dry-run prints plan and touches nothing"
} else {
    Write-Host "FAIL dry-run exit=${LASTEXITCODE} out=$dry"; $fail++
}

$gameRunning = [bool](Get-Process -Name 'Disc Golf Masters' -ErrorAction SilentlyContinue)
if ($gameRunning) {
    Write-Host "FAIL dry-run left a game running (it must not launch)"; $fail++
} else { Write-Host "ok no game launched by dry-run" }

$tmp = $env:TEMP
$cases = @(
    @('dialog-sample.png', 0, 'dialog sample is present'),
    @('after-esc.png', 1, 'dismissed dialog is absent'),
    @('after-enter2.png', 1, 'menu page is not the dialog')
)
foreach ($case in $cases) {
    $p = Join-Path $tmp $case[0]
    if (-not (Test-Path $p)) {
        Write-Host "skip parser case $case[0] (sample not present)"; continue
    }
    $out = python (Join-Path $PSScriptRoot 'GameAutomation\dialog-detect.py') $p 2>&1 | Out-String
    if ($LASTEXITCODE -eq $case[1]) {
        Write-Host "ok parser: $($case[2]) - $out"
    } else {
        Write-Host "FAIL parser: $($case[2]) expected exit $($case[1]) got ${LASTEXITCODE} - $out"; $fail++
    }
}

if ($fail -gt 0) { Write-Host "FAILED: $fail check(s)"; exit 1 }
Write-Host "all GameAutomation checks passed"
