<#
.SYNOPSIS
  Run 14 E2E runner (FX14-8, K14): seed-dev first, the operator environment from a local file, fail fast naming an unset variable, then the specs.
.DESCRIPTION
  Windows PowerShell 5.1. The Playwright specs read these variables; this script never prints a value, only the NAME of a missing one.
    WW_E2E_OPERATOR_EMAIL           the bootstrap platform operator (dirty-forms-ux1, operator-r3, route-sweep-r6 operator console)
    WW_E2E_OPERATOR_PASSWORD_FILE   path of the operator password file (a path, never the password)
    WW_E2E_PASSWORD_FILE            path of the dev users password file seed-dev was given
    WW_E2E_STATE_DIR                folder for the kept authenticator keys (outside the repo)
    WW_E2E_BASE_URL                 the web stack (production build served as static files; never ng serve)
  Optional: WW_E2E_BADGE_FILE (the dev_badge.txt seed-dev writes beside the password file; role-pages-r6 falls back to issuing a badge without it).
  The values come from the LOCAL env file (-EnvFile, default $env:USERPROFILE\.wrenchwell\run14-e2e.env): one NAME=VALUE per line, '#' comments.
  The file is never committed and holds paths and the operator e-mail only (values come from the dev seed). Variables already set in the process win.
  Seed: seed-dev runs through the Tools project against the stack's database (needs -DevPasswordFile and the secrets folder of scripts\dev\ww-env.ps1);
  pass -SkipSeed only when scripts\dev\db-reset.ps1 (which runs seed-dev) was just run. The Run 14 gate: a fresh database, then this script; the
  Run 12 order-class specs are listed by name as "known, deferred" in the release notes (never skipped silently).
  Run 15 K (FX15-22): -Fresh makes "stop the stack, reset the database, start the stack" one command before the specs: stack.ps1 -Action stop
  -Confirm on -PidFile, then the API, Worker and web ports must be free (else exit 5 BEFORE any reset), then db-reset.ps1 (which runs seed-dev,
  so the seed step is skipped), then stack.ps1 -Action start. -Fresh needs -Database, -SecretsDir, -SuperPasswordFile, -KeyDir, -FilesDir,
  -LogDir and -PidFile (-PacksDir optional). Without -Fresh nothing is stopped, reset or started (as before).
  Run 15 K (FX15-19): without -Project the three Playwright projects run in the order demo, desktop, phone (one playwright call each; every
  project runs, the exit code is non-zero when any failed): the Run 12 specs read data the demo project writes. -Project runs that one only.
.EXAMPLE
  powershell.exe -File scripts\dev\run14-e2e.ps1 -Specs 'e2e/run14-*.spec.ts' -DevPasswordFile C:\path\dev_users.pw -Database wrenchwell_run14_e2e
.EXAMPLE
  powershell.exe -File scripts\dev\run14-e2e.ps1 -Specs 'e2e' -Fresh -Database wrenchwell_run15_chain -SecretsDir C:\x\pw -SuperPasswordFile C:\x\pg.txt -KeyDir C:\x\dpkeys -FilesDir C:\x\files -LogDir C:\x\logs -PidFile C:\x\stack.pids
#>
param(
    [Parameter(Mandatory = $true)][string]$Specs,
    [string]$EnvFile = (Join-Path $env:USERPROFILE '.wrenchwell\run14-e2e.env'),
    [string]$DevPasswordFile = '',
    [string]$Database = '',
    [string]$SecretsDir = '',
    [string]$SuperPasswordFile = '',
    [string]$Project = '',
    [switch]$SkipSeed,
    [string]$Grep = '',
    # Run 15 K FX15-22: stop, reset, start before the specs
    [switch]$Fresh,
    [string]$PidFile = '',
    [string]$KeyDir = '',
    [string]$FilesDir = '',
    [string]$LogDir = '',
    [string]$PacksDir = '',
    [int]$ApiPort = 5400,
    [int]$WorkerPort = 5401,
    [int]$WebPort = 4400
)
$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '..\..')

# 1. the local env file (names and paths only), process variables win
if (Test-Path $EnvFile) {
    foreach ($line in Get-Content -LiteralPath $EnvFile) {
        if ($line -match '^\s*#' -or $line -notmatch '^\s*([A-Z0-9_]+)\s*=\s*(.*)$') { continue }
        if (-not [Environment]::GetEnvironmentVariable($Matches[1])) { [Environment]::SetEnvironmentVariable($Matches[1], $Matches[2].Trim().Trim('"')) }
    }
}

# 2. fail fast, by NAME, before anything is seeded or started (negative control: unset one and the run stops here)
$required = 'WW_E2E_OPERATOR_EMAIL', 'WW_E2E_OPERATOR_PASSWORD_FILE', 'WW_E2E_PASSWORD_FILE', 'WW_E2E_STATE_DIR', 'WW_E2E_BASE_URL'
foreach ($name in $required) {
    if (-not [Environment]::GetEnvironmentVariable($name)) { [Console]::Error.WriteLine("Run 14 E2E: the environment variable $name is not set (set it in $EnvFile or the process)."); exit 2 }
}
foreach ($name in 'WW_E2E_OPERATOR_PASSWORD_FILE', 'WW_E2E_PASSWORD_FILE') {
    if (-not (Test-Path -LiteralPath ([Environment]::GetEnvironmentVariable($name)))) { [Console]::Error.WriteLine("Run 14 E2E: the file named by $name does not exist."); exit 2 }
}
New-Item -ItemType Directory -Force -Path $env:WW_E2E_STATE_DIR | Out-Null

