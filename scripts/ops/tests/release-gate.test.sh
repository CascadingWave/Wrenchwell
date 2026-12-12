#!/usr/bin/env bash
# Harness for the C-08 release gate: scripts/ops/restore-test-evidence.sh (writes the restore-test evidence file) and
# scripts/ops/release-gate.sh (blocks a candidate without passed, current, matching evidence and a passing scan).
#   bash scripts/ops/tests/release-gate.test.sh
# No network, no database, no containers: a throwaway git repository (mktemp) with one commit is the candidate; a fake
# tools command prints a fixed migration list; a fake scan command exits with a fixture code; a fake restore command
# stands in for restore.sh --execute --test. The pass case and the drift and stale-commit cases use evidence files
# PRODUCED BY restore-test-evidence.sh (fake restore exiting 0), never hand-written JSON, so the gate is tested against
# the real evidence format. Prints one line per case (PASS/FAIL) and exits 1 when any case fails.
set -u
here="$(cd "$(dirname "$0")" && pwd)"
gate="$here/../release-gate.sh"
writer="$here/../restore-test-evidence.sh"
work="$(mktemp -d)"
case "$work" in */tmp.*) trap 'rm -rf -- "$work"' EXIT ;; esac
mkdir -p "$work/bin" "$work/backups/ww-backup-20261101T010000Z" "$work/reports"

# ---- the candidate: a throwaway repository root with one commit
repo="$work/repo"
mkdir -p "$repo/backend/src/Wrenchwell.Api" "$repo/frontend" "$repo/scripts/ops"
# the candidate's own release record names no REC/FDA item, so step 6 (validation package) is not required by default
printf '{ "version": "0.1.0", "build": "harness", "change_list": [ { "id": "PEN-48", "summary": "harness item", "risk": "low: none" } ], "migration_list": [] }\n' \
  > "$repo/backend/src/Wrenchwell.Api/release-record.json"
printf 'Microsoft Visual Studio Solution File, Format Version 12.00\n' > "$repo/backend/Wrenchwell.sln"
echo '{}' > "$repo/frontend/package.json"
printf 'release-evidence/\n' > "$repo/.gitignore"
(
  cd "$repo" && git init -q && git config user.email "qa@wrenchwell.invalid" && git config user.name "QA harness" \
    && git config core.autocrlf false && git add -A && git commit -q -m "candidate one"
) || { echo "FAIL setup: could not create the throwaway repository"; exit 1; }
sha_of_head() { (cd "$repo" && git rev-parse HEAD); }

# ---- the backup the restore test used (its SHA256SUMS is what backup_checksum names)
backup="$work/backups/ww-backup-20261101T010000Z"
printf '%s  database.dump\n%s  files.tar\n' "$(printf 'a%.0s' $(seq 1 64))" "$(printf 'b%.0s' $(seq 1 64))" > "$backup/SHA256SUMS"
backup_sum="$(sha256sum "$backup/SHA256SUMS" | cut -d' ' -f1)"
printf 'WW_Db__Host=127.0.0.1\n' > "$work/env"

# ---- fakes (executable scripts with a shebang, so a caller may run them directly, word-split or through bash)
# tools: `migrations` prints the list in $FX_MIGRATIONS (one id per line, CRLF like the Windows host prints it); exit $FX_TOOLS_RC
cat > "$work/bin/fake-tools" <<'EOF'
#!/usr/bin/env bash
for a in "$@"; do
  if [ "$a" = "migrations" ]; then
    [ "${FX_TOOLS_RC:-0}" = "0" ] || { echo "tools: database unavailable" >&2; exit "$FX_TOOLS_RC"; }
    sed 's/$/\r/' "$FX_MIGRATIONS"; exit 0
  fi
