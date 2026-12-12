# Harness for CSE16-3 (Run 16 Gate 4 Compliance/Security; scripts/dev/rotate-dev-password.ps1:36-45 at db32fb75).
#   powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\dev\tests\rotate-dev-password-cse16.test.ps1 [-Target <script>]
# Plain Windows PowerShell 5.1 script (no Pester), like rotate-dev-password.test.ps1: one PASS/FAIL line per case, exit 1 when any case fails.
# No database, no network, no file written: the script under test is PARSED (PowerShell AST), never run. This file adds cases; it does not edit
# the FX16-5 harness.
# Finding: the new password value is written with [IO.File]::WriteAllText (line 36) BEFORE the owner-only ACL is applied with
# [IO.File]::SetAccessControl (line 45); a new file inherits the folder's ACL, so for that window the secret is readable by whoever the folder lets
# read (and if SetAccessControl throws, the value stays readable). CONTRACT: the owner-only ACL is in place before the value is written: the first
# statement that applies the ACL (SetAccessControl, Set-Acl, or a File.Create / FileStream constructed with the FileSecurity $acl) comes before the
# first statement that writes $value (WriteAllText / WriteAllBytes / WriteAllLines / .Write / .WriteLine / Set-Content / Out-File / Add-Content
# with $value as an argument). The behaviour after rotation (owner-only ACL, value, output) stays pinned by rotate-dev-password.test.ps1.
# Expected red at db32fb75: CSE16-3_acl_before_value_written FAILS (the value write is at line 36, the ACL at line 45).
param(
  [string]$Target = ''   # harness self-check only: parse another implementation (default: the repo script)
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path.TrimEnd('\')
$target = if ($Target) { $Target } else { Join-Path $repoRoot 'scripts\dev\rotate-dev-password.ps1' }
$script:failures = 0
function Pass([string]$name) { Write-Output "PASS $name" }
function Fail([string]$name, [string]$why) { Write-Output "FAIL ${name}: $why"; $script:failures++ }

$name = 'CSE16-3_acl_before_value_written'
if (-not (Test-Path -LiteralPath $target)) { Fail $name "the script is absent: $target" }
else {
  $tokens = $null; $errors = $null
  $ast = [System.Management.Automation.Language.Parser]::ParseFile($target, [ref]$tokens, [ref]$errors)
  if ($errors -and $errors.Count -gt 0) { Fail $name "the script does not parse: $($errors[0].Message)" }
  else {
    $writeMembers = @('WriteAllText', 'WriteAllBytes', 'WriteAllLines', 'Write', 'WriteLine')
    $writeCommands = @('Set-Content', 'Out-File', 'Add-Content')
    $aclStarts = New-Object System.Collections.Generic.List[int]
    $writeStarts = New-Object System.Collections.Generic.List[int]

    # method calls: [IO.File]::SetAccessControl(...), $x.SetAccessControl(...), [IO.File]::Create(..., $acl), [IO.File]::WriteAllText($f, $value, ...), $sw.Write($value)
    $calls = $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.InvokeMemberExpressionAst] }, $true)
    foreach ($c in $calls) {
      $member = $c.Member.Extent.Text.Trim("'`"")
      $argText = if ($c.Arguments) { ($c.Arguments | ForEach-Object { $_.Extent.Text }) -join ',' } else { '' }
      if ($member -eq 'SetAccessControl') { $aclStarts.Add($c.Extent.StartOffset) }
      elseif ($member -in @('Create', 'Open') -and $argText -match '\$acl\b') { $aclStarts.Add($c.Extent.StartOffset) }
      elseif ($member -in $writeMembers -and $argText -match '\$value\b') { $writeStarts.Add($c.Extent.StartOffset) }
    }
    # commands: Set-Acl ..., New-Object System.IO.FileStream(..., $acl), Set-Content -Value $value, $value | Out-File
    $commands = $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] }, $true)
    foreach ($c in $commands) {
      $cmd = $c.GetCommandName()
      if (-not $cmd) { continue }
      if ($cmd -eq 'Set-Acl') { $aclStarts.Add($c.Extent.StartOffset) }
      elseif ($cmd -eq 'New-Object' -and $c.Extent.Text -match 'FileStream' -and $c.Extent.Text -match '\$acl\b') { $aclStarts.Add($c.Extent.StartOffset) }
      elseif ($cmd -in $writeCommands) {
        $pipeline = $c.Parent
        $text = if ($pipeline -is [System.Management.Automation.Language.PipelineAst]) { $pipeline.Extent.Text } else { $c.Extent.Text }
        if ($text -match '\$value\b') { $writeStarts.Add($c.Extent.StartOffset) }
      }
    }

    $lineOf = { param($offset) ($ast.Extent.Text.Substring(0, $offset) -split "`n").Count }
    if ($aclStarts.Count -eq 0) { Fail $name 'no statement applies the owner-only ACL (SetAccessControl, Set-Acl or a FileStream/File.Create with $acl)' }
    elseif ($writeStarts.Count -eq 0) { Fail $name 'no statement writes $value to the file (the harness cannot locate the write)' }
    else {
      $acl = ($aclStarts | Measure-Object -Minimum).Minimum
      $write = ($writeStarts | Measure-Object -Minimum).Minimum
      if ($acl -lt $write) { Pass "$name (ACL applied at line $(& $lineOf $acl), value written at line $(& $lineOf $write))" }
      else { Fail $name "the value is written at line $(& $lineOf $write) before the owner-only ACL is applied at line $(& $lineOf $acl)" }
    }
  }
}

Write-Output "rotate-dev-password CSE16-3 harness: $($script:failures) failing case(s)"
if ($script:failures -gt 0) { exit 1 } else { exit 0 }
