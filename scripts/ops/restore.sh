#!/bin/sh
# Wrenchwell restore (PLT-03, D75): a backup made by scripts/ops/backup.sh into an explicitly named database, with the
# checksums verified first, the release version checked, the row counts compared, then migrate and the audit chain
# verification. Dry run unless --execute.
WW_SCRIPT=restore
. "$(dirname -- "$0")/lib/common.sh"

usage() {
  cat <<'EOF'
Usage: scripts/ops/restore.sh --database <target> --from <backup folder> --env-file <file> --log <file> [--execute] [options]

Without --execute this is a DRY RUN: it verifies every checksum in the backup's SHA256SUMS, checks that the backup is
not from a newer release than this one, inspects the target database and folders, prints what a real run would do,
and changes nothing.

With --execute, in this order (any failure stops the run; the database step is one transaction):
  1. checksums of every backup file (a changed byte stops everything: nothing is applied, PLT-03 AC3)
  2. version: every migration in the backup must be known to this release (a newer backup is refused, PLT-02 AC5)
  3. target database: created when missing (Wrenchwell.Tools bootstrap --create-database: roles, owner, grants).
     A target that already has tables, or a non-empty files or key folder, is refused unless --confirm repeats the
     target name; then a safety copy of the current state is written first (--safety-dir), the files and keys
     folders are moved aside (host mode) or emptied after the safety copy (compose mode), and the database's
     schemas are replaced in the same single transaction as the restore. A database is never dropped.
  4. pg_restore of database.dump in ONE transaction (psql --single-transaction): all or nothing
  5. row counts of every table compared with the backup's rowcounts.tsv (must be equal)
  6. stored files and Data Protection keys extracted; every stored-file row checked against the archive
  7. Wrenchwell.Tools migrate (applies nothing on a same-release backup; brings an older backup up to this release),
     then the row counts are compared again and any change is listed
  8. Wrenchwell.Tools audit-verify: every organization's audit chain recomputed; a break fails the run
  8b. Wrenchwell.Tools audit-verify --signatures: every signature re-checked against its stored content and the live
     record (REC-38); a mismatch fails the run and the first mismatch line (record, signer, time) is printed
  9. the restore (or, with --test, the restore test) is written to the target's operations register

Required:
  --database <name>        target database (no default)
  --from <folder>          backup folder (contains SHA256SUMS)
  --env-file <file>        env file of the target installation
  --log <file>             log file (appended)
Options:
  --execute                perform the restore (default: dry run)
  --confirm <name>         required when the target is not empty; must equal --database
  --safety-dir <folder>    where the safety copy of a non-empty target goes (default: next to the backup folder)
  --from-store <name>      (WW_Storage__Provider AzureBlob or S3) first copy backup <name> from the backup container into
                           the --from folder with tools backup-get (SHA256SUMS checked); the restore then uses --from/<name>
  --test                   record the run as a restore test (scr-plt-opsregister-list shows "passed")
  --no-register            do not write the operations register
  --compose-file, --pg-container, --tools-cmd   as for scripts/ops/backup.sh (host mode for rehearsals)
  -h, --help               this text
Exit code 0 only when every step passed.
EOF
}

FROM=""; EXECUTE=0; CONFIRM=""; SAFETY_DIR=""; KIND=restore; REGISTER=1
handle_option() {
  case "$1" in
    --from) FROM="$2"; return 0 ;;
    --from-store) FROM_STORE="$2"; return 0 ;;
    --confirm) CONFIRM="$2"; return 0 ;;
    --safety-dir) SAFETY_DIR="$2"; return 0 ;;
    --execute) EXECUTE=1; return 1 ;;
    --test) KIND=restore_test; return 1 ;;
    --no-register) REGISTER=0; return 1 ;;
  esac
  return 2
}
# sums_strict <folder>: every SHA256SUMS line is "<64 hex>  <plain file name>" and every file in the folder is listed (backup-get's rule)
sums_strict() {
  _names=$(tr -d '\r' < "$1/SHA256SUMS" | sed -n 's/^[0-9A-Fa-f]\{64\}  \*\{0,1\}//p')
  if tr -d '\r' < "$1/SHA256SUMS" | grep -Ev '^$|^[0-9A-Fa-f]{64}  \*?[A-Za-z0-9._-]+$' >/dev/null; then return 1; fi
  if printf '%s\n' "$_names" | grep -Ex '\.{1,2}' >/dev/null; then return 1; fi
  for _f in "$1"/* "$1"/.[!.]*; do
    [ -f "$_f" ] || continue
    _n=${_f##*/}
    [ "$_n" = SHA256SUMS ] && continue
    case "
