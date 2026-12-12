<#
.SYNOPSIS
  Run 7 REL-R7-1: generate the larger data set for the performance pass (not shipped in the product).
.DESCRIPTION
  Multiplies the rows of ONE organization (default acme, the harness organization) with scripts/perf/scale-up.sql:
  assets x AssetFactor, work orders x WorkOrderFactor (with their asset lines while open), stock ledger rows x
  LedgerFactor. Copies get new uuidv7() ids and suffixed business keys ("-PFnn", ":pfnn"); one transaction.
  The SQL runs as the database superuser through the container's local socket (docker exec ... psql, the scripts/ops
  host mode), so no password is read or printed. Rows are never deleted afterwards (tg_reject_delete): the set is
  permanent in the target database, so the database name must be a run-scoped dev database and is repeated with
  -ConfirmName. Generated once per database (the SQL refuses a second run).
.EXAMPLE
  powershell -File scripts\perf\scale-up.ps1 -Database wrenchwell_20261111_run7_dev_r1 -ConfirmName wrenchwell_20261111_run7_dev_r1 -Log C:\x\scale-up.log
#>
param(
    [Parameter(Mandatory = $true)][string]$Database,
    [Parameter(Mandatory = $true)][string]$ConfirmName,
    [Parameter(Mandatory = $true)][string]$Log,
    [string]$OrgCode = 'acme',
    [int]$AssetFactor = 10,
    [int]$WorkOrderFactor = 20,
    [int]$LedgerFactor = 50,
    [string]$Container = 'wrenchwell-pg18',
    [switch]$DryRun                                   # runs everything, then ROLLBACK instead of COMMIT (nothing stays)
)
$ErrorActionPreference = 'Stop'
if ($Database -ne $ConfirmName) { throw 'The confirmation name does not match the database name.' }
if ($Database -notmatch '^wrenchwell_[0-9]{8}_[a-z0-9_]*dev[a-z0-9_]*$') { throw 'Only a run-scoped dev database (wrenchwell_<date>_..._dev...) may be scaled up.' }
if ($OrgCode -notmatch '^[a-z0-9_-]{1,40}$') { throw 'Organization code must be a plain code.' }
foreach ($f in $AssetFactor, $WorkOrderFactor, $LedgerFactor) { if ($f -lt 1 -or $f -gt 99) { throw 'Factors are 1 to 99.' } }
$sql = Join-Path $PSScriptRoot 'scale-up.sql'
New-Item -ItemType Directory -Force -Path (Split-Path $Log) | Out-Null
"$(Get-Date -Format s) scale-up of $Database org=$OrgCode assets x$AssetFactor work orders x$WorkOrderFactor ledger x$LedgerFactor" | Out-File -Append -Encoding utf8 $Log
$sw = [System.Diagnostics.Stopwatch]::StartNew()
$text = Get-Content -Raw -Path $sql
if ($DryRun) { $text = $text -replace '(?m)^COMMIT;', 'ROLLBACK;'; "dry run: the transaction is rolled back" | Tee-Object -FilePath $Log -Append }
# psql NOTICE lines arrive on stderr: Windows PowerShell 5.1 turns them into error records, so they must not stop the script
$ErrorActionPreference = 'Continue'
$text | docker exec -i $Container psql -U postgres -d $Database -X -q -v ON_ERROR_STOP=1 `
    -v "org_code=$OrgCode" -v "af=$AssetFactor" -v "wf=$WorkOrderFactor" -v "lf=$LedgerFactor" -f - 2>&1 |
    ForEach-Object { "$_" } | Tee-Object -FilePath $Log -Append
$code = $LASTEXITCODE
$sw.Stop()
"$(Get-Date -Format s) exit=$code elapsed=$([math]::Round($sw.Elapsed.TotalSeconds, 1)) s" | Tee-Object -FilePath $Log -Append
exit $code
