# Harness for OR15 (Run 16 review R3 at 6286f9e3; scripts/dev/run14-e2e.ps1:134 and the same defect class on every "Write-Error ...; exit N"
# line of run14-e2e.ps1 and run15-e2e.ps1 at a8e11da8).
#   powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\dev\tests\e2e-runner-exit-codes.test.ps1 [-Run14 <path>] [-Run15 <path>]
# Plain Windows PowerShell 5.1 script (no Pester), like rotate-dev-password.test.ps1: one PASS/FAIL line per case, exit 1 when any case fails.
# Both runners set $ErrorActionPreference = 'Stop'; under Stop, Write-Error is a terminating error, so "Write-Error '...'; exit 2" never reaches
# "exit 2": the process ends with 1 and the documented exit code (2 configuration, 3 reset/seed, 4 stack or scrub, 5 stop) is lost.
# The cases drive only the EARLY refusals (no database, no network, no process started or stopped, no file written): a malformed or shared
# -Database on run15-e2e.ps1 (exit 2) and an unset WW_E2E_* variable on run14-e2e.ps1 with a missing env file (exit 2). The scrub exit 4 the review
# named sits in the finally block after the Playwright run and is covered structurally (Run16RoundFixORTests S4, every line of both files).
# Expected red on a8e11da8: every case below exits 1, not 2.
param(
  [string]$Run14 = '',   # harness self-check only: run the cases against another copy of the runner (default: the repo script)
  [string]$Run15 = ''
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path.TrimEnd('\')
$run14 = if ($Run14) { $Run14 } else { Join-Path $repoRoot 'scripts\dev\run14-e2e.ps1' }
$run15 = if ($Run15) { $Run15 } else { Join-Path $repoRoot 'scripts\dev\run15-e2e.ps1' }
$script:failures = 0
function Pass([string]$name) { Write-Output "PASS $name" }
function Fail([string]$name, [string]$why) { Write-Output "FAIL ${name}: $why"; $script:failures++ }

$wwVars = 'WW_E2E_OPERATOR_EMAIL', 'WW_E2E_OPERATOR_PASSWORD_FILE', 'WW_E2E_PASSWORD_FILE', 'WW_E2E_STATE_DIR', 'WW_E2E_BASE_URL', 'WW_MOBILE_E2E_PASSWORD'

# Invoke-Runner <script> <args[]> : a fresh powershell.exe with every WW_E2E_* variable removed; returns @{ Code; Out } (stdout and stderr)
function Invoke-Runner([string]$target, [string[]]$ArgList) {
  $quoted = ($ArgList | ForEach-Object { if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ } }) -join ' '
  $psi = New-Object System.Diagnostics.ProcessStartInfo
  $psi.FileName = 'powershell.exe'
  $psi.Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$target`" $quoted"
  $psi.UseShellExecute = $false
  $psi.RedirectStandardOutput = $true
  $psi.RedirectStandardError = $true
  $psi.CreateNoWindow = $true
  foreach ($v in $wwVars) { if ($psi.EnvironmentVariables.ContainsKey($v)) { $psi.EnvironmentVariables.Remove($v) } }
  $p = [System.Diagnostics.Process]::Start($psi)
  $errTask = $p.StandardError.ReadToEndAsync()
  $out = $p.StandardOutput.ReadToEnd()
  if (-not $p.WaitForExit(120000)) { try { $p.Kill() } catch { }; return @{ Code = $null; Out = 'timeout' } }
  return @{ Code = $p.ExitCode; Out = ($out + "`n" + $errTask.Result) }
}

function Expect-Exit([string]$name, [hashtable]$r, [int]$code, [string]$says) {
  if ($null -eq $r.Code) { Fail $name 'the runner did not exit within 120 s'; return }
  if ($r.Code -ne $code) { Fail $name "exit $($r.Code), expected $code (Write-Error under ErrorActionPreference Stop ends the run with 1)"; return }
  if ($says -and $r.Out -notlike "*$says*") { Fail $name "exit $code but the message naming the cause is missing ('$says')"; return }
  Pass "$name (exit $code)"
}

foreach ($t in @($run14, $run15)) { if (-not (Test-Path -LiteralPath $t)) { Write-Output "FAIL setup: $t is absent"; exit 1 } }

# 1. run15-e2e.ps1: a -Database that is not lower-case letters, digits and underscores (line 43)
Expect-Exit 'run15 malformed -Database is exit 2' (Invoke-Runner $run15 @('-Database', 'Bad-Name', '-SkipSeed')) 2 'Database'

# 2. run15-e2e.ps1: a well-formed but not run-scoped -Database (a shared database refused, line 44)
Expect-Exit 'run15 shared -Database is exit 2' (Invoke-Runner $run15 @('-Database', 'wrenchwell_shared', '-SkipSeed')) 2 'run15'

# 3. run14-e2e.ps1: no env file and no WW_E2E_* variable: the first required NAME is refused before anything runs (line 63)
$noEnv = Join-Path ([System.IO.Path]::GetTempPath()) ('ww-or15-no-such-' + [Guid]::NewGuid().ToString('N').Substring(0, 12) + '.env')
Expect-Exit 'run14 unset WW_E2E_OPERATOR_EMAIL is exit 2' (Invoke-Runner $run14 @('-Specs', 'e2e/none.spec.ts', '-EnvFile', $noEnv, '-SkipSeed')) 2 'WW_E2E_OPERATOR_EMAIL'
if (Test-Path -LiteralPath $noEnv) { Fail 'run14 env file' 'the runner created the env file it was told about' }

Write-Output "e2e-runner-exit-codes harness: $($script:failures) failing case(s)"
if ($script:failures -gt 0) { exit 1 } else { exit 0 }
