#!/bin/sh
# Wrenchwell preflight (PLT-01 AC1/AC2): checks a host and an env file before the first start or an upgrade.
# Changes nothing and starts nothing. Every failure names the problem and the fix.
WW_SCRIPT=preflight
. "$(dirname -- "$0")/lib/common.sh"

usage() {
  cat <<'USAGE'
Usage: scripts/ops/preflight.sh --database <name> --env-file <file> --log <file> [options]

Checks, each reported as OK, WARN or FAIL with the fix:
  container runtime   docker engine 24 or later and docker compose v2.20 or later answer
  env file            every setting of deploy/env.example present and filled (WW_Db__Name, WW_VERSION, ...); no unknown
                      WW_ setting (a typo); --database equals WW_Db__Name; WW_Web__SecureCookies=true; WW_PUBLIC_URL is
                      https and names WW_PUBLIC_HOSTNAME; WW_Web__TrustedProxies inside WW_BACKEND_SUBNET
  secrets             the four files in WW_SECRETS_DIR exist, are readable, hold at least 16 letters or digits
                      (their content is never printed), and are not writable by others
  certificates        WW_TLS_MODE=files: certificate and key present and readable; with openssl: not expired, valid for
                      30 more days (WARN), covers WW_PUBLIC_HOSTNAME, and the key matches the certificate
  ports               WW_HTTPS_PORT and WW_HTTP_PORT free on the host (--installed: may be held by this installation's proxy)
  disk                free space where Docker keeps its data and in WW_BACKUP_DIR (--min-disk-gb, default 10)
  memory              total memory (--min-memory-gb, default 4)
  clock               the host clock is synchronised (timedatectl, Linux) and the Docker engine's clock, and the
                      database's when running, agree with the host within --clock-tolerance seconds (default 60)
  images              the release images wrenchwell/{api,worker,web}:WW_VERSION and the PostgreSQL image are loaded
  database            when the postgres service runs: it answers, and whether the database exists
Exit code 0 when nothing FAILed (WARN lines are advice), 1 otherwise: do not start the services until it passes.

Required:
  --database <name>          the installation's database name (no default)
  --env-file <file>          the env file to check
  --log <file>               log file (appended)
Options:
  --installed                the installation already runs (before an upgrade): its own ports and containers are expected
  --min-disk-gb <n>          default 10
  --min-memory-gb <n>        default 4
  --clock-tolerance <s>      default 60
  --compose-file <file>      default deploy/compose.yaml (also the place of env.example used as the list of settings)
  -h, --help                 this text
USAGE
}

INSTALLED=0; MIN_DISK_GB=10; MIN_MEM_GB=4; CLOCK_TOL=60
handle_option() {
  case "$1" in
    --installed) INSTALLED=1; return 1 ;;
    --min-disk-gb) MIN_DISK_GB="$2"; return 0 ;;
    --min-memory-gb) MIN_MEM_GB="$2"; return 0 ;;
    --clock-tolerance) CLOCK_TOL="$2"; return 0 ;;
  esac
  return 2
}
parse_args "$@"
start_log "$@"
require_env_file
FAILS=0; WARNS=0
ok() { log "OK    $*"; }
warn() { log "WARN  $*"; WARNS=$((WARNS + 1)); }
fail() { log "FAIL  $*"; FAILS=$((FAILS + 1)); }

# ---------------------------------------------------------------- container runtime
if command -v docker >/dev/null 2>&1 && DV=$(docker version --format '{{.Server.Version}}' 2>/dev/null); then
  [ "${DV%%.*}" -ge 24 ] 2>/dev/null && ok "docker engine $DV" || fail "docker engine $DV is older than 24. Fix: update the container runtime."
else
  fail "docker is not installed or the engine does not answer. Fix: install Docker Engine 24+ and start it (systemctl start docker)."
fi
if CV=$(docker compose version --short 2>/dev/null); then
  CMAJ=$(printf '%s' "$CV" | sed 's/^v//' | cut -d. -f1); CMIN=$(printf '%s' "$CV" | sed 's/^v//' | cut -d. -f2)
  { [ "$CMAJ" -gt 2 ] || { [ "$CMAJ" -eq 2 ] && [ "$CMIN" -ge 20 ]; }; } 2>/dev/null && ok "docker compose $CV" || fail "docker compose $CV is older than 2.20. Fix: install the compose plugin 2.20 or later."
