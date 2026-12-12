<#
.SYNOPSIS
  Run 15 E2E runner (the D1-D25 walkthrough, e2e/run15-walkthrough.spec.ts): checks the Developer stack, the operator environment from a local
  file, fails fast naming an unset variable, then the specs. Modelled on run14-e2e.ps1.
.DESCRIPTION
  Windows PowerShell 5.1. Developer ports of Run 15: web 4471, API 5472, Worker 5473 (the stack itself is started by Desktop: API first and its
  /healthz awaited, Worker second; rule 16 of the Demo Mode standard). This script never starts or stops a process.
  -Database is REQUIRED and has no committed default: a run-scoped name (for example wrenchwell_run15_demo_20261201). The script refuses a name
  that does not carry "run15" so a shared earlier-run database is never used by mistake.
  The Playwright specs read these variables; this script never prints a value, only the NAME of a missing one:
    WW_E2E_OPERATOR_EMAIL           the bootstrap platform operator (provisions Cedar Valley Foods and Bravo)
    WW_E2E_OPERATOR_PASSWORD_FILE   path of the operator password file (a path, never the password)
    WW_E2E_PASSWORD_FILE            path of the dev users password file (read by the shared support helpers)
    WW_E2E_STATE_DIR                folder for the kept authenticator keys and the walkthrough logs (outside the repo)
    WW_E2E_BASE_URL                 the web stack; set to http://127.0.0.1:4471 when unset
  Optional: WW_DEMO_OUT (narrated output folder outside the repo), WW_DEMO_STAMP, WW_E2E_SLOWMO.
  Demo profile overrides (rule 26) are environment settings of the stack, set by the launcher; this script lists the NAMES of any Wrenchwell
  overrides present in its own environment so the run report can list them.
  Seed: this walkthrough provisions its own organizations through the operator API and needs no dev seed; pass -SkipSeed after a fresh
  migration. Without -SkipSeed, seed-dev runs as in run14-e2e.ps1 (needs -SecretsDir and -SuperPasswordFile).
.EXAMPLE
  powershell.exe -File scripts\dev\run15-e2e.ps1 -Database wrenchwell_run15_demo_20261201 -SkipSeed
#>
param(
    [Parameter(Mandatory = $true)][string]$Database,
    [string]$Specs = 'e2e/run15-walkthrough.spec.ts',
    [string]$EnvFile = (Join-Path $env:USERPROFILE '.wrenchwell\run15-e2e.env'),
    [string]$DevPasswordFile = '',
    [string]$SecretsDir = '',
    [string]$SuperPasswordFile = '',
    [string]$Project = 'demo',
    [int]$WebPort = 4471,
    [int]$ApiPort = 5472,
    [int]$WorkerPort = 5473,
    [switch]$SkipSeed,
    [switch]$Headed,
    [string]$Grep = ''
)
$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '..\..')

# 0. a run-scoped database only (rule 16)
if ($Database -notmatch '^[a-z0-9_]{1,63}$') { [Console]::Error.WriteLine('Run 15 E2E: -Database must be lower-case letters, digits and underscores.'); exit 2 }
if ($Database -notmatch 'run15') { [Console]::Error.WriteLine("Run 15 E2E: -Database '$Database' is not run-scoped (it must contain 'run15'); refusing a shared database."); exit 2 }

# 1. the local env file (names and paths only), process variables win
if (Test-Path $EnvFile) {
    foreach ($line in Get-Content -LiteralPath $EnvFile) {
        if ($line -match '^\s*#' -or $line -notmatch '^\s*([A-Z0-9_]+)\s*=\s*(.*)$') { continue }
        if (-not [Environment]::GetEnvironmentVariable($Matches[1])) { [Environment]::SetEnvironmentVariable($Matches[1], $Matches[2].Trim().Trim('"')) }
    }
}
if (-not $env:WW_E2E_BASE_URL) { $env:WW_E2E_BASE_URL = "http://127.0.0.1:$WebPort" }

