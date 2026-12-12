#!/bin/sh
# Wrenchwell backup (PLT-03): database + stored files + Data Protection keys, with row counts, the applied migrations,
# a configuration inventory (names and non-secret values) and a SHA-256 manifest, in one new dated folder.
WW_SCRIPT=backup
. "$(dirname -- "$0")/lib/common.sh"

usage() {
  cat <<'EOF'
Usage: scripts/ops/backup.sh --database <name> --out <parent folder> --env-file <file> --log <file> [options]

Backs up one installation: a pg_dump (custom format) of the named database, a tar of the stored files folder and a
tar of the Data Protection key folder, plus rowcounts.tsv (exact row count of every table, taken right before and
right after the dump), migrations.txt, config-inventory.txt (setting names; secret values are never present in the
env file and nothing is read from the secret files), manifest.json and SHA256SUMS. The folder is
<out>/wrenchwell-backup-<database>-<UTC time>. The backup holds every organization's data AND the encryption keys:
store it encrypted, off the host, readable by few people.

Required:
  --database <name>       database to back up (no default; must be the installation's database)
  --out <folder>          parent folder for the new backup folder (WW_BACKUP_DIR in compose mode)
  --env-file <file>       the installation's env file (deploy/env.example format)
  --log <file>            log file (appended)
Options:
  --label <text>          short label added to manifest.json (for example pre-upgrade)
  --no-register           do not write the backup to the operations register (platform.backup_restore_record)
  --min-free-mb <n>       refuse when the out folder has less free space than the estimate plus n MB (default 512)
  --put-to-store          (WW_Storage__Provider AzureBlob or S3) copy the finished folder to the backup container (tools backup-put)
  --simulate-failure      fail on purpose before anything is written (used by the upgrade rehearsal, PLT-02 AC1)
  --compose-file <file>   compose file (default deploy/compose.yaml)
  --pg-container <name>   host mode: run pg_dump in this existing container instead of the compose postgres service
  --tools-cmd "<cmd>"     host mode: how to run Wrenchwell.Tools on the host, for example "dotnet /opt/ww/tools/Wrenchwell.Tools.dll"
  -h, --help              this text
Prints on the last line:  BACKUP_DIR=<folder>  and exits 0, or exits 1 with the reason (nothing partial is left marked complete).
EOF
}

OUT=""; LABEL=""; PUT_TO_STORE=0; REGISTER=1; MIN_FREE_MB=512; SIMULATE_FAILURE=0
handle_option() {
  case "$1" in
    --out) OUT="$2"; return 0 ;;
    --label) LABEL="$2"; return 0 ;;
    --put-to-store) PUT_TO_STORE=1; return 1 ;;
    --min-free-mb) MIN_FREE_MB="$2"; return 0 ;;
    --no-register) REGISTER=0; return 1 ;;
    --simulate-failure) SIMULATE_FAILURE=1; return 1 ;;
  esac
  return 2
}
parse_args "$@"
start_log "$@"
require_env_file
check_database_name "$DATABASE"
require_value --out "$OUT"
START=$(date +%s); STARTED_AT=$(ts)

[ "$SIMULATE_FAILURE" -eq 0 ] || die "simulated backup failure (--simulate-failure); nothing was written"
database_exists "$DATABASE" || die "database $DATABASE does not exist"
mkdir -p -- "$OUT" || die "cannot create $OUT"

# space: database size + files are compressed or copied; refuse early rather than fill the disk (PLT-02 AC1)
DB_BYTES=$(psql_at postgres "SELECT pg_database_size('$DATABASE')" | tr -d '\r')
FREE_KB=$(df -Pk "$OUT" | awk 'NR==2 {print $4}')
NEED_KB=$(( DB_BYTES / 1024 + MIN_FREE_MB * 1024 ))
log "database $DATABASE size $DB_BYTES bytes; free in $OUT: $FREE_KB KB; needed at least $NEED_KB KB"
[ "$FREE_KB" -ge "$NEED_KB" ] || die "not enough free space in $OUT ($FREE_KB KB free, $NEED_KB KB needed); nothing was written"

STAMP=$(date -u +%Y%m%dT%H%M%SZ)
DIR="$OUT/wrenchwell-backup-$DATABASE-$STAMP"
[ ! -e "$DIR" ] || die "$DIR already exists"
mkdir -- "$DIR" || die "cannot create $DIR"
INCOMPLETE="$DIR/INCOMPLETE"
: > "$INCOMPLETE"

log "row counts before the dump"
row_counts "$DATABASE" > "$DIR/rowcounts.before.tsv" || die "row count query failed"
applied_migrations "$DATABASE" > "$DIR/migrations.txt" || die "migration history query failed"
PG_VERSION=$(psql_at postgres "SHOW server_version" | tr -d '\r')

