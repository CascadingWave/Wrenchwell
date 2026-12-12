#!/usr/bin/env bash
# Wrenchwell restore-test evidence (C-08, decision D9): runs a real restore test of a backup into a throwaway database
# (scripts/ops/restore.sh --execute --test) and, ONLY when it passed (exit 0), writes the evidence file the release gate
# needs: <evidence dir>/restore-test-<full sha of HEAD>.json naming the candidate commit, the backup, its checksum, the
# throwaway database, the time and the release's own migration list. A failed restore writes nothing and this script
# exits with the restore's code. Run from the repository root of the candidate, on a clean tree.
#   scripts/ops/restore-test-evidence.sh --database <throwaway> --from <backup folder> --env-file <file> \
#       --evidence-dir <dir> --log <file> [--tools-cmd <cmd>] [--pg-container <name>] [--restore-cmd <path>]
# --tools-cmd and --pg-container are passed to restore.sh as for the other ops scripts (host mode, rehearsals);
# --restore-cmd replaces restore.sh (the test harness).
# The database name is always explicit (no default, D04); the evidence folder is outside the repository or in the
# ignored release-evidence/ folder. Exit 0 evidence written, 2 usage error, otherwise the restore's exit code.
set -u
database=""; from=""; env_file=""; evidence_dir=""; log=""; tools_cmd=""; restore_cmd=""; pg_container=""
while [ $# -gt 0 ]; do
  case "$1" in
    --database) database="${2:-}"; shift 2 ;;
    --from) from="${2:-}"; shift 2 ;;
    --env-file) env_file="${2:-}"; shift 2 ;;
    --evidence-dir) evidence_dir="${2:-}"; shift 2 ;;
    --log) log="${2:-}"; shift 2 ;;
    --tools-cmd) tools_cmd="${2:-}"; shift 2 ;;
    --restore-cmd) restore_cmd="${2:-}"; shift 2 ;;
    --pg-container) pg_container="${2:-}"; shift 2 ;;
    -h|--help) sed -n '2,12p' "$0"; exit 0 ;;
    *) echo "restore-test-evidence: unknown argument $1" >&2; exit 2 ;;
  esac
done
for v in database from env_file evidence_dir log; do
  [ -n "${!v}" ] || { echo "restore-test-evidence: --${v//_/-} is required" >&2; exit 2; }
done
[ -f "$from/SHA256SUMS" ] || { echo "restore-test-evidence: $from has no SHA256SUMS (not a backup folder)" >&2; exit 2; }
sha="$(git rev-parse HEAD 2>/dev/null)" || { echo "restore-test-evidence: run from the repository root of the candidate" >&2; exit 2; }
[ -n "$restore_cmd" ] || restore_cmd="$(cd "$(dirname "$0")" && pwd)/restore.sh"

args=(--database "$database" --from "$from" --env-file "$env_file" --log "$log" --execute --test)
[ -n "$tools_cmd" ] && args+=(--tools-cmd "$tools_cmd")
[ -n "$pg_container" ] && args+=(--pg-container "$pg_container")
bash "$restore_cmd" "${args[@]}"
rc=$?
if [ "$rc" -ne 0 ]; then
  echo "restore-test-evidence: the restore test did not pass (exit $rc); no evidence written" >&2
  exit "$rc"
fi

# the release's own migration list (what this build knows), one id per line; CR stripped (Windows host output)
# (Wrenchwell.Tools reads its settings from the environment: the env file's WW_* values, as restore.sh uses them)
list_migrations() {
  set -a; . "$env_file"; set +a
  export WW_Db__Name="$database"
  if [ -n "$tools_cmd" ]; then $tools_cmd migrations; else dotnet run --project backend/src/Wrenchwell.Tools --no-build -- migrations; fi
}
mig="$( (list_migrations) 2>/dev/null)"
[ $? -eq 0 ] || { echo "restore-test-evidence: could not list the release's migrations; no evidence written" >&2; exit 2; }
mig="$(printf '%s\n' "$mig" | tr -d '\r' | grep -E '^[0-9]{14}_' || true)"
[ -n "$mig" ] || { echo "restore-test-evidence: the migration list is empty; no evidence written" >&2; exit 2; }

checksum="$(sha256sum "$from/SHA256SUMS" | cut -d' ' -f1)"
mkdir -p "$evidence_dir" || exit 2
target="$evidence_dir/restore-test-$sha.json"
tmp="$target.tmp.$$"
MIG="$mig" node -e '
  const fs = require("fs");
  const [file, sha, database, backup, checksum] = process.argv.slice(1);
  const evidence = { kind: "restore_test", candidate: sha, outcome: "passed", tested_at: new Date().toISOString(),
    database, backup, backup_checksum: checksum, migrations: process.env.MIG.split("\n").filter(Boolean) };
  fs.writeFileSync(file, JSON.stringify(evidence, null, 2) + "\n");
' "$tmp" "$sha" "$database" "$(basename "$from")" "$checksum" || { rm -f -- "$tmp"; echo "restore-test-evidence: writing the evidence failed" >&2; exit 2; }
mv -f -- "$tmp" "$target"
echo "restore-test-evidence: written $target (candidate $sha, $(printf '%s\n' "$mig" | wc -l | tr -d ' ') migrations)"
exit 0