done
exit 0
EOF
# scan: exits $FX_SCAN_RC (0 pass, 1 blocked, 2 tool error)
cat > "$work/bin/fake-scan" <<'EOF'
#!/usr/bin/env bash
echo "fake release-scan: exit ${FX_SCAN_RC:-0}"
exit "${FX_SCAN_RC:-0}"
EOF
# restore: records its arguments in $FX_RESTORE_ARGS and exits $FX_RESTORE_RC
cat > "$work/bin/fake-restore" <<'EOF'
#!/usr/bin/env bash
printf '%s\n' "$@" > "$FX_RESTORE_ARGS"
exit "${FX_RESTORE_RC:-0}"
EOF
chmod +x "$work/bin/fake-tools" "$work/bin/fake-scan" "$work/bin/fake-restore"

m_base="$work/migrations_base.txt"
printf '%s\n' 20261030000001_M001_Foundations 20261030000002_M002_PlatformRegistry 20261101000031_M031_Run2 > "$m_base"
m_drift="$work/migrations_drift.txt"
cat "$m_base" > "$m_drift"; echo 20261101000032_M032_AddedAfterTheTest >> "$m_drift"

failures=0
pass() { echo "PASS $1"; }
fail() { echo "FAIL $1: $2"; failures=$((failures + 1)); }

# write_evidence <evidence dir> <restore rc> : runs restore-test-evidence.sh from the candidate root; prints its exit code
write_evidence() {
  local dir="$1" rc="$2"
  mkdir -p "$dir"
  (cd "$repo" && FX_MIGRATIONS="$m_base" FX_RESTORE_RC="$rc" FX_RESTORE_ARGS="$dir.restore-args" \
    bash "$writer" --database ww_restore_test_qa --from "$backup" --env-file "$work/env" --evidence-dir "$dir" --log "$dir.log" \
      --tools-cmd "$work/bin/fake-tools" --restore-cmd "$work/bin/fake-restore" > "$dir.out" 2>&1)
  echo $?
}

# run_gate <name> <evidence dir> <migrations file> <scan rc> [extra args...] : sets GATE_RC and GATE_OUT
run_gate() {
  local name="$1" dir="$2" mig="$3" scan_rc="$4"; shift 4
  GATE_OUT="$(cd "$repo" && FX_MIGRATIONS="$mig" FX_SCAN_RC="$scan_rc" FX_TOOLS_RC="${FX_TOOLS_RC_GATE:-0}" \
    bash "$gate" --evidence-dir "$dir" --tools-cmd "$work/bin/fake-tools" --scan-cmd "$work/bin/fake-scan" --report-dir "$work/reports/$name" "$@" 2>&1)"
  GATE_RC=$?
}

# expect_gate <name> <expected rc> <expected text or ""> : judges the last run_gate
expect_gate() {
  local name="$1" want_rc="$2" want_text="$3"
  if [ "$GATE_RC" != "$want_rc" ]; then fail "$name" "expected exit $want_rc, got $GATE_RC: $(echo "$GATE_OUT" | tr '\n' ' ' | cut -c1-220)"; return; fi
  if [ -n "$want_text" ] && ! printf '%s' "$GATE_OUT" | grep -qF -- "$want_text"; then fail "$name" "exit $GATE_RC but the output lacks \"$want_text\": $(echo "$GATE_OUT" | tr '\n' ' ' | cut -c1-220)"; return; fi
  pass "$name (exit $GATE_RC)"
}

# json_get <file> <field> : one field of the evidence JSON (arrays joined by newlines); empty when missing or unreadable
json_get() {
  node -e 'const fs=require("fs");try{const j=JSON.parse(fs.readFileSync(process.argv[1],"utf8"));const v=j[process.argv[2]];process.stdout.write(Array.isArray(v)?v.join("\n"):(v===undefined||v===null?"":String(v)));}catch(e){process.exit(3)}' "$1" "$2"
}

sha1="$(sha_of_head)"

