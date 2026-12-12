# FileHashShim.ps1 - a Get-FileHash for a Windows PowerShell that does not carry one.
#
# Some Windows PowerShell 5.1 installs have no Get-FileHash at all - the utility module is trimmed -
# and SHA-256 is then a .NET call. Every tool that compares a file's bytes needs the same answer, so
# this is one definition rather than one per script. Dot-source it near the top of a script:
#
#   . (Join-Path $PSScriptRoot 'FileHashShim.ps1')
#
# It defines the function only when the real cmdlet is absent, so a machine that has the cmdlet keeps
# the cmdlet - including its -Path wildcards and its multi-file behavior - and nothing here shadows it.
# The shape it returns is the cmdlet's: Path, Algorithm, Hash as uppercase hex.

if (-not (Get-Command Get-FileHash -ErrorAction SilentlyContinue)) {
    function Get-FileHash {
        [CmdletBinding()]
        param(
            [string]$Path,
            [string]$LiteralPath,
            [string]$Algorithm = 'SHA256'
        )
        $target = if ($LiteralPath) { $LiteralPath } elseif ($Path) { $Path }
                  else { throw 'Get-FileHash needs a path.' }
        # One file, exactly as the callers use it; a wildcard would need the cmdlet's own enumeration.
        $full = [System.IO.Path]::GetFullPath($target)
        if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { throw "file not found for hashing: $full" }
        # The algorithm types' own Create, and no local named like the $Algorithm parameter: PowerShell
        # names are not case-sensitive, so a helper variable of that name reads back the parameter and
        # a hash computed from it comes out empty.
        $hasher = switch ($Algorithm) {
            'SHA1' { [System.Security.Cryptography.SHA1]::Create() }
            'MD5' { [System.Security.Cryptography.MD5]::Create() }
            'SHA256' { [System.Security.Cryptography.SHA256]::Create() }
            default { throw "unsupported hash algorithm: $Algorithm" }
        }
        try {
            $stream = [System.IO.File]::OpenRead($full)
            try { $digest = $hasher.ComputeHash($stream) } finally { $stream.Dispose() }
        } finally { $hasher.Dispose() }
        $hex = New-Object System.Text.StringBuilder
        foreach ($byte in $digest) { [void]$hex.Append($byte.ToString('x2')) }
        [pscustomobject]@{
            Path = $full
            Algorithm = $Algorithm
            Hash = $hex.ToString().ToUpperInvariant()
        }
    }
}
