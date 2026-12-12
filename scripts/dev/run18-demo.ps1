<#
.SYNOPSIS
  Run 18 demo chain (F1973): narrated steps for the walkthrough recording, on a freshly reset dev database and a running dev stack.
.DESCRIPTION
  The caller resets the database and starts the stack first (scripts/dev/db-reset.ps1, scripts/dev/stack.ps1); this script never
  starts, stops or resets anything. Steps:
    1. bootstrap-verify: the database security result (PASS/FAIL per role and table class) - read-only, as ww_owner.
    2. the storage provider: the About page line (Playwright @demo test e2e/run18-r2-storage.spec.ts) with zero failed requests.
    3. the Azure kit dry run with FAKE inputs (deploy/azure/install.ps1 -WhatIf), when the kit exists (Run 18 R3).
    4. the AWS kit dry run with FAKE inputs (deploy/aws/install.ps1 -WhatIf), when the kit exists (Run 18 R4).
  No cloud is contacted, no sign-in happens, nothing is deployed. Secrets are passed as file paths and never printed.
.EXAMPLE
  .\scripts\dev\run18-demo.ps1 -Database wrenchwell_20261208_run18_dev_demo -SecretsDir C:\x\pw -SuperPasswordFile C:\x\pg.txt -PasswordFile C:\x\pw\dev_users.pw -StateDir C:\x\e2e -WebBase http://127.0.0.1:4471
#>
param(
    [Parameter(Mandatory = $true)][string]$Database,
    [Parameter(Mandatory = $true)][string]$SecretsDir,
    [Parameter(Mandatory = $true)][string]$SuperPasswordFile,
    [Parameter(Mandatory = $true)][string]$PasswordFile,
    [Parameter(Mandatory = $true)][string]$StateDir,
    [string]$WebBase = 'http://127.0.0.1:4471',
    [switch]$SkipE2E
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
function Say([string]$text) { Write-Output ''; Write-Output "=== $text" }
$failed = 0

Say 'Step 1. The database gives the same security result without a superuser: bootstrap-verify (read-only).'
. (Join-Path $PSScriptRoot 'ww-env.ps1') -Database $Database -SecretsDir $SecretsDir -SuperPasswordFile $SuperPasswordFile | Out-Null
& dotnet run --project (Join-Path $repo 'backend/src/Wrenchwell.Tools') --no-build -- bootstrap-verify
if ($LASTEXITCODE -ne 0) { $failed++ ; Write-Output 'bootstrap-verify reported a FAIL line (see above).' }

if (-not $SkipE2E) {
    Say 'Step 2. The About page names the active file and backup storage provider (Local on this machine; AzureBlob or S3 in the cloud kits).'
    $env:WW_E2E_BASE_URL = $WebBase; $env:WW_E2E_PASSWORD_FILE = $PasswordFile; $env:WW_E2E_STATE_DIR = $StateDir
    Push-Location (Join-Path $repo 'frontend')
    try { & npx playwright test e2e/run18-r2-storage.spec.ts --project=demo --workers=1 --reporter=line; if ($LASTEXITCODE -ne 0) { $failed++ } }
    finally { Pop-Location }
}

$azure = Join-Path $repo 'deploy/azure/install.ps1'
if (Test-Path $azure) {
    Say 'Step 3. The Azure kit with FAKE inputs: validation and what-if only, nothing is deployed and no sign-in happens.'
    & powershell -NoProfile -ExecutionPolicy Bypass -File $azure -WhatIf -ParametersFile (Join-Path $repo 'deploy/azure/main.parameters.example.json') -ResourceGroup rg-fake-wrenchwell -SubscriptionId 00000000-0000-0000-0000-000000000000 -NonInteractive
    if ($LASTEXITCODE -ne 0) { $failed++ }
}

$aws = Join-Path $repo 'deploy/aws/install.ps1'
if (Test-Path $aws) {
    Say 'Step 4. The AWS kit with FAKE inputs: validation and plan only, nothing is applied and no sign-in happens.'
    & powershell -NoProfile -ExecutionPolicy Bypass -File $aws -WhatIf -VarFile (Join-Path $repo 'deploy/aws/terraform.tfvars.example.json') -AccountId 000000000000 -NonInteractive
    if ($LASTEXITCODE -ne 0) { $failed++ }
}

Say $(if ($failed -eq 0) { 'Demo chain complete: every step passed.' } else { "Demo chain: $failed step(s) failed." })
exit $failed
