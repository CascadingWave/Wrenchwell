#!/usr/bin/env bash
# Harness for scripts/ops/release-scan.sh (R6g items 6 and 7, decision D87). No network, no real scan: fake `dotnet` and
# `npm` commands placed first on PATH print fixture output, and the scan runs in a throwaway repository root.
#   bash scripts/ops/tests/release-scan.test.sh
# Prints one line per case (PASS/FAIL, expected and actual exit code) and exits 1 when any case fails.
set -u
here="$(cd "$(dirname "$0")" && pwd)"
scan="$here/../release-scan.sh"
work="$(mktemp -d)"
case "$work" in */tmp.*) trap 'rm -rf -- "$work"' EXIT ;; esac
mkdir -p "$work/bin" "$work/root/backend" "$work/root/frontend"
# a solution with two projects (and one solution folder): the gate expects a per-project result line for each (R6h CR1, D88)
printf '%s\r\n' 'Microsoft Visual Studio Solution File, Format Version 12.00' \
  'Project("{2150E333-8FDC-42A3-9474-1A3956D46DE8}") = "src", "src", "{827E0CD3-B72D-47B6-A68D-7590B98EB39B}"' 'EndProject' \
  'Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Wrenchwell.Api", "src\Wrenchwell.Api\Wrenchwell.Api.csproj", "{5E514F26-B8B5-4A86-B355-72B14D07FE0F}"' 'EndProject' \
  'Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Wrenchwell.Data", "src\Wrenchwell.Data\Wrenchwell.Data.csproj", "{0B82C82A-06C0-4010-ACC1-0C6E580AF73B}"' 'EndProject' \
  > "$work/root/backend/Wrenchwell.sln"
echo '{}' > "$work/root/frontend/package.json"

# fake dotnet: `list ... --vulnerable` prints $FX/dotnet_vuln.txt and exits $FX_DOTNET_RC; other calls print nothing
cat > "$work/bin/dotnet" <<'EOF'
#!/usr/bin/env bash
case "$*" in
  *--vulnerable*) cat "$FX/dotnet_vuln.txt"; exit "${FX_DOTNET_RC:-0}" ;;
  *) exit 0 ;;
esac
EOF
# fake npm: `audit` prints $FX/npm_audit.json and exits $FX_NPM_RC; other calls print nothing
cat > "$work/bin/npm" <<'EOF'
#!/usr/bin/env bash
case "$1" in
  audit) cat "$FX/npm_audit.json"; exit "${FX_NPM_RC:-0}" ;;
  *) exit 0 ;;
esac
EOF
chmod +x "$work/bin/dotnet" "$work/bin/npm"

clean_dotnet='The given project `Wrenchwell.Api` has no vulnerable packages given the current sources.
The given project `Wrenchwell.Data` has no vulnerable packages given the current sources.'
high_dotnet='Project `Wrenchwell.Api` has the following vulnerable packages
   [net10.0]:
   Top-level Package      Requested   Resolved   Severity   Advisory URL
   > Newtonsoft.Json      12.0.1      12.0.1     High       https://github.com/advisories/GHSA-5crp-9r3c-p9vr
The given project `Wrenchwell.Data` has no vulnerable packages given the current sources.'
lookalike_dotnet='Project `Wrenchwell.Api` has the following vulnerable packages
   [net10.0]:
   Top-level Package      Requested   Resolved   Severity   Advisory URL
   > System.Text.Json     1.0.0       1.0.0      Critical   https://github.com/advisories/GHSA-aaaa-bbbb-cccc
The given project `Wrenchwell.Data` has no vulnerable packages given the current sources.'
# R6h CR1 (D88): the real `dotnet list package --vulnerable` layout prints a package's second and later advisories on
# continuation lines (severity and advisory URL only, no ">"); a High second advisory must block
two_advisory_dotnet='Project `Wrenchwell.Api` has the following vulnerable packages
   [net10.0]:
   Top-level Package      Requested   Resolved   Severity   Advisory URL
   > System.Text.Json     8.0.0       8.0.0      Moderate   https://github.com/advisories/GHSA-hh2w-p6rv-4g7w
                                                 High       https://github.com/advisories/GHSA-8g4q-xg66-9fp4

   Transitive Package      Resolved   Severity   Advisory URL
   > System.Net.Http       4.3.0      Low        https://github.com/advisories/GHSA-7jgj-8wvc-jh57