else
  fail "docker compose v2 is missing. Fix: install the docker-compose-plugin package."
fi

# ---------------------------------------------------------------- env file
EXAMPLE="$(dirname -- "$COMPOSE_FILE")/env.example"
KNOWN=$( [ -f "$EXAMPLE" ] && sed -n 's/^\([A-Za-z_][A-Za-z0-9_]*\)=.*/\1/p' "$EXAMPLE" | tr -d '\r' )
[ -n "$KNOWN" ] || warn "no env.example next to $COMPOSE_FILE: the completeness check uses the built-in list only"
# settings that must be present AND filled; the rest of env.example must be present (may be empty)
FILLED="WW_VERSION WW_Db__Name WW_SECRETS_DIR WW_PUBLIC_HOSTNAME WW_PUBLIC_URL WW_TLS_MODE WW_TLS_DIR WW_BACKEND_SUBNET WW_Web__TrustedProxies WW_Web__SecureCookies WW_BACKUP_DIR"
for k in $KNOWN; do
  grep -Eq "^[[:space:]]*$k=" "$ENV_FILE" || fail "setting $k is missing from $ENV_FILE. Fix: copy the line from deploy/env.example and fill it."
done
for k in $FILLED; do
  [ -n "$(env_get "$k")" ] || fail "setting $k is empty. Fix: fill it (see the comment above it in deploy/env.example)."
done
for k in $(sed -n 's/^[[:space:]]*\(WW_[A-Za-z0-9_]*\)=.*/\1/p' "$ENV_FILE" | tr -d '\r'); do
  [ -z "$KNOWN" ] || printf '%s\n' "$KNOWN" | grep -qx "$k" || warn "setting $k is not a known setting (a typo?). It is ignored."
done
DBN=$(env_get WW_Db__Name)
if [ -z "$DATABASE" ]; then fail "--database is required (the name is never assumed)."
elif [ "$DATABASE" != "$DBN" ]; then fail "--database $DATABASE differs from WW_Db__Name=$DBN in the env file. Fix: use the same name in both."
else printf '%s' "$DBN" | grep -Eq '^[a-z][a-z0-9_]{0,62}$' && ok "database name $DBN" || fail "WW_Db__Name=$DBN: use lower-case letters, digits and underscores."
fi
[ "$(env_get WW_Web__SecureCookies)" = "true" ] && ok "WW_Web__SecureCookies=true" || fail "WW_Web__SecureCookies must be true behind TLS (session cookies otherwise lack Secure). Fix: set WW_Web__SecureCookies=true."
URL=$(env_get WW_PUBLIC_URL); HOST=$(env_get WW_PUBLIC_HOSTNAME)
case "$URL" in
  https://"$HOST"|https://"$HOST"/|https://"$HOST":*) ok "WW_PUBLIC_URL $URL names WW_PUBLIC_HOSTNAME" ;;
  *) fail "WW_PUBLIC_URL=$URL must be https://$HOST (with :port when not 443). Fix: correct WW_PUBLIC_URL or WW_PUBLIC_HOSTNAME." ;;
