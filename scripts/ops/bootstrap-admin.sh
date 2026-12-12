#!/bin/sh
# Wrenchwell first-run bootstrap (PLT-01 AC1): the first organization and its first administrator, once.
WW_SCRIPT=bootstrap-admin
. "$(dirname -- "$0")/lib/common.sh"

usage() {
  cat <<'USAGE'
Usage: scripts/ops/bootstrap-admin.sh --database <name> --org <code> --org-name <name> --time-zone <IANA zone> --email <address>
                                       --link-file <new file> --env-file <file> --log <file> [--name <full name>] [options]

One-time first-run step after "tools bootstrap --create-database" and "tools migrate" (docs/install/README.md):
creates the first organization (installed edition) with its baseline (roles, lists, numbering, audit chain head) and
invites its first administrator. The invitation's one-time sign-up path is the local token: it is written to
--link-file (a new file, readable only by you; never printed, never logged). Open https://<WW_PUBLIC_HOSTNAME><path>
in a browser, choose the password, enrol the second factor, then delete the file. The link expires (the time is
printed). Refuses when the installation already has an organization, so it can never add an administrator behind
the application's back; a run that stopped part-way is resumed.

Required:
  --database <name>       installation database (no default)
  --org <code>            short code, 3-40 lower-case letters, digits or hyphens (set WW_Identity__DefaultOrganization to it
                          for a single-organization installation)
  --org-name <name>       organization name as users see it
  --time-zone <zone>      IANA time zone of the organization, for example America/Chicago
  --email <address>       the first administrator's email address
  --link-file <file>      new file that receives the one-time sign-up path (compose mode: inside WW_BACKUP_DIR)
  --env-file <file>       the installation's env file
  --log <file>            log file (appended)
Options:
  --name <full name>      the administrator's name (default "First administrator"; they can change it)
  --compose-file, --pg-container, --tools-cmd   as for scripts/ops/backup.sh
  -h, --help              this text
USAGE
}

ORG=""; ORG_NAME=""; ZONE=""; EMAIL=""; LINK_FILE=""; FULL_NAME=""
handle_option() {
  case "$1" in
    --org) ORG="$2"; return 0 ;;
    --org-name) ORG_NAME="$2"; return 0 ;;
    --time-zone) ZONE="$2"; return 0 ;;
    --email) EMAIL="$2"; return 0 ;;
    --link-file) LINK_FILE="$2"; return 0 ;;
    --name) FULL_NAME="$2"; return 0 ;;
  esac
  return 2
}
parse_args "$@"
start_log "$@"
require_env_file
check_database_name "$DATABASE"
for v in ORG ORG_NAME ZONE EMAIL LINK_FILE; do eval "[ -n \"\$$v\" ]" || die "--$(printf '%s' "$v" | tr 'A-Z_' 'a-z-') is required (see --help)"; done
[ ! -e "$LINK_FILE" ] || die "$LINK_FILE already exists; give a new file"
LINK_FILE=$(abs_path "$LINK_FILE")
LINK_DIR=$(dirname -- "$LINK_FILE"); mkdir -p -- "$LINK_DIR" || die "cannot create $LINK_DIR"
[ "$(env_get WW_Db__Name)" = "$DATABASE" ] || log "WARNING: --database $DATABASE differs from WW_Db__Name in the env file"

set -- bootstrap-admin --org "$ORG" --org-name "$ORG_NAME" --time-zone "$ZONE" --email "$EMAIL"
[ -z "$FULL_NAME" ] || set -- "$@" --name "$FULL_NAME"
if [ -n "$TOOLS_CMD" ]; then
  RESULT=$(tools "$DATABASE" "$@" --link-file "$LINK_FILE" 2>&1); RC=$?
else
  CPATH=$(in_backup_dir "$LINK_FILE") || exit 1
  RESULT=$(tools "$DATABASE" "$@" --link-file "$CPATH" 2>&1); RC=$?
fi
printf '%s\n' "$RESULT" | tr -d '\r' | while IFS= read -r l; do log "$l"; done
[ "$RC" -eq 0 ] || die "bootstrap-admin did not complete (exit $RC); see the line above"
chmod 600 "$LINK_FILE" 2>/dev/null || true
log "the one-time sign-up path is in $LINK_FILE (not shown here). Open $(env_get WW_PUBLIC_URL)<path> and delete the file afterwards."
