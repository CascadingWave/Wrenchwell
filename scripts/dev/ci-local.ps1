<#
.SYNOPSIS
  Wrenchwell local CI for Windows PowerShell 5.1 (C-10): runs scripts/ci/run-steps.sh with scripts/ci/steps.txt
  through scripts/dev/ci-local.sh in Git Bash. The same step list as the workflow; no step of its own; no defaults.
.EXAMPLE
  .\scripts\dev\ci-local.ps1 --db-name wrenchwell_x_test_ci --secrets-dir C:\x\pw --super-password-file C:\x\pg.txt --files-root C:\x\dev_scratch\files --keys-dir C:\x\keys --results C:\x\ci-result.json
#>
# All arguments (--db-name, --secrets-dir, --super-password-file, --files-root, --keys-dir, --results, --port, --only)
# are passed unchanged to ci-local.sh, which calls: bash scripts/ci/run-steps.sh scripts/ci/steps.txt --results <file>
$sh = Join-Path $PSScriptRoot 'ci-local.sh'
# Git Bash, not the WSL bash.exe that PowerShell finds first on Windows (System32)
$candidates = @((Join-Path $env:ProgramFiles 'Git\bin\bash.exe'))
if (${env:ProgramFiles(x86)}) { $candidates += (Join-Path ${env:ProgramFiles(x86)} 'Git\bin\bash.exe') }
$bash = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $bash) { Write-Error 'Git Bash (Git for Windows) is required to run this script.'; exit 2 }
& $bash $sh @args
exit $LASTEXITCODE
