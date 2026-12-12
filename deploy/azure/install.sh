#!/usr/bin/env bash
# Install Wrenchwell on Azure (Container Apps, PostgreSQL 18, Key Vault, blob storage, Front Door) from the release images.
# Run 18 R3 (roadmap E1); the same steps as install.ps1. Reads a parameter file (main.parameters.example.json is the template), checks
# every input, shows the Azure what-if and deploys ONLY after you type "yes". You sign in yourself first (az login; az account set);
# this script never signs in, never asks for a password and never prints one: the four database passwords are generated here, passed
# to Azure in a temporary parameter file readable only by you (deleted at the end) and stored only in Key Vault.
# --dry-run checks the inputs (and builds the template when the bicep CLI is found) and prints every planned step ("PLAN: ...") without
# calling Azure, Docker or anything else. Exit codes: 0 done, 2 invalid input, 3 refused, 1 a step failed. Needs bash and python3.
set -euo pipefail

usage() {
  cat <<'EOF'
Usage: deploy/azure/install.sh --parameters-file <file> --resource-group <name> --subscription <guid> [--release-tarball <file>]
                               [--dry-run] [--non-interactive] [--bicep <bicep executable>] [--tools-timeout-minutes <1-720, default 60>]
EOF
}

PARAMS=""; RG=""; SUB=""; TARBALL=""; DRY=0; NONINTERACTIVE=0; BICEP=""; TOOLS_TIMEOUT_MIN=60
while [ $# -gt 0 ]; do
  case "$1" in
    --parameters-file) PARAMS="${2:-}"; shift 2 ;;
    --resource-group) RG="${2:-}"; shift 2 ;;
    --subscription) SUB="${2:-}"; shift 2 ;;
    --release-tarball) TARBALL="${2:-}"; shift 2 ;;
    --dry-run) DRY=1; shift ;;
    --non-interactive) NONINTERACTIVE=1; shift ;;
    --bicep) BICEP="${2:-}"; shift 2 ;;
    --tools-timeout-minutes) TOOLS_TIMEOUT_MIN="${2:-}"; shift 2 ;;
    -h|--help) usage; exit 0 ;;
    *) echo "INVALID: unknown option $1"; usage; exit 2 ;;
  esac
done

HERE="$(cd "$(dirname "$0")" && pwd)"
SECRET_SHOWN='<generated, not shown>'
PY=""
for c in python3 python; do if "$c" -c 'import json' >/dev/null 2>&1; then PY="$c"; break; fi; done
PROBLEMS=()
invalid() { PROBLEMS+=("$1"); }
case "$TOOLS_TIMEOUT_MIN" in ""|*[!0-9]*) invalid "--tools-timeout-minutes must be a whole number from 1 to 720" ;; *) [ "$TOOLS_TIMEOUT_MIN" -ge 1 ] && [ "$TOOLS_TIMEOUT_MIN" -le 720 ] || invalid "--tools-timeout-minutes must be a whole number from 1 to 720" ;; esac
plan() { echo "PLAN: $1"; }