$_names
" in *"
$_n
"*) ;; *) return 1 ;; esac
  done
  return 0
}
parse_args "$@"
start_log "$@"
require_env_file
check_database_name "$DATABASE"
require_value --from "$FROM"
# Run 18 R2 (E1b, F1966): the provider decides where stored files go back (tools files-restore for AzureBlob or S3)
STORAGE_PROVIDER=$(env_get WW_Storage__Provider); [ -n "$STORAGE_PROVIDER" ] || STORAGE_PROVIDER=local
# the product reads the provider name case-insensitively; so do the scripts (Gate 4, CSE-C-8)
STORAGE_PROVIDER=$(printf '%s' "$STORAGE_PROVIDER" | tr '[:upper:]' '[:lower:]')
if [ -n "${FROM_STORE:-}" ]; then
  [ "$STORAGE_PROVIDER" != "local" ] || die "--from-store needs WW_Storage__Provider AzureBlob or S3"
  # review fix O2: the dry run copies the backup; the --execute that follows reuses that copy when it still verifies against its SHA256SUMS
  if [ -d "$FROM/$FROM_STORE" ]; then
    # scope 0 fix (F2035): the same checks as backup-get: well-formed lines, no file the list does not name, every listed file matches
    if [ -f "$FROM/$FROM_STORE/SHA256SUMS" ] && sums_strict "$FROM/$FROM_STORE" && sha256_check "$FROM/$FROM_STORE" >/dev/null 2>&1; then
      log "backup $FROM_STORE already copied to $FROM/$FROM_STORE and it verifies against its SHA256SUMS: reused"
    else
      die "$FROM/$FROM_STORE exists but does not verify against its SHA256SUMS; move it away and run again. Nothing was applied."
    fi
  else
    tools "$DATABASE" backup-get --name "$FROM_STORE" --to "$(tools_path "$FROM")" || die "backup-get of $FROM_STORE failed; nothing was applied"
    log "backup $FROM_STORE copied from the $STORAGE_PROVIDER backup container to $FROM/$FROM_STORE"
  fi
  FROM="$FROM/$FROM_STORE"
fi
[ -f "$FROM/SHA256SUMS" ] || die "$FROM has no SHA256SUMS (not a backup folder made by scripts/ops/backup.sh)"
[ ! -e "$FROM/INCOMPLETE" ] || die "$FROM is an incomplete backup (the backup did not finish)"
START=$(date +%s); STARTED_AT=$(ts)
FAILED=0

# 1. checksums ---------------------------------------------------------------------------------------------------
T0=$(date +%s)
if CHECK=$(sha256_check "$FROM" 2>&1); then
  printf '%s\n' "$CHECK" | while IFS= read -r l; do log "checksum $l"; done
  log "step 1 checksums: all files match SHA256SUMS ($(elapsed_since "$T0") s)"
else
  printf '%s\n' "$CHECK" | while IFS= read -r l; do log "checksum $l"; done
  die "step 1 checksums: MISMATCH; the backup was changed or damaged. Nothing was applied."
fi
for f in database.dump files.tar keys.tar rowcounts.tsv migrations.txt manifest.json; do
  grep -q "  $f\$" "$FROM/SHA256SUMS" || die "SHA256SUMS does not cover $f; nothing was applied"
done

# 2. version -------------------------------------------------------------------------------------------------------
RELEASE_LIST=$(mktemp)
tools "$DATABASE" migrations | tr -d '\r' | grep -E '^[0-9]{14}_' > "$RELEASE_LIST" || die "step 2 version: could not list this release's migrations (Wrenchwell.Tools migrations)"
NEWER=$(grep -vxF -f "$RELEASE_LIST" "$FROM/migrations.txt" | tr -d '\r' || true)
if [ -n "$NEWER" ]; then
  # C-09 AC2: the refusal names both versions (the backup's last migration and the last one this release knows)
  BACKUP_AT=$(grep -E '^[0-9]{14}_' "$FROM/migrations.txt" | tr -d '\r' | tail -n 1)
  RELEASE_AT=$(tail -n 1 "$RELEASE_LIST")
  rm -f -- "$RELEASE_LIST"
  die "step 2 version: the backup is from a newer release (backup at $BACKUP_AT, this release at $RELEASE_AT; migration(s) unknown here: $(printf '%s' "$NEWER" | tr '\n' ' ')). Install that release first. Nothing was applied."
