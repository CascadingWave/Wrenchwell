# Wrenchwell operations scripts: shared functions (POSIX sh). Sourced by scripts/ops/*.sh; not run on its own.
#
# Two ways to reach the installation:
#   compose mode (default)  the licensee's compose set: PostgreSQL commands run in the "postgres" service
#                           (docker compose exec), Wrenchwell.Tools and the file/key archives in the "tools" service
#                           (docker compose run --rm). Needs --env-file and, when not deploy/compose.yaml, --compose-file.
#   host mode               PostgreSQL commands run with "docker exec" in an existing container (--pg-container),
#                           Wrenchwell.Tools runs on the host (--tools-cmd "dotnet /path/Wrenchwell.Tools.dll"), the files
#                           and keys folders are host folders (WW_Files__Root, WW_DataProtection__KeyPath of the env file).
#                           Used for rehearsals on a development host; the commands are the same.
# Secrets are never read or printed by these scripts: PostgreSQL commands use the container's local socket, and
# Wrenchwell.Tools reads the password files named in the env file itself.

set -u
umask 077
# Git Bash on Windows: never rewrite container paths such as /data/files into C:/Program Files/Git/data/files
export MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*'

# (pwd -W: on Git Bash for Windows, a path docker.exe and dotnet.exe understand; plain pwd elsewhere)
WW_OPS_DIR=$(CDPATH= cd -- "$(dirname -- "$0")" && { pwd -W 2>/dev/null || pwd; })
WW_REPO_DIR=$(CDPATH= cd -- "$WW_OPS_DIR/../.." && { pwd -W 2>/dev/null || pwd; })
COMPOSE_FILE="$WW_REPO_DIR/deploy/compose.yaml"
ENV_FILE=""
LOG_FILE=""
PG_CONTAINER=""
TOOLS_CMD=""
DATABASE=""

ts() { date -u +%Y-%m-%dT%H:%M:%SZ; }

log() {
  _line="$(ts) [$WW_SCRIPT] $*"
  printf '%s\n' "$_line"
  if [ -n "$LOG_FILE" ]; then printf '%s\n' "$_line" >> "$LOG_FILE"; fi
}

die() {
  log "ERROR: $*"
  exit 1
}

# require_value <option> <value>
require_value() {
  [ -n "${2:-}" ] || die "$1 is required (see --help)"
}

# common option parsing: call with "$@"; sets the variables above; leaves other options to the caller through
# the function handle_option <name> <value> which must return 0 when it consumed a value, 1 for a flag, 2 if unknown.
parse_args() {
  while [ $# -gt 0 ]; do
    case "$1" in
      -h|--help|-Help) usage; exit 0 ;;
      --env-file) ENV_FILE="${2:-}"; shift 2 ;;
      --log) LOG_FILE="${2:-}"; shift 2 ;;
      --database) DATABASE="${2:-}"; shift 2 ;;
      --compose-file) COMPOSE_FILE="${2:-}"; shift 2 ;;
      --pg-container) PG_CONTAINER="${2:-}"; shift 2 ;;
      --tools-cmd) TOOLS_CMD="${2:-}"; shift 2 ;;
      *)
        handle_option "$1" "${2:-}"
        case $? in
          0) shift 2 ;;
          1) shift ;;
          *) printf 'Unknown option: %s (see --help)\n' "$1" >&2; exit 2 ;;
        esac ;;
    esac
  done
}

# start_log: the log file is required; every line printed is also appended there
start_log() {
  require_value --log "$LOG_FILE"
  _d=$(dirname -- "$LOG_FILE")
  mkdir -p -- "$_d" || { printf 'Cannot create the log folder %s\n' "$_d" >&2; exit 1; }
  : >> "$LOG_FILE" || { printf 'Cannot write the log file %s\n' "$LOG_FILE" >&2; exit 1; }
  log "start: $WW_SCRIPT $(printf '%s ' "$@" | sed 's/[[:space:]]*$//')"
}

# check_database_name <value> [option name]: required, and a plain PostgreSQL name (no default database name, D04)
check_database_name() {
  require_value "${2:---database}" "${1:-}"
  printf '%s' "$1" | grep -Eq '^[a-z][a-z0-9_]{0,62}$' || die "database name '$1': use lower-case letters, digits and underscores (at most 63)"
}

