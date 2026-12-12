<#
.SYNOPSIS
  Wrenchwell packaged-artifact egress scan (PLT-04 AC3), Windows PowerShell 5.1 entry point.
.DESCRIPTION
  Runs scripts/ops/egress-scan.mjs with Node.js (build host); every argument is passed through. -Help prints them.
.EXAMPLE
  powershell -File scripts\ops\egress-scan.ps1 --log C:\x\egress.log --path C:\x\publish\api --path frontend\dist\wrenchwell-web\browser
#>
$ErrorActionPreference = 'Stop'
$node = (Get-Command node -ErrorAction SilentlyContinue)
if (-not $node) { Write-Error 'egress-scan needs Node.js (node) on the build host.'; exit 2 }
$pass = @($args | ForEach-Object { if ($_ -eq '-Help') { '--help' } else { [string]$_ } })
& $node.Source (Join-Path $PSScriptRoot 'egress-scan.mjs') @pass
exit $LASTEXITCODE
