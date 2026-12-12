<#
.SYNOPSIS
  Sets the WW_* environment variables for the current PowerShell 5.1 session (dot-source it).
.DESCRIPTION
  The database name and the folder holding the password files are required; there is no committed default (D04).
  Password files: ww_owner.pw, ww_app.pw, ww_operator.pw in -SecretsDir; the superuser password file is -SuperPasswordFile.
  Nothing here prints a password.
.EXAMPLE
  . .\scripts\dev\ww-env.ps1 -Database wrenchwell_20261030_run1 -SecretsDir C:\path\pw -SuperPasswordFile C:\path\pg_dev_password.txt
#>
param(
    [Parameter(Mandatory = $true)][string]$Database,
    [Parameter(Mandatory = $true)][string]$SecretsDir,
    [Parameter(Mandatory = $true)][string]$SuperPasswordFile,
    [int]$Port = 5435,
    [string]$DbHost = '127.0.0.1'
)
if ($Database -notmatch '^[a-z0-9_]{1,63}$') { throw "Database name must be lower-case letters, digits and underscores." }
foreach ($f in @('ww_owner.pw', 'ww_app.pw', 'ww_operator.pw')) {
    if (-not (Test-Path (Join-Path $SecretsDir $f))) { throw "Missing password file $f in the secrets folder." }
}
if (-not (Test-Path $SuperPasswordFile)) { throw "Missing superuser password file." }
$env:WW_Db__Host = $DbHost
$env:WW_Db__Port = "$Port"
$env:WW_Db__Name = $Database
$env:WW_Db__OwnerPasswordFile = Join-Path $SecretsDir 'ww_owner.pw'
$env:WW_Db__AppPasswordFile = Join-Path $SecretsDir 'ww_app.pw'
$env:WW_Db__OperatorPasswordFile = Join-Path $SecretsDir 'ww_operator.pw'
$env:WW_Db__SuperPasswordFile = $SuperPasswordFile
Write-Output "WW_* set for database $Database on ${DbHost}:$Port"