# ======== evidence writer
ev_ok="$work/ev_ok"
rc="$(write_evidence "$ev_ok" 0)"
file="$ev_ok/restore-test-$sha1.json"
if [ "$rc" != "0" ]; then fail writer_restore_ok "expected exit 0, got $rc: $(tr '\n' ' ' < "$ev_ok.out" 2>/dev/null | cut -c1-220)"
elif [ ! -f "$file" ]; then fail writer_restore_ok "no evidence file restore-test-<full sha>.json ($(ls "$ev_ok" 2>/dev/null | tr '\n' ' '))"
else
  problems=""
  [ "$(json_get "$file" kind)" = "restore_test" ] || problems="$problems kind"
  [ "$(json_get "$file" candidate)" = "$sha1" ] || problems="$problems candidate"
  [ "$(json_get "$file" outcome)" = "passed" ] || problems="$problems outcome"
  [ "$(json_get "$file" database)" = "ww_restore_test_qa" ] || problems="$problems database"
  [ "$(json_get "$file" backup)" = "ww-backup-20261101T010000Z" ] || problems="$problems backup"
  [ "$(json_get "$file" backup_checksum)" = "$backup_sum" ] || problems="$problems backup_checksum"
  [ "$(json_get "$file" migrations)" = "$(cat "$m_base")" ] || problems="$problems migrations"
  tested="$(json_get "$file" tested_at)"
  printf '%s' "$tested" | grep -qE '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]+)?Z$' || problems="$problems tested_at($tested)"
  if [ -n "$tested" ] && t="$(date -u -d "$tested" +%s 2>/dev/null)"; then
    [ $(( $(date -u +%s) - t )) -lt 600 ] || problems="$problems tested_at-not-now"
  fi
  args="$(cat "$ev_ok.restore-args" 2>/dev/null)"
  printf '%s\n' "$args" | grep -qx -- '--execute' || problems="$problems restore-without---execute"
  printf '%s\n' "$args" | grep -qx -- '--test' || problems="$problems restore-without---test"
  printf '%s\n' "$args" | grep -qx -- 'ww_restore_test_qa' || problems="$problems restore-without-database"
  if [ -z "$problems" ]; then pass "writer_restore_ok (exit 0, evidence fields correct)"; else fail writer_restore_ok "wrong evidence fields:$problems"; fi
fi

# the restore fails (exit 3): no evidence file is written and the writer exits with the restore's code
ev_fail="$work/ev_fail"
rc="$(write_evidence "$ev_fail" 3)"
if [ "$rc" != "3" ]; then fail writer_restore_exit3 "expected exit 3, got $rc"
elif [ -n "$(ls -A "$ev_fail" 2>/dev/null)" ]; then fail writer_restore_exit3 "files were written: $(ls -A "$ev_fail" | tr '\n' ' ')"
else pass "writer_restore_exit3 (exit 3, nothing written)"; fi

# usage: a missing required argument is exit 2
out="$(cd "$repo" && bash "$writer" --database x --from "$backup" 2>&1)"; rc=$?
if [ "$rc" = "2" ]; then pass "writer_usage_missing_args (exit 2)"; else fail writer_usage_missing_args "expected exit 2, got $rc"; fi

# ======== gate: pass (evidence produced by the writer)
run_gate gate_pass "$ev_ok" "$m_base" 0
expect_gate gate_pass 0 "RELEASE GATE PASSED: restore-test-$sha1.json, candidate $sha1, tested $(json_get "$ev_ok/restore-test-$sha1.json" tested_at)"

# ---- missing evidence
mkdir -p "$work/ev_empty"
run_gate gate_missing_evidence "$work/ev_empty" "$m_base" 0
expect_gate gate_missing_evidence 1 "No passed restore test for candidate $sha1"

# ---- outcome failed (the writer never writes a failed file, so a writer file is altered: the format stays real)
ev_failed="$work/ev_outcome_failed"; mkdir -p "$ev_failed"
sed 's/"passed"/"failed"/' "$ev_ok/restore-test-$sha1.json" > "$ev_failed/restore-test-$sha1.json" 2>/dev/null
run_gate gate_outcome_failed "$ev_failed" "$m_base" 0
expect_gate gate_outcome_failed 1 "No passed restore test for candidate $sha1"

# ---- migration drift: writer evidence for HEAD, but the candidate now lists one more migration
run_gate gate_migration_drift "$ev_ok" "$m_drift" 0
expect_gate gate_migration_drift 1 "Migration list differs from the candidate's"