esac
case "$(env_get WW_TLS_MODE)" in files|internal) ok "WW_TLS_MODE=$(env_get WW_TLS_MODE)" ;; *) fail "WW_TLS_MODE must be files or internal." ;; esac
ip2int() { printf '%s' "$1" | awk -F. '{ printf "%d", (($1*256+$2)*256+$3)*256+$4 }'; }
SUBNET=$(env_get WW_BACKEND_SUBNET); PROXY=$(env_get WW_Web__TrustedProxies)
if printf '%s' "$SUBNET" | grep -Eq '^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+/[0-9]+$' && printf '%s' "$PROXY" | grep -Eq '^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$'; then
  BITS=${SUBNET#*/}; NET=$(ip2int "${SUBNET%/*}"); P=$(ip2int "$PROXY"); SIZE=$(( 1 << (32 - BITS) ))
  if [ $(( P / SIZE )) -eq $(( NET / SIZE )) ] && [ $(( P % SIZE )) -gt 1 ]; then ok "proxy address $PROXY inside $SUBNET"
  else fail "WW_Web__TrustedProxies=$PROXY is not a usable address inside WW_BACKEND_SUBNET=$SUBNET. Fix: pick an address in that range (not .0 or .1)."; fi
else
  fail "WW_BACKEND_SUBNET must be an IPv4 range like 172.30.80.0/24 and WW_Web__TrustedProxies one IPv4 address in it."
fi

# ---------------------------------------------------------------- secrets
SD=$(env_get WW_SECRETS_DIR)
# C-15: key ring certificate (optional; unset means the Data Protection keys are stored unencrypted)
if [ -f "$SD/dp_keys.pfx" ]; then
  if [ ! -f "$SD/dp_keys.pw" ]; then fail "key ring certificate $SD/dp_keys.pfx has no password file dp_keys.pw. Fix: put its password (one line) in $SD/dp_keys.pw."
  elif command -v openssl >/dev/null 2>&1; then
    END=$(openssl pkcs12 -in "$SD/dp_keys.pfx" -passin "file:$SD/dp_keys.pw" -nokeys 2>/dev/null | openssl x509 -noout -enddate 2>/dev/null | cut -d= -f2)
    if [ -z "$END" ]; then fail "key ring certificate $SD/dp_keys.pfx cannot be opened with dp_keys.pw (content not shown)."
    elif ! openssl pkcs12 -in "$SD/dp_keys.pfx" -passin "file:$SD/dp_keys.pw" -nokeys 2>/dev/null | openssl x509 -noout -checkend 0 >/dev/null 2>&1; then warn "key ring certificate expired ($END). Keys stay readable; replace it (docs/runbooks/key-rotation.md)."
    else ok "key ring certificate dp_keys.pfx (valid until $END)"; fi
  else ok "key ring certificate dp_keys.pfx present (openssl not found: expiry not checked)"; fi
else
  warn "key ring not encrypted: no $SD/dp_keys.pfx. Fix: create a certificate and add deploy/compose.key-protection.yaml (docs/runbooks/key-rotation.md)."
fi
for f in pg_superuser.pw ww_owner.pw ww_app.pw ww_operator.pw; do
  p="$SD/$f"
  if [ ! -f "$p" ]; then fail "secret file $p is missing. Fix: create it (one line, at least 16 letters or digits; see docs/install/README.md)."; continue; fi
  if [ ! -r "$p" ]; then fail "secret file $p cannot be read by this user. Fix: run preflight as the administrator who runs docker compose."; continue; fi
  n=$(tr -d '\r\n' < "$p" | wc -c | tr -d ' ')
  if [ "$n" -lt 16 ] || tr -d '\r\n' < "$p" | grep -q '[^A-Za-z0-9]'; then fail "secret file $p must hold one line of at least 16 letters or digits (content not shown)."; else ok "secret file $f"; fi
  if [ -n "$(find "$p" -perm -0002 2>/dev/null)" ]; then fail "secret file $p is writable by everyone. Fix: chmod 0444 $p (and keep $SD at 0700)."; fi
done
if [ -d "$SD" ] && [ -n "$(find "$SD" -maxdepth 0 -perm -0005 2>/dev/null)" ]; then warn "the secrets folder $SD can be listed by everyone. Fix: chmod 0700 $SD."; fi

# ---------------------------------------------------------------- certificates
TD=$(env_get WW_TLS_DIR)
if [ "$(env_get WW_TLS_MODE)" = "files" ]; then
  CERT="$TD/$(env_get WW_TLS_CERT_FILE)"; KEY="$TD/$(env_get WW_TLS_KEY_FILE)"
  [ -r "$CERT" ] && ok "certificate file $CERT readable" || fail "certificate file $CERT is missing or unreadable. Fix: put the PEM chain (leaf first) there, or set WW_TLS_MODE=internal."
  [ -r "$KEY" ] && ok "key file $KEY readable" || fail "key file $KEY is missing or unreadable. Fix: put the PEM private key there (mode 0444 inside a 0700 folder)."
  if [ -r "$CERT" ] && [ -r "$KEY" ]; then
    if command -v openssl >/dev/null 2>&1; then
      openssl x509 -in "$CERT" -noout -checkend 0 >/dev/null 2>&1 && ok "certificate not expired" || fail "the certificate has expired or cannot be read. Fix: renew it."
      openssl x509 -in "$CERT" -noout -checkend 2592000 >/dev/null 2>&1 || warn "the certificate expires within 30 days. Fix: renew it soon."
      openssl x509 -in "$CERT" -noout -checkhost "$HOST" 2>/dev/null | grep -q 'does match' && ok "certificate covers $HOST" || fail "the certificate does not cover $HOST. Fix: issue it for $HOST or correct WW_PUBLIC_HOSTNAME."
      CPUB=$(openssl x509 -in "$CERT" -noout -pubkey 2>/dev/null | openssl sha256 2>/dev/null)
      KPUB=$(openssl pkey -in "$KEY" -pubout 2>/dev/null | openssl sha256 2>/dev/null)
      [ -n "$CPUB" ] && [ "$CPUB" = "$KPUB" ] && ok "private key matches the certificate" || fail "the private key does not match the certificate (or is encrypted). Fix: use the unencrypted key issued with this certificate."
    else
      warn "openssl not found: the certificate's dates, host name and key were not checked."
    fi
  fi
else
  [ -d "$TD" ] && ok "WW_TLS_DIR $TD exists (internal CA mode)" || fail "WW_TLS_DIR $TD must exist (it may be empty in internal mode). Fix: mkdir -p $TD."
  warn "internal CA mode: every browser must trust the installation's root certificate (docs/install/README.md, Certificates)."
fi

# ---------------------------------------------------------------- ports
port_in_use() {
  if command -v ss >/dev/null 2>&1; then ss -ltnH 2>/dev/null | awk '{print $4}' | grep -Eq "[:.]$1\$"
  elif command -v netstat >/dev/null 2>&1; then netstat -an 2>/dev/null | grep -Ei 'listen' | awk '{print $2 " " $4}' | grep -Eq "[:.]$1( |\$)"
  else return 2; fi
}
OWN_WEB=$( [ "$INSTALLED" -eq 1 ] && compose ps -q web 2>/dev/null | head -n 1 )
for v in WW_HTTPS_PORT WW_HTTP_PORT; do
  port=$(env_get "$v"); [ -n "$port" ] || port=$( [ "$v" = WW_HTTPS_PORT ] && echo 443 || echo 80 )
  port_in_use "$port"; rc=$?
  if [ "$rc" -eq 2 ]; then warn "neither ss nor netstat is available: port $port not checked."
  elif [ "$rc" -eq 0 ]; then
    if [ -n "$OWN_WEB" ]; then ok "port $port in use by this installation's proxy (--installed)"
    else fail "port $port ($v) is already in use on this host. Fix: stop the program using it (ss -ltnp | grep :$port) or set $v to a free port."; fi
  else ok "port $port ($v) is free"; fi
done

# ---------------------------------------------------------------- disk and memory
free_gb() { df -Pk "$1" 2>/dev/null | awk 'NR==2 {printf "%d", $4/1024/1024}'; }
DROOT=$(docker info --format '{{.DockerRootDir}}' 2>/dev/null)
for d in "$DROOT" "$(env_get WW_BACKUP_DIR)"; do
  [ -n "$d" ] || continue
  if [ -d "$d" ]; then
    g=$(free_gb "$d"); [ -n "$g" ] || { warn "free space in $d could not be read"; continue; }
    [ "$g" -ge "$MIN_DISK_GB" ] && ok "free disk in $d: $g GB" || fail "only $g GB free in $d (at least $MIN_DISK_GB GB needed for the images, the database and one full backup). Fix: free space or add disk."
  else
    [ "$d" = "$DROOT" ] && warn "Docker data folder $d is not visible from this shell (Docker Desktop VM): disk not checked" || fail "WW_BACKUP_DIR $d does not exist. Fix: mkdir -p $d (on a disk with room for several backups)."
  fi
done
if [ -r /proc/meminfo ]; then
  MEM=$(awk '/^MemTotal:/ {printf "%d", $2/1024/1024 + 0.5}' /proc/meminfo)
  [ "$MEM" -ge "$MIN_MEM_GB" ] && ok "memory $MEM GB" || fail "only $MEM GB of memory (at least $MIN_MEM_GB GB). Fix: add memory."
else
  MEMB=$(docker info --format '{{.MemTotal}}' 2>/dev/null); MEM=$(( ${MEMB:-0} / 1024 / 1024 / 1024 ))
  [ "$MEM" -ge "$MIN_MEM_GB" ] && ok "memory available to Docker: $MEM GB" || fail "Docker has $MEM GB of memory (at least $MIN_MEM_GB GB). Fix: give the engine more memory."
fi

# ---------------------------------------------------------------- clock
if command -v timedatectl >/dev/null 2>&1; then
  [ "$(timedatectl show -p NTPSynchronized --value 2>/dev/null)" = "yes" ] && ok "host clock synchronised (NTP)" \
    || fail "the host clock is not synchronised. Fix: enable time synchronisation (chrony or systemd-timesyncd) against your own time server; signed records and sessions depend on the clock."
else
  warn "timedatectl not available: time synchronisation of the host not checked."
fi
HOSTNOW=$(date -u +%s)
DNOW=$(docker info --format '{{.SystemTime}}' 2>/dev/null | cut -c1-19 | sed 's/T/ /')
if [ -n "$DNOW" ] && DSEC=$(date -u -d "$DNOW" +%s 2>/dev/null); then
  DIFF=$(( DSEC - HOSTNOW )); [ "$DIFF" -lt 0 ] && DIFF=$(( -DIFF ))
  [ "$DIFF" -le "$CLOCK_TOL" ] && ok "Docker engine clock within ${DIFF}s of the host" || fail "the Docker engine clock is ${DIFF}s off the host (tolerance ${CLOCK_TOL}s). Fix: synchronise the clock of the host or of the Docker VM."
else
  warn "the Docker engine clock could not be compared."
fi
if PGNOW=$(compose exec -T postgres psql -U postgres -At -c "SELECT extract(epoch FROM now())::bigint" 2>/dev/null | tr -d '\r') && [ -n "$PGNOW" ]; then
  DIFF=$(( PGNOW - $(date -u +%s) )); [ "$DIFF" -lt 0 ] && DIFF=$(( -DIFF ))
  [ "$DIFF" -le "$CLOCK_TOL" ] && ok "database clock within ${DIFF}s of the host" || fail "the database clock is ${DIFF}s off the host (tolerance ${CLOCK_TOL}s)."
  [ "$(compose exec -T postgres psql -U postgres -At -c "SELECT count(*) FROM pg_database WHERE datname = '$DBN'" 2>/dev/null | tr -d '\r')" = "1" ] \
    && ok "database $DBN exists" || log "INFO  database $DBN does not exist yet (created by: docker compose run --rm tools bootstrap --create-database)"
else
  log "INFO  the postgres service is not running: database checks skipped"
fi

# ---------------------------------------------------------------- images
PREFIX=$(env_get WW_IMAGE_PREFIX); PREFIX=${PREFIX:-wrenchwell}; VER=$(env_get WW_VERSION); PGI=$(env_get WW_POSTGRES_IMAGE); PGI=${PGI:-postgres:18.6}
for img in "$PREFIX/api:$VER" "$PREFIX/worker:$VER" "$PREFIX/web:$VER" "$PGI"; do
  docker image inspect "$img" >/dev/null 2>&1 && ok "image $img loaded" || fail "image $img is not loaded. Fix: docker load -i wrenchwell-images-$VER.tar (nothing is pulled from the internet)."
done

# ---------------------------------------------------------------- compose file
if docker compose -f "$COMPOSE_FILE" --env-file "$ENV_FILE" config --quiet >/dev/null 2>&1; then ok "compose file valid with this env file"
else fail "docker compose config reports an error: run docker compose -f $COMPOSE_FILE --env-file $ENV_FILE config"; fi

log "preflight: $FAILS failure(s), $WARNS warning(s)"
[ "$FAILS" -eq 0 ] && { log "PREFLIGHT PASSED"; exit 0; }
log "PREFLIGHT FAILED: fix the FAIL lines, then run it again. Do not start the services."
exit 1
