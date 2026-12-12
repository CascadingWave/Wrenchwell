#!/bin/sh
# Wrenchwell: compare two databases table by table (exact row counts) and their migration histories. Read only.
# Used to prove a restore (source installation vs restored copy) or an import (organization rows) (PLT-03, PLT-46).
WW_SCRIPT=compare-counts
. "$(dirname -- "$0")/lib/common.sh"

usage() {
  cat <<'EOF'
Usage: scripts/ops/compare-counts.sh --source <database> --target <database> --env-file <file> --log <file> [--org <code>] [options]

Counts every row of every table in the application schemas of both databases (as the superuser, so row-level
security does not hide rows) and compares them, then compares the applied migrations. With --org, only rows of that
organization are counted (tables with org_id; the organization is matched by code in each database), which is the
check for a per-organization import. Read only: nothing is written to either database.

Required:
  --source <database>     database the copy was taken from
  --target <database>     restored or imported database
  --env-file <file>       env file (compose mode: the installation's; host mode: any with the paths)
  --log <file>            log file (appended)
Options:
  --org <code>            compare one organization's rows only
  --compose-file, --pg-container   as for scripts/ops/backup.sh
  -h, --help              this text
Exit code 0 when every table and the migration history are equal, 1 otherwise (each difference is listed).
EOF
}

SOURCE=""; TARGET=""; ORG=""
handle_option() {
  case "$1" in
    --source) SOURCE="$2"; return 0 ;;
    --target) TARGET="$2"; return 0 ;;
    --org) ORG="$2"; return 0 ;;
  esac
  return 2
}
parse_args "$@"
start_log "$@"
require_env_file
check_database_name "$SOURCE" --source; check_database_name "$TARGET" --target

counts() {
  if [ -z "$ORG" ]; then row_counts "$1"; return; fi
  psql_at "$1" "SELECT n.nspname || '.' || c.relname || chr(9) || (xpath('/row/c/text()', query_to_xml(format('SELECT count(*) AS c FROM %I.%I WHERE org_id = (SELECT id FROM platform.organization WHERE code = %L)', n.nspname, c.relname, '$ORG'), false, true, '')))[1]::text
    FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE c.relkind IN ('r', 'p') AND n.nspname IN ('app', 'platform', 'rules', 'audit')
      AND EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'org_id' AND NOT a.attisdropped) ORDER BY 1" | tr -d '\r'
}

A=$(mktemp); B=$(mktemp); FAILED=0
counts "$SOURCE" > "$A" || die "counting $SOURCE failed"
counts "$TARGET" > "$B" || die "counting $TARGET failed"
log "$SOURCE: $(wc -l < "$A" | tr -d ' ') tables, $(awk -F'\t' '{s+=$2} END {print s+0}' "$A") rows${ORG:+ of organization $ORG}"
log "$TARGET: $(wc -l < "$B" | tr -d ' ') tables, $(awk -F'\t' '{s+=$2} END {print s+0}' "$B") rows${ORG:+ of organization $ORG}"
if cmp -s "$A" "$B"; then
  log "row counts: every table equal"
else
  FAILED=1
  join -t "$(printf '\t')" -a 1 -a 2 -e missing -o 0,1.2,2.2 "$A" "$B" | awk -F'\t' '$2 != $3 {print}' | while IFS= read -r l; do log "differs (table, source, target): $l"; done
fi
applied_migrations "$SOURCE" > "$A"; applied_migrations "$TARGET" > "$B"
if cmp -s "$A" "$B"; then
  log "migration history: equal ($(wc -l < "$A" | tr -d ' ') migrations, last $(tail -n 1 "$A"))"
else
  FAILED=1
  diff "$A" "$B" | while IFS= read -r l; do log "migration history differs: $l"; done
fi
rm -f -- "$A" "$B"
[ "$FAILED" -eq 0 ] && log "EQUAL" || log "DIFFERENT (listed above)"
exit "$FAILED"
