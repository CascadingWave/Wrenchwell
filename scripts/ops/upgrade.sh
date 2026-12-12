#!/bin/sh
# Wrenchwell upgrade with automatic rollback (PLT-02): pre-upgrade backup, image tag switch, migrate, health checks,
# audit chain verification; on any failure after the backup the previous tag is put back and the pre-upgrade backup
# is restored. Dry run unless --execute.
WW_SCRIPT=upgrade
. "$(dirname -- "$0")/lib/common.sh"

usage() {
  cat <<'USAGE'
Usage:
  scripts/ops/upgrade.sh --database <name> --version <new tag> --backup-dir <folder> --env-file <file> --log <file> [--execute] [options]
  scripts/ops/upgrade.sh --rollback --database <name> --from <pre-upgrade backup> --previous-version <tag> --env-file <file> --log <file> [--execute] [options]

Upgrade (with --execute), in order:
  1. pre-upgrade backup (scripts/ops/backup.sh into --backup-dir). If it fails the upgrade does not start, nothing is
     changed, and the operations register shows the upgrade as refused (PLT-02 AC1).
  2. stop web, worker and api (docker compose stop)
  3. load the new images when --images is given (docker load), then switch WW_VERSION in the env file to the new tag
     (a copy of the env file is kept next to it)
  4. Wrenchwell.Tools migrate with the new release (additive migrations, audit partitions, system seed)
  5. start the services (docker compose up -d: api first and healthy, then worker and web)
  6. health: api, worker and web containers healthy, and GET <WW_PUBLIC_URL>/healthz answers 200
  7. Wrenchwell.Tools audit-verify (every organization's chain intact)
  8. the upgrade is written to the operations register
Any failure in steps 2-7 starts the ROLLBACK automatically: stop the services, put the previous WW_VERSION back,
restore the pre-upgrade backup into the same database (scripts/ops/restore.sh --confirm: a safety copy of the failed
state is taken first, then the database is replaced in one transaction, never dropped), start the previous images,
check health, record the upgrade as rolled back. Anything users recorded between the backup and the rollback is lost,
so keep users out until the upgrade reports success.

Required:
  --database <name>          installation database (no default)
  --version <tag>            new release tag (upgrade)
  --backup-dir <folder>      where the pre-upgrade backup goes (upgrade)
  --env-file <file>          the installation's env file (WW_VERSION is changed in it)
  --log <file>               log file (appended)
Rollback only:
  --rollback --from <folder> --previous-version <tag>
Options:
  --execute                  perform it (default: dry run, which checks and prints the plan)
  --images <tar>             image archive of the new release, loaded with docker load (offline installations)
  --health-timeout <s>       seconds to wait for healthy services (default 240)
  --no-auto-rollback         stop after a failure without rolling back (for diagnosis; roll back by hand later)
  --simulate-failure <point> rehearsal: fail on purpose at backup | after-backup | mid-migration | before-health | health.
                             mid-migration first changes the schema (creates platform.zz_simulated_partial_migration)
                             so the rollback is shown to remove a partial migration
  --no-containers            rehearsal without containers: docker compose steps are logged, not run; the backup,
                             migrate, restore, audit verification and register steps run for real (needs host mode)
  --compose-file, --pg-container, --tools-cmd   as for scripts/ops/backup.sh
  -h, --help                 this text
Exit code 0 when upgraded; 1 when refused, failed or rolled back (the log says which).
USAGE
}

NEW=""; BACKUP_DIR=""; EXECUTE=0; IMAGES=""; HEALTH_TIMEOUT=240; AUTO_ROLLBACK=1; SIMULATE=""; NO_CONTAINERS=0
ROLLBACK_ONLY=0; FROM=""; PREVIOUS=""
handle_option() {
  case "$1" in
    --version) NEW="$2"; return 0 ;;
    --backup-dir) BACKUP_DIR="$2"; return 0 ;;
    --images) IMAGES="$2"; return 0 ;;
    --health-timeout) HEALTH_TIMEOUT="$2"; return 0 ;;
    --simulate-failure) SIMULATE="$2"; return 0 ;;
    --from) FROM="$2"; return 0 ;;
    --previous-version) PREVIOUS="$2"; return 0 ;;
    --execute) EXECUTE=1; return 1 ;;
    --no-auto-rollback) AUTO_ROLLBACK=0; return 1 ;;
    --no-containers) NO_CONTAINERS=1; return 1 ;;
    --rollback) ROLLBACK_ONLY=1; return 1 ;;
  esac
  return 2
}
parse_args "$@"
start_log "$@"
require_env_file
check_database_name "$DATABASE"
case "$SIMULATE" in ''|backup|after-backup|mid-migration|before-health|health) ;; *) die "--simulate-failure: use backup, after-backup, mid-migration, before-health or health" ;; esac
if [ "$NO_CONTAINERS" -eq 1 ]; then
  { [ -n "$PG_CONTAINER" ] && [ -n "$TOOLS_CMD" ]; } || die "--no-containers needs host mode (--pg-container and --tools-cmd)"
