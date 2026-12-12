#!/usr/bin/env bash
# Full test of C-09 (dev machine only, NOT part of CI): a second-release upgrade N -> N+1 and the newer-backup refusal.
#   bash scripts/ops/tests/upgrade-second-release.test.sh --n-root <release N worktree> --work <scratch folder> \
#        --secrets-dir <folder with ww_owner.pw ww_app.pw ww_operator.pw> --super-password-file <file> --dev-password-file <file>
# Release N   = the worktree given by --n-root (built; its Wrenchwell.Tools.dll and scripts/ops are used).
# Release N+1 = this worktree (built: backend/src/Wrenchwell.Tools/bin/Debug/net10.0/Wrenchwell.Tools.dll).
# Host mode only: PostgreSQL through `docker exec wrenchwell-pg18` (never stopped or recreated), Wrenchwell.Tools on the host,
# upgrade.sh --no-containers. Databases are fixed and run-scoped (and dropped by this test before it starts):
#   wrenchwell_20261101_run2_test_upg     the installation (N, then upgraded to N+1)
#   wrenchwell_20261101_run2_test_upgold  target of release N's restore of an N+1 backup (must be refused)
#   wrenchwell_20261101_run2_test_upgnew  target of release N+1's restore of an N backup (must succeed)
# Throwaway env files, backups, logs, files and keys folders go under --work (never the repository). Secrets are never
# printed: the env files only NAME the password files. Prints one line per assertion and an evidence summary; exit 1 on any
# failure. A KNOWN-DEFECT line is reported and does not fail the run (behaviour of release N's unchangeable scripts).
set -u
export MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*'
here="$(cd "$(dirname "$0")" && pwd)"
N1_ROOT="$(cd "$here/../../.." && { pwd -W 2>/dev/null || pwd; })"
N_ROOT=""; WORK=""; SECRETS=""; SUPER_PW=""; DEV_PW=""
while [ $# -gt 0 ]; do
  case "$1" in
    --n-root) N_ROOT="${2:-}"; shift 2 ;;
    --work) WORK="${2:-}"; shift 2 ;;
    --secrets-dir) SECRETS="${2:-}"; shift 2 ;;
    --super-password-file) SUPER_PW="${2:-}"; shift 2 ;;
    --dev-password-file) DEV_PW="${2:-}"; shift 2 ;;
    -h|--help) sed -n '2,15p' "$0"; exit 0 ;;
    *) echo "upgrade-second-release: unknown argument $1" >&2; exit 2 ;;
  esac
done
for v in N_ROOT WORK SECRETS SUPER_PW DEV_PW; do [ -n "${!v}" ] || { echo "upgrade-second-release: missing argument for $v (see --help)" >&2; exit 2; }; done
for f in ww_owner.pw ww_app.pw ww_operator.pw; do [ -f "$SECRETS/$f" ] || { echo "upgrade-second-release: $SECRETS/$f missing" >&2; exit 2; }; done
[ -f "$SUPER_PW" ] && [ -f "$DEV_PW" ] || { echo "upgrade-second-release: password file missing" >&2; exit 2; }

PG=wrenchwell-pg18
DB=wrenchwell_20261101_run2_test_upg
DB_OLD=wrenchwell_20261101_run2_test_upgold
DB_NEW=wrenchwell_20261101_run2_test_upgnew
N_DLL="$N_ROOT/backend/src/Wrenchwell.Tools/bin/Debug/net10.0/Wrenchwell.Tools.dll"
N1_DLL="$N1_ROOT/backend/src/Wrenchwell.Tools/bin/Debug/net10.0/Wrenchwell.Tools.dll"
[ -f "$N_DLL" ] || { echo "upgrade-second-release: release N tools not built: $N_DLL" >&2; exit 2; }
[ -f "$N1_DLL" ] || { echo "upgrade-second-release: release N+1 tools not built: $N1_DLL" >&2; exit 2; }
N_TOOLS="dotnet $N_DLL"
N1_TOOLS="dotnet $N1_DLL"
N_OPS="$N_ROOT/scripts/ops"
N1_OPS="$N1_ROOT/scripts/ops"
N_LABEL="n-$(git -C "$N_ROOT" rev-parse --short HEAD)"
N1_LABEL="n1-$(git -C "$N1_ROOT" rev-parse --short HEAD)"
# Tables whose row count may change across the upgrade (everything else that existed in N must keep its count):
#   the migration history (N+1's migrations), the operations register (pre-upgrade backup + upgrade rows) and the
#   rules seed tables (the system seed of N+1 may add rule versions/values), and the audit chain seal / verification
#   records that upgrade.sh step 7 (audit-verify) writes, one per organization (seen in the first run: 0 -> 2).
ALLOWED_CHANGES="platform.__ef_migrations_history platform.backup_restore_record platform.upgrade_record rules.rule_set rules.rule_value audit.audit_chain_seal audit.audit_chain_verification"
# System seed catalogs a newer release may ADD rows to (never remove): Run 2 Round E added the custody notification types
# and templates, the custody permission area and the custody_record record type. A decrease is still a failure.
SEED_GROWS="app.notification_template platform.notification_type platform.permission rules.record_type"

