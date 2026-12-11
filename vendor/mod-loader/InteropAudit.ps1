# InteropAudit.ps1 - does the built plugin ask the installed game for a member the game does not
# have?
#
# A plugin is compiled against some set of assemblies; the game it loads into answers with the
# interop assemblies BepInEx generated from GameAssembly.dll. A call to a member that generation
# did not produce - `Rigidbody.velocity` on a build that only has `linearVelocity`, `LODGroup.SetLODs`
# on a build whose LODGroup has no setter - compiles happily and throws
# System.MissingMethodException when the *calling method* is JIT-compiled, which is before its own
# try block runs. No catch can see it. That is how one mod's patch stopped the game's FixedUpdate.
#
# So the release gate reads the plugin dll's member references and answers each one against the
# interop catalog: present by name, and present at the argument count the call site uses.
#
#   pwsh -File loader\InteropAudit.ps1 -PluginDll X.dll -InteropDir Y\interop
#   pwsh -File loader\InteropAudit.ps1 -PluginDll X.dll -InteropDir Y\interop -Json
#
# It needs System.Reflection.Metadata, which Windows PowerShell 5.1 does not have: run it under
# pwsh, which is what tools\interop-audit.ps1 does.

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$PluginDll,
    [Parameter(Mandatory = $true)][string]$InteropDir,
    # also answer references to these assemblies, for a plugin that calls BepInEx or the game's own
    # code: any dll in the interop folder is catalogued
    [string[]]$Assemblies = @(),
    # restrict the report to references into these assembly names (default: UnityEngine only plus
    # Assembly-CSharp, which is where the game's own types live)
    [string[]]$Only = @('UnityEngine', 'Assembly-CSharp'),
    [string[]]$IgnoreMembers = @(),
    # where to compile the reader against; defaults to the .NET reference pack the SDK installs
    [string]$RefDir = '',
    # answer every assembly the plugin asks, not only the game's own: used by the audit's own
    # fixture, whose fake assemblies carry generated names
    [switch]$AllAssemblies,
    [switch]$Json,
    [switch]$Detailed
)

$ErrorActionPreference = 'Stop'

# a list handed through -File arrives as one string when a caller joined it
function Expand-List([string[]]$In) {
    $out = @()
    foreach ($v in @($In)) {
        if (-not $v) { continue }
        if ($v -match '[;,]') { $out += @($v -split '[;,]' | ForEach-Object { $_.Trim() } | Where-Object { $_ }) }
        else { $out += $v }
    }
    return $out
}
$Only = Expand-List $Only
$IgnoreMembers = Expand-List $IgnoreMembers

if (-not (Test-Path -LiteralPath $PluginDll)) { throw "no plugin dll at $PluginDll" }
if (-not (Test-Path -LiteralPath $InteropDir)) { throw "no interop folder at $InteropDir" }

# ---- compile the reader ------------------------------------------------------------------------

$csPath = Join-Path $PSScriptRoot 'InteropAudit.cs'
if (-not (Test-Path -LiteralPath $csPath)) { throw "no $csPath beside this script" }
if (-not ('DgmInteropAudit' -as [type])) {
    $src = Get-Content -LiteralPath $csPath -Raw
    # Passing -ReferencedAssemblies replaces PowerShell's default set, and a compiled helper needs
    # real reference assemblies to compile against: the .NET reference pack the SDK installs. The
    # runtime then resolves the metadata types from the running PowerShell, which carries them.
    $refDirs = @()
    if ($RefDir) { $refDirs += $RefDir }
    $dotnetRoot = if (${env:DOTNET_ROOT}) { ${env:DOTNET_ROOT} } else { 'C:\Program Files\dotnet' }
    foreach ($root in @((Join-Path $dotnetRoot 'packs\Microsoft.NETCore.App.Ref'),
                        'C:\Program Files\dotnet\packs\Microsoft.NETCore.App.Ref')) {
        if (-not (Test-Path -LiteralPath $root)) { continue }
        foreach ($ver in @(Get-ChildItem -LiteralPath $root -Directory -ErrorAction SilentlyContinue |
                           Sort-Object { try { [version]$_.Name } catch { [version]'0.0' } } -Descending)) {
            foreach ($tfm in @(Get-ChildItem -LiteralPath (Join-Path $ver.FullName 'ref') -Directory -ErrorAction SilentlyContinue)) {
                $refDirs += $tfm.FullName
            }
        }
    }
    $compileError = $null
    foreach ($dir in $refDirs) {
        $refs = @(Get-ChildItem -LiteralPath $dir -Filter '*.dll' -File | ForEach-Object { $_.FullName })
        if (@($refs).Count -eq 0) { continue }
        try {
            Add-Type -TypeDefinition $src -ReferencedAssemblies $refs
            $compileError = $null
            break
        } catch {
            $compileError = $_
        }
    }
    if ($compileError) { throw "the interop audit could not be compiled: $($compileError.Exception.Message) (looked for a .NET reference pack in: $($refDirs -join ', '); pass -RefDir)" }
}

