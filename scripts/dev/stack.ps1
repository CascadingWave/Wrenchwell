<#
.SYNOPSIS
  Start, stop or report the local Wrenchwell stack (Windows PowerShell 5.1). Never starts a framework dev server.
.DESCRIPTION
  start : API (5400) first and waits for /healthz, then the Worker (5401) when built, then the static web server
          (4400, production build in frontend/dist, /api proxied to 5400). Hosts run with --no-build after one build.
          Each started process id, and the id of the process listening on its port, is written to -PidFile.
  stop  : stops only the process ids recorded in -PidFile (each must be a number greater than 0). Runs as a dry run
          unless -Confirm is given. Never stops a process tree and never selects a process by command-line text.
  status: shows the recorded ids and whether each is alive.
  The database name and every secret path are required parameters; there is no committed default (D04).
.EXAMPLE
  .\scripts\dev\stack.ps1 -Action start -Database wrenchwell_20261030_run1 -SecretsDir C:\x\pw -SuperPasswordFile C:\x\pg.txt -KeyDir C:\x\dpkeys -FilesDir C:\x\files -LogDir C:\x\logs -PidFile C:\x\stack.pids
#>
param(
    [Parameter(Mandatory = $true)][ValidateSet('start', 'stop', 'status')][string]$Action,
    [Parameter(Mandatory = $true)][string]$PidFile,
    [string]$Database,
    [string]$SecretsDir,
    [string]$SuperPasswordFile,
    [string]$KeyDir,
    [string]$FilesDir,
    [string]$LogDir,
    [string]$DefaultOrganization = 'acme',
    # Run 2: ports are parameters so a second stack (for example a Developer's own) runs beside the orchestrator's
    [int]$ApiPort = 5400,
    [int]$WorkerPort = 5401,
    [int]$WebPort = 4400,
    # C-14: the per-address credential limit (production default 20 per 60 s) would stop E2E runs that sign in many
    # times from 127.0.0.1; the local stack raises it. Never used for an installation (deploy/env.example).
    [int]$AuthRequestsPerWindow = 1000,
    # Run 7 CO-R7-14 (CSE-18): the anonymous public-intake routes fail closed (503) on a non-Development host without
    # Notifications:PublicBaseUrl, so the local stack names the address people open (default the web origin on localhost,
    # which passkeys need too). An installation sets it in its own configuration (deploy/env.example).
    [string]$PublicBaseUrl = '',
    [switch]$Confirm
)
$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '..\..')

function Write-Log([string]$msg) {
    $line = "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') $msg"
    Write-Output $line
    if ($LogDir) { $line | Out-File -FilePath (Join-Path $LogDir 'stack.log') -Append -Encoding utf8 }
}

function Get-ListenerPid([int]$port) {
    $c = Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($c) { return [int]$c.OwningProcess } else { return 0 }
}

function Wait-Healthy([string]$url, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        try {
            $r = Invoke-WebRequest -Uri $url -UseBasicParsing -TimeoutSec 5
            if ($r.StatusCode -eq 200) { return $true }
        } catch { }
        Start-Sleep -Milliseconds 750
    }
    return $false
}

if ($Action -eq 'status') {
    if (-not (Test-Path $PidFile)) { Write-Output 'no pids file'; exit 0 }
    Get-Content $PidFile | ForEach-Object {
        $parts = $_ -split ','
        $id = 0
        if ([int]::TryParse($parts[1], [ref]$id) -and $id -gt 0) {
            $alive = [bool](Get-Process -Id $id -ErrorAction SilentlyContinue)
            Write-Output "$($parts[0]) pid $id alive=$alive"
        }
    }
    exit 0
}

if ($Action -eq 'stop') {
    if (-not (Test-Path $PidFile)) { Write-Output 'no pids file; nothing to stop'; exit 0 }
    foreach ($line in Get-Content $PidFile) {
        $parts = $line -split ','
        $id = 0
        if ($parts.Count -lt 2 -or -not [int]::TryParse($parts[1], [ref]$id) -or $id -le 0) {
            Write-Output "skip unparsed or empty id in line '$line'"
            continue
        }
        $p = Get-Process -Id $id -ErrorAction SilentlyContinue
        if (-not $p) { Write-Output "$($parts[0]) pid $id already gone"; continue }
        if (-not $Confirm) { Write-Output "DRY RUN would stop $($parts[0]) pid $id ($($p.ProcessName))"; continue }
        try { Stop-Process -Id $id -ErrorAction Stop; Write-Output "stopped $($parts[0]) pid $id" }
        catch { Write-Output "could not stop $($parts[0]) pid ${id}: $($_.Exception.Message)" }
    }
    if ($Confirm) { Remove-Item -LiteralPath $PidFile }
    exit 0
}

