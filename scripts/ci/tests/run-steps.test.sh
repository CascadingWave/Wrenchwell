#!/usr/bin/env bash
# Harness for C-10: scripts/ci/run-steps.sh <steps file> [--only <id,...>] [--results <file>] runs the one ordered step list
# (lines "<step-id> | <description> | <command>", # comments and blank lines ignored) in order with bash, prints a table
# line per step (id, PASS/FAIL, seconds), stops at the first failing step and exits 1 with "CI FAILED at step <id>", else
# exits 0 with "CI PASSED"; --results writes JSON { steps: [{id, result, seconds}], exit }.
#   bash scripts/ci/tests/run-steps.test.sh
# No network, no database, no containers: temp steps files whose commands are true / false / marker writes.
# Prints one line per assertion (PASS/FAIL) and exits 1 when any fails.
set -u
here="$(cd "$(dirname "$0")" && pwd)"
runner="$here/../run-steps.sh"
work="$(mktemp -d)"
case "$work" in */tmp.*) trap 'rm -rf -- "$work"' EXIT ;; esac
fails=0
pass() { echo "PASS $1"; }
fail() { echo "FAIL $1"; fails=$((fails + 1)); }
check() { if eval "$2"; then pass "$1"; else fail "$1"; fi; }

if [ ! -f "$runner" ]; then
  echo "FAIL setup: $runner does not exist (the Developer creates it)"
  exit 1
fi

# json_ids <file>: the step ids of the results file, comma-separated; json_field <file> <expr>
json_ids() { node -e 'const r=JSON.parse(require("fs").readFileSync(process.argv[1],"utf8"));console.log(r.steps.map(s=>s.id).join(","))' "$1" 2>/dev/null; }
json_eval() { node -e 'const r=JSON.parse(require("fs").readFileSync(process.argv[1],"utf8"));console.log(eval(process.argv[2]))' "$1" "$2" 2>/dev/null; }

# ---- case 1: true, false, true -> exit 1, names the second step, third not run
cat > "$work/steps-fail.txt" <<EOF
# a comment line is ignored

first-ok | always passes | true
second-bad | always fails | false
third-never | must not run | touch "$work/third-ran"
EOF
out="$(bash "$runner" "$work/steps-fail.txt" --results "$work/fail.json" 2>&1)"; rc=$?
check "failing list exits 1" '[ "$rc" -eq 1 ]'
check "failing list names the step: CI FAILED at step second-bad" 'printf "%s" "$out" | grep -q "CI FAILED at step second-bad"'
check "the step after the failure did not run" '[ ! -e "$work/third-ran" ]'
check "table line for first-ok says PASS" 'printf "%s\n" "$out" | grep -E "first-ok" | grep -q "PASS"'
check "table line for second-bad says FAIL" 'printf "%s\n" "$out" | grep -E "second-bad" | grep -q "FAIL"'
check "no table line for third-never" '! printf "%s\n" "$out" | grep -E "third-never" | grep -Eq "PASS|FAIL"'
check "no CI PASSED on a failure" '! printf "%s" "$out" | grep -q "CI PASSED"'
check "results JSON written on failure" '[ -s "$work/fail.json" ]'
check "results JSON ids are first-ok,second-bad" '[ "$(json_ids "$work/fail.json")" = "first-ok,second-bad" ]'
check "results JSON exit is 1" '[ "$(json_eval "$work/fail.json" "r.exit")" = "1" ]'
check "results JSON second-bad result is FAIL" '[ "$(json_eval "$work/fail.json" "r.steps[1].result")" = "FAIL" ]'
check "results JSON seconds are numbers" '[ "$(json_eval "$work/fail.json" "r.steps.every(s=>typeof s.seconds===\"number\")")" = "true" ]'
check "the comment line was not run as a step" '! printf "%s\n" "$out" | grep -q "a comment line"'

# ---- case 2: all true -> exit 0, CI PASSED, every step in order
cat > "$work/steps-ok.txt" <<EOF
alpha | one | echo alpha-ran >> "$work/order"

# comment between steps
beta | two | echo beta-ran >> "$work/order"
gamma | three | echo gamma-ran >> "$work/order"
EOF
out="$(bash "$runner" "$work/steps-ok.txt" --results "$work/ok.json" 2>&1)"; rc=$?
check "passing list exits 0" '[ "$rc" -eq 0 ]'
check "passing list prints CI PASSED" 'printf "%s" "$out" | grep -q "CI PASSED"'
check "steps ran in file order" '[ "$(tr -d "\r" < "$work/order" | paste -sd, -)" = "alpha-ran,beta-ran,gamma-ran" ]'
check "results JSON ids alpha,beta,gamma" '[ "$(json_ids "$work/ok.json")" = "alpha,beta,gamma" ]'
check "results JSON exit is 0" '[ "$(json_eval "$work/ok.json" "r.exit")" = "0" ]'
check "results JSON every result PASS" '[ "$(json_eval "$work/ok.json" "r.steps.every(s=>s.result===\"PASS\")")" = "true" ]'

# ---- case 3: --only runs only the named steps
rm -f -- "$work/order"
out="$(bash "$runner" "$work/steps-ok.txt" --only alpha,gamma --results "$work/only.json" 2>&1)"; rc=$?
check "--only exits 0" '[ "$rc" -eq 0 ]'
check "--only ran alpha and gamma only" '[ "$(tr -d "\r" < "$work/order" | paste -sd, -)" = "alpha-ran,gamma-ran" ]'
check "--only results ids alpha,gamma" '[ "$(json_ids "$work/only.json")" = "alpha,gamma" ]'

# ---- case 4: a command with a pipe character inside the command field still runs whole
cat > "$work/steps-pipe.txt" <<EOF
piped | uses a pipe | echo hello | grep -q hello
EOF
out="$(bash "$runner" "$work/steps-pipe.txt" 2>&1)"; rc=$?
check "a command containing | runs whole (exit 0)" '[ "$rc" -eq 0 ]'

echo "run-steps harness: $fails failure(s)"
[ "$fails" -eq 0 ]
