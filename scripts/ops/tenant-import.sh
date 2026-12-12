#!/bin/sh
# Wrenchwell per-organization import (PLT-41 AC2, PLT-46 AC5): loads a tenant-export folder into a database that does
# not have that organization, through "Wrenchwell.Tools tenant-import". Dry run unless --execute.
WW_SCRIPT=tenant-import
. "$(dirname -- "$0")/lib/common.sh"

usage() {
  cat <<'USAGE'
Usage: scripts/ops/tenant-import.sh --database <name> --org <code> --from <export folder> --env-file <file> --log <file> [--execute] [options]

Without --execute: DRY RUN. Verifies the folder's SHA256SUMS, reads organization.json, and checks that the target
database exists, is at the same release (same last applied migration) and does not already have the organization.

With --execute, Wrenchwell.Tools tenant-import (as the PostgreSQL superuser, one transaction):
  - every zip entry checked against the export manifest; kind, schema version, the full migration list and the
    chain result at export checked
  - the organization's registry row and all its rows loaded with their original ids (installation-wide reference ids
    mapped by natural key), every reference checked afterwards, the stored files written under the file root with
    their SHA-256 checked; any failure rolls everything back and removes the files written (never half applied)
  - the import is written to the organization's own audit trail, then its audit chain is verified
Authentication material is never in an export: sessions, second factors, recovery codes and password-reset requests
are not imported, every password is replaced by one that matches nothing (users reset their password), invitation,
API key and badge token hashes are replaced (re-issue them) and the mail server secret is cleared. To enter the
organization afterwards, give one administrator a password with --admin-email and --admin-password-file (must
change at first sign-in; second factor enrolled again).
The import does not replace an existing organization's data: restoring one organization over itself in a live
installation is not provided in this release (see docs/runbooks/restore.md).

Required:
  --database <name>          target database (no default), already bootstrapped and migrated to the same release
  --org <code>               organization code (must match the export)
  --from <folder>            folder written by scripts/ops/tenant-export.sh
  --env-file <file>          the target installation's env file
  --log <file>               log file (appended)
Options:
  --execute                  perform the import (default: dry run)
  --admin-email <address>    an active administrator in the export who gets the password from the file below
  --admin-password-file <f>  file holding that password (at least 12 characters; never on the command line)
  --compose-file, --pg-container, --tools-cmd   as for scripts/ops/backup.sh
  -h, --help                 this text
USAGE
}

ORG=""; FROM=""; EXECUTE=0; ADMIN_EMAIL=""; ADMIN_PW_FILE=""
handle_option() {
  case "$1" in
    --org) ORG="$2"; return 0 ;;
    --from) FROM="$2"; return 0 ;;
    --admin-email) ADMIN_EMAIL="$2"; return 0 ;;
    --admin-password-file) ADMIN_PW_FILE="$2"; return 0 ;;
    --execute) EXECUTE=1; return 1 ;;
  esac
  return 2
}
parse_args "$@"
start_log "$@"
require_env_file
check_database_name "$DATABASE"
require_value --org "$ORG"
require_value --from "$FROM"
[ -d "$FROM" ] || die "$FROM is not a folder"
FROM=$(abs_path "$FROM")
if [ -n "$ADMIN_EMAIL" ] || [ -n "$ADMIN_PW_FILE" ]; then
  { [ -n "$ADMIN_EMAIL" ] && [ -n "$ADMIN_PW_FILE" ]; } || die "--admin-email and --admin-password-file go together"
  [ -r "$ADMIN_PW_FILE" ] || die "the administrator password file cannot be read"
fi
START=$(date +%s)

CHECK=$(sha256_check "$FROM" 2>&1) || die "checksum MISMATCH in $FROM; nothing was applied: $(printf '%s' "$CHECK" | grep -v ': OK' | tr '\n' ' ')"
log "SHA256SUMS verified"
CODE=$(tr -d '\r' < "$FROM/organization.json" | sed -n 's/^  "code": "\(.*\)",$/\1/p' | head -n 1)
[ "$CODE" = "$ORG" ] || die "the export is of organization '$CODE', not '$ORG'"
database_exists "$DATABASE" || die "database $DATABASE does not exist: create and migrate it first (tools bootstrap --create-database, tools migrate)"
EXISTS=$(psql_at "$DATABASE" "SELECT count(*) FROM platform.organization WHERE code = '$ORG'" | tr -d '\r')
[ "$EXISTS" = "0" ] || die "organization $ORG already exists in $DATABASE; the import only goes into a database without it"
SRC_LAST=$(tr -d '\r' < "$FROM/organization.json" | grep -o '"[0-9]\{14\}_[^"]*"' | tail -n 1 | tr -d '"')
DST_LAST=$(applied_migrations "$DATABASE" | tail -n 1)
[ "$SRC_LAST" = "$DST_LAST" ] || die "version mismatch: the export was taken at $SRC_LAST, $DATABASE is at $DST_LAST; nothing was applied"
log "target $DATABASE at $DST_LAST without organization $ORG: ready"
if [ "$EXECUTE" -eq 0 ]; then
  log "DRY RUN complete. Add --execute to import."
  exit 0
fi

set -- tenant-import --org "$ORG"
if [ -n "$TOOLS_CMD" ]; then
  set -- "$@" --from "$FROM"
  [ -z "$ADMIN_EMAIL" ] || set -- "$@" --admin-email "$ADMIN_EMAIL" --admin-password-file "$ADMIN_PW_FILE"
  RESULT=$(tools "$DATABASE" "$@" 2>&1); RC=$?
else
  OPTS="-v $FROM:/import:ro"
  set -- "$@" --from /import
  if [ -n "$ADMIN_EMAIL" ]; then
    OPTS="$OPTS -v $(CDPATH= cd -- "$(dirname -- "$ADMIN_PW_FILE")" && pwd)/$(basename -- "$ADMIN_PW_FILE"):/run/import-admin.pw:ro"
    set -- "$@" --admin-email "$ADMIN_EMAIL" --admin-password-file /run/import-admin.pw
  fi
  RESULT=$(TOOLS_RUN_OPTS="$OPTS" tools "$DATABASE" "$@" 2>&1); RC=$?
fi
printf '%s\n' "$RESULT" | tr -d '\r' | while IFS= read -r l; do log "$l"; done
[ "$RC" -eq 0 ] || die "tenant-import failed (exit $RC): see the lines above"
log "tenant import of $ORG into $DATABASE complete in $(elapsed_since "$START") s"
