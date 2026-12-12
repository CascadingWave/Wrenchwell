#!/usr/bin/env bash
# Wrenchwell release dependency and vulnerability scan (PLT-25 AC1-AC4). Run from the repository root for every
# release candidate; the report goes into the release record.
#   scripts/ops/release-scan.sh --report <file.md> [--exceptions <file>] [--threshold high|critical]
# Runs: dotnet list backend/Wrenchwell.sln package --vulnerable --include-transitive; npm audit --omit=dev (frontend, and mobile/
# when the repository has mobile/package.json: Run 17 R4, S17-2; its findings meet the same threshold and exceptions file);
# dotnet list package --outdated and npm outdated --omit=dev (support/currency, AC3); and lists every package for the
# licence check against docs/licence-register.md (AC4).
# Exit 0 when nothing at or above the threshold is found without an exception; exit 1 when the release is blocked
# (AC2); exit 2 on a usage or tool error - fail closed: a vulnerability scan that fails or whose output cannot be read
# never passes (R6g item 6, D87). Exceptions file: one line per accepted finding
#   <package or advisory id> | <owner> | <reason> | <expiry yyyy-mm-dd>
# A line applies only with an owner, a reason and an expiry that has not passed; the id is compared whole (no pattern)
# with the package name or an advisory id (GHSA/CVE) of the finding (R6g item 7). The gate is scripts/ops/lib/release-gate.mjs.
set -u
report=""; exceptions="scripts/ops/vuln-exceptions.txt"; threshold="high"
while [ $# -gt 0 ]; do
  case "$1" in
    --report) report="$2"; shift 2 ;;
    --exceptions) exceptions="$2"; shift 2 ;;
    --threshold) threshold="$2"; shift 2 ;;
    --help|-h) sed -n '2,15p' "$0"; exit 0 ;;
    *) echo "unknown argument: $1" >&2; exit 2 ;;
  esac
done
[ -n "$report" ] || { echo "--report is required" >&2; exit 2; }
[ -f backend/Wrenchwell.sln ] && [ -f frontend/package.json ] || { echo "run from the repository root" >&2; exit 2; }
case "$threshold" in high) levels="High|Critical" ;; critical) levels="Critical" ;; *) echo "--threshold high|critical" >&2; exit 2 ;; esac

gate_script="$(cd "$(dirname "$0")" && pwd)/lib/release-gate.mjs"
[ -f "$gate_script" ] || { echo "release-scan: TOOL ERROR: $gate_script is missing" >&2; exit 2; }
tmp="$(mktemp -d)"
# CR6 (C-08): the temporary folder goes on every exit, also after a tool error
case "$tmp" in */tmp.*) trap 'rm -rf -- "$tmp"' EXIT ;; esac
dotnet list backend/Wrenchwell.sln package --vulnerable --include-transitive > "$tmp/dotnet_vuln.txt" 2>&1 || { echo "release-scan: TOOL ERROR: dotnet list package --vulnerable failed; the release is not cleared" >&2; exit 2; }
dotnet list backend/Wrenchwell.sln package --outdated > "$tmp/dotnet_outdated.txt" 2>&1 || true
# npm audit exits 1 when it finds vulnerabilities, so its JSON (checked by the gate) decides, not its exit code
( cd frontend && npm audit --omit=dev --json > "$tmp/npm_audit.json" 2>"$tmp/npm_audit.err" ); true
( cd frontend && npm outdated --omit=dev > "$tmp/npm_outdated.txt" 2>&1 ); true
( cd frontend && npm ls --omit=dev --depth=0 > "$tmp/npm_ls.txt" 2>&1 ); true
# Run 17 R4 (S17-2): the mobile app is audited too (same threshold, same exceptions file); fail closed like the frontend audit
mobile=0
if [ -f mobile/package.json ]; then
  mobile=1
  ( cd mobile && npm audit --omit=dev --json > "$tmp/npm_audit_mobile.json" 2>"$tmp/npm_audit_mobile.err" ); true
  ( cd mobile && npm ls --omit=dev --depth=0 > "$tmp/npm_ls_mobile.txt" 2>&1 ); true