# env_get <KEY>: value of KEY in the env file (last occurrence), empty when absent
env_get() {
  [ -n "$ENV_FILE" ] || return 0
  sed -n "s/^[[:space:]]*$1=//p" "$ENV_FILE" | tail -n 1 | tr -d '\r'
}

require_env_file() {
  require_value --env-file "$ENV_FILE"
  [ -f "$ENV_FILE" ] && [ -r "$ENV_FILE" ] || die "the env file $ENV_FILE does not exist or cannot be read"
}

# export every KEY=value line of the env file (host mode: Wrenchwell.Tools reads WW_* from its environment)
export_env_file() {
  while IFS= read -r _l || [ -n "$_l" ]; do
    _l=$(printf '%s' "$_l" | tr -d '\r')
    case "$_l" in ''|'#'*) continue ;; esac
    _k=${_l%%=*}
    _v=${_l#*=}
    printf '%s' "$_k" | grep -Eq '^[A-Za-z_][A-Za-z0-9_]*$' || continue
    export "$_k=$_v"
  done < "$ENV_FILE"
}

compose() {
  docker compose -f "$COMPOSE_FILE" --env-file "$ENV_FILE" "$@"
}

# pg <command...>: run a PostgreSQL client command as the superuser over the container's local socket
pg() {
  if [ -n "$PG_CONTAINER" ]; then docker exec -i "$PG_CONTAINER" "$@"; else compose exec -T postgres "$@"; fi
}

# psql_at <database> <sql>: one value per line, unaligned, stop on error
psql_at() {
  pg psql -U postgres -d "$1" -X -A -t -q -v ON_ERROR_STOP=1 -c "$2"
}

# tools <database> <args...>: Wrenchwell.Tools against the named database (extra docker options in TOOLS_RUN_OPTS)
# tools_path <host path>: the path the tools command sees (Run 18): unchanged in host mode (--tools-cmd), in_backup_dir otherwise.
tools_path() {
  if [ -n "$TOOLS_CMD" ]; then printf '%s' "$1"; else in_backup_dir "$1"; fi
}

tools() {
  _db=$1; shift
  if [ -n "$TOOLS_CMD" ]; then
    ( export_env_file; export WW_Db__Name="$_db"; $TOOLS_CMD "$@" )
  else
    # shellcheck disable=SC2086
    compose run --rm -T ${TOOLS_RUN_OPTS:-} -e "WW_Db__Name=$_db" tools "$@"
  fi
}

# archive_out <files|keys> : tar of the folder to stdout
archive_out() {
  if [ -n "$TOOLS_CMD" ]; then
    _dir=$(host_dir "$1")
    [ -d "$_dir" ] || die "the $1 folder $_dir does not exist"
    tar -C "$_dir" -cf - .
  else
    compose run --rm -T --no-deps --entrypoint tar tools -C "/data/$1" -cf - .
  fi
}

# archive_in <files|keys> : extract a tar from stdin into the folder
archive_in() {
  if [ -n "$TOOLS_CMD" ]; then
    _dir=$(host_dir "$1")
    mkdir -p -- "$_dir"
    tar -C "$_dir" -xf -
  else
    compose run --rm -T --no-deps --entrypoint tar tools -C "/data/$1" -xf -
  fi
}

# folder_count <files|keys> : number of regular files in the folder
folder_count() {
  if [ -n "$TOOLS_CMD" ]; then
    _dir=$(host_dir "$1")
    if [ -d "$_dir" ]; then find "$_dir" -type f | wc -l | tr -d ' '; else echo 0; fi
  else
    compose run --rm -T --no-deps --entrypoint find tools "/data/$1" -type f | wc -l | tr -d ' '
  fi
}

host_dir() {
  case "$1" in
    files) _v=$(env_get WW_Files__Root) ;;
    keys) _v=$(env_get WW_DataProtection__KeyPath) ;;
  esac
  [ -n "$_v" ] || die "host mode needs $( [ "$1" = files ] && echo WW_Files__Root || echo WW_DataProtection__KeyPath ) in the env file"
  printf '%s' "$_v"
}