The given project `Wrenchwell.Data` has no vulnerable packages given the current sources.'
two_advisory_low_dotnet='Project `Wrenchwell.Api` has the following vulnerable packages
   [net10.0]:
   Top-level Package      Requested   Resolved   Severity   Advisory URL
   > System.Text.Json     8.0.0       8.0.0      Moderate   https://github.com/advisories/GHSA-hh2w-p6rv-4g7w
                                                 Low        https://github.com/advisories/GHSA-8g4q-xg66-9fp4
The given project `Wrenchwell.Data` has no vulnerable packages given the current sources.'
# a severity in a line the gate does not recognise (here a changed row marker) must not be skipped silently
unparsed_severity_dotnet='Project `Wrenchwell.Api` has the following vulnerable packages
   [net10.0]:
   Top-level Package      Requested   Resolved   Severity   Advisory URL
   * System.Text.Json     8.0.0       8.0.0      High       https://github.com/advisories/GHSA-hh2w-p6rv-4g7w
The given project `Wrenchwell.Data` has no vulnerable packages given the current sources.'
missing_project_dotnet='The given project `Wrenchwell.Api` has no vulnerable packages given the current sources.'
no_assets_dotnet='The given project `Wrenchwell.Api` has no vulnerable packages given the current sources.
No assets file was found for `C:\repo\backend\src\Wrenchwell.Data\Wrenchwell.Data.csproj`. Please run restore before running this command.
The given project `Wrenchwell.Data` has no vulnerable packages given the current sources.'
clean_npm='{"auditReportVersion":2,"vulnerabilities":{},"metadata":{"vulnerabilities":{"info":0,"low":0,"moderate":0,"high":0,"critical":0,"total":0}}}'
high_npm='{"auditReportVersion":2,"vulnerabilities":{"left-pad":{"name":"left-pad","severity":"high","via":[{"source":1,"name":"left-pad","title":"Bad pad","url":"https://github.com/advisories/GHSA-xxxx-yyyy-zzzz","severity":"high"}]}},"metadata":{"vulnerabilities":{"info":0,"low":0,"moderate":0,"high":1,"critical":0,"total":1}}}'

failures=0
# run_case <name> <expected exit> <dotnet output> <dotnet rc> <npm output> <npm rc> <exceptions file content>
run_case() {
  local name="$1" expect="$2"
  local fx="$work/fx_$name"
  mkdir -p "$fx"
  printf '%s\n' "$3" > "$fx/dotnet_vuln.txt"
  printf '%s' "$5" > "$fx/npm_audit.json"
  printf '%s\n' "$7" > "$fx/exceptions.txt"
  local out rc
  out="$(cd "$work/root" && FX="$fx" FX_DOTNET_RC="$4" FX_NPM_RC="$6" PATH="$work/bin:$PATH" bash "$scan" --report "$fx/report.md" --exceptions "$fx/exceptions.txt" 2>&1)"
  rc=$?
  if [ "$rc" = "$expect" ]; then echo "PASS $name (exit $rc)"; else echo "FAIL $name: expected exit $expect, got $rc"; failures=$((failures + 1)); fi
  echo "     $(echo "$out" | tr '\n' ' ' | cut -c1-200)"
}

