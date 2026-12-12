<#
.SYNOPSIS
  Wrenchwell operations: restore (Windows PowerShell 5.1 entry point; the procedure itself is scripts/ops/restore.sh).
.DESCRIPTION
  Docker Desktop on Windows is an evaluation platform only (docs/security/overview.md); production installations
  run the .sh scripts on Linux. This wrapper runs scripts/ops/restore.sh with Git Bash (Git for Windows) and passes every
  argument through unchanged, so the parameters are exactly those of the .sh script. Use forward slashes in paths
  (C:/wrenchwell/backups). -Help (or --help) prints them.
  Run 18 (E1b): with WW_Storage__Provider AzureBlob or S3 in the env file the .sh script uses tools files-restore and
  backup-get (the provider's backup container); Local keeps the files volume and the backup folder.
  Verification runs inside restore.sh, so this wrapper runs the same steps: step 8 (Wrenchwell.Tools audit-verify, the
  audit chains) and step 8b (Run 15 R3, REC-38): Wrenchwell.Tools audit-verify --signatures re-checks every signature;
  a mismatch fails the restore, restore.sh prints the first mismatch line, and its non-zero exit code is returned here.
.EXAMPLE
  powershell -File scripts\ops$n.ps1 -Help
#>
$ErrorActionPreference = 'Stop'
$bash = @("$env:ProgramFiles\Git\bin\bash.exe", "${env:ProgramFiles(x86)}\Git\bin\bash.exe") | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $bash) { Write-Error 'Git Bash (Git for Windows) is required to run the Wrenchwell operations scripts on Windows.'; exit 2 }
$script = (Join-Path $PSScriptRoot 'restore.sh').Replace([char]92, [char]47)
$pass = @($args | ForEach-Object { if ($_ -eq '-Help') { '--help' } else { [string]$_ } })
& $bash $script @pass
exit $LASTEXITCODE
