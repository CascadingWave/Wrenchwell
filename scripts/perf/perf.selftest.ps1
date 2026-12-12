# REL-R7-1 AC1 self-test of scripts/perf/perf.ps1 (Windows PowerShell 5.1, no module).
# Slow fixture over target must exit 1 and be flagged; fast fixture (negative control) must exit 0.
$ErrorActionPreference = 'Stop'
$script:pass = 0
$script:fail = 0

function Assert-That([string]$Name, [bool]$Cond, [string]$Detail) {
    if ($Cond) { $script:pass++; Write-Host "PASS: $Name" }
    else { $script:fail++; Write-Host "FAIL: $Name ($Detail)" }
}

$prefix = 'wwperf-selftest-'
$tempRoot = [System.IO.Path]::GetFullPath($env:TEMP)
$work = Join-Path $tempRoot ($prefix + [guid]::NewGuid().ToString('N'))
$perf = Join-Path $PSScriptRoot 'perf.ps1'

function Invoke-Case([string]$Label, [int]$SleepMs, [int]$TargetMs) {
    $calls = Join-Path $work "$Label.calls.json"
    $out = Join-Path $work "$Label.result.json"
    $json = '[{"name":"' + $Label + '","kind":"fixture","sleepMs":' + $SleepMs + ',"targetMs":' + $TargetMs + '}]'
    Set-Content -LiteralPath $calls -Value $json -Encoding UTF8
    $code = $null
    try {
        if (-not (Test-Path -LiteralPath $perf)) { throw "perf.ps1 not found at $perf" }
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $perf -CallsFile $calls -Runs 5 -Out $out | Out-Host
        $code = $LASTEXITCODE
    } catch {
        Write-Host "harness invocation error: $($_.Exception.Message)"
        $code = -1
    }
    $res = $null
    if (Test-Path -LiteralPath $out) {
        try { $res = Get-Content -LiteralPath $out -Raw | ConvertFrom-Json } catch { $res = $null }
    }
    return @{ Code = $code; Out = $out; Res = $res }
}

try {
    New-Item -ItemType Directory -Path $work -Force | Out-Null

    $s = Invoke-Case 'slow' 600 500
    Assert-That 'slow: exit code is 1' ($s.Code -eq 1) "exit=$($s.Code)"
    Assert-That 'slow: result file exists' (Test-Path -LiteralPath $s.Out) $s.Out
    $c = $null; if ($s.Res -and $s.Res.calls) { $c = @($s.Res.calls)[0] }
    Assert-That 'slow: calls[0].over is true' ($c -ne $null -and $c.over -eq $true) 'over missing/false'
    Assert-That 'slow: calls[0].p95 >= 590' ($c -ne $null -and [double]$c.p95 -ge 590) 'p95 missing/low'
    Assert-That 'slow: failed = 1' ($s.Res -ne $null -and $s.Res.failed -eq 1) 'failed missing/wrong'

    $f = Invoke-Case 'fast' 10 500
    Assert-That 'fast: exit code is 0' ($f.Code -eq 0) "exit=$($f.Code)"
    Assert-That 'fast: result file exists' (Test-Path -LiteralPath $f.Out) $f.Out
    $c2 = $null; if ($f.Res -and $f.Res.calls) { $c2 = @($f.Res.calls)[0] }
    Assert-That 'fast: calls[0].over is false' ($c2 -ne $null -and $c2.over -eq $false) 'over missing/true'
    Assert-That 'fast: failed = 0' ($f.Res -ne $null -and $f.Res.failed -eq 0) 'failed missing/wrong'
}
finally {
    # Remove only the folder this script created.
    if ($work -and $work.StartsWith($tempRoot, [System.StringComparison]::OrdinalIgnoreCase) -and
        ((Split-Path -Leaf $work).StartsWith($prefix)) -and (Test-Path -LiteralPath $work)) {
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "Self-test: $($script:pass) passed, $($script:fail) failed"
if ($script:fail -eq 0) { exit 0 } else { exit 1 }
