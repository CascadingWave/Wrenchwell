<#
.SYNOPSIS
  Wrenchwell operations: backup (Windows PowerShell 5.1 entry point; the procedure itself is scripts/ops/backup.sh).
.DESCRIPTION
  Docker Desktop on Windows is an evaluation platform only (docs/security/overview.md); production installations
  run the .sh scripts on Linux. This wrapper runs scripts/ops/backup.sh with Git Bash (Git for Windows) and passes every
  argument through unchanged, so the parameters are exactly those of the .sh script. Use forward slashes in paths
  (C:/wrenchwell/backups). -Help (or --help) prints them.
  Run 18 (E1b): with WW_Storage__Provider AzureBlob or S3 in the env file the .sh script uses tools files-archive and
  backup-put (the provider's backup container); Local keeps the files volume and the backup folder.
.EXAMPLE
  powershell -File scripts\ops$n.ps1 -Help
#>
$ErrorActionPreference = 'Stop'
$bash = @("$env:ProgramFiles\Git\bin\bash.exe", "${env:ProgramFiles(x86)}\Git\bin\bash.exe") | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $bash) { Write-Error 'Git Bash (Git for Windows) is required to run the Wrenchwell operations scripts on Windows.'; exit 2 }
$script = (Join-Path $PSScriptRoot 'backup.sh').Replace([char]92, [char]47)
$pass = @($args | ForEach-Object { if ($_ -eq '-Help') { '--help' } else { [string]$_ } })
& $bash $script @pass
exit $LASTEXITCODE