none='# no exceptions'
# ---- controls
run_case control_clean            0 "$clean_dotnet" 0 "$clean_npm" 0 "$none"
run_case control_npm_high_blocks  1 "$clean_dotnet" 0 "$high_npm" 1 "$none"
run_case control_dotnet_high      1 "$high_dotnet" 0 "$clean_npm" 0 "$none"
# ---- item 6: fail closed (exit 2, never PASS)
run_case 6_npm_not_json           2 "$clean_dotnet" 0 "npm ERR! network request to https://registry.npmjs.org failed" 1 "$none"
run_case 6_npm_empty              2 "$clean_dotnet" 0 "" 1 "$none"
run_case 6_npm_error_json         2 "$clean_dotnet" 0 '{"error":{"code":"ENOAUDIT","summary":"Your configured registry does not support audit requests."}}' 1 "$none"
run_case 6_dotnet_fails           2 "error: Unable to load the service index for source https://api.nuget.org/v3/index.json." 1 "$clean_npm" 0 "$none"
run_case 6_dotnet_error_exit0      2 "error: Unable to load the service index for source https://api.nuget.org/v3/index.json." 0 "$clean_npm" 0 "$none"
run_case 6_dotnet_empty_output     2 "" 0 "$clean_npm" 0 "$none"
# ---- item 7: exceptions
run_case 7_expired_does_not_excuse 1 "$high_dotnet" 0 "$clean_npm" 0 "Newtonsoft.Json | ops | accepted risk | 2025-01-01"
run_case 7_valid_package_excuses   0 "$high_dotnet" 0 "$clean_npm" 0 "Newtonsoft.Json | ops | accepted risk | 2099-12-31"
run_case 7_npm_advisory_id_excuses 0 "$clean_dotnet" 0 "$high_npm" 1 "GHSA-xxxx-yyyy-zzzz | ops | not reachable from our code | 2099-12-31"
run_case 7_dotnet_advisory_excuses 0 "$high_dotnet" 0 "$clean_npm" 0 "GHSA-5crp-9r3c-p9vr | ops | not reachable from our code | 2099-12-31"
# the finding System.Text.Json is not excused by a line for a different package whose name its dots would match as a pattern
run_case 7_name_is_fixed_string    1 "$lookalike_dotnet" 0 "$clean_npm" 0 "SystemXTextXJson | ops | accepted risk | 2099-12-31"
run_case 7_owner_required          1 "$high_dotnet" 0 "$clean_npm" 0 "Newtonsoft.Json |   | accepted risk | 2099-12-31"
run_case 7_reason_required         1 "$high_dotnet" 0 "$clean_npm" 0 "Newtonsoft.Json | ops |  | 2099-12-31"
run_case 7_bad_expiry              1 "$high_dotnet" 0 "$clean_npm" 0 "Newtonsoft.Json | ops | accepted risk | someday"
# ---- R6h CR1 (D88): continuation advisories, unparsed severity lines, missing project results, missing assets file
run_case cr1_second_advisory_high_blocks 1 "$two_advisory_dotnet" 0 "$clean_npm" 0 "$none"
run_case cr1_second_advisory_low_passes  0 "$two_advisory_low_dotnet" 0 "$clean_npm" 0 "$none"
run_case cr1_first_id_does_not_excuse    1 "$two_advisory_dotnet" 0 "$clean_npm" 0 "GHSA-hh2w-p6rv-4g7w | ops | not reachable | 2099-12-31"
run_case cr1_second_id_excuses           0 "$two_advisory_dotnet" 0 "$clean_npm" 0 "GHSA-8g4q-xg66-9fp4 | ops | not reachable | 2099-12-31"
run_case cr1_unparsed_severity_line      2 "$unparsed_severity_dotnet" 0 "$clean_npm" 0 "$none"
run_case cr1_missing_project_result      2 "$missing_project_dotnet" 0 "$clean_npm" 0 "$none"
run_case cr1_no_assets_file              2 "$no_assets_dotnet" 0 "$clean_npm" 0 "$none"

