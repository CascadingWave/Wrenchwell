param(
    [Parameter(Mandatory = $true)][string]$CallsFile,   # JSON array: {name, kind: http|fixture, path, targetMs} or {name, kind: fixture, sleepMs, targetMs}
    [int]$Runs = 20,
    [Parameter(Mandatory = $true)][string]$Out,         # JSON result file
    [string]$BaseUrl = 'http://localhost:4410',
    [string]$SessionCookieFile = '',                    # a file holding the Cookie header value of a signed-in session (never printed)
    [string]$SiteId = ''                                # replaces {siteId} in a call path (database-specific, e.g. the scheduling board)
)
# Run 7 REL-R7-1: the repeatable performance measurement (not shipped in the product; no module, no new library). Each call runs $Runs
# times, timed with System.Diagnostics.Stopwatch; p50 and p95 are nearest-rank percentiles. Exit 1 when any p95 exceeds its targetMs.
# Self-test: scripts/perf/perf.selftest.ps1 (a slow fixture must fail, a fast one pass).
$ErrorActionPreference = 'Stop'

function Percentile([double[]]$sorted, [double]$p) {
    $rank = [math]::Ceiling($p / 100.0 * $sorted.Count)
    if ($rank -lt 1) { $rank = 1 }
    return $sorted[$rank - 1]
}

$calls = Get-Content -Raw -Path $CallsFile | ConvertFrom-Json
$cookie = if ($SessionCookieFile -and (Test-Path $SessionCookieFile)) { (Get-Content -Raw -Path $SessionCookieFile).Trim() } else { '' }
$results = @()
foreach ($c in @($calls)) {
    $times = New-Object System.Collections.Generic.List[double]
    $errors = 0
    for ($i = 0; $i -lt $Runs; $i++) {
        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        if ($c.kind -eq 'fixture') {
            Start-Sleep -Milliseconds ([int]$c.sleepMs)
        } else {
            try {
                $req = [System.Net.HttpWebRequest]::Create($BaseUrl.TrimEnd('/') + ([string]$c.path).Replace('{siteId}', $SiteId))
                $req.Method = 'GET'
                $req.Timeout = 60000
                if ($cookie) { $req.Headers.Add('Cookie', $cookie) }
                $res = $req.GetResponse()
                $stream = $res.GetResponseStream()
                $buf = New-Object byte[] 65536
                while ($stream.Read($buf, 0, $buf.Length) -gt 0) { }
                $res.Close()
            } catch {
                $errors++
            }
        }
        $sw.Stop()
        $times.Add($sw.Elapsed.TotalMilliseconds)
    }
    $sorted = [double[]]($times | Sort-Object)
    $p95 = Percentile $sorted 95
    $results += [pscustomobject]@{
        name = $c.name; path = $c.path; p50 = [math]::Round((Percentile $sorted 50), 1); p95 = [math]::Round($p95, 1); runs = $Runs
        targetMs = [int]$c.targetMs; over = ($p95 -gt [double]$c.targetMs); errors = $errors
    }
}
$failed = @($results | Where-Object { $_.over -or $_.errors -gt 0 }).Count
[pscustomobject]@{ calls = $results; failed = $failed; at = (Get-Date).ToString('s'); baseUrl = $BaseUrl } | ConvertTo-Json -Depth 4 | Out-File -Encoding utf8 $Out
foreach ($r in $results) { '{0,-40} p50 {1,8} ms  p95 {2,8} ms  target {3,6} ms  {4}' -f $r.name, $r.p50, $r.p95, $r.targetMs, $(if ($r.over) { 'OVER' } elseif ($r.errors) { "ERRORS $($r.errors)" } else { 'ok' }) }
if ($failed -gt 0) { exit 1 }
exit 0