# ---- too old: tested_at 31 days ago with --max-age-days 30
ev_old="$work/ev_old"; mkdir -p "$ev_old"
old="$(date -u -d '31 days ago' +%Y-%m-%dT%H:%M:%SZ)"
node -e 'const fs=require("fs");const j=JSON.parse(fs.readFileSync(process.argv[1],"utf8"));j.tested_at=process.argv[2];fs.writeFileSync(process.argv[3],JSON.stringify(j,null,2));' \
  "$ev_ok/restore-test-$sha1.json" "$old" "$ev_old/restore-test-$sha1.json" 2>/dev/null
run_gate gate_too_old "$ev_old" "$m_base" 0 --max-age-days 30
expect_gate gate_too_old 1 "Restore test evidence is older than 30 days"
# control: 29 days old passes the age check
ev_29="$work/ev_29"; mkdir -p "$ev_29"
node -e 'const fs=require("fs");const j=JSON.parse(fs.readFileSync(process.argv[1],"utf8"));j.tested_at=process.argv[2];fs.writeFileSync(process.argv[3],JSON.stringify(j,null,2));' \
  "$ev_ok/restore-test-$sha1.json" "$(date -u -d '29 days ago' +%Y-%m-%dT%H:%M:%SZ)" "$ev_29/restore-test-$sha1.json" 2>/dev/null
run_gate gate_29_days_ok "$ev_29" "$m_base" 0 --max-age-days 30
expect_gate gate_29_days_ok 0 "RELEASE GATE PASSED"

# ---- scan blocked (exit 1) and scan tool error (exit 2) both block, with valid evidence
run_gate gate_scan_blocked "$ev_ok" "$m_base" 1
expect_gate gate_scan_blocked 1 "Release scan did not pass"
run_gate gate_scan_tool_error "$ev_ok" "$m_base" 2
if [ "$GATE_RC" = "0" ]; then fail gate_scan_tool_error "a scan tool error passed the gate"
elif ! printf '%s' "$GATE_OUT" | grep -qF "Release scan did not pass"; then fail gate_scan_tool_error "exit $GATE_RC but no \"Release scan did not pass\": $(echo "$GATE_OUT" | tr '\n' ' ' | cut -c1-200)"
else pass "gate_scan_tool_error (exit $GATE_RC, blocked)"; fi

# ---- the tools command fails: fail closed (exit 2), never pass
FX_TOOLS_RC_GATE=1 run_gate gate_tools_error "$ev_ok" "$m_base" 0
expect_gate gate_tools_error 2 ""

# ---- usage: unknown argument and missing --evidence-dir are exit 2
out="$(cd "$repo" && bash "$gate" --no-such-flag 2>&1)"; rc=$?
if [ "$rc" = "2" ]; then pass "gate_usage_unknown_arg (exit 2)"; else fail gate_usage_unknown_arg "expected exit 2, got $rc"; fi
out="$(cd "$repo" && bash "$gate" --tools-cmd "$work/bin/fake-tools" --scan-cmd "$work/bin/fake-scan" 2>&1)"; rc=$?
if [ "$rc" = "2" ]; then pass "gate_usage_no_evidence_dir (exit 2)"; else fail gate_usage_no_evidence_dir "expected exit 2, got $rc"; fi

# ---- dirty tree: an untracked file in the candidate blocks first, even with valid evidence
echo "stray" > "$repo/stray.txt"
run_gate gate_dirty_tree "$ev_ok" "$m_base" 0
expect_gate gate_dirty_tree 1 "Working tree not clean"
rm -f "$repo/stray.txt"
# a modified tracked file too
echo "changed" >> "$repo/frontend/package.json"
run_gate gate_dirty_tracked "$ev_ok" "$m_base" 0
expect_gate gate_dirty_tracked 1 "Working tree not clean"
(cd "$repo" && git checkout -q -- frontend/package.json)