fi
HOST_OPTS=""
[ -z "$PG_CONTAINER" ] || HOST_OPTS="--pg-container $PG_CONTAINER"
PERFORMER="scripts/ops/upgrade ($(id -un 2>/dev/null || echo unknown)@$(hostname))"

# container steps: real, or logged only in a rehearsal without containers
run_compose() {
  if [ "$NO_CONTAINERS" -eq 1 ]; then log "SKIPPED (no containers): docker compose $*"; return 0; fi
  log "docker compose $*"
  compose "$@" >> "$LOG_FILE" 2>&1
}

set_version() {
  _tmp="$ENV_FILE.tmp.$$"
  awk -v v="$1" 'BEGIN { done = 0 } /^[[:space:]]*WW_VERSION=/ { print "WW_VERSION=" v; done = 1; next } { print } END { if (!done) print "WW_VERSION=" v }' "$ENV_FILE" > "$_tmp" \
    && mv -- "$_tmp" "$ENV_FILE" || die "could not write WW_VERSION=$1 into $ENV_FILE"
  log "env file: WW_VERSION=$1"
}

wait_healthy() {
  if [ "$NO_CONTAINERS" -eq 1 ]; then log "SKIPPED (no containers): health of api, worker, web and GET \$WW_PUBLIC_URL/healthz"; return 0; fi
  _deadline=$(( $(date +%s) + HEALTH_TIMEOUT ))
  for svc in api worker web; do
    while :; do
      _id=$(compose ps -q "$svc" 2>/dev/null | head -n 1)
      _st=$( [ -n "$_id" ] && docker inspect -f '{{if .State.Health}}{{.State.Health.Status}}{{else}}{{.State.Status}}{{end}}' "$_id" 2>/dev/null || echo missing)
      [ "$_st" = "healthy" ] && { log "health: $svc healthy"; break; }
      [ "$(date +%s)" -lt "$_deadline" ] || { log "health: $svc is $_st after ${HEALTH_TIMEOUT}s"; return 1; }
      sleep 5
    done
  done
  _url="$(env_get WW_PUBLIC_URL)/healthz"
  if command -v curl >/dev/null 2>&1; then
    curl -fsS -k --max-time 15 -o /dev/null "$_url" || { log "health: GET $_url failed"; return 1; }
    log "health: GET $_url 200"
  else
    log "WARNING: curl not found; the public /healthz was not checked (the web container's own check passed)"
  fi
}

register_upgrade() { # outcome from to backup_record notes
  [ -n "$4" ] || { log "WARNING: no backup record id; the upgrade is not written to the register"; return 0; }
  _r=$(tools "$DATABASE" ops-record --kind upgrade --from-version "$2" --to-version "$3" --backup-record "$4" --outcome "$1" \
       --started "$STARTED_AT" --finished "$(ts)" --performed-by "$PERFORMER" --notes "$5" 2>&1) \
    && log "register: $(printf '%s' "$_r" | tr -d '\r' | tail -n 1)" || log "WARNING: register not written: $(printf '%s' "$_r" | tr -d '\r' | tail -n 1)"
}

rollback() { # backup_dir previous_version reason
  log "ROLLBACK to $2 from $1: $3"
  RB_START=$(date +%s)
  run_compose stop web worker api || log "WARNING: stopping the services reported an error; continuing the rollback"
  set_version "$2"
  # shellcheck disable=SC2086
  if sh "$WW_OPS_DIR/restore.sh" --database "$DATABASE" --from "$1" --confirm "$DATABASE" --execute --no-register \
        --env-file "$ENV_FILE" --log "$LOG_FILE" --compose-file "$COMPOSE_FILE" $HOST_OPTS ${TOOLS_CMD:+--tools-cmd "$TOOLS_CMD"} > /dev/null; then
    log "rollback: pre-upgrade backup restored (row counts equal the backup, audit chain verified; details above in this log)"
  else
    log "ROLLBACK RESTORE FAILED: the services stay stopped. Follow docs/runbooks/incident.md; the failed state's safety copy is next to the backup."
    return 1
  fi
  run_compose up -d || { log "rollback: starting the previous images failed"; return 1; }
  wait_healthy || { log "rollback: the previous version is not healthy"; return 1; }
  log "ROLLED BACK to $2 in $(elapsed_since "$RB_START") s"
  return 0
}