mkdir -p "$WORK" || exit 2
WORK="$(cd "$WORK" && { pwd -W 2>/dev/null || pwd; })"
RUN="$WORK/upg-$(date -u +%Y%m%dT%H%M%SZ)"
mkdir -p "$RUN/logs" "$RUN/backups-n" "$RUN/backups-n1" "$RUN/backups-upgrade"
fails=0; known=0
pass() { echo "PASS $1"; }
fail() { echo "FAIL $1"; fails=$((fails + 1)); }
known_defect() { echo "KNOWN-DEFECT $1"; known=$((known + 1)); }
check() { if eval "$2"; then pass "$1"; else fail "$1"; fi; }
note() { echo "  .. $*"; }

psql_at() { docker exec -i "$PG" psql -U postgres -d "$1" -X -A -t -q -v ON_ERROR_STOP=1 -c "$2" | tr -d '\r'; }
db_exists() { [ "$(psql_at postgres "SELECT count(*) FROM pg_database WHERE datname = '$1'")" = "1" ]; }
app_tables() { psql_at "$1" "SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE c.relkind IN ('r','p') AND n.nspname NOT IN ('pg_catalog','information_schema','pg_toast')"; }
row_counts() {
  psql_at "$1" "SELECT n.nspname || '.' || c.relname || chr(9) || (xpath('/row/c/text()', query_to_xml(format('SELECT count(*) AS c FROM %I.%I', n.nspname, c.relname), false, true, '')))[1]::text
    FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE c.relkind IN ('r', 'p') AND n.nspname IN ('app', 'platform', 'rules', 'audit', 'reporting') ORDER BY 1"
}

# make_env <name> <database>: a throwaway host-mode env file (names the password files only)
make_env() {
  mkdir -p "$RUN/data/$1"
  cat > "$RUN/$1.env" <<EOF
WW_VERSION=$N_LABEL
WW_Db__Host=127.0.0.1
WW_Db__Port=5435
WW_Db__OwnerPasswordFile=$SECRETS/ww_owner.pw
WW_Db__AppPasswordFile=$SECRETS/ww_app.pw
WW_Db__OperatorPasswordFile=$SECRETS/ww_operator.pw
WW_Db__SuperPasswordFile=$SUPER_PW
WW_Db__Name=$2
WW_Files__Root=$RUN/data/$1/files
WW_DataProtection__KeyPath=$RUN/data/$1/keys
EOF
}

# tools <tools cmd> <env name> <database> <args...>
tools() {
  _cmd=$1; _env=$2; _db=$3; shift 3
  ( set -a; . "$RUN/$_env.env"; set +a; export WW_Db__Name="$_db"; $_cmd "$@" )
}
list_of() { tools "$1" "$2" "$3" migrations "${@:4}" 2>/dev/null | tr -d '\r' | grep -E '^[0-9]{14}_'; }

# ---- clean start: the three run-scoped databases dropped (test databases of this test only)
for d in "$DB" "$DB_OLD" "$DB_NEW"; do
  case "$d" in wrenchwell_20261101_run2_test_*) psql_at postgres "DROP DATABASE IF EXISTS $d WITH (FORCE)" > /dev/null || { echo "FAIL setup: could not drop $d"; exit 1; } ;; esac
done
make_env upg "$DB"; make_env upgold "$DB_OLD"; make_env upgnew "$DB_NEW"
mkdir -p "$RUN/data/upg/files" "$RUN/data/upg/keys"