# ---- stale commit: writer evidence for commit one; the candidate is now a newer commit
(cd "$repo" && echo "change" > change.txt && git add change.txt && git commit -q -m "candidate two")
sha2="$(sha_of_head)"
run_gate gate_stale_commit "$ev_ok" "$m_base" 0
expect_gate gate_stale_commit 1 "Evidence is for $sha1, not $sha2"
# and a fresh restore test for the new candidate passes again (control)
ev_two="$work/ev_two"
rc="$(write_evidence "$ev_two" 0)"
run_gate gate_new_candidate_pass "$ev_two" "$m_base" 0
expect_gate gate_new_candidate_pass 0 "candidate $sha2"

# ======== step 6: the validation package (Run 15 R3, REC-43-AC3), with valid restore evidence for the current candidate
# The package is PRODUCED BY tools/validation-package/build.mjs (the real format), never hand-written; the release record
# naming REC ids lives outside the candidate (--release-record) so the tree stays clean.
vp_tool="$here/../../../tools/validation-package/build.mjs"
vp="$work/vp"; mkdir -p "$vp/entries" "$vp/trx"
for id in REC-31 REC-32; do
  printf -- '---\nid: %s\ntitle: "harness requirement"\npriority: Must\nstatus: Open\n---\n# %s\n\n## Acceptance\n\n### %s-AC1: harness scenario\n' "$id" "$id" "$id" > "$vp/entries/$id.md"
done
cat > "$vp/trx/run.trx" <<'EOF'
<?xml version="1.0" encoding="utf-8"?>
<TestRun id="5d1c2b3a-0000-4000-8000-0000000000aa" name="harness" xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <Results>
    <UnitTestResult testName="Harness.REC31_AC1_GivenX_WhenY_ThenZ" computerName="harness" startTime="2027-01-18T10:01:00Z" endTime="2027-01-18T10:01:01Z" outcome="Passed" />
    <UnitTestResult testName="Harness.REC32_AC1_GivenX_WhenY_ThenZ" computerName="harness" startTime="2027-01-18T10:01:02Z" endTime="2027-01-18T10:01:03Z" outcome="Passed" />
  </Results>
</TestRun>
EOF
printf '# Known issues\n\nNone.\n' > "$vp/known-issues.md"
rr_rec="$vp/release-record-rec.json"
printf '{ "version": "0.2.0", "build": "harness", "change_list": [ { "id": "REC-31", "summary": "a", "risk": "low: a" }, { "id": "REC-32", "summary": "b", "risk": "low: b" } ] }\n' > "$rr_rec"
rr_next="$vp/release-record-next.json"
printf '{ "version": "0.2.1", "build": "harness", "change_list": [ { "id": "FDA-01", "summary": "a", "risk": "low: a" } ] }\n' > "$rr_next"
vp_out="$(node "$vp_tool" --release-record "$rr_rec" --entries "$vp/entries" --trx "$vp/trx" --known-issues "$vp/known-issues.md" --out "$vp/out" 2>&1)"; vp_rc=$?
pkg="$vp/out/validation-package-0.2.0"
if [ "$vp_rc" != "0" ] || [ ! -f "$pkg/SHA256SUMS" ]; then fail package_built "build.mjs exit $vp_rc: $(echo "$vp_out" | tr '\n' ' ' | cut -c1-220)"
else pass "package_built (build.mjs exit 0)"; fi

# a release naming REC ids without --package-dir is blocked (fail closed)
run_gate gate_package_missing "$ev_two" "$m_base" 0 --release-record "$rr_rec"
expect_gate gate_package_missing 1 "Validation package missing or not for this release"
# a folder that does not exist is blocked
run_gate gate_package_no_folder "$ev_two" "$m_base" 0 --release-record "$rr_rec" --package-dir "$vp/none"
expect_gate gate_package_no_folder 1 "Validation package missing or not for this release"
# the good package passes
run_gate gate_package_pass "$ev_two" "$m_base" 0 --release-record "$rr_rec" --package-dir "$pkg"
expect_gate gate_package_pass 0 "RELEASE GATE PASSED"
# the package of 0.2.0 does not clear release 0.2.1 (build_version differs)
run_gate gate_package_other_release "$ev_two" "$m_base" 0 --release-record "$rr_next" --package-dir "$pkg"
expect_gate gate_package_other_release 1 "Validation package missing or not for this release"
# a changed file in the package fails the SHA256SUMS check
tampered="$vp/tampered"; cp -r "$pkg" "$tampered"; echo "edited" >> "$tampered/known_issues.md"
run_gate gate_package_tampered "$ev_two" "$m_base" 0 --release-record "$rr_rec" --package-dir "$tampered"
expect_gate gate_package_tampered 1 "SHA256SUMS does not verify"
# no SHA256SUMS at all
nosums="$vp/nosums"; cp -r "$pkg" "$nosums"; rm -f "$nosums/SHA256SUMS"
run_gate gate_package_no_sums "$ev_two" "$m_base" 0 --release-record "$rr_rec" --package-dir "$nosums"
expect_gate gate_package_no_sums 1 "Validation package missing or not for this release"
# a release record that does not exist is a tool error (exit 2), never a pass
run_gate gate_package_no_record "$ev_two" "$m_base" 0 --release-record "$vp/missing.json" --package-dir "$pkg"
expect_gate gate_package_no_record 2 ""

