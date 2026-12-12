<#
.SYNOPSIS
  Run 8 MR8-27: measure the mobile download, delta, queue push, idempotency growth and manifest query plans (not shipped).
.DESCRIPTION
  Thin wrapper over scripts/perf/run8-measure.mjs (Node 20+, no packages). Needs a RUNNING API (the Run 8 Developer stack,
  default http://127.0.0.1:5422) and the performance set from run8-scale.ps1. Run it ALONE (after the full regression has
  finished): it times requests, so a concurrent build or test run would inflate the numbers; the free memory floor is
  checked first. The script signs in as the perf technician through the mobile token route; on its FIRST run it enrols an
  authenticator for that technician through the public enrolment routes and keeps the TOTP secret in -TotpFile (outside the
  repository, never printed; reruns reuse it). It writes the markdown report (default <OutDir>\MR8-27_report.md), the raw
  JSON, the 2000-op fixture and a log into -OutDir.
  Writes it makes (perf organization only, never deleted): one mobile device row and session for the measurer install, the
  change set (start + time entry on -ChangeSet orders), -PushTotal comments with their idempotency keys, sync run state rows.
  Secrets: the file PATHS are handed to Node in environment variables (WW_PERF_USER_PASSWORD_FILE,
  WW_PERF_SUPER_PASSWORD_FILE); Node reads them and gives the database password to psql inside the container as PGPASSWORD
  only. No password, code or token is printed or written to the report.
.EXAMPLE
  powershell -File scripts\perf\run8-measure.ps1 -Database wrenchwell_20261111_run8 `
    -SuperPasswordFile <WW_PRIVATE_WORK_DIR>\Runs\Run1\work\pg_dev_password.txt `
    -UserPasswordFile <WW_PRIVATE_WORK_DIR>\Runs\Run8\work\dev_scratch\pw\dev_users.pw `
    -TotpFile <WW_PRIVATE_WORK_DIR>\Runs\Run8\work\dev_scratch\pw\perf8_totp.json `
    -OutDir <WW_PRIVATE_WORK_DIR>\Runs\Run8\work\perf
#>
param(
    [Parameter(Mandatory = $true)][string]$Database,
    [Parameter(Mandatory = $true)][string]$SuperPasswordFile,
    [Parameter(Mandatory = $true)][string]$UserPasswordFile,
    [Parameter(Mandatory = $true)][string]$TotpFile,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [string]$Report = '',
    [string]$ApiBase = 'http://127.0.0.1:5422',
    [string]$OrgCode = 'perf8',
    [string]$Email = 'perf.tech@perf8.test',
    [string]$Container = 'wrenchwell-pg18',
    [string]$PgUser = 'postgres',
    [string]$AppVersion = '99.0.0',
    [int]$PageSize = 500,
    [int]$ChangeSet = 20,
    [int]$PushTotal = 2000,
    [int]$PushTimed = 100,
    [int]$PassesPerDay = 32,
    [int]$RttMs = 0,
    [double]$MinFreeGB = 4.0,
    [switch]$SkipPush,
    [switch]$SkipCatalogue,
    [switch]$SkipExplain
)
$ErrorActionPreference = 'Stop'
if ($Database -notmatch '^wrenchwell_[0-9]{8}_[a-z0-9_]+$') { throw 'Only a run-scoped dev database (wrenchwell_<date>_...).' }
if ($OrgCode -notmatch '^perf[a-z0-9]{0,12}$') { throw 'The organization must be the dedicated performance organization (perf...).' }
if ($ApiBase -notmatch '^http://(127\.0\.0\.1|localhost):[0-9]{2,5}$') { throw 'The API must be a local address (http://127.0.0.1:<port>).' }
foreach ($f in @($SuperPasswordFile, $UserPasswordFile)) { if (-not (Test-Path $f)) { throw "Missing password file $(Split-Path -Leaf $f)." } }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
New-Item -ItemType Directory -Force -Path (Split-Path $TotpFile) | Out-Null

$free = [math]::Round((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory / 1MB, 2)
if ($free -lt $MinFreeGB) { throw "Free memory $free GB is below $MinFreeGB GB: run the measurement alone, after the regression." }
try {
    $h = Invoke-WebRequest -Uri "$ApiBase/healthz" -UseBasicParsing -TimeoutSec 10
    if ($h.StatusCode -ne 200) { throw "API health answered $($h.StatusCode)" }
} catch { throw "The API at $ApiBase is not healthy ($($_.Exception.Message)); start the Run 8 stack first." }

$env:WW_PERF_USER_PASSWORD_FILE = (Resolve-Path $UserPasswordFile).Path
$env:WW_PERF_SUPER_PASSWORD_FILE = (Resolve-Path $SuperPasswordFile).Path
$nodeArgs = @((Join-Path $PSScriptRoot 'run8-measure.mjs'), '--api', $ApiBase, '--org', $OrgCode, '--email', $Email, '--db', $Database,
    '--container', $Container, '--pg-user', $PgUser, '--out-dir', $OutDir, '--totp-file', $TotpFile, '--app-version', $AppVersion,
    '--page-size', "$PageSize", '--change-set', "$ChangeSet", '--push-total', "$PushTotal", '--push-timed', "$PushTimed",
    '--passes-per-day', "$PassesPerDay", '--rtt-ms', "$RttMs")
if ($Report) { $nodeArgs += @('--report', $Report) }
if ($SkipPush) { $nodeArgs += '--skip-push' }
if ($SkipCatalogue) { $nodeArgs += '--skip-catalogue' }
if ($SkipExplain) { $nodeArgs += '--skip-explain' }
try {
    $ErrorActionPreference = 'Continue'
    & node @nodeArgs 2>&1 | ForEach-Object { "$_" }
    $code = $LASTEXITCODE
} finally {
    Remove-Item Env:\WW_PERF_USER_PASSWORD_FILE, Env:\WW_PERF_SUPER_PASSWORD_FILE -ErrorAction SilentlyContinue
    $ErrorActionPreference = 'Stop'
}
# 0 = every phase ran; 2 = a phase failed (the report lists it under Errors); anything else = the script itself failed
exit $code
