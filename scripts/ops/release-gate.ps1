# Wrenchwell release gate for Windows PowerShell 5.1 (C-08): a thin wrapper that runs scripts/ops/release-gate.sh through
# Git Bash with the same arguments and returns its exit code. All checks live in the .sh (one implementation).
#   .\scripts\ops\release-gate.ps1 --evidence-dir C:\path\release-evidence [--env-file <file>] [--max-age-days 30]
#       [--package-dir <folder> | -PackageDir <folder>] [--release-record <file> | -ReleaseRecord <file>]
# Step 6 (Run 15 R3, REC-43-AC3) runs in the .sh: a release naming REC- or FDA- items needs the package-dir of its
# validation package (a SHA256SUMS that verifies, a requirements_trace.csv of this release's version); otherwise the .sh
# prints "Validation package missing or not for this release" and this wrapper returns its exit code 1.
$sh = Join-Path $PSScriptRoot 'release-gate.sh'
# Git Bash, not the WSL bash.exe that PowerShell finds first on Windows (System32)
$candidates = @((Join-Path $env:ProgramFiles 'Git\bin\bash.exe'))
if (${env:ProgramFiles(x86)}) { $candidates += (Join-Path ${env:ProgramFiles(x86)} 'Git\bin\bash.exe') }
$bash = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $bash) { Write-Error 'Git Bash (Git for Windows) is required to run this script.'; exit 2 }
# PowerShell-style names map to the .sh options; everything else passes through unchanged
$pass = @($args | ForEach-Object {
    if ($_ -eq '-PackageDir') { '--package-dir' }
    elseif ($_ -eq '-ReleaseRecord') { '--release-record' }
    else { [string]$_ }
})
& $bash $sh @pass
exit $LASTEXITCODE
