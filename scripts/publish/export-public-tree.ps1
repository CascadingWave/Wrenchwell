# Builds the public snapshot: tracked files of HEAD, minus public-tree-exclude.txt, plus public-tree-keep.txt.
# Usage: powershell -File scripts\publish\export-public-tree.ps1 -Out C:\path\to\Wrenchwell
param([Parameter(Mandatory=$true)][string]$Out)
$ErrorActionPreference = 'Stop'
$repo = (git rev-parse --show-toplevel).Trim()
Set-Location $repo
if (Test-Path $Out) { Remove-Item $Out -Recurse -Force }
New-Item -ItemType Directory -Force $Out | Out-Null
$zip = Join-Path ([IO.Path]::GetTempPath()) 'ww-public-snap.zip'
git archive --format=zip -o $zip HEAD
Expand-Archive $zip $Out -Force
Remove-Item $zip
$ex = Get-Content scripts\publish\public-tree-exclude.txt | Where-Object { $_ -notmatch '^\s*(#|$)' }
$keep = Get-Content scripts\publish\public-tree-keep.txt | Where-Object { $_ -notmatch '^\s*(#|$)' }
$stash = Join-Path ([IO.Path]::GetTempPath()) 'ww-keep'
if (Test-Path $stash) { Remove-Item $stash -Recurse -Force }
foreach ($k in $keep) { $src = Join-Path $Out $k.Replace('/','\'); $dst = Join-Path $stash $k.Replace('/','\'); New-Item -ItemType Directory -Force (Split-Path $dst) | Out-Null; Copy-Item $src $dst }
foreach ($l in $ex) { Get-ChildItem -Path (Join-Path $Out $l.Replace('/','\')) -Force -ErrorAction SilentlyContinue | ForEach-Object { Remove-Item $_.FullName -Recurse -Force } }
foreach ($k in $keep) { $dst = Join-Path $Out $k.Replace('/','\'); New-Item -ItemType Directory -Force (Split-Path $dst) | Out-Null; Copy-Item (Join-Path $stash $k.Replace('/','\')) $dst }
Remove-Item $stash -Recurse -Force
$bad = Get-ChildItem $Out -Recurse -File -Include *.md,*.cs,*.ts,*.json,*.html,*.mjs,*.sh,*.ps1,*.yml,*.yaml | Select-String -Pattern 'C:\\Users\\sgood' -SimpleMatch:$false -List
if ($bad) { $bad | ForEach-Object { Write-Warning "local path left in $($_.Path)" }; exit 2 }
"public tree ready: $Out ($((Get-ChildItem $Out -Recurse -File | Measure-Object).Count) files)"