# ------------------------------------------------------------------ inputs
if [ "$NONINTERACTIVE" -eq 1 ] && [ "$DRY" -eq 0 ]; then echo 'REFUSED: a deployment needs an interactive "yes"; run without --non-interactive, or add --dry-run for a dry run.'; exit 3; fi
if [ -z "$PY" ]; then echo "REFUSED: python3 is needed to read the parameter file."; exit 3; fi
CHECKED=""
if [ -z "$PARAMS" ]; then invalid "parameters-file is required (copy deploy/azure/main.parameters.example.json and fill it)."
elif [ ! -f "$PARAMS" ]; then invalid "parameters-file does not exist."
else
  # one line per problem, then KEY=value lines for the values the plan prints (no secret is ever in the file)
  if ! CHECKED=$("$PY" - "$PARAMS" <<'PYEOF'
import json, re, sys
try:
    p = json.load(open(sys.argv[1], encoding='utf-8')).get('parameters')
except Exception:
    print('INVALID: parameters-file is not valid JSON.'); sys.exit(0)
if not isinstance(p, dict):
    print('INVALID: parameters-file has no "parameters" object.'); sys.exit(0)
v = lambda n, d=None: (p.get(n) or {}).get('value', d)
out = []
for n in p:
    if re.search(r'(?i)password|secret|connectionstring|accountkey|apikey|privatekey|token|credential', n):
        out.append(f'INVALID: {n} must not be in a parameter file: the script generates the passwords and stores them only in Key Vault.')
prefix, loc, host, tag = str(v('namePrefix', '')), str(v('location', '')), str(v('publicHostname', '')), str(v('imageTag', ''))
mode, mn, mx = v('postgresMode', 'flexible'), v('apiMinReplicas', 1), v('apiMaxReplicas', 3)
if not re.fullmatch(r'[a-z][a-z0-9]{2,11}', prefix): out.append('INVALID: namePrefix must be 3 to 12 lower-case letters or digits, starting with a letter.')
if not re.fullmatch(r'[a-z][a-z0-9]{2,30}', loc): out.append('INVALID: location must be an Azure region name such as eastus.')
if not (4 <= len(host) <= 253 and re.fullmatch(r'([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}', host)): out.append('INVALID: publicHostname must be a lower-case DNS host name such as cmms.example.com.')
if not re.fullmatch(r'[0-9A-Za-z][0-9A-Za-z._-]{0,63}', tag) or tag == 'latest': out.append('INVALID: imageTag must be the release tag (never latest).')
if mode not in ('flexible', 'vm'): out.append('INVALID: postgresMode must be flexible or vm.')
if mode == 'vm' and not re.match(r'(ssh-ed25519|ssh-rsa|ecdsa-sha2-nistp256) ', str(v('postgresVmSshPublicKey', ''))): out.append('INVALID: postgresVmSshPublicKey (an SSH public key) is required when postgresMode is vm.')
if not (type(mn) is int and type(mx) is int and 1 <= mn <= mx <= 10): out.append('INVALID: apiMinReplicas and apiMaxReplicas must be whole numbers with 1 <= apiMinReplicas <= apiMaxReplicas <= 10.')
out += [f'VALUE prefix={prefix}', f'VALUE location={loc}', f'VALUE host={host}', f'VALUE tag={tag}', f'VALUE mode={mode}', f'VALUE min={mn}', f'VALUE max={mx}']
print('\n'.join(out))
PYEOF
  ); then invalid "parameters-file could not be read."; fi
  while IFS= read -r line; do case "$line" in INVALID:\ *) invalid "${line#INVALID: }" ;; esac; done <<< "$CHECKED"
fi
val() { printf '%s\n' "$CHECKED" | sed -n "s/^VALUE $1=//p" | head -n 1; }
[[ "$RG" =~ ^[-A-Za-z0-9_.()]{1,89}[-A-Za-z0-9_()]$ ]] || invalid "resource-group must be a resource group name (letters, digits, - _ . ( ), up to 90)."
[[ "$SUB" =~ ^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$ ]] || invalid "subscription must be a subscription id (GUID)."
if [ -n "$TARBALL" ] && [ ! -f "$TARBALL" ]; then invalid "release-tarball does not exist."; fi
if [ "$DRY" -eq 0 ] && [ -z "$TARBALL" ]; then invalid "release-tarball (wrenchwell-images-<version>.tar) is required for a deployment."; fi

if [ "${#PROBLEMS[@]}" -gt 0 ]; then for m in "${PROBLEMS[@]}"; do echo "INVALID: $m"; done; exit 2; fi

PREFIX=$(val prefix); LOCATION=$(val location); HOST=$(val host); TAG=$(val tag); MODE=$(val mode); MIN=$(val min); MAX=$(val max)
TAR_TEXT="${TARBALL:-<release tarball>}"
COMMON="--resource-group $RG --template-file deploy/azure/main.bicep --parameters @$PARAMS --parameters @<temporary secure parameter file: four passwords $SECRET_SHOWN>"

# ------------------------------------------------------------------ dry run: the plan only
if [ "$DRY" -eq 1 ]; then
  if [ -z "$BICEP" ]; then BICEP=$(command -v bicep || true); fi
  if [ -n "$BICEP" ] && [ -x "$BICEP" ]; then
    OUT=$(mktemp)
    if "$BICEP" build "$HERE/main.bicep" --outfile "$OUT" >/dev/null 2>&1; then echo "CHECK: bicep build deploy/azure/main.bicep: ok"; rm -f -- "$OUT"
    else rm -f -- "$OUT"; echo "INVALID: the template does not build (bicep build)."; exit 2; fi
  else echo "CHECK: bicep CLI not found; the template is built by az during a real deployment."; fi
  echo "Inputs are valid. Resource group $RG, region $LOCATION, prefix $PREFIX, PostgreSQL mode $MODE, API copies $MIN to $MAX."
  plan "az account show --subscription $SUB (you sign in yourself beforehand: az login; this script never signs in)"
  plan "az group create --name $RG --location $LOCATION --subscription $SUB   (an empty resource group; created before the first yes)"
  plan "generate four database passwords (32 letters and digits each) on the first install only: $SECRET_SHOWN; a rerun or upgrade finds them in the existing Key Vault and reuses them (never rotated by this script)"
  plan "generate the Front Door edge key (X-WW-Edge-Key, edgeKey) on the first install only: $SECRET_SHOWN; reused on a rerun"
  plan "az deployment group what-if $COMMON --parameters deployApps=false   (phase 1: infrastructure and the container registry)"
  plan 'ask for an explicit "yes" before anything is created'
  plan "az deployment group create $COMMON --parameters deployApps=false   (phase 1)"
  plan "docker load -i $TAR_TEXT; az acr login --name <registry>; docker tag and docker push wrenchwell/api, worker, web:$TAG to <registry>   (images before apps)"
  plan "az deployment group what-if $COMMON --parameters deployApps=true   (phase 2: Container Apps and Front Door), then ask again"
  plan "az deployment group create $COMMON --parameters deployApps=true   (phase 2)"
  plan "az containerapp job update --name <prefix>-tools --container-name tools --args '<step>', then job start (no overrides), for bootstrap-managed --create-database, then migrate, then bootstrap-verify (each waited for)"
  plan "print the DNS records for Front Door (TXT _dnsauth, CNAME) and the bootstrap-admin command for the first administrator"
  echo "DRY RUN complete: nothing was deployed and nothing was signed in."
  exit 0