# ======== step 6 content checks (Run 16 R3, FX16-9): a traced row per REC/FDA id of the change list, not all "no evidence",
# SHA256SUMS covers every file of the folder. Each case builds its OWN package with build.mjs (the real format) from its own
# TRX folder, so these cases do not depend on the good package above. The gate keeps its prefix
# "Validation package missing or not for this release" and the check's reason follows it; both are asserted.
# write_trx <file> <test token...> : one passed UnitTestResult per token (e.g. REC31_AC1 -> Harness.REC31_AC1_GivenX_WhenY_ThenZ)
write_trx() {
  local f="$1"; shift
  mkdir -p "$(dirname "$f")"
  {
    printf '<?xml version="1.0" encoding="utf-8"?>\n<TestRun id="5d1c2b3a-0000-4000-8000-0000000000bb" name="harness" xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">\n  <Results>\n'
    for t in "$@"; do
      printf '    <UnitTestResult testName="Harness.%s_GivenX_WhenY_ThenZ" computerName="harness" startTime="2027-01-18T10:01:00Z" endTime="2027-01-18T10:01:01Z" outcome="Passed" />\n' "$t"
    done
    printf '  </Results>\n</TestRun>\n'
  } > "$f"
}
# build_pkg <case> <release record> <entries dir> <trx dir> : runs build.mjs into $vp/<case>; sets BUILT to the package folder
build_pkg() {
  local name="$1" rr="$2" entries="$3" trx="$4" out
  out="$(node "$vp_tool" --release-record "$rr" --entries "$entries" --trx "$trx" --known-issues "$vp/known-issues.md" --out "$vp/$name" 2>&1)"
  BUILT="$(ls -d "$vp/$name"/validation-package-* 2>/dev/null | head -1)"
  if [ -z "$BUILT" ] || [ ! -f "$BUILT/SHA256SUMS" ]; then fail "$name" "setup: build.mjs did not write a package: $(echo "$out" | tr '\n' ' ' | cut -c1-200)"; return 1; fi
}
# expect_gate_all <name> <expected rc> <text>... : like expect_gate, every text must be in the output; a text starting with
# "!" must NOT be (one PASS or FAIL line per case)
expect_gate_all() {
  local name="$1" want_rc="$2" t; shift 2
  local seen; seen="$(echo "$GATE_OUT" | tr '\n' ' ' | cut -c1-220)"
  if [ "$GATE_RC" != "$want_rc" ]; then fail "$name" "expected exit $want_rc, got $GATE_RC: $seen"; return; fi
  for t in "$@"; do
    case "$t" in
      '!'*) if printf '%s' "$GATE_OUT" | grep -qF -- "${t#!}"; then fail "$name" "exit $GATE_RC but the output holds \"${t#!}\": $seen"; return; fi ;;
      *) if ! printf '%s' "$GATE_OUT" | grep -qF -- "$t"; then fail "$name" "exit $GATE_RC but the output lacks \"$t\": $seen"; return; fi ;;
    esac
  done
  pass "$name (exit $GATE_RC)"
}
vp_prefix="Validation package missing or not for this release"