log "pg_dump (custom format) of $DATABASE"
T0=$(date +%s)
pg pg_dump -U postgres -d "$DATABASE" -Fc -Z 6 > "$DIR/database.dump" || die "pg_dump failed"
log "pg_dump done in $(elapsed_since "$T0") s, $(wc -c < "$DIR/database.dump" | tr -d ' ') bytes"
row_counts "$DATABASE" > "$DIR/rowcounts.tsv" || die "row count query failed"
if cmp -s "$DIR/rowcounts.before.tsv" "$DIR/rowcounts.tsv"; then
  COUNTS_STABLE=true
  rm -f -- "$DIR/rowcounts.before.tsv"
else
  COUNTS_STABLE=false
  log "WARNING: rows changed while the dump ran (the dump is one consistent snapshot; rowcounts.tsv is after it). Changed tables:"
  diff "$DIR/rowcounts.before.tsv" "$DIR/rowcounts.tsv" | sed -n 's/^> /  after: /p' | while IFS= read -r l; do log "$l"; done
fi

# Run 18 R2 (E1b, F1966): with WW_Storage__Provider AzureBlob or S3 the stored files are read through the provider by
# "tools files-archive" (every object SHA-256 checked against its row) instead of a tar of the files volume
STORAGE_PROVIDER=$(env_get WW_Storage__Provider); [ -n "$STORAGE_PROVIDER" ] || STORAGE_PROVIDER=local
# the product reads the provider name case-insensitively; so do the scripts (Gate 4, CSE-C-8)
STORAGE_PROVIDER=$(printf '%s' "$STORAGE_PROVIDER" | tr '[:upper:]' '[:lower:]')
if [ "$STORAGE_PROVIDER" = "local" ]; then
  log "stored files folder"
  FILES_SOURCE=$(folder_count files)
  archive_out files > "$DIR/files.tar" || die "archiving the files folder failed"
  FILES_COUNT=$(tar_count "$DIR/files.tar") || die "files.tar cannot be read back"
  [ "$FILES_COUNT" -eq "$FILES_SOURCE" ] || die "files.tar holds $FILES_COUNT files but the folder has $FILES_SOURCE"
else
  log "stored files through the $STORAGE_PROVIDER provider (tools files-archive)"
  tools "$DATABASE" files-archive --out "$(tools_path "$DIR")/files.tar" || die "files-archive failed (a stored file that does not match its SHA-256 stops it)"
  FILES_COUNT=$(tar_count "$DIR/files.tar") || die "files.tar cannot be read back"
  # code review (CR2-4): files-archive lists every row whose object is missing (any status), so its list is kept in the backup and counted
  mv -- "$DIR/files.tar.missing.txt" "$DIR/provider-missing-files.txt" || die "files-archive wrote no missing-object list"
  PROVIDER_MISSING=$(wc -l < "$DIR/provider-missing-files.txt" | tr -d ' ')
  [ "$PROVIDER_MISSING" -eq 0 ] || log "WARNING: $PROVIDER_MISSING stored file object(s) missing from the $STORAGE_PROVIDER store (provider-missing-files.txt)"
fi
log "Data Protection keys folder"
KEYS_SOURCE=$(folder_count keys)
archive_out keys > "$DIR/keys.tar" || die "archiving the key folder failed"
KEYS_COUNT=$(tar_count "$DIR/keys.tar") || die "keys.tar cannot be read back"
[ "$KEYS_COUNT" -eq "$KEYS_SOURCE" ] || die "keys.tar holds $KEYS_COUNT files but the folder has $KEYS_SOURCE"
[ "$KEYS_COUNT" -gt 0 ] || log "WARNING: the Data Protection key folder is empty"
# a file row whose file is not in the archive (for example an upload still being written) is reported, never hidden
missing_files "$DATABASE" "$DIR/files.tar" > "$DIR/missing-files.txt"
MISSING=$(wc -l < "$DIR/missing-files.txt" | tr -d ' ')
[ "$MISSING" -eq 0 ] || log "WARNING: $MISSING stored-file row(s) have no file in the archive; listed in missing-files.txt"

# configuration inventory: setting names with values, except anything that looks like a secret value
grep -E '^[A-Za-z_][A-Za-z0-9_]*=' "$ENV_FILE" | tr -d '\r' | sed -E 's/^([A-Za-z0-9_]*(PASSWORD|Password|SECRET|Secret|TOKEN|Token)[A-Za-z0-9_]*)=.*$/\1=<not recorded>/' >"$DIR/config-inventory.txt"

