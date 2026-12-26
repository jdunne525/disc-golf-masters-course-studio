<#
StudioExportServers.ps1 - the GlideLine tree-export servers, tracked by PID.

The export harness needs two servers that answer before the headless page loads:
  - the Studio dev server (vite) in the GlideLine repo, http://localhost:5199/export-trees.html
  - this repo's document server, http://127.0.0.1:8791/__doc.json, serving THE document the export asks for

Never kill these by image name. `taskkill /IM node.exe` takes down the agent's own runtime as well as
these servers, and the run dies mid-command. Each server started here is recorded with its PID in
_server-pids.json and stopped by PID only.

  powershell -ExecutionPolicy Bypass -File Tools/StudioExportServers.ps1 -Action start -DocumentPath "maps/thunder-hollow.dgcourse (1).json"
  powershell -ExecutionPolicy Bypass -File Tools/StudioExportServers.ps1 -Action status
  powershell -ExecutionPolicy Bypass -File Tools/StudioExportServers.ps1 -Action export -DocumentPath "maps/thunder-hollow.dgcourse (1).json"
  powershell -ExecutionPolicy Bypass -File Tools/StudioExportServers.ps1 -Action stop
#>
param(
    [ValidateSet('start', 'status', 'export', 'stop')] [string] $Action = 'status',
    [string] $DocumentPath = '',
    [string] $UnityProject = '_sandbox\thunder-unity',
    [string] $StudioRepo = 'G:\work\git\GlideLine',
    [int] $VitePort = 5199,
    [int] $DocPort = 8791,
    [int] $ReadyTimeoutSeconds = 60
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot
$pidFile = Join-Path '_sandbox' 'studio-servers.json'
$docFull = if ($DocumentPath) { (Resolve-Path -LiteralPath $DocumentPath).Path } else { '' }

function Read-Pids {
    if (Test-Path -LiteralPath $pidFile) {
        return (Get-Content -LiteralPath $pidFile -Raw | ConvertFrom-Json)
    }
    return $null
}

function Write-Pids($info) {
    New-Item -ItemType Directory -Force -Path '_sandbox' | Out-Null
    [IO.File]::WriteAllText($pidFile, ($info | ConvertTo-Json -Depth 6), [Text.UTF8Encoding]::new($false))
}

function Probe-Url([string] $url) {
    try {
        $resp = Invoke-WebRequest -Uri $url -UseBasicParsing -TimeoutSec 5
        return $resp.StatusCode
    } catch {
        return 0
    }
}

function Listener-Pid([int] $port) {
    # The process actually holding the port, found by port rather than by the process that started it:
    # `cmd start` detaches, and the listener is the node worker npx spawns.
    $lines = & netstat.exe -ano 2>$null
    foreach ($line in $lines) {
        if ($line -match '^\s*TCP\s+\S+:(\d+)\s+\S+\s+LISTENING\s+(\d+)$') {
            if ([int]$Matches[1] -eq $port) { return [int]$Matches[2] }
        }
    }
    return 0
}

function Start-Detached([string] $workDir, [string] $command, [string] $log, [string] $launcher) {
    # Written as a .cmd file and launched with Start-Process, so quoting cannot fall apart and a harness
    # command that times out cannot take the server down with it. `cmd /c start` was tried first and it
    # inherited this shell's stdin, which hung the script.
    $text = '@echo off' + "`r`n" + 'cd /d "' + $workDir + '"' + "`r`n" + $command + ' > "' + $log + '" 2>&1' + "`r`n"
    [IO.File]::WriteAllText($launcher, $text)
    Start-Process -FilePath 'cmd.exe' -ArgumentList '/c', $launcher -WindowStyle Hidden
    Start-Sleep -Seconds 2
}

function Start-Vite([int] $waitSeconds) {
    $log = Join-Path $repoRoot '_sandbox\studio-vite.log'
    Start-Detached $StudioRepo "npx vite --port $VitePort --strictPort" $log (Join-Path $repoRoot '_sandbox\studio-vite-server.cmd')
    $deadline = (Get-Date).AddSeconds($waitSeconds)
    $procId = 0
    while ((Get-Date) -lt $deadline) {
        $procId = Listener-Pid $VitePort
        if ($procId -gt 0) { break }
        Start-Sleep -Seconds 3
    }
    return @{ pid = $procId; started = (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'); log = $log }
}

function Start-DocServer([string] $doc, [int] $waitSeconds) {
    if (-not $doc) { throw 'The document server needs -DocumentPath; serving the wrong document makes the export die with "forest plan: ... userData".' }
    $log = Join-Path $repoRoot '_sandbox\studio-doc-server.log'
    # Studio's downloaded documents carry spaces in their names, and argument passing mangles a quoted
    # path into pieces. Copy the document to a space-free path and serve that.
    $served = Join-Path $repoRoot '_sandbox\studio-doc-current.json'
    Copy-Item -LiteralPath $doc -Destination $served -Force
    Start-Detached $repoRoot "node Tools\ExportStudioTrees\serve-doc.cjs $served" $log (Join-Path $repoRoot '_sandbox\studio-doc-server.cmd')
    $deadline = (Get-Date).AddSeconds($waitSeconds)
    $procId = 0
    while ((Get-Date) -lt $deadline) {
        $procId = Listener-Pid $DocPort
        if ($procId -gt 0) { break }
        Start-Sleep -Seconds 2
    }
    return @{ pid = $procId; started = (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'); log = $log; document = $doc }
}

function Stop-Tracked([int] $procId) {
    if ($procId -le 0) { return }
    $proc = Get-Process -Id $procId -ErrorAction SilentlyContinue
    if ($null -eq $proc) { Write-Host "not running: pid $procId"; return }
    # Its children (the vite node worker) are stopped too, and only by PID.
    & taskkill.exe '/PID' $procId '/T' '/F' 2>&1 | ForEach-Object { Write-Host $_ }
}

switch ($Action) {
    'start' {
        $info = Read-Pids
        $aliveVite = $info -and $info.vite -and (Probe-Url "http://localhost:$VitePort/index.html") -eq 200
        $vite = if ($aliveVite) { @{ pid = Listener-Pid $VitePort; started = $info.vite.started; log = $info.vite.log } } else { Start-Vite $ReadyTimeoutSeconds }
        $aliveDoc = $docFull -and $info -and $info.doc -and $info.doc.document -eq $docFull -and (Probe-Url "http://127.0.0.1:$DocPort/__doc.json") -eq 200
        $doc = if ($aliveDoc) { @{ pid = Listener-Pid $DocPort; started = $info.doc.started; log = $info.doc.log; document = $docFull } } elseif ($docFull) { Start-DocServer $docFull $ReadyTimeoutSeconds } elseif ($info -and $info.doc) { $info.doc } else { $null }
        Write-Pids @{ vite = $vite; doc = $doc }
        $viteOk = Probe-Url "http://localhost:$VitePort/index.html"
        $docOk = if ($doc) { Probe-Url "http://127.0.0.1:$DocPort/__doc.json" } else { 0 }
        Write-Host "vite pid $($vite.pid) http $viteOk; doc server $(if ($doc) { "pid $($doc.pid) http $docOk for '$($doc.document)'" } else { 'not started (give -DocumentPath)' })"
        if ($viteOk -ne 200) { throw "the Studio dev server did not answer on port $VitePort within $ReadyTimeoutSeconds s; see _sandbox\studio-vite.log" }
        if ($doc -and $docOk -ne 200) { throw "the document server did not answer on port $DocPort; see _sandbox\studio-doc-server.log" }
    }

    'status' {
        $info = Read-Pids
        $vitePid = if ($info -and $info.vite) { $info.vite.pid } else { 0 }
        $docPid = if ($info -and $info.doc) { $info.doc.pid } else { 0 }
        Write-Host ("vite: pid $vitePid " + $(if ($vitePid -gt 0 -and (Get-Process -Id $vitePid -ErrorAction SilentlyContinue)) { 'running' } else { 'unknown process' }) + ", http " + (Probe-Url "http://localhost:$VitePort/export-trees.html"))
        Write-Host ("doc:  " + $(if ($docPid) { "pid $docPid " + $(if (Get-Process -Id $docPid -ErrorAction SilentlyContinue) { 'running' } else { 'unknown process' }) + ", http " + (Probe-Url "http://127.0.0.1:$DocPort/__doc.json") + ", document '$($info.doc.document)'" } else { 'not tracked' }))
    }

    'export' {
        if (-not $docFull) { throw 'export needs -DocumentPath' }
        & '.\Tools\StudioExportServers.ps1' -Action start -DocumentPath $DocumentPath -StudioRepo $StudioRepo -VitePort $VitePort -DocPort $DocPort
        & node 'Tools\ExportStudioTrees\run-export.cjs' '--doc' $docFull '--unity' (Resolve-Path -LiteralPath $UnityProject).Path '--glideline' $StudioRepo
        if ($LASTEXITCODE -ne 0) { throw "tree export failed with exit code $LASTEXITCODE" }
    }

    'stop' {
        $info = Read-Pids
        if ($info) {
            Stop-Tracked $info.vite.pid
            if ($info.doc) { Stop-Tracked $info.doc.pid }
        }
        Remove-Item -LiteralPath $pidFile -ErrorAction SilentlyContinue
        Write-Host 'tracked servers stopped by PID; nothing else was touched'
    }
}
