#!/usr/bin/env bash
# Wrenchwell release gate (C-08, PLT-03 AC5, decision D9): a candidate commit is released only when a restore test
# PASSED for exactly that commit and its migration list, recently enough, and the dependency scan gate passes.
#   scripts/ops/release-gate.sh --evidence-dir <dir> [--env-file <file>] [--max-age-days 30] [--tools-cmd <cmd>] [--scan-cmd <cmd>] [--report-dir <dir>]
#                               [--package-dir <validation-package-<version> folder>] [--release-record <file>]
# Run from the repository root of the candidate. Checks, in order (the first failure stops):
#   1 the working tree is clean                      "Working tree not clean"
#   2 a passed evidence file for HEAD exists          "No passed restore test for candidate <sha>" (+ "Evidence is for <x>, not <sha>")
#   3 its migration list equals this build's list     "Migration list differs from the candidate's"
#   4 it is not older than --max-age-days (30)        "Restore test evidence is older than N days"
#   5 scripts/ops/release-scan.sh exits 0             "Release scan did not pass"
#     (it audits backend, frontend and, Run 17 R4 S17-2, mobile/ against scripts/ops/vuln-exceptions.txt)
#   6 validation package (Run 15 R3, REC-43): when the release record's change_list names a REC- or FDA- id, --package-dir
#     must hold a SHA256SUMS that verifies (and lists requirements_trace.csv) and a requirements_trace.csv whose
#     build_version column equals the release version   "Validation package missing or not for this release"
#     (--release-record defaults to backend/src/Wrenchwell.Api/release-record.json; the package is written by
#     tools/validation-package/build.mjs; the check is scripts/ops/lib/validation-package-check.mjs)
# Exit 0 pass (prints "RELEASE GATE PASSED: <file>, candidate <sha>, tested <time>"), 1 blocked, 2 usage or tool error
# (fail closed: a check that cannot run never passes). The evidence comes from scripts/ops/restore-test-evidence.sh.
# The build's own Wrenchwell.Tools (or --tools-cmd) lists the migrations; it reads its settings from the environment,
# so pass --env-file of a test installation (no default database name, D04; the list is the release's own).
set -u
evidence_dir=""; max_age=30; tools_cmd=""; scan_cmd=""; report_dir=""; env_file=""; package_dir=""; release_record=""
while [ $# -gt 0 ]; do
  case "$1" in
    --evidence-dir) evidence_dir="${2:-}"; shift 2 ;;
    --max-age-days) max_age="${2:-}"; shift 2 ;;
    --tools-cmd) tools_cmd="${2:-}"; shift 2 ;;
    --scan-cmd) scan_cmd="${2:-}"; shift 2 ;;
    --report-dir) report_dir="${2:-}"; shift 2 ;;
    --env-file) env_file="${2:-}"; shift 2 ;;
    --package-dir) package_dir="${2:-}"; shift 2 ;;
    --release-record) release_record="${2:-}"; shift 2 ;;
    -h|--help) sed -n '2,20p' "$0"; exit 0 ;;
    *) echo "release-gate: unknown argument $1" >&2; exit 2 ;;
  esac
done
[ -n "$evidence_dir" ] || { echo "release-gate: --evidence-dir is required" >&2; exit 2; }
case "$max_age" in ''|*[!0-9]*) echo "release-gate: --max-age-days must be a whole number" >&2; exit 2 ;; esac
sha="$(git rev-parse HEAD 2>/dev/null)" || { echo "release-gate: run from the repository root of the candidate" >&2; exit 2; }
[ -n "$scan_cmd" ] || scan_cmd="$(cd "$(dirname "$0")" && pwd)/release-scan.sh"
[ -n "$report_dir" ] || report_dir="$evidence_dir"
blocked() { echo "RELEASE GATE BLOCKED: $*"; exit 1; }

# 1 clean tree (untracked files count: the candidate is exactly the commit)
[ -z "$(git status --porcelain 2>/dev/null)" ] || blocked "Working tree not clean (commit or remove the changes; the candidate is the commit $sha)"