fi
OLDER=$(grep -vxF -f "$FROM/migrations.txt" "$RELEASE_LIST" | wc -l | tr -d ' ')
rm -f -- "$RELEASE_LIST"
log "step 2 version: backup at $(tail -n 1 "$FROM/migrations.txt" | tr -d '\r'); this release adds $OLDER migration(s) on top"

# 3. target state --------------------------------------------------------------------------------------------------
NON_EMPTY=""
if database_exists "$DATABASE"; then
  TABLES_NOW=$(application_tables "$DATABASE")
  log "target database $DATABASE exists with $TABLES_NOW table(s)"
  [ "$TABLES_NOW" -eq 0 ] || NON_EMPTY="database($TABLES_NOW tables)"
  DB_EXISTS=1
else
  log "target database $DATABASE does not exist; it will be created"
  DB_EXISTS=0
fi
FILES_NOW=$(folder_count files); KEYS_NOW=$(folder_count keys)
log "target files folder: $FILES_NOW file(s); key folder: $KEYS_NOW file(s)"
[ "$FILES_NOW" -eq 0 ] || NON_EMPTY="$NON_EMPTY files($FILES_NOW)"
[ "$KEYS_NOW" -eq 0 ] || NON_EMPTY="$NON_EMPTY keys($KEYS_NOW)"
if [ -n "$NON_EMPTY" ]; then
  if [ "$CONFIRM" != "$DATABASE" ]; then
    die "the target is not empty:$NON_EMPTY. Restore into an empty target, or repeat the target name with --confirm $DATABASE (a safety copy is taken first). Nothing was applied."
  fi
  log "target not empty:$NON_EMPTY; confirmed by name; a safety copy will be taken first"
fi

if [ "$EXECUTE" -eq 0 ]; then
  log "DRY RUN complete: checksums ok, version ok, target $( [ -n "$NON_EMPTY" ] && echo "not empty (confirmed)" || echo empty ). Add --execute to restore."
  exit 0
fi

# safety copy of a non-empty target --------------------------------------------------------------------------------
STAMP=$(date -u +%Y%m%dT%H%M%SZ)
if [ -n "$NON_EMPTY" ]; then
  [ -n "$SAFETY_DIR" ] || SAFETY_DIR="$(dirname -- "$FROM")/pre-restore-$DATABASE-$STAMP"
  mkdir -p -- "$SAFETY_DIR" || die "cannot create $SAFETY_DIR"
  log "safety copy of the current target into $SAFETY_DIR"
  if [ "$DB_EXISTS" -eq 1 ] && [ "$TABLES_NOW" -gt 0 ]; then
    pg pg_dump -U postgres -d "$DATABASE" -Fc -Z 6 > "$SAFETY_DIR/database.dump" || die "safety dump failed; nothing was applied"
  fi
  archive_out files > "$SAFETY_DIR/files.tar" || die "safety copy of the files folder failed; nothing was applied"
  archive_out keys > "$SAFETY_DIR/keys.tar" || die "safety copy of the key folder failed; nothing was applied"
  ( cd -- "$SAFETY_DIR" && for f in *; do printf '%s  %s\n' "$(sha256_of "$f")" "$f"; done ) > "$SAFETY_DIR/SHA256SUMS.tmp" && mv -- "$SAFETY_DIR/SHA256SUMS.tmp" "$SAFETY_DIR/SHA256SUMS"
  log "safety copy written"
fi

# 3b. roles, database, owner, grants (idempotent) -------------------------------------------------------------------
if [ "$DB_EXISTS" -eq 0 ]; then
  tools "$DATABASE" bootstrap --create-database >> "$LOG_FILE" 2>&1 || die "step 3 bootstrap --create-database failed (see the log)"
else
  tools "$DATABASE" bootstrap >> "$LOG_FILE" 2>&1 || die "step 3 bootstrap failed (see the log)"
fi
log "step 3 target database ready (roles, owner ww_owner, grants)"