# start
foreach ($name in 'Database', 'SecretsDir', 'SuperPasswordFile', 'KeyDir', 'FilesDir', 'LogDir') {
    if (-not (Get-Variable -Name $name -ValueOnly)) { throw "-$name is required for start." }
}
if (Test-Path $PidFile) { throw "A pids file exists; stop the running stack first ($PidFile)." }
foreach ($port in $ApiPort, $WorkerPort, $WebPort) {
    if ((Get-ListenerPid $port) -gt 0) { throw "Port $port is already in use; not starting." }
}
New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
. (Join-Path $PSScriptRoot 'ww-env.ps1') -Database $Database -SecretsDir $SecretsDir -SuperPasswordFile $SuperPasswordFile | Out-Null
$env:WW_DataProtection__KeyPath = $KeyDir
$env:WW_Files__Root = $FilesDir
$env:WW_Identity__DefaultOrganization = $DefaultOrganization
$env:ASPNETCORE_ENVIRONMENT = 'Production'
$env:WW_Web__AuthRequestsPerWindow = "$AuthRequestsPerWindow"
$env:WW_Notifications__PublicBaseUrl = if ($PublicBaseUrl) { $PublicBaseUrl } else { "http://localhost:$WebPort" }

$api = Start-Process -FilePath 'dotnet' -ArgumentList @('run', '--project', "$repo\backend\src\Wrenchwell.Api", '--no-build', '--urls', "http://127.0.0.1:$ApiPort") `
    -RedirectStandardOutput (Join-Path $LogDir 'api.out.log') -RedirectStandardError (Join-Path $LogDir 'api.err.log') -WindowStyle Hidden -PassThru
Write-Log "api host pid $($api.Id)"
if (-not (Wait-Healthy "http://127.0.0.1:$ApiPort/healthz" 90)) { throw 'API did not become healthy; see api logs.' }
"api,$($api.Id)" | Out-File -FilePath $PidFile -Encoding ascii
"api-listener,$(Get-ListenerPid $ApiPort)" | Out-File -FilePath $PidFile -Append -Encoding ascii
Write-Log "api healthy on $ApiPort"

$workerDll = Join-Path $repo 'backend\src\Wrenchwell.Worker\bin\Debug\net10.0\Wrenchwell.Worker.dll'
if (Test-Path $workerDll) {
    $worker = Start-Process -FilePath 'dotnet' -ArgumentList @('run', '--project', "$repo\backend\src\Wrenchwell.Worker", '--no-build', '--urls', "http://127.0.0.1:$WorkerPort") `
        -RedirectStandardOutput (Join-Path $LogDir 'worker.out.log') -RedirectStandardError (Join-Path $LogDir 'worker.err.log') -WindowStyle Hidden -PassThru
    "worker,$($worker.Id)" | Out-File -FilePath $PidFile -Append -Encoding ascii
    $healthy = Wait-Healthy "http://127.0.0.1:$WorkerPort/healthz" 90
    "worker-listener,$(Get-ListenerPid $WorkerPort)" | Out-File -FilePath $PidFile -Append -Encoding ascii
    if ($healthy) { Write-Log "worker healthy on $WorkerPort" } else { Write-Log 'worker did not report healthy; see worker logs' }
}

$dist = Join-Path $repo 'frontend\dist\wrenchwell-web\browser'
if (Test-Path $dist) {
    $web = Start-Process -FilePath 'node' -ArgumentList @("$repo\scripts\serve-static.mjs", '--port', "$WebPort", '--api', "http://127.0.0.1:$ApiPort", '--root', $dist, '--log', (Join-Path $LogDir 'web.log')) `
        -RedirectStandardOutput (Join-Path $LogDir 'web.out.log') -RedirectStandardError (Join-Path $LogDir 'web.err.log') -WindowStyle Hidden -PassThru
    "web,$($web.Id)" | Out-File -FilePath $PidFile -Append -Encoding ascii
    if (-not (Wait-Healthy "http://127.0.0.1:$WebPort/healthz" 30)) { throw 'Static web server did not become healthy; see web logs.' }
    "web-listener,$(Get-ListenerPid $WebPort)" | Out-File -FilePath $PidFile -Append -Encoding ascii
    Write-Log "web healthy on $WebPort (production build, /api proxied to $ApiPort)"
} else { Write-Log 'frontend not built; web server not started (run npx ng build in frontend/)' }
Write-Log 'stack ready'