START=$(date +%s); STARTED_AT=$(ts)
CURRENT=$(env_get WW_VERSION)
[ -n "$CURRENT" ] || die "the env file has no WW_VERSION"

# ---------------------------------------------------------------------------------------------- rollback only
if [ "$ROLLBACK_ONLY" -eq 1 ]; then
  require_value --from "$FROM"; require_value --previous-version "$PREVIOUS"
  [ -f "$FROM/SHA256SUMS" ] || die "$FROM is not a backup folder"
  if [ "$EXECUTE" -eq 0 ]; then
    log "DRY RUN: would stop the services, set WW_VERSION=$PREVIOUS (now $CURRENT), restore $FROM into $DATABASE (safety copy first), start and check health"
    exit 0
  fi
  if rollback "$FROM" "$PREVIOUS" "requested with --rollback"; then
    log "record the rollback in the incident record; the upgrade attempt itself was registered by the upgrade run"
    exit 0
  fi
  exit 1
fi

# ---------------------------------------------------------------------------------------------- upgrade
require_value --version "$NEW"
require_value --backup-dir "$BACKUP_DIR"
[ "$NEW" != "$CURRENT" ] || die "WW_VERSION is already $NEW"
log "upgrade of $DATABASE from $CURRENT to $NEW"
if [ "$NO_CONTAINERS" -eq 0 ] && [ -z "$IMAGES" ]; then
  PREFIX=$(env_get WW_IMAGE_PREFIX); PREFIX=${PREFIX:-wrenchwell}
  for img in api worker web; do
    docker image inspect "$PREFIX/$img:$NEW" > /dev/null 2>&1 || die "image $PREFIX/$img:$NEW is not loaded; load the release tarball or give --images"
  done
fi
[ -z "$IMAGES" ] || [ -f "$IMAGES" ] || die "--images $IMAGES does not exist"
if [ "$EXECUTE" -eq 0 ]; then
  log "DRY RUN: would back up $DATABASE into $BACKUP_DIR, stop web/worker/api, ${IMAGES:+load $IMAGES, }set WW_VERSION=$NEW, migrate, start, check health, verify the audit chain; rollback to $CURRENT on failure. Add --execute."
  exit 0
fi

# 1. pre-upgrade backup
log "step 1 pre-upgrade backup"
# shellcheck disable=SC2086
BK_OUT=$(sh "$WW_OPS_DIR/backup.sh" --database "$DATABASE" --out "$BACKUP_DIR" --env-file "$ENV_FILE" --log "$LOG_FILE" --compose-file "$COMPOSE_FILE" \
          --label "pre-upgrade $CURRENT to $NEW" $HOST_OPTS ${TOOLS_CMD:+--tools-cmd "$TOOLS_CMD"} $( [ "$SIMULATE" = backup ] && echo --simulate-failure ) 2>&1)
BK_RC=$?
BACKUP=$(printf '%s\n' "$BK_OUT" | sed -n 's/^BACKUP_DIR=//p' | tail -n 1)
BACKUP_RECORD=$(printf '%s\n' "$BK_OUT" | sed -n 's/^BACKUP_RECORD=//p' | tail -n 1)
if [ "$BK_RC" -ne 0 ] || [ -z "$BACKUP" ]; then
  log "step 1 FAILED: the pre-upgrade backup did not complete; the upgrade is REFUSED and nothing was changed"
  R=$(tools "$DATABASE" ops-record --kind backup --scope installation --outcome failed --started "$STARTED_AT" --finished "$(ts)" --performed-by "$PERFORMER" 2>&1)
  FAILED_RECORD=$(printf '%s' "$R" | tr -d '\r' | sed -n 's/^ops-record ok: [a-z_]* [a-z_]* //p' | tail -n 1)
  register_upgrade failed "$CURRENT" "$NEW" "$FAILED_RECORD" "Refused: the pre-upgrade backup failed"
  exit 1
fi
log "step 1 pre-upgrade backup: $BACKUP (register record ${BACKUP_RECORD:-none})"