# 2b. Run 15 K FX15-22: -Fresh = stop the stack, reset the database (db-reset.ps1 requires the stack stopped), start the stack
if ($Fresh) {
    foreach ($name in 'Database', 'SecretsDir', 'SuperPasswordFile', 'KeyDir', 'FilesDir', 'LogDir', 'PidFile') {
        if (-not (Get-Variable -Name $name -ValueOnly)) { [Console]::Error.WriteLine("Run 14 E2E: -Fresh needs -$name."); exit 2 }
    }
    if (-not $DevPasswordFile) { $DevPasswordFile = $env:WW_E2E_PASSWORD_FILE }
    try { & (Join-Path $PSScriptRoot 'stack.ps1') -Action stop -PidFile $PidFile -Confirm }
    catch { [Console]::Error.WriteLine("Run 14 E2E: the stack could not be stopped ($($_.Exception.Message)); nothing was reset."); exit 5 }
    # stack.ps1 stop reports a refused stop and still exits 0, so the ports decide: wait up to 30 s for them to be free
    $deadline = (Get-Date).AddSeconds(30)
    do {
        $busy = @($ApiPort, $WorkerPort, $WebPort | Where-Object { Get-NetTCPConnection -LocalPort $_ -State Listen -ErrorAction SilentlyContinue })
        if ($busy.Count -eq 0) { break }
        Start-Sleep -Seconds 1
    } while ((Get-Date) -lt $deadline)
    if ($busy.Count -gt 0) { [Console]::Error.WriteLine("Run 14 E2E: the stack did not stop (port(s) $($busy -join ', ') still listening); nothing was reset."); exit 5 }
    Write-Output 'stack stopped'
    $reset = @{ Database = $Database; ConfirmName = $Database; SecretsDir = $SecretsDir; SuperPasswordFile = $SuperPasswordFile; KeyDir = $KeyDir; FilesDir = $FilesDir
        DevPasswordFile = $DevPasswordFile; LogDir = $LogDir; ApiPort = $ApiPort; WorkerPort = $WorkerPort }
    if ($PacksDir) { $reset['PacksDir'] = $PacksDir }
    try { & (Join-Path $PSScriptRoot 'db-reset.ps1') @reset }
    catch { [Console]::Error.WriteLine("Run 14 E2E: db-reset failed ($($_.Exception.Message))."); exit 3 }
    Write-Output "database $Database reset (seed-dev included)"
    try {
        & (Join-Path $PSScriptRoot 'stack.ps1') -Action start -PidFile $PidFile -Database $Database -SecretsDir $SecretsDir -SuperPasswordFile $SuperPasswordFile `
            -KeyDir $KeyDir -FilesDir $FilesDir -LogDir $LogDir -ApiPort $ApiPort -WorkerPort $WorkerPort -WebPort $WebPort
    }
    catch { [Console]::Error.WriteLine("Run 14 E2E: the stack did not start ($($_.Exception.Message))."); exit 4 }
    Write-Output 'stack started'
    $SkipSeed = $true
}

# 3. seed-dev first (the Run 9 seed class: the dev seeds must exist before the specs run)
if (-not $SkipSeed) {
    if (-not $DevPasswordFile) { $DevPasswordFile = $env:WW_E2E_PASSWORD_FILE }
    if (-not $Database -or -not $SecretsDir -or -not $SuperPasswordFile) { [Console]::Error.WriteLine('Run 14 E2E: seed-dev needs -Database, -SecretsDir and -SuperPasswordFile (or pass -SkipSeed after db-reset.ps1).'); exit 2 }
    . (Join-Path $PSScriptRoot 'ww-env.ps1') -Database $Database -SecretsDir $SecretsDir -SuperPasswordFile $SuperPasswordFile | Out-Null
    $out = & dotnet run --project "$repo\backend\src\Wrenchwell.Tools" --no-build -- seed-dev --password-file $DevPasswordFile 2>&1
    if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("Run 14 E2E: seed-dev failed (exit $LASTEXITCODE)."); exit 3 }
    Write-Output 'seed-dev complete'
}

# 4. the specs: one worker, the frontend folder, the demo output left to the caller's WW_DEMO_OUT
# Run 15 K FX15-19: the projects in the order demo, desktop, phone (the order is enforced here, in one place)
$projects = if ($Project) { @($Project) } else { @('demo', 'desktop', 'phone') }
# Run 16 R3 (FX16-6): Playwright 1.64 writes error-context.md unconditionally; this skips its page snapshot (the scrubber is the control)
$env:PLAYWRIGHT_NO_COPY_PROMPT = '1'
$worst = 0
Push-Location "$repo\frontend"
try {
    foreach ($p in $projects) {
        $npx = "npx playwright test $Specs --workers=1 --reporter=line --project=$p"
        if (-not $Project) { $npx += ' --pass-with-no-tests' } # a spec set with no @phone (or no @demo) test is not a failure of the chain
        if ($Grep) { $npx += " --grep `"$Grep`"" }
        Write-Output "project $p"
        cmd.exe /c $npx
        if ($LASTEXITCODE -ne 0) { Write-Output "project $p exit $LASTEXITCODE"; if ($worst -eq 0) { $worst = $LASTEXITCODE } }
    }
    exit $worst
} finally {
    Pop-Location
    # Run 16 R3 (FX16-6, RS-R16-6): the failure artifacts are scrubbed of the dev and operator passwords; a value left behind fails the run
    $results = if ($env:WW_E2E_STATE_DIR) { Join-Path $env:WW_E2E_STATE_DIR 'results' } else { "$repo\frontend\test-results" }
    & node "$repo\scripts\dev\scrub-e2e-results.mjs" $results
    # OR15: not Write-Error (under ErrorActionPreference Stop it throws and the run would end 1, never 4)
    if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("E2E: scrub-e2e-results.mjs exit $LASTEXITCODE (a password value remains in the results; see above)"); exit 4 }
}
