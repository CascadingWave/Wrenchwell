#!/usr/bin/env bash
# Wrenchwell local CI (C-10, decision D11): the same step list as the workflow (scripts/ci/steps.txt), run here through
# scripts/ci/run-steps.sh. Everything is explicit: no default database name or path (D04).
#   scripts/dev/ci-local.sh --db-name <run-scoped name> --secrets-dir <folder with ww_owner.pw ww_app.pw ww_operator.pw> \
#     --super-password-file <file> --files-root <folder under a dev_scratch folder> --keys-dir <folder> --results <ci-result.json> \
#     [--port 5435] [--only <id,id>]
# The test suite derives <db-name>_test and recreates only that database. Writes the step logs next to --results.
set -u
db=""; secrets=""; super=""; files=""; keys=""; results=""; port="5435"; only=""
while [ $# -gt 0 ]; do
  case "$1" in
    --db-name) db="${2:-}"; shift 2 ;;
    --secrets-dir) secrets="${2:-}"; shift 2 ;;
    --super-password-file) super="${2:-}"; shift 2 ;;
    --files-root) files="${2:-}"; shift 2 ;;
    --keys-dir) keys="${2:-}"; shift 2 ;;
    --results) results="${2:-}"; shift 2 ;;
    --port) port="${2:-}"; shift 2 ;;
    --only) only="${2:-}"; shift 2 ;;
    *) echo "ci-local: unknown argument $1" >&2; exit 2 ;;
  esac
done
for v in db secrets super files keys results; do [ -n "${!v}" ] || { echo "ci-local: --${v} is required (no defaults)" >&2; exit 2; }; done
case "$db" in *[!a-z0-9_]*) echo "ci-local: the database name is lower-case letters, digits and underscores" >&2; exit 2 ;; esac
root="$(cd "$(dirname "$0")/../.." && pwd)"
export WW_Db__Host=127.0.0.1 WW_Db__Port="$port" WW_Db__Name="$db"
export WW_Db__OwnerPasswordFile="$secrets/ww_owner.pw" WW_Db__AppPasswordFile="$secrets/ww_app.pw" WW_Db__OperatorPasswordFile="$secrets/ww_operator.pw"
export WW_Db__SuperPasswordFile="$super" WW_Files__Root="$files" WW_DataProtection__KeyPath="$keys"
export CI_OUT="$(dirname "$results")/ci-steps"
mkdir -p "$files" "$keys" "$CI_OUT"
cd "$root" || exit 2
start=$(date +%s)
args=(scripts/ci/run-steps.sh scripts/ci/steps.txt --results "$results")
[ -n "$only" ] && args+=(--only "$only")
bash "${args[@]}"
rc=$?
echo "ci-local: exit $rc in $(( $(date +%s) - start )) s; results $results; step logs $CI_OUT"
exit $rc