# ---- the two sides -----------------------------------------------------------------------------

$interopFiles = @(Get-ChildItem -LiteralPath $InteropDir -Filter '*.dll' -File | Sort-Object Name)
if (@($interopFiles).Count -eq 0) { throw "$InteropDir holds no dll; interop assemblies are generated on first run." }
$names = @($interopFiles | ForEach-Object { $_.Name })
$catalog = [DgmInteropAudit]::BuildCatalog($InteropDir, $names)

$refs = [DgmInteropAudit]::ReferencedMembers($PluginDll)

function InScope([string]$assembly) {
    if ($AllAssemblies) { return $true }
    if (@($Only).Count -eq 0) { return $true }
    foreach ($prefix in $Only) { if ($assembly -like "$prefix*") { return $true } }
    return $false
}

$missing = @()
$checked = 0
foreach ($ref in ($refs | Sort-Object -Unique)) {
    $parts = $ref.Split('|')
    if (@($parts).Count -lt 4) { continue }
    $assembly = $parts[0]
    $type = $parts[1]
    $member = $parts[2]
    $argc = $parts[3]
    if (-not (InScope $assembly)) { continue }
    if ($IgnoreMembers -contains $member) { continue }
    $answered = $false
    foreach ($asmName in $catalog.Keys) {
        $types = $catalog[$asmName]
        if (-not $types.ContainsKey($type)) { continue }
        $members = $types[$type]
        if (-not $members.ContainsKey($member)) {
            $missing += [pscustomobject]@{
                Assembly = $assembly; Type = $type; Member = $member; Args = [int]$argc
                Reason = 'member absent from installed interop'
                Catalogued = $asmName
            }
            $answered = $true; break
        }
        $overloads = $members[$member]
        if (($argc -eq '-1') -or $overloads.Contains([int]$argc)) { $answered = $true; break }
        $missing += [pscustomobject]@{
            Assembly = $assembly; Type = $type; Member = $member; Args = [int]$argc
            Reason = "no overload at that argument count (interop has $($overloads -join ', '))"
            Catalogued = $asmName
        }
        $answered = $true; break
    }
    # A type nobody catalogued is not a missing member: the interop folder can hold a different
    # split of the Unity modules than the reference set the plugin was built against.
    if (-not $answered) { continue }
    $checked++
}

$result = [pscustomobject]@{
    PluginDll  = [System.IO.Path]::GetFullPath($PluginDll)
    InteropDir = [System.IO.Path]::GetFullPath($InteropDir)
    InteropHash = $(
        $hashFile = Join-Path $InteropDir 'assembly-hash.txt'
        if (Test-Path -LiteralPath $hashFile) { (Get-Content -LiteralPath $hashFile -Raw).Trim() } else { '' }
    )
    CatalogAssemblies = @($catalog.Keys).Count
    References = @($refs).Count
    Checked = $checked
    Missing = @($missing | Sort-Object Type, Member)
}

if ($Json) {
    Write-Output ($result | ConvertTo-Json -Depth 6)
} else {
    Write-Host "plugin : $($result.PluginDll)"
    Write-Host "interop: $($result.InteropDir)  hash=$($result.InteropHash)"
    Write-Host "catalogued assemblies: $($result.CatalogAssemblies), member references read: $($result.References), checked: $($result.Checked)"
    if (@($result.Missing).Count -eq 0) {
        Write-Host 'OK: every referenced member this build answers'
    } else {
        Write-Host "MISSING: $(@($result.Missing).Count) referenced member(s) this build does not answer"
        foreach ($m in $result.Missing) {
            Write-Host "  $($m.Type)::$($m.Member)  args=$($m.Args)  $($m.Reason)  [asked of $($m.Assembly)]"
        }
        if ($Detailed) {
            Write-Host ''
            Write-Host 'all references read:'
            foreach ($r in ($refs | Sort-Object -Unique)) { Write-Host "  $r" }
        }
    }
}

if (@($result.Missing).Count -gt 0) { exit 1 } else { exit 0 }
