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

function Get-Sha256Bytes([string]$Path) {
    # a built exe is bytes, not text, and Get-FileHash is not present on every Windows PowerShell
    $digest = [System.Security.Cryptography.SHA256]::Create().ComputeHash(
        [System.IO.File]::ReadAllBytes($Path))
    $hex = New-Object System.Text.StringBuilder
    foreach ($b in $digest) { [void]$hex.Append($b.ToString('x2')) }
    return $hex.ToString()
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

# what else the loader pins into a mod repo: its command line, and the manager a player opens. Both
# are said only when the copy is there - a mod repo pinned before them is not failing for their want.
$cli = Join-Path $VendorDir 'loader-cli.ps1'
if (Test-Path -LiteralPath $cli -PathType Leaf) {
    $cliWant = if ($record -and $record.cliSha256) { [string]$record.cliSha256 } else { '' }
    Check 'and the pinned command line matches its recorded hash' `
        ($cliWant -and ((Get-Sha256 $cli) -eq $cliWant.ToLowerInvariant()))
}
$ManagerName = 'DiscGolfMastersModManager'
$gui = Join-Path $VendorDir "$ManagerName.exe"
if (Test-Path -LiteralPath $gui -PathType Leaf) {
    $guiWant = if ($record -and $record.guiSha256) { [string]$record.guiSha256 } else { '' }
    $guiHash = Get-Sha256Bytes $gui
    Check 'and the pinned manager matches its recorded hash' ($guiWant -and ($guiHash -eq $guiWant))
    # The launcher is only a launcher: it runs the dll beside it, and a mod that ships the launcher alone
    # gives the player a shortcut that opens an error. Each file the pin records is checked against the
    # copy in vendor, hashed the way it was recorded - bytes for a dll, LF-folded text for json.
    $guiDll = Join-Path $VendorDir "$ManagerName.dll"
    Check 'and the pinned manager has its own dll beside the launcher' (Test-Path -LiteralPath $guiDll -PathType Leaf)
    if ($record -and $record.guiFiles) {
        foreach ($side in @($record.guiFiles.PSObject.Properties)) {
            $sidePath = Join-Path $VendorDir $side.Name
            if (-not (Test-Path -LiteralPath $sidePath -PathType Leaf)) {
                Check "and the pinned manager's $($side.Name) is there" $false
                continue
            }
            $sideHash = if ($side.Name -like '*.dll') { Get-Sha256Bytes $sidePath } else { Get-Sha256 $sidePath }
            Check "and the pinned manager's $($side.Name) matches its recorded hash" `
                ([string]$side.Value -and ($sideHash -eq ([string]$side.Value).ToLowerInvariant()))
        }
    }
}

# One manager, under the name the player sees. A vendor folder still holding the file this loader first
# built - ModLoaderGui.exe - means the pin was taken from an older loader, and a setup program that
# copies what it finds would ship two managers into one loader folder.
foreach ($retired in @('ModLoaderGui.exe', 'ModLoaderGui.dll')) {
    if (Test-Path -LiteralPath (Join-Path $VendorDir $retired) -PathType Leaf) {
        Check "and the retired $retired is out of vendor" $false
    }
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
        Check 'and the pinned copy is the loader repo current file' ((Get-Sha256 $upstream) -eq (Get-Sha256 $lib))
    }
}

Write-Host ''
Write-Host "== $script:pass passed, $script:fail failed =="
if ($script:fail -gt 0) { exit 1 } else { exit 0 }