fi

# ------------------------------------------------------------------ real deployment
for c in az docker; do command -v "$c" >/dev/null 2>&1 || { echo "REFUSED: $c is not installed."; exit 3; }; done
confirm_yes() { local a; read -r -p "Type yes to $1: " a; [ "$a" = "yes" ] || { echo "REFUSED: you did not type yes; nothing more was changed."; exit 3; }; }
new_password() { LC_ALL=C tr -dc 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789' < /dev/urandom | head -c 32; }
umask 077
SECURE=$(mktemp)
trap 'rm -f -- "$SECURE"' EXIT
fail() { echo "FAILED: $1"; exit 1; }

az account show --subscription "$SUB" --query id -o tsv >/dev/null 2>&1 || { echo "REFUSED: not signed in to that subscription. Run az login and az account set first."; exit 3; }
# Gate 4 (CSE-D-3): a rerun or upgrade reuses the secrets already in this resource group's Key Vault; only a first install generates
# code review (CR2-2): a failed read never becomes a new password. The vault lookup and the list of secret names must succeed; a listed
# secret must be read; only a secret that is not in the vault is generated. A rerun needs Key Vault Secrets Officer on the vault.
VAULT=$(az keyvault list --resource-group "$RG" --subscription "$SUB" --query '[0].name' -o tsv) || fail "could not look up the Key Vault in $RG"
VAULT=$(printf '%s' "$VAULT" | tr -d '\r')
NAMES=""
if [ -n "$VAULT" ]; then
  NAMES=$(az keyvault secret list --vault-name "$VAULT" --query '[].name' -o tsv) || fail "could not list the secrets in Key Vault $VAULT (a rerun needs the Key Vault Secrets Officer role on it: docs/install/azure.md)"
  NAMES=$(printf '%s' "$NAMES" | tr -d '\r')
fi
secret_or_new() {
  # called only in an assignment (below): exit ends that read alone and the assignment's || fail stops the script
  if grep -qxF -- "$1" <<< "$NAMES"; then
    az keyvault secret show --vault-name "$VAULT" --name "$1" --query value -o tsv | tr -d '\r\n' || exit 1
  else
    new_password
  fi
}
PG_ADMIN=$(secret_or_new pg-admin-password) || fail "could not read Key Vault secret pg-admin-password"
OWNER_PW=$(secret_or_new ww-owner-password) || fail "could not read Key Vault secret ww-owner-password"
APP_PW=$(secret_or_new ww-app-password) || fail "could not read Key Vault secret ww-app-password"
OPERATOR_PW=$(secret_or_new ww-operator-password) || fail "could not read Key Vault secret ww-operator-password"
EDGE_KEY=$(secret_or_new edge-key) || fail "could not read Key Vault secret edge-key"
for v in "$PG_ADMIN" "$OWNER_PW" "$APP_PW" "$OPERATOR_PW" "$EDGE_KEY"; do [ -n "$v" ] || fail "a Key Vault secret read back empty"; done
[ -z "$VAULT" ] || echo "Existing Key Vault $VAULT found: listed secrets kept, missing ones generated."
printf '{"contentVersion":"1.0.0.0","parameters":{"pgAdminPassword":{"value":"%s"},"ownerPassword":{"value":"%s"},"appPassword":{"value":"%s"},"operatorPassword":{"value":"%s"},"edgeKey":{"value":"%s"}}}' \
  "$PG_ADMIN" "$OWNER_PW" "$APP_PW" "$OPERATOR_PW" "$EDGE_KEY" > "$SECURE"
unset PG_ADMIN OWNER_PW APP_PW OPERATOR_PW EDGE_KEY
P=(--resource-group "$RG" --template-file "$HERE/main.bicep" --parameters "@$PARAMS" --parameters "@$SECURE" --subscription "$SUB")

az group create --name "$RG" --location "$LOCATION" --subscription "$SUB" -o none || fail "az group create"
JOB="$PREFIX-tools"
# review fix round 2 (D): on a rerun or upgrade the tools job moves to the new image and migrates BEFORE phase 2 rolls the apps
EXISTING_JOB=$(az containerapp job list --resource-group "$RG" --subscription "$SUB" --query "[?name=='$JOB'].name" -o tsv | tr -d '\r') || fail "looking up the tools job"
az deployment group what-if "${P[@]}" --parameters deployApps=false || fail "what-if (phase 1)"
confirm_yes "create the infrastructure shown above"
INFRA=$(az deployment group create "${P[@]}" --parameters deployApps=false --query properties.outputs -o json) || fail "phase 1 deployment"
out() { printf '%s' "$1" | "$PY" -c "import json,sys; print(json.load(sys.stdin)['$2']['value'])"; }
REGISTRY=$(out "$INFRA" registryLoginServer)
az acr login --name "$(out "$INFRA" registryName)" || fail "az acr login"
docker load -i "$TARBALL" || fail "docker load"
for img in api worker web; do
  docker tag "wrenchwell/$img:$TAG" "$REGISTRY/wrenchwell/$img:$TAG" || fail "docker tag $img"
  docker push "$REGISTRY/wrenchwell/$img:$TAG" || fail "docker push $img"
done
run_tools() {
  echo "tools: $1"
  # code review (CR1-3): the tools command line is ONE --args value (the job's shell splits it), set on the stored job, then the job
  # starts with no overrides (a start override builds a new container and replaces its settings)
  az containerapp job update --name "$JOB" --resource-group "$RG" --container-name tools --args "$1" -o none || fail "tools $1 (update)"
  EXEC=$(az containerapp job start --name "$JOB" --resource-group "$RG" --query name -o tsv | tr -d '\r') || fail "tools $1"
  [ -n "$EXEC" ] || fail "tools $1: no execution name"
  echo "  started execution $EXEC; waiting for it to finish (at most $TOOLS_TIMEOUT_MIN minutes)"
  # review fix O6 (parity with AWS): the script itself waits for the execution and stops unless it Succeeded
  DEADLINE=$(( $(date +%s) + TOOLS_TIMEOUT_MIN * 60 ))
  while :; do
    STATUS=$(az containerapp job execution show --name "$JOB" --resource-group "$RG" --job-execution-name "$EXEC" --query properties.status -o tsv | tr -d '\r') || fail "reading tools execution $EXEC"
    case "$STATUS" in
      Succeeded) echo "  $EXEC Succeeded"; break ;;
      Failed|Stopped|Degraded) fail "tools $1: execution $EXEC ended $STATUS (az containerapp job logs show --name $JOB --resource-group $RG --execution $EXEC)" ;;
    esac
    [ "$(date +%s)" -lt "$DEADLINE" ] || fail "tools $1: execution $EXEC still $STATUS after $TOOLS_TIMEOUT_MIN minutes (--tools-timeout-minutes)"
    sleep 15
  done
}
run_tools_steps() {
  run_tools "bootstrap-managed --create-database"
  run_tools migrate
  run_tools bootstrap-verify
}
if [ -n "$EXISTING_JOB" ]; then
  echo "The tools job exists (rerun or upgrade): it moves to the new image and migrates before the apps roll."
  az containerapp job update --name "$JOB" --resource-group "$RG" --container-name tools --image "$REGISTRY/wrenchwell/api:$TAG" -o none || fail "tools job image update"
  run_tools_steps
fi
az deployment group what-if "${P[@]}" --parameters deployApps=true || fail "what-if (phase 2)"
confirm_yes "create or update the apps and Front Door shown above"
APPS=$(az deployment group create "${P[@]}" --parameters deployApps=true --query properties.outputs -o json) || fail "phase 2 deployment"
[ "$(out "$APPS" toolsJobName)" = "$JOB" ] || fail "the tools job is not named $JOB"
[ -n "$EXISTING_JOB" ] || run_tools_steps
echo
echo "Installed. Next (docs/install/azure.md steps 6 and 7):"
echo "  DNS: TXT _dnsauth.$HOST = $(out "$APPS" domainValidationToken)   and   CNAME $HOST -> $(out "$APPS" frontDoorEndpoint)"
echo "  First administrator: az containerapp job update --name $JOB --resource-group $RG --container-name tools --args \"bootstrap-admin --org <code> --org-name '<name>' --time-zone <zone> --email <you> --link-file /data/keys/first-admin-link.txt\""
echo "    then: az containerapp job start --name $JOB --resource-group $RG   (then download the link from the key share and delete it at once: docs/install/azure.md section 4)"
echo "    then: az containerapp job update --name $JOB --resource-group $RG --container-name tools --args bootstrap-verify"