fail() { # reason
  log "UPGRADE FAILED: $1"
  if [ "$AUTO_ROLLBACK" -eq 0 ]; then
    log "automatic rollback is off: roll back with: scripts/ops/upgrade.sh --rollback --database $DATABASE --from $BACKUP --previous-version $CURRENT --env-file $ENV_FILE --log $LOG_FILE --execute"
    register_upgrade failed "$CURRENT" "$NEW" "$BACKUP_RECORD" "Failed: $1 (not rolled back)"
    exit 1
  fi
  if rollback "$BACKUP" "$CURRENT" "$1"; then
    # the register lives in the database that was just restored to its pre-backup state: record the pre-upgrade
    # backup and the rollback's restore again, then the upgrade attempt against that backup record
    _sum=$(sha256_of "$BACKUP/SHA256SUMS")
    _r=$(tools "$DATABASE" ops-record --kind backup --scope installation --outcome succeeded --checksum "$_sum" --started "$STARTED_AT" --finished "$(ts)" \
         --performed-by "$PERFORMER (pre-upgrade backup, recorded again after the rollback)" --files-and-audit 2>&1)
    BACKUP_RECORD=$(printf '%s' "$_r" | tr -d '\r' | sed -n 's/^ops-record ok: [a-z_]* [a-z_]* //p' | tail -n 1)
    tools "$DATABASE" ops-record --kind restore --scope installation --outcome succeeded --checksum "$_sum" --started "$STARTED_AT" --finished "$(ts)" \
         --performed-by "$PERFORMER (rollback)" --files-and-audit > /dev/null 2>&1 || log "WARNING: the rollback restore was not written to the register"
    register_upgrade rolled_back "$CURRENT" "$NEW" "$BACKUP_RECORD" "Rolled back: $1"
  else
    register_upgrade failed "$CURRENT" "$NEW" "$BACKUP_RECORD" "Failed and the rollback did not complete: $1"
  fi
  log "upgrade attempt finished after $(elapsed_since "$START") s; installation at $(env_get WW_VERSION)"
  exit 1
}

[ "$SIMULATE" != after-backup ] || fail "simulated failure after the backup (--simulate-failure after-backup)"

# 2. stop
run_compose stop web worker api || fail "stopping the services failed"
# 3. images and tag
if [ -n "$IMAGES" ]; then
  if [ "$NO_CONTAINERS" -eq 1 ]; then log "SKIPPED (no containers): docker load -i $IMAGES"; else docker load -i "$IMAGES" >> "$LOG_FILE" 2>&1 || fail "docker load failed"; fi
fi
cp -- "$ENV_FILE" "$ENV_FILE.before-upgrade-$(date -u +%Y%m%dT%H%M%SZ)" || fail "could not keep a copy of the env file"
set_version "$NEW"
# 4. migrate
if [ "$SIMULATE" = mid-migration ]; then
  psql_at "$DATABASE" "CREATE TABLE platform.zz_simulated_partial_migration (id int)" > /dev/null || fail "could not simulate the partial migration"
  log "simulated partial migration: table platform.zz_simulated_partial_migration created"
  fail "simulated failure in the middle of the migration (--simulate-failure mid-migration)"
fi
MIG=$(tools "$DATABASE" migrate 2>&1) || { printf '%s\n' "$MIG" >> "$LOG_FILE"; fail "migrate failed"; }
printf '%s\n' "$MIG" | tr -d '\r' | while IFS= read -r l; do log "migrate: $l"; done
# 5. start
run_compose up -d || fail "starting the services failed"
[ "$SIMULATE" != before-health ] || fail "simulated failure before the health check (--simulate-failure before-health)"
# 6. health
if [ "$SIMULATE" = health ]; then fail "simulated failed health check (--simulate-failure health)"; fi
wait_healthy || fail "the services did not become healthy"
# 7. audit chain
V=$(tools "$DATABASE" audit-verify 2>&1) || { printf '%s\n' "$V" >> "$LOG_FILE"; fail "audit chain verification failed after the upgrade"; }
printf '%s\n' "$V" | tr -d '\r' | while IFS= read -r l; do log "$l"; done
# 8. register
register_upgrade succeeded "$CURRENT" "$NEW" "$BACKUP_RECORD" "Upgraded; pre-upgrade backup $(basename -- "$BACKUP")"
log "UPGRADED $DATABASE from $CURRENT to $NEW in $(elapsed_since "$START") s; keep the pre-upgrade backup $BACKUP until the new version has run for a while"
exit 0