# ---- FX16-9-AC1: REC-31 traced, REC-32 only "no evidence" -> blocked naming REC-32 (and not REC-31)
write_trx "$vp/trx_rec31_only/run.trx" REC31_AC1
if build_pkg untraced "$rr_rec" "$vp/entries" "$vp/trx_rec31_only"; then
  pkg_untraced="$BUILT"
  run_gate gate_package_untraced_id "$ev_two" "$m_base" 0 --release-record "$rr_rec" --package-dir "$pkg_untraced"
  expect_gate_all gate_package_untraced_id 1 "no traced row for REC-32" "$vp_prefix" "!no traced row for REC-31"
  # replay: the check is a pure read; a second run gives the same exit and reason
  run_gate gate_package_untraced_id_replay "$ev_two" "$m_base" 0 --release-record "$rr_rec" --package-dir "$pkg_untraced"
  expect_gate gate_package_untraced_id_replay 1 "no traced row for REC-32"
fi

# ---- FX16-9-AC2: a package built from an empty TRX folder (every row "no evidence") -> blocked
# (the all-"no evidence" check must be evaluated before the per-id check, or this reason is never reachable)
mkdir -p "$vp/trx_empty"
if build_pkg noevidence "$rr_rec" "$vp/entries" "$vp/trx_empty"; then
  run_gate gate_package_all_no_evidence "$ev_two" "$m_base" 0 --release-record "$rr_rec" --package-dir "$BUILT"
  expect_gate_all gate_package_all_no_evidence 1 "requirements_trace.csv has no traced row" "$vp_prefix"
  fi

# ---- FX16-9-AC3: a fully traced package passes "verified" (control); a copy with notes.txt not in SHA256SUMS is blocked
write_trx "$vp/trx_full/run.trx" REC31_AC1 REC32_AC1
if build_pkg full "$rr_rec" "$vp/entries" "$vp/trx_full"; then
  pkg_full="$BUILT"
  run_gate gate_package_full_verified "$ev_two" "$m_base" 0 --release-record "$rr_rec" --package-dir "$pkg_full"
  expect_gate_all gate_package_full_verified 0 "verified: validation package for 0.2.0" "RELEASE GATE PASSED"
  uncovered="$vp/uncovered"; rm -rf "$uncovered"; cp -r "$pkg_full" "$uncovered"; printf 'not listed\n' > "$uncovered/notes.txt"
  run_gate gate_package_uncovered_file "$ev_two" "$m_base" 0 --release-record "$rr_rec" --package-dir "$uncovered"
  expect_gate_all gate_package_uncovered_file 1 "SHA256SUMS does not cover notes.txt" "$vp_prefix"
  # the folder walk is recursive: a file in a subfolder not listed is blocked too (separator of the name not asserted)
  uncovered2="$vp/uncovered_nested"; rm -rf "$uncovered2"; cp -r "$pkg_full" "$uncovered2"; mkdir -p "$uncovered2/extra"; printf 'x\n' > "$uncovered2/extra/hidden.txt"
  run_gate gate_package_uncovered_nested_file "$ev_two" "$m_base" 0 --release-record "$rr_rec" --package-dir "$uncovered2"
  expect_gate_all gate_package_uncovered_nested_file 1 "SHA256SUMS does not cover" "hidden.txt"
  fi

# ---- FX16-9-AC4: a release naming only FX16 ids needs no package ("not required", exit 0, as before)
rr_fx="$vp/release-record-fx.json"
printf '{ "version": "0.2.2", "build": "harness", "change_list": [ { "id": "FX16-5", "summary": "a", "risk": "low: a" }, { "id": "FX16-9", "summary": "b", "risk": "low: b" } ] }\n' > "$rr_fx"
run_gate gate_package_no_rec_ids "$ev_two" "$m_base" 0 --release-record "$rr_fx"
expect_gate_all gate_package_no_rec_ids 0 "not required" "RELEASE GATE PASSED"

