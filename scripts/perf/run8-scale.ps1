<#
.SYNOPSIS
  Run 8 MR8-27: generate the larger mobile data set in ONE dedicated performance organization (not shipped in the product).
.DESCRIPTION
  Runs `Wrenchwell.Tools seed-perf` (backend/src/Wrenchwell.Tools/DevSeed.Perf.cs) against the run-scoped dev database: the
  organization perf8 (tagged PF8 throughout, never mixed with the demo organizations acme and birch) with a technician
  perf.tech@perf8.test holding 200 assigned open work orders, 300 assets, 25 000 parts stocked across the technician's two
  storerooms, and 500 registered devices. The 2 000 queued ops are produced by run8-measure.mjs (a fixture of client-side
  ops it then replays through the API). Idempotent: a second run tops up what is missing and leaves what exists; nothing is
  deleted (and generated rows cannot be: tg_reject_delete). Then scripts/perf/run8-scale.sql verifies the set per
  organization (PF8 rows outside the perf organization must be 0), runs the ww_app negative control and ANALYZEs.
  Secrets: the database passwords come from the password files (ww-env.ps1); the users' password from -UserPasswordFile;
  the superuser password reaches psql inside the container as the PGPASSWORD environment variable only (never a command
  line, never printed). The tool must have been built OUTSIDE the default bin folders (the live API runs from those):
    dotnet build backend\src\Wrenchwell.Tools\Wrenchwell.Tools.csproj --artifacts-path <scratch>\perf_build
  Never applies migrations: the database must already be migrated (the API's bootstrap did that).
.EXAMPLE
  powershell -File scripts\perf\run8-scale.ps1 -Database wrenchwell_20261111_run8 -ConfirmName wrenchwell_20261111_run8 `
    -SecretsDir <WW_PRIVATE_WORK_DIR>\Runs\Run8\work\dev_scratch\pw `
    -SuperPasswordFile <WW_PRIVATE_WORK_DIR>\Runs\Run1\work\pg_dev_password.txt `
    -KeyDir <WW_PRIVATE_WORK_DIR>\Runs\Run8\work\dev_scratch\dpkeys `
    -FilesDir <WW_PRIVATE_WORK_DIR>\Runs\Run8\work\dev_scratch\files `
    -UserPasswordFile <WW_PRIVATE_WORK_DIR>\Runs\Run8\work\dev_scratch\pw\dev_users.pw `
    -ToolsDll <WW_PRIVATE_WORK_DIR>\Runs\Run8\work\dev_scratch\perf_build\bin\Wrenchwell.Tools\debug\Wrenchwell.Tools.dll `
    -Log <WW_PRIVATE_WORK_DIR>\Runs\Run8\work\perf\run8-scale.log
#>
param(
    [Parameter(Mandatory = $true)][string]$Database,
    [Parameter(Mandatory = $true)][string]$ConfirmName,
    [Parameter(Mandatory = $true)][string]$SecretsDir,
    [Parameter(Mandatory = $true)][string]$SuperPasswordFile,
    [Parameter(Mandatory = $true)][string]$Log,
    [string]$KeyDir,
    [string]$FilesDir,
    [string]$UserPasswordFile,
    [string]$ToolsDll,
    [string]$OrgCode = 'perf8',
    [string]$TechEmail = 'perf.tech@perf8.test',
    [int]$WorkOrders = 200,
    [int]$Assets = 300,
    [int]$Parts = 25000,
    [int]$Devices = 500,
    [int]$Port = 5435,
    [string]$DbHost = '127.0.0.1',
    [string]$Container = 'wrenchwell-pg18',
    [string]$PgUser = 'postgres',
    [double]$MinFreeGB = 4.0,                          # shared machine: wait (up to 30 min) until this much memory is free
    [switch]$VerifyOnly                                # skip the generator; verify, negative control and ANALYZE only
)
$ErrorActionPreference = 'Stop'
if ($Database -ne $ConfirmName) { throw 'The confirmation name does not match the database name.' }
if ($Database -notmatch '^wrenchwell_[0-9]{8}_[a-z0-9_]+$') { throw 'Only a run-scoped dev database (wrenchwell_<date>_...) may take the performance set.' }
if ($OrgCode -notmatch '^perf[a-z0-9]{0,12}$') { throw 'The organization must be a dedicated performance organization code (perf...).' }
if ($TechEmail -notmatch '^[A-Za-z0-9._+-]+@[A-Za-z0-9.-]+$') { throw 'The technician email is not a plain address.' }
if (-not (Test-Path $SuperPasswordFile)) { throw 'Missing superuser password file.' }
if (-not $VerifyOnly) {
    foreach ($p in @($KeyDir, $FilesDir, $UserPasswordFile, $ToolsDll)) { if (-not $p) { throw 'The generator needs -KeyDir, -FilesDir, -UserPasswordFile and -ToolsDll (or use -VerifyOnly).' } }
    if (-not (Test-Path $UserPasswordFile)) { throw 'Missing users'' password file.' }
    if (-not (Test-Path $ToolsDll)) { throw 'Wrenchwell.Tools.dll not found: build it with --artifacts-path first (never into the default bin).' }
    if ($ToolsDll -match '\\backend\\src\\[^\\]+\\bin\\') { throw 'Use a Tools build from an --artifacts-path folder, not a default bin folder (the live API runs from those).' }
}
New-Item -ItemType Directory -Force -Path (Split-Path $Log) | Out-Null
function Write-Log([string]$m) { $line = "$(Get-Date -Format s) $m"; Write-Output $line; $line | Out-File -Append -Encoding utf8 $Log }

# memory floor (another run shares the machine): wait, never push it over
$waited = 0
while ($true) {
    $free = [math]::Round((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory / 1MB, 2)
    if ($free -ge $MinFreeGB) { break }
    if ($waited -eq 0) { Write-Log "free memory $free GB is below $MinFreeGB GB; waiting" }
    $waited++
    if ($waited -gt 30) { Write-Log 'gave up waiting for memory after 30 minutes'; exit 3 }
    Start-Sleep -Seconds 60
}
Write-Log "run8-scale on $Database org=$OrgCode (free memory $free GB) work orders $WorkOrders assets $Assets parts $Parts devices $Devices$(if ($VerifyOnly) { ' (verify only)' })"
$sw = [System.Diagnostics.Stopwatch]::StartNew()
$code = 0

if (-not $VerifyOnly) {
    . (Join-Path $PSScriptRoot '..\dev\ww-env.ps1') -Database $Database -SecretsDir $SecretsDir -SuperPasswordFile $SuperPasswordFile -Port $Port -DbHost $DbHost | Out-Null
    $env:WW_DataProtection__KeyPath = $KeyDir
    $env:WW_Files__Root = $FilesDir
    $ErrorActionPreference = 'Continue'   # the tool's stderr lines must not stop Windows PowerShell 5.1
    & dotnet $ToolsDll seed-perf --password-file $UserPasswordFile --org $OrgCode --work-orders $WorkOrders --assets $Assets --parts $Parts --devices $Devices 2>&1 |
        ForEach-Object { "$_" } | Tee-Object -FilePath $Log -Append
    $code = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    Write-Log "seed-perf exit=$code after $([math]::Round($sw.Elapsed.TotalSeconds, 1)) s"
    if ($code -ne 0) { exit $code }
}

# verification as the superuser inside the container; the password travels as PGPASSWORD in this process's environment only
$env:PGPASSWORD = (Get-Content -Raw -Path $SuperPasswordFile).Trim()
try {
    $ErrorActionPreference = 'Continue'
    Get-Content -Raw -Path (Join-Path $PSScriptRoot 'run8-scale.sql') |
        docker exec -i -e PGPASSWORD $Container psql -h 127.0.0.1 -U $PgUser -d $Database -X -q -v ON_ERROR_STOP=1 `
            -v "org_code=$OrgCode" -v "tech_email=$TechEmail" -f - 2>&1 | ForEach-Object { "$_" } | Tee-Object -FilePath $Log -Append
    $code = $LASTEXITCODE
} finally {
    Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue
    $ErrorActionPreference = 'Stop'
}
Write-Log "verification exit=$code; total $([math]::Round($sw.Elapsed.TotalSeconds, 1)) s"
exit $code