# 2. fail fast, by NAME, before anything runs
$required = 'WW_E2E_OPERATOR_EMAIL', 'WW_E2E_OPERATOR_PASSWORD_FILE', 'WW_E2E_PASSWORD_FILE', 'WW_E2E_STATE_DIR', 'WW_E2E_BASE_URL'
foreach ($name in $required) {
    if (-not [Environment]::GetEnvironmentVariable($name)) { [Console]::Error.WriteLine("Run 15 E2E: the environment variable $name is not set (set it in $EnvFile or the process)."); exit 2 }
}
foreach ($name in 'WW_E2E_OPERATOR_PASSWORD_FILE', 'WW_E2E_PASSWORD_FILE') {
    if (-not (Test-Path -LiteralPath ([Environment]::GetEnvironmentVariable($name)))) { [Console]::Error.WriteLine("Run 15 E2E: the file named by $name does not exist."); exit 2 }
}
New-Item -ItemType Directory -Force -Path $env:WW_E2E_STATE_DIR | Out-Null

# 3. the stack Desktop started: API, then Worker, then web (health only; nothing is started or stopped here)
foreach ($probe in @(@{ Name = 'API'; Url = "http://127.0.0.1:$ApiPort/healthz" }, @{ Name = 'Worker'; Url = "http://127.0.0.1:$WorkerPort/healthz" }, @{ Name = 'web'; Url = $env:WW_E2E_BASE_URL })) {
    try { $r = Invoke-WebRequest -UseBasicParsing -TimeoutSec 10 -Uri $probe.Url; if ($r.StatusCode -ge 400) { throw "status $($r.StatusCode)" } }
    catch { [Console]::Error.WriteLine("Run 15 E2E: the $($probe.Name) is not healthy at $($probe.Url) (start the Developer stack on database $Database first)."); exit 4 }
}
Write-Output "stack healthy: web $env:WW_E2E_BASE_URL, API :$ApiPort, Worker :$WorkerPort, database $Database"

# 4. demo profile overrides present in this environment (names only, rule 26)
$overrides = Get-ChildItem Env: | Where-Object { $_.Name -like 'Wrenchwell__*' -or $_.Name -like 'WW_Demo__*' } | Select-Object -ExpandProperty Name
if ($overrides) { Write-Output "demo profile overrides set: $($overrides -join ', ')" } else { Write-Output 'demo profile overrides set: none in this environment (the stack may carry its own)' }

# 5. seed-dev only when asked (the walkthrough provisions its own organizations)
if (-not $SkipSeed) {
    if (-not $DevPasswordFile) { $DevPasswordFile = $env:WW_E2E_PASSWORD_FILE }
    if (-not $SecretsDir -or -not $SuperPasswordFile) { [Console]::Error.WriteLine('Run 15 E2E: seed-dev needs -SecretsDir and -SuperPasswordFile (or pass -SkipSeed).'); exit 2 }
    . (Join-Path $PSScriptRoot 'ww-env.ps1') -Database $Database -SecretsDir $SecretsDir -SuperPasswordFile $SuperPasswordFile | Out-Null
    & dotnet run --project "$repo\backend\src\Wrenchwell.Tools" --no-build -- seed-dev --password-file $DevPasswordFile 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("Run 15 E2E: seed-dev failed (exit $LASTEXITCODE)."); exit 3 }
    Write-Output 'seed-dev complete'
}

# 6. the walkthrough: one worker, the demo project (@demo), the frontend folder
$npx = "npx playwright test $Specs --workers=1 --reporter=line --project=$Project"
if ($Headed) { $npx += ' --headed' }
if ($Grep) { $npx += " --grep `"$Grep`"" }
# Run 16 R3 (FX16-6): Playwright 1.64 writes error-context.md unconditionally; this skips its page snapshot (the scrubber is the control)
$env:PLAYWRIGHT_NO_COPY_PROMPT = '1'
Push-Location "$repo\frontend"
try { cmd.exe /c $npx; exit $LASTEXITCODE } finally {
    Pop-Location
    # Run 16 R3 (FX16-6, RS-R16-6): the failure artifacts are scrubbed of the dev and operator passwords; a value left behind fails the run
    $results = if ($env:WW_E2E_STATE_DIR) { Join-Path $env:WW_E2E_STATE_DIR 'results' } else { "$repo\frontend\test-results" }
    & node "$repo\scripts\dev\scrub-e2e-results.mjs" $results
    # OR15: not Write-Error (under ErrorActionPreference Stop it throws and the run would end 1, never the scrub exit code)
    if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("E2E: scrub-e2e-results.mjs exit $LASTEXITCODE (a password value remains in the results; see above)"); exit 4 }
}
