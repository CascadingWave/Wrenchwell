#!/usr/bin/env bash
# Wrenchwell CI step runner (C-10, decision D11): runs the ONE shared step list (scripts/ci/steps.txt) in order, for the
# workflow (.github/workflows/ci.yml) and for scripts/dev/ci-local alike, so both run the identical commands.
#   bash scripts/ci/run-steps.sh <steps file> [--only <id,id,...>] [--results <file.json>]
# A steps line is "<id> | <description> | <command>" (the command is the rest of the line and may contain "|");
# blank lines and lines starting with # are skipped. Each command runs with bash from the repository root; CI_OUT names a
# folder for step outputs (created when unset). Prints one table line per step (id, PASS/FAIL, seconds), stops at the
# first failing step: "CI FAILED at step <id>" and exit 1; otherwise "CI PASSED" and exit 0. --results writes
# { steps: [{ id, result, seconds }], exit } as JSON. Exit 2 on a usage error.
set -u
steps_file="${1:-}"; shift || true
only=""; results=""
while [ $# -gt 0 ]; do
  case "$1" in
    --only) only="${2:-}"; shift 2 ;;
    --results) results="${2:-}"; shift 2 ;;
    *) echo "run-steps: unknown argument $1" >&2; exit 2 ;;
  esac
done
[ -n "$steps_file" ] && [ -f "$steps_file" ] || { echo "usage: run-steps.sh <steps file> [--only ids] [--results file]" >&2; exit 2; }
if [ -z "${CI_OUT:-}" ]; then CI_OUT="$(mktemp -d)"; fi
mkdir -p "$CI_OUT" || exit 2
export CI_OUT

json='{"steps":['; first=1; rc=0; failed=""
trim() { local s="$1"; s="${s#"${s%%[![:space:]]*}"}"; s="${s%"${s##*[![:space:]]}"}"; printf '%s' "$s"; }
printf '%-26s %-6s %s\n' "STEP" "RESULT" "SECONDS"
while IFS= read -r line || [ -n "$line" ]; do
  line="${line%$'\r'}"
  case "$(trim "$line")" in ''|'#'*) continue ;; esac
  id="$(trim "${line%%|*}")"; rest="${line#*|}"; cmd="$(trim "${rest#*|}")"
  if [ -n "$only" ] && ! printf ',%s,' "$only" | grep -qF ",$id,"; then continue; fi
  start=$(date +%s)
  bash -c "$cmd" > "$CI_OUT/step-$id.log" 2>&1 </dev/null
  step_rc=$?
  secs=$(( $(date +%s) - start ))
  result=PASS; [ "$step_rc" -eq 0 ] || result=FAIL
  printf '%-26s %-6s %s\n' "$id" "$result" "$secs"
  [ $first -eq 1 ] || json="$json,"; first=0
  json="$json{\"id\":\"$id\",\"result\":\"$result\",\"seconds\":$secs}"
  if [ "$result" = FAIL ]; then
    rc=1; failed="$id"
    echo "--- last lines of $CI_OUT/step-$id.log"; tail -n 20 "$CI_OUT/step-$id.log"
    break
  fi
done < "$steps_file"
json="$json],\"exit\":$rc}"
[ -z "$results" ] || { mkdir -p "$(dirname "$results")" && printf '%s\n' "$json" > "$results"; }
if [ "$rc" -ne 0 ]; then echo "CI FAILED at step $failed"; exit 1; fi
echo "CI PASSED"; exit 0