TABLES=$(wc -l < "$DIR/rowcounts.tsv" | tr -d ' ')
ROWS=$(awk -F'\t' '{s+=$2} END {print s+0}' "$DIR/rowcounts.tsv")
LAST_MIGRATION=$(tail -n 1 "$DIR/migrations.txt")
cat > "$DIR/manifest.json" <<EOF
{
  "format": "wrenchwell-backup/1",
  "database": "$DATABASE",
  "created_at": "$STARTED_AT",
  "label": "$LABEL",
  "postgres_server_version": "$PG_VERSION",
  "release": "$(env_get WW_VERSION)",
  "last_migration": "$LAST_MIGRATION",
  "migrations": $(wc -l < "$DIR/migrations.txt" | tr -d ' '),
  "tables": $TABLES,
  "rows": $ROWS,
  "row_counts_stable_during_dump": $COUNTS_STABLE,
  "files_in_files_tar": $FILES_COUNT,
  "files_in_keys_tar": $KEYS_COUNT,
  "file_rows_without_file": $MISSING,
  "dump_format": "pg_dump custom (-Fc), restore with scripts/ops/restore.sh",
  "contains": ["database.dump", "files.tar", "keys.tar", "rowcounts.tsv", "migrations.txt", "config-inventory.txt", "missing-files.txt"],
  "warning": "Contains every organization's records and the Data Protection keys. Store encrypted; restrict access."
}
EOF
# the provider's missing-object list (CR2-4) is covered too, so backup-get's strict check accepts the folder
LISTED="database.dump files.tar keys.tar rowcounts.tsv migrations.txt config-inventory.txt missing-files.txt manifest.json"
[ ! -f "$DIR/provider-missing-files.txt" ] || LISTED="$LISTED provider-missing-files.txt"
# scope 0 fix (F2032): the counts taken before the dump stay when they changed during it; listed so backup-get accepts the stored copy
[ ! -f "$DIR/rowcounts.before.tsv" ] || LISTED="$LISTED rowcounts.before.tsv"
# shellcheck disable=SC2086  # LISTED is a list of plain file names, split on purpose
( cd -- "$DIR" && for f in $LISTED; do
    printf '%s  %s\n' "$(sha256_of "$f")" "$f"; done ) > "$DIR/SHA256SUMS" || die "writing SHA256SUMS failed"
CHECKSUM=$(sha256_of "$DIR/SHA256SUMS")
rm -f -- "$INCOMPLETE"
if [ "$PUT_TO_STORE" -eq 1 ]; then
  # Run 18 R2: copy the finished folder to the provider's write-once backup container or bucket
  [ "$STORAGE_PROVIDER" != "local" ] || die "--put-to-store needs WW_Storage__Provider AzureBlob or S3 (Local keeps backups in this folder)"
  # review fix O7: a failed copy is still recorded in the operations register (outcome failed) and the script exits 1 at the end
  if ! tools "$DATABASE" backup-put --from "$(tools_path "$DIR")"; then
    PUT_FAILED=1
    log "ERROR: backup-put failed; the backup folder itself is complete ($DIR); run tools backup-put --from it again (objects already copied are skipped)"
  else
    log "backup copied to the $STORAGE_PROVIDER backup container"
  fi
fi
OUTCOME=succeeded; [ "${PUT_FAILED:-0}" -eq 0 ] || OUTCOME=failed
log "backup complete: $DIR ($TABLES tables, $ROWS rows, $FILES_COUNT stored files, $KEYS_COUNT key files) in $(elapsed_since "$START") s; SHA256SUMS sha256 $CHECKSUM"

if [ "$REGISTER" -eq 1 ]; then
  if REC=$(tools "$DATABASE" ops-record --kind backup --scope installation --outcome "$OUTCOME" --checksum "$CHECKSUM" --started "$STARTED_AT" --finished "$(ts)" \
       --performed-by "scripts/ops/backup ($(id -un 2>/dev/null || echo unknown)@$(hostname))" --files-and-audit 2>&1); then
    log "$(printf '%s' "$REC" | tr -d '\r' | tail -n 1)"
    echo "BACKUP_RECORD=$(printf '%s' "$REC" | tr -d '\r' | sed -n 's/^ops-record ok: [a-z_]* [a-z_]* //p' | tail -n 1)"
  else
    log "$(printf '%s' "$REC" | tr -d '\r' | tail -n 3)"
    log "WARNING: the backup is complete but could not be recorded in the operations register (see the log)"
  fi
fi
echo "BACKUP_DIR=$DIR"
[ "${PUT_FAILED:-0}" -eq 0 ] || { log "FAILED: the copy to the $STORAGE_PROVIDER backup container did not finish (recorded as failed)"; exit 1; }