# tar_list <archive>: member files (no directories), one per line; fails when the archive cannot be read.
# GNU tar would read "C:/..." as host:path, so archive names are always local (--force-local).
tar_list() {
  _tl=$(mktemp)
  if tar --version 2>/dev/null | grep -q GNU; then tar --force-local -tf "$1" > "$_tl"; else tar -tf "$1" > "$_tl"; fi || { rm -f -- "$_tl"; return 1; }
  sed 's#^\./##' "$_tl" | grep -v '/$' | grep -v '^\.$' | grep -v '^$'
  rm -f -- "$_tl"
  return 0
}

# tar_count <archive>
tar_count() {
  _tc=$(mktemp)
  tar_list "$1" > "$_tc" || { rm -f -- "$_tc"; return 1; }
  wc -l < "$_tc" | tr -d ' '
  rm -f -- "$_tc"
}

sha256_of() {
  if command -v sha256sum >/dev/null 2>&1; then sha256sum "$1" | cut -d' ' -f1; else shasum -a 256 "$1" | cut -d' ' -f1; fi
}

# sha256 check of a SHA256SUMS file inside a folder (prints one line per file)
sha256_check() {
  ( cd -- "$1" && if command -v sha256sum >/dev/null 2>&1; then sha256sum -c SHA256SUMS; else shasum -a 256 -c SHA256SUMS; fi )
}

# row_counts <database>: "schema.table<TAB>count" for every table of the application schemas (exact counts, superuser)
row_counts() {
  psql_at "$1" "SELECT n.nspname || '.' || c.relname || chr(9) || (xpath('/row/c/text()', query_to_xml(format('SELECT count(*) AS c FROM %I.%I', n.nspname, c.relname), false, true, '')))[1]::text
    FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE c.relkind IN ('r', 'p') AND n.nspname IN ('app', 'platform', 'rules', 'audit', 'reporting') ORDER BY 1" | tr -d '\r'
}

# applied_migrations <database>
applied_migrations() {
  psql_at "$1" "SELECT \"MigrationId\" FROM platform.__ef_migrations_history ORDER BY 1" | tr -d '\r'
}

# database_exists <database> -> 0/1
database_exists() {
  [ "$(psql_at postgres "SELECT count(*) FROM pg_database WHERE datname = '$1'" | tr -d '\r')" = "1" ]
}

# application_tables <database>: number of tables in the application schemas (0 = empty database)
application_tables() {
  psql_at "$1" "SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE c.relkind IN ('r', 'p') AND n.nspname NOT IN ('pg_catalog', 'information_schema', 'pg_toast')" | tr -d '\r'
}

elapsed_since() {
  echo $(( $(date +%s) - $1 ))
}

# missing_files <database> <files.tar>: storage keys of stored file rows that have no file in the archive (PLT-03 AC4)
# code review (CR1-5): content cleared by retention is in no archive (files-archive skips it), so it is not missing
missing_files() {
  _tmp_keys=$(mktemp); _tmp_tar=$(mktemp)
  psql_at "$1" "SELECT storage_key FROM app.file_object WHERE status = 'stored' AND content_cleared_at IS NULL ORDER BY 1" | tr -d '\r' | sort > "$_tmp_keys"
  tar_list "$2" | sort > "$_tmp_tar"
  comm -23 "$_tmp_keys" "$_tmp_tar"
  rm -f -- "$_tmp_keys" "$_tmp_tar"
}

# abs_path <path>: the path made absolute WITHOUT rewriting its form (a Windows "C:/x" stays as given, so a Windows
# program such as dotnet on a Git Bash host receives a path it understands)
abs_path() {
  case "$1" in
    /*|[A-Za-z]:/*|[A-Za-z]:\*) printf '%s' "$1" ;;
    *) printf '%s/%s' "$(pwd)" "$1" ;;
  esac
}

# in_backup_dir <host path>: the same place inside the tools container (/backups/...). Compose mode writes output
# only under WW_BACKUP_DIR, the one host folder owned by the containers' user (uid 1654, docs/install/README.md).
in_backup_dir() {
  _b=$(env_get WW_BACKUP_DIR); _b=${_b%/}
  case "$1" in
    "$_b"/*) printf '/backups/%s' "${1#"$_b"/}" ;;
    *) die "in compose mode $1 must be inside WW_BACKUP_DIR ($_b), the folder the containers may write to" ;;
  esac
}