# ---- grouped ids (F1813 / SA-R16-21: the real release record carries "FDA-01..11" and "FDA-13..18, 21, 24..28"):
# a group expands to every id (zero padding kept: FDA-01..03 is FDA-01, FDA-02, FDA-03) and each needs a traced row.
# build.mjs (unchanged) matches change-list ids literally, so a grouped-only change list traces every entry in --entries;
# the entries folder below holds exactly the FDA ids of the case.
vpg="$vp/grouped"; mkdir -p "$vpg/entries"
for id in FDA-01 FDA-02 FDA-03 FDA-04; do
  printf -- '---\nid: %s\ntitle: "harness requirement"\npriority: Must\nstatus: Open\n---\n# %s\n\n## Acceptance\n\n### %s-AC1: harness scenario\n' "$id" "$id" "$id" > "$vpg/entries/$id.md"
done
rr_grp="$vpg/release-record-grouped.json"
printf '{ "version": "0.3.0", "build": "harness", "change_list": [ { "id": "FDA-01..03", "summary": "a", "risk": "low: a" } ] }\n' > "$rr_grp"
mkdir -p "$vpg/entries3"; cp "$vpg/entries/FDA-01.md" "$vpg/entries/FDA-02.md" "$vpg/entries/FDA-03.md" "$vpg/entries3/"
# FDA-01 and FDA-03 traced, FDA-02 only "no evidence" -> blocked naming FDA-02
write_trx "$vpg/trx_gap/run.trx" FDA01_AC1 FDA03_AC1
if build_pkg grouped_gap "$rr_grp" "$vpg/entries3" "$vpg/trx_gap"; then
  run_gate gate_package_grouped_range_gap "$ev_two" "$m_base" 0 --release-record "$rr_grp" --package-dir "$BUILT"
  expect_gate_all gate_package_grouped_range_gap 1 "no traced row for FDA-02" "$vp_prefix"
  fi
# control: all three traced -> verified (a group is not itself an id needing a row named "FDA-01..03")
write_trx "$vpg/trx_all/run.trx" FDA01_AC1 FDA02_AC1 FDA03_AC1
if build_pkg grouped_all "$rr_grp" "$vpg/entries3" "$vpg/trx_all"; then
  run_gate gate_package_grouped_range_pass "$ev_two" "$m_base" 0 --release-record "$rr_grp" --package-dir "$BUILT"
  expect_gate gate_package_grouped_range_pass 0 "verified: validation package for 0.3.0"
fi
# the comma form "FDA-01..02, 04": FDA-04 (a single number after the comma) has no traced row -> blocked naming FDA-04
rr_grp2="$vpg/release-record-grouped-comma.json"
printf '{ "version": "0.3.1", "build": "harness", "change_list": [ { "id": "FDA-01..02, 04", "summary": "a", "risk": "low: a" } ] }\n' > "$rr_grp2"
mkdir -p "$vpg/entries124"; cp "$vpg/entries/FDA-01.md" "$vpg/entries/FDA-02.md" "$vpg/entries/FDA-04.md" "$vpg/entries124/"
write_trx "$vpg/trx_comma/run.trx" FDA01_AC1 FDA02_AC1
if build_pkg grouped_comma "$rr_grp2" "$vpg/entries124" "$vpg/trx_comma"; then
  run_gate gate_package_grouped_comma_gap "$ev_two" "$m_base" 0 --release-record "$rr_grp2" --package-dir "$BUILT"
  expect_gate_all gate_package_grouped_comma_gap 1 "no traced row for FDA-04" "$vp_prefix"
  fi

# ======== the PowerShell wrapper is a thin pass-through (no logic of its own)
ps1="$here/../release-gate.ps1"
if [ ! -f "$ps1" ]; then fail ps1_wrapper "scripts/ops/release-gate.ps1 is missing"
elif ! grep -q "release-gate.sh" "$ps1"; then fail ps1_wrapper "release-gate.ps1 does not call release-gate.sh"
elif grep -qE "Working tree not clean|No passed restore test|Migration list differs" "$ps1"; then fail ps1_wrapper "release-gate.ps1 carries gate logic of its own"
else pass ps1_wrapper; fi

echo "release-gate harness: $failures failing case(s)"
[ "$failures" -eq 0 ]
