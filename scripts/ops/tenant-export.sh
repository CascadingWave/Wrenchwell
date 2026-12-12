#!/bin/sh
# Wrenchwell per-organization export (PLT-41, PLT-46): wraps "Wrenchwell.Tools tenant-export", the application's own
# complete organization export, and checks the result.
WW_SCRIPT=tenant-export
. "$(dirname -- "$0")/lib/common.sh"

usage() {
  cat <<'USAGE'
Usage: scripts/ops/tenant-export.sh --database <name> --org <code> --out <new folder> --env-file <file> --log <file> [options]

Produces one organization's complete export with the application's export service (the same content as the
operator console's complete export: every table of the organization as JSON lines, every stored file, schema.json,
and manifest.json with the SHA-256 of every entry and the audit chain result at export time). Writes into --out:
the export zip, organization.json (registry row and applied migrations), globals.json (installation-wide reference
ids by natural key, for an import elsewhere) and SHA256SUMS, then verifies SHA256SUMS. The export request and its
completion are audit events of the organization. Not destructive: no record of the organization is changed.
The export never contains passwords, second-factor secrets or token hashes (decision A7).

Required:
  --database <name>      installation database (no default)
  --org <code>           organization code
  --out <folder>         new or empty folder for the export (compose mode: inside WW_BACKUP_DIR)
  --env-file <file>      the installation's env file
  --log <file>           log file (appended)
Options:
  --compose-file, --pg-container, --tools-cmd   as for scripts/ops/backup.sh
  -h, --help             this text
USAGE
}

ORG=""; OUT=""
handle_option() {
  case "$1" in
    --org) ORG="$2"; return 0 ;;
    --out) OUT="$2"; return 0 ;;
  esac
  return 2
}
parse_args "$@"
start_log "$@"
require_env_file
check_database_name "$DATABASE"
require_value --org "$ORG"
require_value --out "$OUT"
mkdir -p -- "$OUT" || die "cannot create $OUT"
[ -z "$(ls -A -- "$OUT")" ] || die "$OUT is not empty"
OUT=$(abs_path "$OUT")
START=$(date +%s)
if [ -n "$TOOLS_CMD" ]; then
  RESULT=$(tools "$DATABASE" tenant-export --org "$ORG" --out "$OUT" 2>&1); RC=$?
else
  CPATH=$(in_backup_dir "$OUT") || exit 1
  RESULT=$(tools "$DATABASE" tenant-export --org "$ORG" --out "$CPATH" 2>&1); RC=$?
fi
printf '%s\n' "$RESULT" | tr -d '\r' | while IFS= read -r l; do log "$l"; done
[ "$RC" -eq 0 ] || die "tenant-export failed (exit $RC)"
CHECK=$(sha256_check "$OUT" 2>&1) || die "the export folder does not verify against its SHA256SUMS: $CHECK"
log "SHA256SUMS verified: $(printf '%s' "$CHECK" | tr -d '\r' | tr '\n' ' ')"
log "tenant export of $ORG complete in $(elapsed_since "$START") s: $OUT"
echo "EXPORT_DIR=$OUT"