# 2 evidence for exactly HEAD, passed
file="$evidence_dir/restore-test-$sha.json"
json() { node -e 'const fs=require("fs");try{const j=JSON.parse(fs.readFileSync(process.argv[1],"utf8"));const v=j[process.argv[2]];process.stdout.write(Array.isArray(v)?v.join("\n"):(v===undefined||v===null?"":String(v)));}catch(e){process.exit(3)}' "$1" "$2"; }
if [ ! -f "$file" ]; then
  other="$(ls -t "$evidence_dir"/restore-test-*.json 2>/dev/null | head -n 1)"
  if [ -n "$other" ]; then
    blocked "No passed restore test for candidate $sha. Evidence is for $(json "$other" candidate), not $sha ($(basename "$other") is not accepted)."
  fi
  blocked "No passed restore test for candidate $sha (run scripts/ops/restore-test-evidence.sh)"
fi
[ "$(json "$file" kind)" = "restore_test" ] && [ "$(json "$file" candidate)" = "$sha" ] && [ "$(json "$file" outcome)" = "passed" ] \
  || blocked "No passed restore test for candidate $sha ($(basename "$file") does not record a passed restore test for it)"

# 3 migration list of this build
# Wrenchwell.Tools reads its settings from the environment; --env-file loads a test installation's WW_* values first
if [ -n "$env_file" ]; then
  [ -f "$env_file" ] || { echo "release-gate: --env-file $env_file does not exist" >&2; exit 2; }
  set -a; . "$env_file"; set +a
fi
if [ -n "$tools_cmd" ]; then listed="$($tools_cmd migrations 2>/dev/null)"; rc=$?
else
  [ -n "${WW_Db__Name:-}" ] || { echo "release-gate: set WW_Db__Name (pass --env-file of a test installation) or pass --tools-cmd" >&2; exit 2; }
  listed="$(dotnet run --project backend/src/Wrenchwell.Tools --no-build -- migrations 2>/dev/null)"; rc=$?
fi
[ "$rc" -eq 0 ] || { echo "release-gate: TOOL ERROR: could not list the candidate's migrations; the release is not cleared" >&2; exit 2; }
listed="$(printf '%s\n' "$listed" | tr -d '\r' | grep -E '^[0-9]{14}_' || true)"
[ -n "$listed" ] || { echo "release-gate: TOOL ERROR: the candidate's migration list is empty; the release is not cleared" >&2; exit 2; }
[ "$(json "$file" migrations)" = "$listed" ] || blocked "Migration list differs from the candidate's (the restore test ran on another schema; run a new restore test)"

# 4 age
tested="$(json "$file" tested_at)"
tested_s="$(date -u -d "$tested" +%s 2>/dev/null)" || { echo "release-gate: TOOL ERROR: tested_at '$tested' cannot be read" >&2; exit 2; }
[ $(( $(date -u +%s) - tested_s )) -le $(( max_age * 86400 )) ] || blocked "Restore test evidence is older than $max_age days (tested $tested)"

# 5 the dependency and vulnerability scan gate (PLT-25); its exit 2 (tool error) blocks too
mkdir -p "$report_dir" || { echo "release-gate: cannot create $report_dir" >&2; exit 2; }
bash -c "$scan_cmd --report \"\$1\"" _ "$report_dir/release-scan-$sha.md"
scan_rc=$?
if [ "$scan_rc" -ne 0 ]; then
  echo "RELEASE GATE BLOCKED: Release scan did not pass (exit $scan_rc; see $report_dir/release-scan-$sha.md)"
  [ "$scan_rc" -eq 1 ] && exit 1
  exit 2
fi

# 6 the validation package (Run 15 R3, REC-43-AC3): a release naming REC- or FDA- items needs --package-dir with a
# verifying SHA256SUMS and a requirements_trace.csv of this release's version; fail closed (a missing record is exit 2)
[ -n "$release_record" ] || release_record="backend/src/Wrenchwell.Api/release-record.json"
[ -f "$release_record" ] || { echo "release-gate: TOOL ERROR: release record $release_record not found; the release is not cleared" >&2; exit 2; }
pkg_out="$(node "$(cd "$(dirname "$0")" && pwd)/lib/validation-package-check.mjs" "$release_record" "$package_dir")"
pkg_rc=$?
case "$pkg_rc" in
  0) echo "release-gate: step 6 $pkg_out" ;;
  1) blocked "Validation package missing or not for this release ($pkg_out)" ;;
  *) echo "release-gate: TOOL ERROR: the validation package check could not run (exit $pkg_rc); the release is not cleared" >&2; exit 2 ;;
esac

echo "RELEASE GATE PASSED: $(basename "$file"), candidate $sha, tested $tested"
exit 0
