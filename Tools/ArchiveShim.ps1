# ArchiveShim.ps1 - unpack a zip without the Archive module.
#
# Windows PowerShell on this machine has Microsoft.PowerShell.Archive on disk but cannot load it, so
# every Expand-Archive here dies with "the module could not be loaded" before it reads a byte. The
# unpack a test needs is one call into the framework's zip reader, so the function below stands in
# for the cmdlet: a function of the same name is what the caller runs, and it takes the same two
# arguments the callers here use. Dot-source it beside FileHashShim.ps1, which is there for the same
# reason on the same machine.

function Expand-Archive {
    [CmdletBinding()]
    param(
        [Parameter(Position = 0)][string]$Path,
        [string]$LiteralPath,
        [Parameter(Mandatory = $true, Position = 1)][string]$DestinationPath
    )

    $source = if ($LiteralPath) { $LiteralPath } else { $Path }
    if (-not $source) { throw 'Expand-Archive needs the archive to unpack.' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $sourceFull = [IO.Path]::GetFullPath($source)
    $targetFull = [IO.Path]::GetFullPath($DestinationPath)
    New-Item -ItemType Directory -Force -Path $targetFull | Out-Null
    $zip = [IO.Compression.ZipFile]::OpenRead($sourceFull)
    try {
        foreach ($entry in $zip.Entries) {
            $entryTarget = [IO.Path]::GetFullPath((Join-Path $targetFull $entry.FullName))
            # an entry that climbs out of the folder it was asked to unpack into is not this test's
            # business to write, and a zip a test tampered with can carry one
            if (-not $entryTarget.StartsWith($targetFull + [IO.Path]::DirectorySeparatorChar,
                    [StringComparison]::OrdinalIgnoreCase) -and
                ($entryTarget -ne $targetFull)) {
                throw "Archive entry escapes its destination: $entryTarget"
            }
            if ($entry.FullName.EndsWith('\') -or $entry.FullName.EndsWith('/')) {
                New-Item -ItemType Directory -Force -Path $entryTarget | Out-Null
                continue
            }
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $entryTarget) | Out-Null
            $stream = $entry.Open()
            try {
                $file = [IO.File]::Create($entryTarget)
                try { $stream.CopyTo($file) } finally { $file.Dispose() }
            } finally { $stream.Dispose() }
        }
    } finally { $zip.Dispose() }
}