echo "== step 1: prepare release N ($N_LABEL) on $DB"
tools "$N_TOOLS" upg "$DB" bootstrap --create-database > "$RUN/logs/n-bootstrap.log" 2>&1; rc=$?; check "N bootstrap --create-database exit 0" '[ "$rc" -eq 0 ]'
tools "$N_TOOLS" upg "$DB" migrate > "$RUN/logs/n-migrate.log" 2>&1; rc=$?; check "N migrate exit 0" '[ "$rc" -eq 0 ]'
tools "$N_TOOLS" upg "$DB" seed-dev --password-file "$DEV_PW" > "$RUN/logs/n-seed.log" 2>&1; rc=$?; check "N seed-dev exit 0" '[ "$rc" -eq 0 ]'
N_LIST="$(list_of "$N_TOOLS" upg "$DB")"
N_APPLIED="$(list_of "$N_TOOLS" upg "$DB" --applied)"
N_LAST="$(printf '%s\n' "$N_LIST" | tail -n 1)"
check "N applied migrations = 18 (got $(printf '%s\n' "$N_APPLIED" | grep -c .))" '[ "$(printf "%s\n" "$N_APPLIED" | grep -c .)" -eq 18 ]'
check "N applied list equals N's own list" '[ "$N_APPLIED" = "$N_LIST" ]'
BK_N_OUT="$(sh "$N_OPS/backup.sh" --database "$DB" --out "$RUN/backups-n" --env-file "$RUN/upg.env" --log "$RUN/logs/n-backup.log" --label "qa release N" --pg-container "$PG" --tools-cmd "$N_TOOLS" 2>&1)"
BK_N="$(printf '%s\n' "$BK_N_OUT" | sed -n 's/^BACKUP_DIR=//p' | tail -n 1 | tr -d '\r')"
check "N backup (release N backup.sh) written" '[ -n "$BK_N" ] && [ -f "$BK_N/SHA256SUMS" ]'
row_counts "$DB" > "$RUN/counts-before.tsv"
note "row counts before: $(wc -l < "$RUN/counts-before.tsv" | tr -d ' ') tables, $(awk -F'\t' '{s+=$2} END {print s}' "$RUN/counts-before.tsv") rows"

echo "== step 2 (AC1): upgrade with release N+1 ($N1_LABEL) upgrade.sh"
sh "$N1_OPS/upgrade.sh" --database "$DB" --version "$N1_LABEL" --backup-dir "$RUN/backups-upgrade" --env-file "$RUN/upg.env" --log "$RUN/logs/upgrade.log" \
  --execute --no-containers --pg-container "$PG" --tools-cmd "$N1_TOOLS" > "$RUN/logs/upgrade.out" 2>&1
UPG_RC=$?
check "upgrade.sh --execute exit 0 (got $UPG_RC)" '[ "$UPG_RC" -eq 0 ]'
N1_LIST="$(list_of "$N1_TOOLS" upg "$DB")"
N1_APPLIED="$(list_of "$N1_TOOLS" upg "$DB" --applied)"
N1_LAST="$(printf '%s\n' "$N1_LIST" | tail -n 1)"
check "N+1 knows 19 or more migrations (got $(printf '%s\n' "$N1_LIST" | grep -c .))" '[ "$(printf "%s\n" "$N1_LIST" | grep -c .)" -ge 19 ]'
check "after the upgrade: applied list = N+1 list" '[ "$N1_APPLIED" = "$N1_LIST" ]'
row_counts "$DB" > "$RUN/counts-after.tsv"
DIFFS=""
while IFS="$(printf '\t')" read -r t c; do
  a="$(awk -F'\t' -v t="$t" '$1 == t {print $2}' "$RUN/counts-after.tsv")"
  if [ "$a" != "$c" ]; then
    case " $ALLOWED_CHANGES " in
      *" $t "*) note "allowed change: $t $c -> ${a:-missing}" ;;
      *) case " $SEED_GROWS " in
           *" $t "*) if [ -n "$a" ] && [ "$a" -gt "$c" ]; then note "seed grew: $t $c -> $a"; else DIFFS="$DIFFS $t($c->${a:-missing})"; fi ;;
           *) DIFFS="$DIFFS $t($c->${a:-missing})" ;;
         esac ;;
    esac
  fi
done < "$RUN/counts-before.tsv"
check "every table of N kept its row count (allowed to change: $ALLOWED_CHANGES; seed catalogs may only grow: $SEED_GROWS)${DIFFS:+; changed:$DIFFS}" '[ -z "$DIFFS" ]'
note "new tables in N+1: $(comm -13 <(cut -f1 "$RUN/counts-before.tsv" | sort) <(cut -f1 "$RUN/counts-after.tsv" | sort) | tr '\n' ' ')"
UPG_ROW="$(psql_at "$DB" "SELECT from_version || ' -> ' || to_version FROM platform.upgrade_record WHERE outcome = 'succeeded' ORDER BY started_at DESC LIMIT 1")"
check "platform.upgrade_record has a succeeded row $N_LABEL -> $N1_LABEL (got '${UPG_ROW}')" '[ "$UPG_ROW" = "$N_LABEL -> $N1_LABEL" ]'
tools "$N1_TOOLS" upg "$DB" audit-verify > "$RUN/logs/audit-verify.log" 2>&1; AV=$?
check "audit-verify (N+1) exit 0" '[ "$AV" -eq 0 ]'