# 4. one-transaction restore -----------------------------------------------------------------------------------------
T0=$(date +%s)
PRELUDE=""
if [ "$DB_EXISTS" -eq 1 ] && [ "$TABLES_NOW" -gt 0 ]; then
  PRELUDE="SET client_min_messages = warning; "$(psql_at "$DATABASE" "SELECT string_agg(format('DROP SCHEMA IF EXISTS %I CASCADE;', nspname), ' ') FROM pg_namespace WHERE nspname NOT LIKE 'pg\_%' AND nspname NOT IN ('information_schema', 'public')" | tr -d '\r')
fi
# the archive is turned into one SQL script first (so a damaged archive can never feed psql half a script), then
# applied by psql as a single transaction together with the schema replacement of a confirmed non-empty target
WORK=$(mktemp -d "$(dirname -- "$FROM")/.restore-work.XXXXXX") || die "cannot create a work folder next to the backup"
pg pg_restore -f - < "$FROM/database.dump" > "$WORK/restore.sql" 2>> "$LOG_FILE" || { rm -f -- "$WORK/restore.sql"; rmdir -- "$WORK"; die "step 4 the dump could not be read (pg_restore); nothing was applied"; }
if { [ -z "$PRELUDE" ] || printf '%s\n' "$PRELUDE"; cat -- "$WORK/restore.sql"; } \
     | pg psql -U postgres -d "$DATABASE" -X -q -v ON_ERROR_STOP=1 --single-transaction > /dev/null 2>> "$LOG_FILE"; then
  rm -f -- "$WORK/restore.sql"; rmdir -- "$WORK"
  log "step 4 database restored in one transaction ($(elapsed_since "$T0") s)"
else
  rm -f -- "$WORK/restore.sql"; rmdir -- "$WORK"
  die "step 4 restore FAILED and was rolled back (see the log); the target database is as it was before step 4"
fi

# 5. row counts ------------------------------------------------------------------------------------------------------
AFTER=$(mktemp)
row_counts "$DATABASE" > "$AFTER"
if cmp -s "$FROM/rowcounts.tsv" "$AFTER"; then
  log "step 5 row counts: $(wc -l < "$AFTER" | tr -d ' ') tables, $(awk -F'\t' '{s+=$2} END {print s+0}' "$AFTER") rows; every table equals the backup"
else
  diff "$FROM/rowcounts.tsv" "$AFTER" | while IFS= read -r l; do log "rowcount diff $l"; done
  FAILED=1
  log "step 5 row counts: MISMATCH (listed above)"
fi

# 6. files and keys --------------------------------------------------------------------------------------------------
if [ -n "$NON_EMPTY" ]; then
  if [ -n "$TOOLS_CMD" ]; then
    for k in files keys; do
      d=$(host_dir "$k")
      if [ -d "$d" ] && [ -n "$(ls -A -- "$d" 2>/dev/null)" ]; then mv -- "$d" "$d.pre-restore-$STAMP" || die "cannot move $d aside"; log "moved $d aside to $d.pre-restore-$STAMP"; fi
    done
  else
    compose run --rm -T --no-deps --entrypoint find tools /data/files -mindepth 1 -delete || die "emptying the files volume failed (the safety copy holds it)"
    compose run --rm -T --no-deps --entrypoint find tools /data/keys -mindepth 1 -delete || die "emptying the key volume failed (the safety copy holds it)"
    log "files and key volumes emptied (their content is in the safety copy)"
  fi
fi
if [ "$STORAGE_PROVIDER" = "local" ]; then
  archive_in files < "$FROM/files.tar" || die "step 6 extracting files.tar failed"
  FILES_AFTER=$(folder_count files)
else
  # every entry through the provider: keys and hashes checked, identical objects skipped, nothing overwritten
  tools "$DATABASE" files-restore --from "$(tools_path "$FROM")/files.tar" || { FAILED=1; log "step 6 files-restore refused entries (listed above)"; }
  FILES_AFTER=$(tar_count "$FROM/files.tar")
