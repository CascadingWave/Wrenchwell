# Harness for FX16-5 (Run 16 R3): scripts/dev/rotate-dev-password.ps1 -File <path> [-Length 24].
#   powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\dev\tests\rotate-dev-password.test.ps1 [-Scratch <folder>]
# Plain Windows PowerShell 5.1 script (no Pester), like the ops shell harnesses: one PASS/FAIL line per case, exit 1 when any
# case fails. No database, no network. Temp files live ONLY under the scratch folder (outside the repository); every file
# this harness creates is removed at the end. The test values are synthetic and are never printed (only "found"/"absent").
# Cases: FX16-5-AC1 (rotate: new value, length, character classes, output names path and length but neither value,
# owner-only ACL), -Length honoured, -Length below 16 refused, FX16-5-AC2 (a path inside the repository is refused and not
# written), a missing parent folder is refused. AC3 (seeded database sign-in) is Gate 5 evidence, not this harness.
param(
  [string]$Scratch = '<WW_PRIVATE_WORK_DIR>\Runs\Run16\work\dev_scratch\qa_r3_tmp',
  [string]$Target = ''   # harness self-check only: run the cases against another implementation (default: the repo script)
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path.TrimEnd('\')
$target = if ($Target) { $Target } else { Join-Path $repoRoot 'scripts\dev\rotate-dev-password.ps1' }
$script:failures = 0
function Pass([string]$name) { Write-Output "PASS $name" }
function Fail([string]$name, [string]$why) { Write-Output "FAIL ${name}: $why"; $script:failures++ }

# the scratch folder must be outside the repository (the script under test refuses repo paths; the harness must not test there)
if ($Scratch.TrimEnd('\').StartsWith($repoRoot + '\', [StringComparison]::OrdinalIgnoreCase)) {
  Write-Output "FAIL setup: scratch folder $Scratch is inside the repository"; exit 1
}
$run = Join-Path $Scratch ("rot-" + [Guid]::NewGuid().ToString('N').Substring(0, 12))
New-Item -ItemType Directory -Force -Path $run | Out-Null
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$oldValue = 'QaR3-old-' + [Guid]::NewGuid().ToString('N').Substring(0, 16)   # synthetic, never printed

# Invoke-Rotate <args[]> : runs the target in a fresh powershell.exe; returns @{ Code; Out } with stdout and stderr together
# (Write-Host, Write-Output, Write-Warning, Write-Error and Write-Information all reach one of the two redirected pipes)
function Invoke-Rotate([string[]]$ArgList) {
  $quoted = ($ArgList | ForEach-Object { if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ } }) -join ' '
  $psi = New-Object System.Diagnostics.ProcessStartInfo
  $psi.FileName = 'powershell.exe'
  $psi.Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$target`" $quoted"
  $psi.UseShellExecute = $false
  $psi.RedirectStandardOutput = $true
  $psi.RedirectStandardError = $true
  $psi.CreateNoWindow = $true
  $p = [System.Diagnostics.Process]::Start($psi)
  $errTask = $p.StandardError.ReadToEndAsync()
  $out = $p.StandardOutput.ReadToEnd()
  $p.WaitForExit()
  return @{ Code = $p.ExitCode; Out = ($out + "`n" + $errTask.Result) }
}

function Write-TestValue([string]$path) { [System.IO.File]::WriteAllText($path, $oldValue, $utf8NoBom) }
function Read-Value([string]$path) { ([System.IO.File]::ReadAllText($path)).Trim() }
function Has-Bom([string]$path) { $b = [System.IO.File]::ReadAllBytes($path); ($b.Length -ge 3 -and $b[0] -eq 0xEF -and $b[1] -eq 0xBB -and $b[2] -eq 0xBF) }

# owner-only ACL: inheritance removed (protected) and every access rule is for the current user (compared by SID)
function Test-OwnerOnlyAcl([string]$path) {
  $acl = Get-Acl -LiteralPath $path
  if (-not $acl.AreAccessRulesProtected) { return 'inheritance is not removed (AreAccessRulesProtected is false)' }
  $me = [System.Security.Principal.WindowsIdentity]::GetCurrent().User
  $rules = @($acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier]))
  if ($rules.Count -eq 0) { return 'no access rule at all (the current user cannot read the file)' }
  $others = @($rules | Where-Object { $_.IdentityReference.Value -ne $me.Value })
  if ($others.Count -gt 0) {
    $names = $others | ForEach-Object { try { $_.IdentityReference.Translate([System.Security.Principal.NTAccount]).Value } catch { $_.IdentityReference.Value } }
    return "access granted to others: $($names -join ', ')"
  }
  $denyOrNoRead = @($rules | Where-Object { $_.AccessControlType -ne 'Allow' -or (($_.FileSystemRights -band [System.Security.AccessControl.FileSystemRights]::ReadData) -eq 0) })
  if ($denyOrNoRead.Count -eq $rules.Count) { return 'the current user has no read access' }
  return ''
}

