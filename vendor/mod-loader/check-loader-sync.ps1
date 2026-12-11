# check-loader-sync.ps1 - does a mod repo's pinned copy of the loader still match the loader repo?
#
#   powershell -File vendor\mod-loader\check-loader-sync.ps1
#
# A mod that quietly edits its pinned copy ships against a loader nobody else has. The check is
# pinned into the mod repo beside the copy, so the build or release that would ship the drift fails
# on it. Same output shape as the mod repos' own tests: "== N passed, M failed ==".
#
# It needs the loader repo checked out to compare against. Without a checkout it says so and passes
# the drift check as a skip: a pinned copy is still verified against its own recorded hash.

[CmdletBinding()]
param(
    [string]$RepoDir = '',
    [string]$VendorDir = '',
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'
$script:pass = 0
$script:fail = 0

function Say([string]$Text) { if (-not $Quiet) { Write-Host $Text } }
function Check {
    param([string]$Name, $Ok)
    # a caller may hand a value that is merely present rather than a literal $true
    $isOk = if ($Ok -is [bool]) { $Ok } elseif ($Ok -eq $null) { $false }
           elseif ($Ok -is [string]) { $Ok.Length -gt 0 } else { [bool]$Ok }
    if ($isOk) { $script:pass++; Say "  ok   $Name" } else { $script:fail++; Say "  FAIL $Name" }
}

function Get-Sha256([string]$Path) {
    # Line endings folded to LF: a git checkout can rewrite them, and a pin recorded against CRLF
    # bytes would read as drift the moment the file was checked out with LF.
    $text = [System.IO.File]::ReadAllText($Path)
    $normalized = $text -replace "`r`n", "`n"
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($normalized)
    $digest = [System.Security.Cryptography.SHA256]::Create().ComputeHash($bytes)
    $hex = New-Object System.Text.StringBuilder
    foreach ($b in $digest) { [void]$hex.Append($b.ToString('x2')) }
    return $hex.ToString()
}

if (-not $RepoDir) { $RepoDir = Split-Path -Parent (Split-Path -Parent $PSScriptRoot) }
if (-not $VendorDir) { $VendorDir = Join-Path $RepoDir 'vendor\mod-loader' }

$lib = Join-Path $VendorDir 'ModLoader.ps1'
$pin = Join-Path $VendorDir 'pin.json'

if (-not (Test-Path -LiteralPath $lib)) {
    Check 'the pinned loader library is in the repo' $false
    Write-Host ''
    Write-Host "== $script:pass passed, $script:fail failed =="
    if ($script:fail -gt 0) { exit 1 } else { exit 0 }
}
Check 'the pinned loader library is in the repo' $true
Check 'and a pin records where it came from' (Test-Path -LiteralPath $pin)

$record = $null
if (Test-Path -LiteralPath $pin) {
    try { $record = Get-Content -LiteralPath $pin -Raw | ConvertFrom-Json } catch { $record = $null }
    Check 'and the pin reads as JSON' ($null -ne $record)
    $want = if ($record -and $record.sha256) { $record.sha256.ToLowerInvariant() } else { '' }
    Check 'and the pinned copy matches its recorded hash' `
        ($want -and ((Get-Sha256 $lib) -eq $want))
}

# where the loader repo is on this machine
$checkout = ''
$checkoutFile = Join-Path $RepoDir 'loader-repo.txt'
if (Test-Path -LiteralPath $checkoutFile) {
    $first = (Get-Content -LiteralPath $checkoutFile -Raw -ErrorAction SilentlyContinue) -split "`r?`n" |
        ForEach-Object { $_.Trim() } | Where-Object { $_ } | Select-Object -First 1
    if ($first) { $checkout = $first }
}
if (-not $checkout -or -not (Test-Path -LiteralPath $checkout)) {
    $sibling = Join-Path (Split-Path -Parent $RepoDir) 'DiscGolfMasters_ModLoader'
    if (Test-Path -LiteralPath $sibling) { $checkout = $sibling }
}

if (-not $checkout -or -not (Test-Path -LiteralPath $checkout)) {
    Say '  skip no loader repo checkout found (loader-repo.txt, or the sibling folder)'
} else {
    $source = 'loader\ModLoader.ps1'
    if ($record -and $record.sourcePath) { $source = $record.sourcePath -replace '/', '\' }
    $upstream = Join-Path $checkout $source
    Check 'and the loader repo holds that file' (Test-Path -LiteralPath $upstream)
    if (Test-Path -LiteralPath $upstream) {
        Check 'and the pinned copy is the loader repo'"'"'s current file' ((Get-Sha256 $upstream) -eq (Get-Sha256 $lib))
    }
}

Write-Host ''
Write-Host "== $script:pass passed, $script:fail failed =="
if ($script:fail -gt 0) { exit 1 } else { exit 0 }
