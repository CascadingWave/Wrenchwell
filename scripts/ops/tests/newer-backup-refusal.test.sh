#!/usr/bin/env bash
# Harness for C-09 AC3 (cheap, CI-safe): this release's scripts/ops/restore.sh refuses a backup from a NEWER release, in a
# dry run, and its message names both versions: the backup's last migration and the last migration this release knows.
#   bash scripts/ops/tests/newer-backup-refusal.test.sh [--tools-cmd "<cmd>"] [--env-file <file>]
# No database, no container, no network: a synthetic backup folder (small dummy database.dump, files.tar, keys.tar,
# rowcounts.tsv, manifest.json; migrations.txt = this release's list + ONE fake newer id; SHA256SUMS over all of them)
# and a fake `docker` first on PATH (records any call and fails, so nothing real can be reached). Without --tools-cmd a
# fake tools command prints a fixed list; with it (for example "dotnet backend/src/Wrenchwell.Tools/bin/Debug/net10.0/Wrenchwell.Tools.dll")
# the real release list is used. A control backup without the fake id must pass the version step.
# Prints one line per assertion (PASS/FAIL) and exits 1 when any fails.
set -u
here="$(cd "$(dirname "$0")" && pwd)"
restore="$here/../restore.sh"
tools_cmd=""; env_in=""
while [ $# -gt 0 ]; do
  case "$1" in
    --tools-cmd) tools_cmd="${2:-}"; shift 2 ;;
    --env-file) env_in="${2:-}"; shift 2 ;;
    -h|--help) sed -n '2,11p' "$0"; exit 0 ;;
    *) echo "newer-backup-refusal: unknown argument $1" >&2; exit 2 ;;
  esac
done
work="$(mktemp -d)"
case "$work" in */tmp.*) [ -n "${QA_KEEP:-}" ] || trap 'rm -rf -- "$work"' EXIT ;; esac
mkdir -p "$work/bin" "$work/logs"
fails=0
pass() { echo "PASS $1"; }
fail() { echo "FAIL $1"; fails=$((fails + 1)); }
check() { if eval "$2"; then pass "$1"; else fail "$1"; fi; }

FUTURE="29991231000099_M099_Future"
DB="wrenchwell_20261101_run2_test_nbr"

# ---- fakes
cat > "$work/bin/docker" <<EOF
#!/usr/bin/env bash
echo "\$*" >> "$work/docker-called"
echo "fake docker: no container in this harness" >&2
exit 1
EOF
chmod +x "$work/bin/docker"
export PATH="$work/bin:$PATH"

cat > "$work/fixed-list.txt" <<'EOF'
20260101000001_M001_Platform
20260102000002_M002_Identity
20260103000003_M003_Assets
EOF
cat > "$work/bin/fake-tools" <<EOF
#!/usr/bin/env bash
for a in "\$@"; do [ "\$a" = "migrations" ] && { sed 's/\$/\r/' "$work/fixed-list.txt"; exit 0; }; done
exit 0
EOF
chmod +x "$work/bin/fake-tools"
[ -n "$tools_cmd" ] || tools_cmd="bash $work/bin/fake-tools"

# ---- env file (throwaway; host mode paths inside the temp folder)
if [ -n "$env_in" ]; then cp -- "$env_in" "$work/env"; else : > "$work/env"; fi
printf 'WW_Db__Name=%s\nWW_Files__Root=%s/files\nWW_DataProtection__KeyPath=%s/keys\n' "$DB" "$work" "$work" >> "$work/env"

# ---- this release's list (through the same tools command restore.sh will use)
release_list="$( (set -a; . "$work/env"; set +a; export WW_Db__Name="$DB"; $tools_cmd migrations) 2>/dev/null | tr -d '\r' | grep -E '^[0-9]{14}_' )"
if [ -z "$release_list" ]; then echo "FAIL setup: the tools command printed no migration list"; exit 1; fi
release_last="$(printf '%s\n' "$release_list" | tail -n 1)"

# make_backup <folder> <with future id: 1|0>
make_backup() {
  mkdir -p "$1"
  printf 'PGDMP dummy\n' > "$1/database.dump"
  printf 'files dummy\n' > "$1/files.tar"
  printf 'keys dummy\n' > "$1/keys.tar"
  printf 'app.organization\t1\n' > "$1/rowcounts.tsv"
  printf '{"kind":"installation","label":"qa synthetic"}\n' > "$1/manifest.json"
  printf '%s\n' "$release_list" > "$1/migrations.txt"
  [ "$2" = "1" ] && printf '%s\n' "$FUTURE" >> "$1/migrations.txt"
  # "<hash>  <name>" (two spaces, text mode: what backup.sh writes and restore.sh greps; Git Bash sha256sum would write " *name")
  ( cd "$1" && for f in database.dump files.tar keys.tar rowcounts.tsv migrations.txt manifest.json; do
      printf '%s  %s\n' "$(sha256sum "$f" | cut -d' ' -f1)" "$f"
    done > SHA256SUMS )
}

# ---- refusal: backup from a newer release, dry run
make_backup "$work/newer" 1
rm -f -- "$work/docker-called"
out="$(sh "$restore" --database "$DB" --from "$work/newer" --env-file "$work/env" --log "$work/logs/newer.log" --tools-cmd "$tools_cmd" --pg-container ww-qa-none 2>&1)"; rc=$?
log="$(cat "$work/logs/newer.log" 2>/dev/null)"
check "newer backup: restore exits non-zero" '[ "$rc" -ne 0 ]'
check "newer backup: the log says \"newer release\"" 'printf "%s" "$log" | grep -q "newer release"'
check "newer backup: names the backup last migration $FUTURE" 'printf "%s" "$log" | grep "newer release" | grep -q "$FUTURE"'
check "newer backup: names the last migration this release knows ($release_last)" 'printf "%s" "$log" | grep "newer release" | grep -q "$release_last"'
check "newer backup: nothing applied (no container or database command was run)" '[ ! -e "$work/docker-called" ]'

# ---- control: same release, dry run passes the version step
make_backup "$work/same" 0
out="$(sh "$restore" --database "$DB" --from "$work/same" --env-file "$work/env" --log "$work/logs/same.log" --tools-cmd "$tools_cmd" --pg-container ww-qa-none 2>&1)"
log="$(cat "$work/logs/same.log" 2>/dev/null)"
check "control: checksums passed" 'printf "%s" "$log" | grep -q "step 1 checksums: all files match"'
check "control: the version step passed (step 2 version: backup at ...)" 'printf "%s" "$log" | grep -q "step 2 version: backup at $release_last"'
check "control: no \"newer release\"" '! printf "%s" "$log" | grep -q "newer release"'

echo "newer-backup-refusal harness: $fails failure(s)"
[ "$fails" -eq 0 ]
