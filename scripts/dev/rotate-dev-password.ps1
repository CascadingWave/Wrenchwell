<#
.SYNOPSIS
  Run 16 R3 (FX16-5, F1733 a, RS-R16-5): rotate the dev-seed password file (the value seed-dev and the E2E runners read).
.DESCRIPTION
  Writes a new random value (default 24 characters: upper and lower case letters and digits, from the system's cryptographic generator) into
  -File as UTF-8 without a byte order mark, then restricts the file to the current user (inheritance removed, read and write only).
  Prints only "rotated: <path> (length N)": never the old or the new value. A path inside the repository (also through ..) is refused, as is
  a missing parent folder or a length below 16. Run it before a run database is seeded for an evidence walkthrough, then rebuild the run
  databases (seed-dev uses the file); the old value is void from then on.
.EXAMPLE
  powershell -NoProfile -File scripts\dev\rotate-dev-password.ps1 -File C:\path\outside\the\repo\dev_users.pw
#>
param([Parameter(Mandatory = $true)][string]$File, [int]$Length = 24)
$ErrorActionPreference = 'Stop'

if ($Length -lt 16) { Write-Error "a length of at least 16 is required (got $Length)"; exit 2 }
$full = [System.IO.Path]::GetFullPath($File)
$repo = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..')).TrimEnd('\')
if ($full.Equals($repo, [StringComparison]::OrdinalIgnoreCase) -or $full.StartsWith($repo + '\', [StringComparison]::OrdinalIgnoreCase)) {
  Write-Error "refusing a file inside the repository: $File"; exit 2
}
$parent = [System.IO.Path]::GetDirectoryName($full)
if (-not $parent -or -not (Test-Path -LiteralPath $parent -PathType Container)) { Write-Error "the parent folder does not exist: $parent"; exit 2 }

$alphabet = 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
try {
  do {
    $bytes = New-Object byte[] ($Length * 4)
    $rng.GetBytes($bytes)
    $chars = for ($i = 0; $i -lt $Length; $i++) { $alphabet[[BitConverter]::ToUInt32($bytes, $i * 4) % $alphabet.Length] }
    $value = -join $chars
  } until ($value -cmatch '[A-Z]' -and $value -cmatch '[a-z]' -and $value -match '[0-9]')
} finally { $rng.Dispose() }

# CSE16-3: the file is owner-only BEFORE the secret is written (a new file is created empty first), so the value never sits under the folder's
# inherited permissions, not even when the script stops between the two steps
if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { [System.IO.File]::WriteAllText($full, '') }
# owner-only: inheritance removed, the current user may read and write
$me = [System.Security.Principal.WindowsIdentity]::GetCurrent().User
$acl = New-Object System.Security.AccessControl.FileSecurity
$acl.SetAccessRuleProtection($true, $false)
$rights = [System.Security.AccessControl.FileSystemRights]::Read -bor [System.Security.AccessControl.FileSystemRights]::Write
$acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($me, $rights, 'Allow')))
[System.IO.File]::SetAccessControl($full, $acl) # not Set-Acl: it also writes the audit list (SeSecurityPrivilege) on a second run

[System.IO.File]::WriteAllText($full, $value, (New-Object System.Text.UTF8Encoding($false)))
$value = $null

Write-Output "rotated: $File (length $Length)"
exit 0