# ---- Run 2 C-08 CR6/CR7: the temp folder goes on every exit; the report is moved into place only when complete
# run_case_tmp <name> <expected exit or "nonzero"> <dotnet output> <dotnet rc> <report path ("" = fx/out/report.md)>
# TMPDIR is a folder of this case only, so any tmp.* left behind is from this run.
run_case_tmp() {
  local name="$1" expect="$2"
  local fx="$work/fx_$name"
  mkdir -p "$fx/tmpdir" "$fx/out"
  local report="${5:-$fx/out/report.md}"
  printf '%s\n' "$3" > "$fx/dotnet_vuln.txt"
  printf '%s' "$clean_npm" > "$fx/npm_audit.json"
  printf '%s\n' "$none" > "$fx/exceptions.txt"
  local out rc
  out="$(cd "$work/root" && TMPDIR="$fx/tmpdir" FX="$fx" FX_DOTNET_RC="$4" FX_NPM_RC=0 PATH="$work/bin:$PATH" bash "$scan" --report "$report" --exceptions "$fx/exceptions.txt" 2>&1)"
  rc=$?
  CASE_RC=$rc; CASE_FX="$fx"; CASE_REPORT="$report"
  if [ "$expect" = "nonzero" ] && [ "$rc" != "0" ]; then echo "PASS $name (exit $rc)"
  elif [ "$rc" = "$expect" ]; then echo "PASS $name (exit $rc)"
  else echo "FAIL $name: expected exit $expect, got $rc"; failures=$((failures + 1)); fi
  echo "     $(echo "$out" | tr '\n' ' ' | cut -c1-200)"
}
# no_leftover_tmp <name> : no tmp.* folder from this run remains in the case's TMPDIR
no_leftover_tmp() {
  local left; left="$(ls -A "$CASE_FX/tmpdir" 2>/dev/null | tr '\n' ' ')"
  if [ -z "$left" ]; then echo "PASS $1 (no temp folder left)"; else echo "FAIL $1: left behind in TMPDIR: $left"; failures=$((failures + 1)); fi
}
# no_report <name> : nothing (complete or partial) exists at the report path
no_report() {
  if [ ! -e "$CASE_REPORT" ]; then echo "PASS $1 (no report at the target path)"; else echo "FAIL $1: a report file exists at $CASE_REPORT ($(wc -c < "$CASE_REPORT") bytes)"; failures=$((failures + 1)); fi
}

# CR6 (a): a tool error (fake dotnet rc 1) leaves no temp folder; CR7 (b): and no report at the target path
run_case_tmp cr6_tool_error_removes_tmp 2 "error: Unable to load the service index for source https://api.nuget.org/v3/index.json." 1 ""
no_leftover_tmp cr6_tool_error_removes_tmp_check
no_report cr7_tool_error_no_report
# CR6: an unreadable scan result (gate exit 2) leaves no temp folder either
run_case_tmp cr6_unparsed_removes_tmp 2 "$unparsed_severity_dotnet" 0 ""
no_leftover_tmp cr6_unparsed_removes_tmp_check
no_report cr7_unparsed_no_report
# CR6 controls: pass and blocked remove the temp folder and write a complete report, with no temp report beside it
run_case_tmp cr6_pass_removes_tmp 0 "$clean_dotnet" 0 ""
no_leftover_tmp cr6_pass_removes_tmp_check
if [ -s "$CASE_REPORT" ] && grep -q "## Licence list (AC4)" "$CASE_REPORT" && [ "$(ls -A "$CASE_FX/out" | tr '\n' ' ')" = "report.md " ]; then
  echo "PASS cr7_pass_complete_report_only"; else echo "FAIL cr7_pass_complete_report_only: $(ls -A "$CASE_FX/out" | tr '\n' ' ')"; failures=$((failures + 1)); fi
run_case_tmp cr6_blocked_removes_tmp 1 "$high_dotnet" 0 ""
no_leftover_tmp cr6_blocked_removes_tmp_check
# CR7 (b): the report folder cannot be written (it does not exist): the run does not pass and no report file exists there
run_case_tmp cr7_report_folder_unwritable nonzero "$clean_dotnet" 0 "$work/fx_cr7_report_folder_unwritable/missing-folder/report.md"
no_report cr7_report_folder_unwritable_no_file
no_leftover_tmp cr7_report_folder_unwritable_tmp_check

echo "release-scan harness: $failures failing case(s)"
[ "$failures" -eq 0 ]