fi

# findings at or above the threshold, against the exceptions (exit 0 pass, 1 blocked, 2 a scan result is unusable)
if [ "$mobile" -eq 1 ]; then
  gate="$(node "$gate_script" "$tmp/dotnet_vuln.txt" "$tmp/npm_audit.json" "$exceptions" "$levels" backend/Wrenchwell.sln "$tmp/npm_audit_mobile.json")"
  gate_rc=$?
else
  gate="$(node "$gate_script" "$tmp/dotnet_vuln.txt" "$tmp/npm_audit.json" "$exceptions" "$levels" backend/Wrenchwell.sln)"
  gate_rc=$?
fi
if [ "$gate_rc" -ne 0 ] && [ "$gate_rc" -ne 1 ]; then
  [ -s "$tmp/npm_audit.err" ] && sed -n '1,5p' "$tmp/npm_audit.err" >&2
  [ -s "$tmp/npm_audit_mobile.err" ] && sed -n '1,5p' "$tmp/npm_audit_mobile.err" >&2
  exit 2
fi

# CR7 (C-08): the report is written beside its target and moved into place only when complete
report_tmp="$report.part.$$"
{
  echo "# Release dependency and vulnerability scan"
  echo
  echo "Date (UTC): $(date -u +%Y-%m-%dT%H:%M:%SZ); commit: $(git rev-parse --short HEAD 2>/dev/null || echo unknown); threshold: $threshold"
  echo
  echo "## Vulnerabilities (AC1)"
  echo "- .NET projects without vulnerable packages: $(grep -c 'has no vulnerable packages' "$tmp/dotnet_vuln.txt")"
  echo "- .NET projects with vulnerable packages: $(grep -c 'has the following vulnerable packages' "$tmp/dotnet_vuln.txt")"
  echo "- npm (frontend, production): $(echo "$gate" | sed -n '1s/^NPM //p')"
  if [ "$mobile" -eq 1 ]; then echo "- npm (mobile, production): $(echo "$gate" | sed -n 's/^NPM_MOBILE //p')"; else echo "- npm (mobile, production): not audited (no mobile/package.json)"; fi
  echo
  echo "## Release gate (AC2)"
  echo "Threshold: $threshold."; echo "$gate" | sed -e '1d' -e '/^NPM_MOBILE /d'
  echo
  echo "## Support and currency (AC3)"
  echo '```'; grep -E "^\s+>" "$tmp/dotnet_outdated.txt" || echo "dotnet: no newer versions reported"; cat "$tmp/npm_outdated.txt"; [ -s "$tmp/npm_outdated.txt" ] || echo "npm: no newer versions reported"; echo '```'
  echo "Runtime and framework support status: see docs/library-currency.md (check it is still current for this release)."
  echo
  echo "## Licence list (AC4)"
  echo "Every package below must have a row in docs/licence-register.md."
  echo '```'; grep -E "^\s+>" backend/*.sln >/dev/null 2>&1; dotnet list backend/Wrenchwell.sln package 2>/dev/null | grep -E "^\s+>" | awk '{print $2}' | sort -u; sed -n '2,$p' "$tmp/npm_ls.txt"; [ "$mobile" -eq 1 ] && { echo "mobile:"; sed -n '2,$p' "$tmp/npm_ls_mobile.txt"; }; echo '```'
} > "$report_tmp" || { rm -f -- "$report_tmp"; echo "release-scan: TOOL ERROR: the report could not be written to $report; the release is not cleared" >&2; exit 2; }
mv -f -- "$report_tmp" "$report" || { rm -f -- "$report_tmp"; echo "release-scan: TOOL ERROR: the report could not be moved into place" >&2; exit 2; }
if [ "$gate_rc" -eq 1 ]; then echo "release-scan: BLOCKED (see $report)"; exit 1; fi
echo "release-scan: PASS (see $report)"; exit 0