function Remove-Scratch([string]$path) {
  if (-not (Test-Path -LiteralPath $path)) { return }
  try { Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction Stop }
  catch { & icacls.exe $path /reset /T /Q | Out-Null; Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction SilentlyContinue }
}

try {
  $absent = -not (Test-Path -LiteralPath $target)
  $why0 = 'scripts/dev/rotate-dev-password.ps1 is absent'

  # ======== FX16-5-AC1: default rotation (length 24)
  $name = 'AC1_rotate_default_length_24'
  $f1 = Join-Path $run 'dev_users.pw'
  Write-TestValue $f1
  if ($absent) { Fail $name $why0 } else {
    $r = Invoke-Rotate @('-File', $f1)
    $problems = @()
    if ($r.Code -ne 0) { $problems += "exit $($r.Code)" }
    $new = if (Test-Path -LiteralPath $f1) { Read-Value $f1 } else { '' }
    if ($new -eq '') { $problems += 'the file is empty or missing after rotation' }
    elseif ($new -ceq $oldValue) { $problems += 'the value did not change' }
    if ($new.Length -ne 24) { $problems += "length $($new.Length), expected 24" }
    if ($new -cnotmatch '[A-Z]') { $problems += 'no upper-case letter' }
    if ($new -cnotmatch '[a-z]') { $problems += 'no lower-case letter' }
    if ($new -notmatch '[0-9]') { $problems += 'no digit' }
    if ($new -match '\s') { $problems += 'whitespace inside the value' }
    if ((Test-Path -LiteralPath $f1) -and (Has-Bom $f1)) { $problems += 'the file starts with a UTF-8 BOM' }
    if (-not $r.Out.Contains("rotated: $f1 (length 24)")) { $problems += "output lacks `"rotated: <path> (length 24)`"" }
    if ($r.Out.Contains($oldValue)) { $problems += 'output contains the OLD value' }
    if ($new -ne '' -and $r.Out.Contains($new)) { $problems += 'output contains the NEW value' }
    if ($problems.Count -eq 0) { Pass "$name (exit 0, value changed, 24 chars, output has path and length only)" } else { Fail $name ($problems -join '; ') }

    # ---- owner-only ACL on the rotated file
    $name = 'AC1_rotated_file_owner_only_acl'
    if (-not (Test-Path -LiteralPath $f1)) { Fail $name 'the file is missing' }
    else { $why = Test-OwnerOnlyAcl $f1; if ($why -eq '') { Pass "$name (inheritance removed, current user only)" } else { Fail $name $why } }

    # ---- a second rotation gives yet another value (randomness, not a fixed string)
    $name = 'AC1_second_rotation_differs'
    $first = $new
    $r2 = Invoke-Rotate @('-File', $f1)
    $second = if (Test-Path -LiteralPath $f1) { Read-Value $f1 } else { '' }
    if ($r2.Code -ne 0) { Fail $name "exit $($r2.Code)" }
    elseif ($second -ceq $first -or $second -eq '') { Fail $name 'the second rotation wrote the same (or no) value' }
    elseif ($r2.Out.Contains($first) -or $r2.Out.Contains($second)) { Fail $name 'output contains a value' }
    else { Pass "$name (exit 0)" }
  }

  # ======== -Length 32 is honoured
  $name = 'AC1_length_32_honoured'
  $f2 = Join-Path $run 'len32.pw'
  Write-TestValue $f2
  if ($absent) { Fail $name $why0 } else {
    $r = Invoke-Rotate @('-File', $f2, '-Length', '32')
    $new = if (Test-Path -LiteralPath $f2) { Read-Value $f2 } else { '' }
    if ($r.Code -ne 0) { Fail $name "exit $($r.Code)" }
    elseif ($new.Length -ne 32) { Fail $name "length $($new.Length), expected 32" }
    elseif (-not $r.Out.Contains('(length 32)')) { Fail $name 'output lacks "(length 32)"' }
    elseif ($r.Out.Contains($new) -or $r.Out.Contains($oldValue)) { Fail $name 'output contains a value' }
    else { Pass "$name (exit 0, 32 chars)" }
  }

  # ======== -Length below 16 is refused, the file is untouched
  $name = 'length_15_refused'
  $f3 = Join-Path $run 'len15.pw'
  Write-TestValue $f3
  if ($absent) { Fail $name $why0 } else {
    $r = Invoke-Rotate @('-File', $f3, '-Length', '15')
    $still = if (Test-Path -LiteralPath $f3) { Read-Value $f3 } else { '' }
    if ($r.Code -eq 0) { Fail $name 'exit 0 (a 15-character password was accepted)' }
    elseif ($still -cne $oldValue) { Fail $name 'the file was changed although the length was refused' }
    elseif ($r.Out.Contains($oldValue)) { Fail $name 'output contains the old value' }
    else { Pass "$name (exit $($r.Code), file unchanged)" }
  }

  # ======== FX16-5-AC2: a -File inside the repository is refused and not written
  $name = 'AC2_repo_path_refused'
  $inRepo = Join-Path $repoRoot 'scripts\dev\tests\tmp-should-not-exist.pw'
  if (Test-Path -LiteralPath $inRepo) { Fail $name "precondition: $inRepo already exists" }
  elseif ($absent) { Fail $name $why0 } else {
    $r = Invoke-Rotate @('-File', $inRepo)
    $created = Test-Path -LiteralPath $inRepo
    if ($created) { Remove-Item -LiteralPath $inRepo -Force -ErrorAction SilentlyContinue }
    if ($r.Code -eq 0) { Fail $name 'exit 0 (a repository path was accepted)' }
    elseif (-not $r.Out.Contains('refusing a file inside the repository')) { Fail $name "exit $($r.Code) but the output lacks `"refusing a file inside the repository`"" }
    elseif ($created) { Fail $name 'the file was written inside the repository' }
    else { Pass "$name (exit $($r.Code), not written)" }
  }
  # the same through a path that only resolves into the repository (.. segments)
  $name = 'AC2_repo_path_via_dotdot_refused'
  $inRepo2 = Join-Path $repoRoot 'scripts\dev\tests\..\tmp-should-not-exist-2.pw'
  $inRepo2Resolved = Join-Path $repoRoot 'scripts\dev\tmp-should-not-exist-2.pw'
  if ($absent) { Fail $name $why0 } else {
    $r = Invoke-Rotate @('-File', $inRepo2)
    $created = Test-Path -LiteralPath $inRepo2Resolved
    if ($created) { Remove-Item -LiteralPath $inRepo2Resolved -Force -ErrorAction SilentlyContinue }
    if ($r.Code -eq 0) { Fail $name 'exit 0' }
    elseif (-not $r.Out.Contains('refusing a file inside the repository')) { Fail $name "exit $($r.Code) but the output lacks the refusal text" }
    elseif ($created) { Fail $name 'the file was written inside the repository' }
    else { Pass "$name (exit $($r.Code), not written)" }
  }

  # ======== a missing parent folder is refused (not created)
  $name = 'missing_parent_folder_refused'
  $noParentDir = Join-Path $run 'no-such-folder'
  $noParent = Join-Path $noParentDir 'dev_users.pw'
  if ($absent) { Fail $name $why0 } else {
    $r = Invoke-Rotate @('-File', $noParent)
    if ($r.Code -eq 0) { Fail $name 'exit 0 (a missing parent folder was accepted)' }
    elseif (Test-Path -LiteralPath $noParentDir) { Fail $name 'the parent folder was created' }
    else { Pass "$name (exit $($r.Code), nothing created)" }
  }
}
finally {
  Remove-Scratch $run
}

Write-Output "rotate-dev-password harness: $($script:failures) failing case(s)"
if ($script:failures -gt 0) { exit 1 } else { exit 0 }