fi
archive_in keys < "$FROM/keys.tar" || die "step 6 extracting keys.tar failed"
KEYS_AFTER=$(folder_count keys)
FILES_IN_TAR=$(tar_count "$FROM/files.tar") || die "files.tar cannot be read"; KEYS_IN_TAR=$(tar_count "$FROM/keys.tar") || die "keys.tar cannot be read"
MISSING=$(missing_files "$DATABASE" "$FROM/files.tar" | wc -l | tr -d ' ')
log "step 6 files: $FILES_AFTER in the folder ($FILES_IN_TAR in the backup); keys: $KEYS_AFTER ($KEYS_IN_TAR in the backup); stored-file rows without a file: $MISSING"
{ [ "$FILES_AFTER" -eq "$FILES_IN_TAR" ] && [ "$KEYS_AFTER" -eq "$KEYS_IN_TAR" ] && [ "$MISSING" -eq 0 ]; } || { FAILED=1; log "step 6 files: MISMATCH"; }

# 7. migrate ---------------------------------------------------------------------------------------------------------
T0=$(date +%s)
MIG_OUT=$(tools "$DATABASE" migrate 2>&1) || { printf '%s\n' "$MIG_OUT" >> "$LOG_FILE"; die "step 7 migrate failed (see the log)"; }
printf '%s\n' "$MIG_OUT" | tr -d '\r' | while IFS= read -r l; do log "migrate: $l"; done
row_counts "$DATABASE" > "$AFTER.2"
if cmp -s "$AFTER" "$AFTER.2"; then
  log "step 7 migrate ($(elapsed_since "$T0") s): row counts unchanged by migrate"
else
  diff "$AFTER" "$AFTER.2" | while IFS= read -r l; do log "after migrate $l"; done
  log "step 7 migrate ($(elapsed_since "$T0") s): migrate changed the tables listed above (expected only when the backup is from an older release)"
fi
rm -f -- "$AFTER" "$AFTER.2"

# 8. audit chain -----------------------------------------------------------------------------------------------------
T0=$(date +%s)
if V_OUT=$(tools "$DATABASE" audit-verify 2>&1); then
  printf '%s\n' "$V_OUT" | tr -d '\r' | while IFS= read -r l; do log "$l"; done
  log "step 8 audit chain verified ($(elapsed_since "$T0") s)"
else
  printf '%s\n' "$V_OUT" | tr -d '\r' | while IFS= read -r l; do log "$l"; done
  FAILED=1
  log "step 8 audit chain: BREAK FOUND or verification failed"
fi

# 8b. signatures (Run 15 R3, REC-38, F1623) --------------------------------------------------------------------------
# step 8b: every signature of both stores re-checked by Wrenchwell.Tools; a non-zero exit (a mismatch) fails the restore
T0=$(date +%s)
if S_OUT=$(tools "$DATABASE" audit-verify --signatures 2>&1); then
  printf '%s\n' "$S_OUT" | tr -d '\r' | while IFS= read -r l; do log "$l"; done
  log "step 8b signatures verified ($(elapsed_since "$T0") s)"
else
  printf '%s\n' "$S_OUT" | tr -d '\r' | while IFS= read -r l; do log "$l"; done
  FAILED=1
  FIRST=$(printf '%s\n' "$S_OUT" | tr -d '\r' | grep -i -m 1 'first mismatch')
  [ -n "$FIRST" ] || FIRST=$(printf '%s\n' "$S_OUT" | tr -d '\r' | grep -m 1 'MISMATCH')
  [ -n "$FIRST" ] || FIRST=$(printf '%s\n' "$S_OUT" | tr -d '\r' | tail -n 1)
  log "step 8b signatures: MISMATCH or verification failed: $FIRST"
fi

# 9. register --------------------------------------------------------------------------------------------------------
OUTCOME=succeeded; [ "$FAILED" -eq 0 ] || OUTCOME=failed
if [ "$REGISTER" -eq 1 ]; then
  REC=$(tools "$DATABASE" ops-record --kind "$KIND" --scope installation --outcome "$OUTCOME" --checksum "$(sha256_of "$FROM/SHA256SUMS")" \
        --started "$STARTED_AT" --finished "$(ts)" --performed-by "scripts/ops/restore ($(id -un 2>/dev/null || echo unknown)@$(hostname))" --files-and-audit 2>&1) \
    && log "step 9 $(printf '%s' "$REC" | tr -d '\r' | tail -n 1)" || log "WARNING: could not write the operations register: $(printf '%s' "$REC" | tr -d '\r' | tail -n 1)"
fi
if [ "$FAILED" -eq 0 ]; then
  log "RESTORE PASSED: $FROM -> $DATABASE in $(elapsed_since "$START") s"
  exit 0
fi
log "RESTORE FAILED verification (see the steps above) after $(elapsed_since "$START") s"
exit 1
