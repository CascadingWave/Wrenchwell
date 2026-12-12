<#
.SYNOPSIS
  One-command local environment reset (Standards Guide #7): recreate the run-scoped dev database, bootstrap roles,
  apply migrations and the system seed, then load the development seed. Windows PowerShell 5.1.
.DESCRIPTION
  The database name is required and must be repeated with -ConfirmName (no committed default, D04). Stop the stack
  first (stack.ps1 -Action stop -Confirm). Writes its own log to -LogDir.
  When <SecretsDir>\operator.pw exists, the platform operator console account (-OperatorEmail, default
  operator@wrenchwell.test) is created from it with Wrenchwell.Tools create-operator; its second factor is enrolled at
  first sign-in (clear any stored authenticator key for that account in the E2E state folder after a reset).
.EXAMPLE
  .\scripts\dev\db-reset.ps1 -Database wrenchwell_20261030_run1 -ConfirmName wrenchwell_20261030_run1 -SecretsDir C:\x\pw -SuperPasswordFile C:\x\pg.txt -KeyDir C:\x\dpkeys -FilesDir C:\x\files -DevPasswordFile C:\x\pw\dev_users.pw -LogDir C:\x\logs
#>
param(
    [Parameter(Mandatory = $true)][string]$Database,
    [Parameter(Mandatory = $true)][string]$ConfirmName,
    [Parameter(Mandatory = $true)][string]$SecretsDir,
    [Parameter(Mandatory = $true)][string]$SuperPasswordFile,
    [Parameter(Mandatory = $true)][string]$KeyDir,
    [Parameter(Mandatory = $true)][string]$FilesDir,
    [string]$PacksDir,
    [Parameter(Mandatory = $true)][string]$DevPasswordFile,
    [Parameter(Mandatory = $true)][string]$LogDir,
    [string]$OperatorEmail = 'operator@wrenchwell.test',
    # Run 2: the ports of the stack this database belongs to (a second stack runs beside the orchestrator's)
    [int]$ApiPort = 5400,
    [int]$WorkerPort = 5401,
    # Run 17 R1 (FX17-2, F1901): the E2E state folder of this database; its stored authenticator keys (totp_*.txt), used-step files
    # (*.step) and signed-in storage states (storage_*.json) belong to the old database and are removed after the reset
    [string]$E2EStateDir = ''
)
$ErrorActionPreference = 'Stop'
if ($Database -ne $ConfirmName) { throw 'The confirmation name does not match the database name.' }
foreach ($port in $ApiPort, $WorkerPort) {
    if (Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue) { throw "Port $port is in use; stop the stack before a reset." }
}
New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
$log = Join-Path $LogDir 'db-reset.log'
$repo = Resolve-Path (Join-Path $PSScriptRoot '..\..')
. (Join-Path $PSScriptRoot 'ww-env.ps1') -Database $Database -SecretsDir $SecretsDir -SuperPasswordFile $SuperPasswordFile | Out-Null
$env:WW_DataProtection__KeyPath = $KeyDir
$env:WW_Files__Root = $FilesDir
if ($PacksDir) { $env:WW_Packs__Folder = $PacksDir }
$tools = "$repo\backend\src\Wrenchwell.Tools"

function Invoke-Tool([string[]]$toolArgs) {
    $out = & dotnet run --project $tools --no-build -- @toolArgs 2>&1
    $out | Out-File -FilePath $log -Append -Encoding utf8
    $out | ForEach-Object { Write-Output $_ }
    if ($LASTEXITCODE -ne 0) { throw "Wrenchwell.Tools $($toolArgs[0]) failed (see $log)." }
}

"$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') reset of $Database" | Out-File -FilePath $log -Append -Encoding utf8
# Run 16 R5 (FX16-34): a fresh run database is created first (bootstrap alone failed: database does not exist)
Invoke-Tool @('bootstrap', '--create-database')
Invoke-Tool @('recreate-database', '--confirm', $Database)
Invoke-Tool @('bootstrap')
Invoke-Tool @('migrate')
Invoke-Tool @('seed-dev', '--password-file', $DevPasswordFile)
# the platform operator console account (relay W3): created on every reset when the operator password file exists in the
# secrets folder, so the console can be signed into after a reset; its second factor is enrolled at first sign-in
$operatorPasswordFile = Join-Path $SecretsDir 'operator.pw'
if (Test-Path $operatorPasswordFile) {
    Invoke-Tool @('create-operator', '--email', $OperatorEmail, '--name', 'Olive Operator', '--password-file', $operatorPasswordFile)
} else {
    "operator account not created: no operator.pw in $SecretsDir" | Out-File -FilePath $log -Append -Encoding utf8
    Write-Output "operator account not created: no operator.pw in the secrets folder"
}
if ($E2EStateDir) {
    if (-not (Test-Path -LiteralPath $E2EStateDir -PathType Container)) { Write-Output "E2E state folder not found; nothing cleared" }
    else {
        $stale = @(Get-ChildItem -LiteralPath $E2EStateDir -File | Where-Object { $_.Name -like 'totp_*.txt' -or $_.Name -like 'totp_*.txt.step' -or $_.Name -like 'storage_*.json' })
        foreach ($f in $stale) { Remove-Item -LiteralPath $f.FullName -Force }
        "cleared $($stale.Count) E2E state file(s) (keys, steps, storage states)" | Out-File -FilePath $log -Append -Encoding utf8
        Write-Output "cleared $($stale.Count) E2E state file(s)"
    }
}
Write-Output "reset complete: $Database"