echo "== step 3 (AC2): an N+1 backup restored by release N is refused, naming both versions"
BK_N1_OUT="$(sh "$N1_OPS/backup.sh" --database "$DB" --out "$RUN/backups-n1" --env-file "$RUN/upg.env" --log "$RUN/logs/n1-backup.log" --label "qa release N+1" --pg-container "$PG" --tools-cmd "$N1_TOOLS" 2>&1)"
BK_N1="$(printf '%s\n' "$BK_N1_OUT" | sed -n 's/^BACKUP_DIR=//p' | tail -n 1 | tr -d '\r')"
check "N+1 backup written" '[ -n "$BK_N1" ] && [ -f "$BK_N1/SHA256SUMS" ]'
BK_LAST="$(tail -n 1 "$BK_N1/migrations.txt" 2>/dev/null | tr -d '\r')"
for mode in dry execute; do
  lf="$RUN/logs/n-restore-$mode.log"
  extra=""; [ "$mode" = execute ] && extra="--execute"
  # shellcheck disable=SC2086
  sh "$N_OPS/restore.sh" --database "$DB_OLD" --from "$BK_N1" --env-file "$RUN/upgold.env" --log "$lf" $extra --pg-container "$PG" --tools-cmd "$N_TOOLS" > /dev/null 2>&1
  rc=$?
  check "N restore.sh ($mode) of the N+1 backup exits non-zero (got $rc)" '[ "$rc" -ne 0 ]'
  check "N restore.sh ($mode): log says \"newer release\"" 'grep -q "newer release" "$lf"'
  check "N restore.sh ($mode): names the backup last migration $BK_LAST" 'grep "newer release" "$lf" | grep -q "$BK_LAST"'
  if grep "newer release" "$lf" | grep -q "$N_LAST"; then pass "N restore.sh ($mode): names the last migration release N knows ($N_LAST)"
  else known_defect "N restore.sh ($mode) does not name release N's last migration ($N_LAST): release $N_LABEL's script is fixed; N+1's restore.sh carries the both-versions message (newer-backup-refusal.test.sh)"; fi
done
if db_exists "$DB_OLD"; then T_OLD="$(app_tables "$DB_OLD")"; else T_OLD=absent; fi
check "nothing applied: $DB_OLD absent or without tables (got $T_OLD)" '[ "$T_OLD" = absent ] || [ "$T_OLD" = 0 ]'

echo "== step 4 (inverse): the N backup restored by release N+1 succeeds and is brought up to N+1"
sh "$N1_OPS/restore.sh" --database "$DB_NEW" --from "$BK_N" --env-file "$RUN/upgnew.env" --log "$RUN/logs/n1-restore.log" --execute --pg-container "$PG" --tools-cmd "$N1_TOOLS" > /dev/null 2>&1
INV=$?
check "N+1 restore.sh --execute of the N backup exit 0 (got $INV)" '[ "$INV" -eq 0 ]'
NEW_APPLIED="$(list_of "$N1_TOOLS" upgnew "$DB_NEW" --applied)"
check "$DB_NEW applied list = N+1 list" '[ "$NEW_APPLIED" = "$N1_LIST" ]'

echo "== evidence"
echo "  release N   $N_ROOT $(git -C "$N_ROOT" rev-parse HEAD) ($(printf '%s\n' "$N_LIST" | grep -c .) migrations, last $N_LAST)"
echo "  release N+1 $N1_ROOT $(git -C "$N1_ROOT" rev-parse HEAD) ($(printf '%s\n' "$N1_LIST" | grep -c .) migrations, last $N1_LAST)"
echo "  rows before $(awk -F'\t' '{s+=$2} END {print s}' "$RUN/counts-before.tsv") / after $(awk -F'\t' '{s+=$2} END {print s}' "$RUN/counts-after.tsv")"
echo "  N backup $BK_N"
echo "  N+1 backup $BK_N1"
echo "  logs $RUN/logs (upgrade.log, n-restore-dry.log, n-restore-execute.log, n1-restore.log)"
echo "  commands: N tools bootstrap/migrate/seed-dev; N backup.sh; N+1 upgrade.sh --execute --no-containers; N+1 backup.sh; N restore.sh (dry, --execute) into $DB_OLD; N+1 restore.sh --execute into $DB_NEW"
echo "upgrade-second-release: $fails failure(s), $known known defect(s)"
[ "$fails" -eq 0 ]
