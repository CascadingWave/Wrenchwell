#!/usr/bin/env bash
# Install Wrenchwell on AWS (ECS Fargate, RDS for PostgreSQL 18, Secrets Manager, S3, EFS, ALB with ACM) from the release images.
# Run 18 R4 (roadmap E1); the same steps as install.ps1 and the same behaviour as deploy/azure/install.sh. Reads a variables file
# (terraform.tfvars.example.json is the template), checks every input, shows the Terraform plan and applies ONLY after you type "yes".
# You sign in yourself first (for example aws sso login); this script never signs in, never asks for a password and never prints one:
# the database passwords are generated here and put into Secrets Manager from a file readable only by you (deleted at the end); they
# are never Terraform variables, so they are never in the plan or the state.
# --dry-run checks the inputs and prints every planned step ("PLAN: ...") without calling AWS, Terraform or Docker.
# Exit codes: 0 done, 2 invalid input, 3 refused, 1 a step failed. Needs bash and python3.
set -euo pipefail

usage() {
  cat <<'EOF'
Usage: deploy/aws/install.sh --var-file <json> --account-id <12 digits> [--release-tarball <file>] [--dry-run] [--non-interactive]
                             [--tools-timeout-minutes <1-720, default 60>]
EOF
}

VARS=""; ACCOUNT=""; TARBALL=""; DRY=0; NONINTERACTIVE=0; TOOLS_TIMEOUT_MIN=60
while [ $# -gt 0 ]; do
  case "$1" in
    --var-file) VARS="${2:-}"; shift 2 ;;
    --account-id) ACCOUNT="${2:-}"; shift 2 ;;
    --release-tarball) TARBALL="${2:-}"; shift 2 ;;
    --dry-run) DRY=1; shift ;;
    --non-interactive) NONINTERACTIVE=1; shift ;;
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
case "$TOOLS_TIMEOUT_MIN" in ""|*[!0-9]*) PROBLEMS+=("--tools-timeout-minutes must be a whole number from 1 to 720") ;; *) [ "$TOOLS_TIMEOUT_MIN" -ge 1 ] && [ "$TOOLS_TIMEOUT_MIN" -le 720 ] || PROBLEMS+=("--tools-timeout-minutes must be a whole number from 1 to 720") ;; esac
invalid() { PROBLEMS+=("$1"); }
plan() { echo "PLAN: $1"; }

# ------------------------------------------------------------------ inputs
if [ "$NONINTERACTIVE" -eq 1 ] && [ "$DRY" -eq 0 ]; then echo 'REFUSED: a deployment needs an interactive "yes"; run without --non-interactive, or add --dry-run for a dry run.'; exit 3; fi
if [ -z "$PY" ]; then echo "REFUSED: python3 is needed to read the variables file."; exit 3; fi
CHECKED=""
if [ -z "$VARS" ]; then invalid "var-file is required (copy deploy/aws/terraform.tfvars.example.json and fill it)."
elif [ ! -f "$VARS" ]; then invalid "var-file does not exist."
else
  if ! CHECKED=$("$PY" - "$VARS" <<'PYEOF'
import json, re, sys
try:
    v = json.load(open(sys.argv[1], encoding='utf-8'))
except Exception:
    print('INVALID: var-file is not valid JSON.'); sys.exit(0)
if not isinstance(v, dict):
    print('INVALID: var-file is not a JSON object of variables.'); sys.exit(0)
out = []
for n in v:
    if re.search(r'(?i)password|secret|token|credential|connection_?string|access_?key|private_?key', n):
        out.append(f'INVALID: {n} must not be in a variables file: the script generates the passwords and puts them only into Secrets Manager.')
prefix, region, host, tag = str(v.get('name_prefix', '')), str(v.get('region', '')), str(v.get('public_hostname', '')), str(v.get('image_tag', ''))
mode, mn, mx, ver = v.get('postgres_mode', 'rds'), v.get('api_min_count', 1), v.get('api_max_count', 3), str(v.get('postgres_engine_version', '18.6'))
if not re.fullmatch(r'[a-z][a-z0-9-]{2,11}', prefix): out.append('INVALID: name_prefix must be 3 to 12 lower-case letters, digits or hyphens, starting with a letter.')
if not re.fullmatch(r'[a-z]{2}(-gov)?-[a-z]+-\d', region): out.append('INVALID: region must be an AWS region such as us-east-1.')
if not (4 <= len(host) <= 253 and re.fullmatch(r'([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}', host)): out.append('INVALID: public_hostname must be a lower-case DNS host name such as cmms.example.com.')
if not re.fullmatch(r'[0-9A-Za-z][0-9A-Za-z._-]{0,63}', tag) or re.fullmatch(r'(?i)latest', tag): out.append('INVALID: image_tag must be the release tag (never latest).')
if mode not in ('rds', 'ec2'): out.append('INVALID: postgres_mode must be rds or ec2.')
if not ver.startswith('18.'): out.append('INVALID: postgres_engine_version must be a PostgreSQL 18 version (18.6 or later).')
if not (type(mn) is int and type(mx) is int and 1 <= mn <= mx <= 10): out.append('INVALID: api_min_count and api_max_count must be whole numbers with 1 <= api_min_count <= api_max_count <= 10.')
out += [f'VALUE prefix={prefix}', f'VALUE region={region}', f'VALUE host={host}', f'VALUE tag={tag}', f'VALUE mode={mode}', f'VALUE min={mn}', f'VALUE max={mx}']
print('\n'.join(out))
PYEOF
  ); then invalid "var-file could not be read."; fi
  while IFS= read -r line; do case "$line" in INVALID:\ *) invalid "${line#INVALID: }" ;; esac; done <<< "$CHECKED"
fi
val() { printf '%s\n' "$CHECKED" | sed -n "s/^VALUE $1=//p" | head -n 1; }
[[ "$ACCOUNT" =~ ^[0-9]{12}$ ]] || invalid "account-id must be the 12-digit AWS account id the deployment is for."
if [ -n "$TARBALL" ] && [ ! -f "$TARBALL" ]; then invalid "release-tarball does not exist."; fi
if [ "$DRY" -eq 0 ] && [ -z "$TARBALL" ]; then invalid "release-tarball (wrenchwell-images-<version>.tar) is required for a deployment."; fi
if [ "${#PROBLEMS[@]}" -gt 0 ]; then for m in "${PROBLEMS[@]}"; do echo "INVALID: $m"; done; exit 2; fi

PREFIX=$(val prefix); REGION=$(val region); HOST=$(val host); TAG=$(val tag); MODE=$(val mode); MIN=$(val min); MAX=$(val max)
TAR_TEXT="${TARBALL:-<release tarball>}"
IMAGES="api, worker and web"; PGNAME=""
if [ "$MODE" = "ec2" ]; then IMAGES="api, worker, web and postgres:18.6"; PGNAME=", pg-admin-password"; fi

# ------------------------------------------------------------------ dry run: the plan only
if [ "$DRY" -eq 1 ]; then
  echo "Inputs are valid. Account $ACCOUNT, region $REGION, prefix $PREFIX, PostgreSQL mode $MODE, API copies $MIN to $MAX."
  plan "aws sts get-caller-identity (must be account $ACCOUNT; you sign in yourself beforehand; this script never signs in)"
  plan "terraform -chdir=deploy/aws init"
  plan "terraform -chdir=deploy/aws plan -var-file=$VARS -var enable_apps=false   (phase 1: infrastructure, registries, empty secrets, certificate)"
  plan 'ask for an explicit "yes" before anything is created, then terraform -chdir=deploy/aws apply of that plan (enable_apps=false, phase 1)'
  plan "generate the database passwords on the first install only (32 letters and digits each): $SECRET_SHOWN; a rerun or upgrade finds them stored and reuses them (never rotated by this script); aws secretsmanager put-secret-value --secret-id $PREFIX/ww-owner-password, ww-app-password, ww-operator-password$PGNAME --secret-string file://<temporary file readable only by you>"
  plan "put the region's public RDS certificate bundle into $PREFIX/rds-ca-bundle (TLS VerifyFull)"
  plan "docker load -i $TAR_TEXT; aws ecr get-login-password | docker login; docker tag and docker push the release images ($IMAGES) to the kit's ECR repositories   (images before services)"
  plan "print the ACM validation CNAME records; add them and type yes when they exist"
  plan "terraform -chdir=deploy/aws plan -var-file=$VARS -var enable_apps=true   (phase 2: ECS services, HTTPS listener, tools task); ask again, then terraform -chdir=deploy/aws apply of that plan (enable_apps=true)"
  plan "aws ecs run-task (tools) bootstrap-managed --create-database: the roles without a superuser (waited for; exit code must be 0)"
  plan "aws ecs run-task (tools) migrate (waited for; exit code must be 0)"
  plan "aws ecs run-task (tools) bootstrap-verify: every line PASS (waited for; exit code must be 0)"
  plan "print the DNS record of your host name (CNAME to the load balancer) and the bootstrap-admin command for the first administrator"
  echo "DRY RUN complete: nothing was deployed and nothing was signed in."
  exit 0
fi

# ------------------------------------------------------------------ real deployment
for c in aws terraform docker; do command -v "$c" >/dev/null 2>&1 || { echo "REFUSED: $c is not installed."; exit 3; }; done
confirm_yes() { local a; read -r -p "Type yes to $1: " a; [ "$a" = "yes" ] || { echo "REFUSED: you did not type yes; nothing more was changed."; exit 3; }; }
new_password() { LC_ALL=C tr -dc 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789' < /dev/urandom | head -c 32; }
fail() { echo "FAILED: $1"; exit 1; }
umask 077
TMP=$(mktemp -d)
trap 'rm -rf -- "$TMP"' EXIT
TF=(terraform "-chdir=$HERE")
VARS_ABS="$(cd "$(dirname "$VARS")" && pwd)/$(basename "$VARS")"
out() { "${TF[@]}" output -json | "$PY" -c "import json,sys; o=json.load(sys.stdin); v=o['$1']['value']; k='${2:-}'; v=v[k] if k else v; print(','.join(v) if isinstance(v,list) else v)"; }

[ "$(aws sts get-caller-identity --query Account --output text 2>/dev/null || true)" = "$ACCOUNT" ] || { echo "REFUSED: not signed in to account $ACCOUNT. Sign in first (for example aws sso login)."; exit 3; }
"${TF[@]}" init -input=false || fail "terraform init"
# review fix O1: a rerun or upgrade never plans the apps away. When the Terraform state already holds the ECS services, phase 1 keeps
# them (enable_apps=true); a state that cannot be read stops the script (it never guesses "first install")
STATE_JSON=$("${TF[@]}" show -json) || fail "terraform show (reading the current state)"
APPS_EXIST=$(printf '%s' "$STATE_JSON" | "$PY" -c "import json,sys; r=(json.load(sys.stdin).get('values') or {}).get('root_module') or {}; print('true' if any(x.get('type')=='aws_ecs_service' for x in r.get('resources',[])) else 'false')") || fail "reading the current state"
if [ "$APPS_EXIST" = "true" ]; then
  # review fix round 2 (D): on a rerun or upgrade the services must not roll to the new image before the database is migrated: the
  # images are pushed first, the tools task alone moves to the new image and migrates, and only then the services roll (below)
  echo "The services already exist (rerun or upgrade): images first, then migrate with the new tools image, then the services."
else
  "${TF[@]}" plan -input=false "-var-file=$VARS_ABS" -var enable_apps=false "-out=$TMP/phase1.plan" || fail "terraform plan (phase 1)"
  confirm_yes "create the infrastructure in the plan above"
  "${TF[@]}" apply -input=false "$TMP/phase1.plan" || fail "terraform apply (phase 1)"
fi
NAMES="ww-owner-password ww-app-password ww-operator-password"; [ "$MODE" = "ec2" ] && NAMES="$NAMES pg-admin-password"
for n in $NAMES; do
  # Gate 4 (CSE-E-2): a password already stored is kept (a rerun or upgrade never rotates it; the database roles hold it)
  # scope 0 fix (F2033): only "no value yet" (ResourceNotFoundException) generates a password; any other error stops the script
  if aws secretsmanager get-secret-value --region "$REGION" --secret-id "$(out secret_ids "$n")" --query VersionId --output text >/dev/null 2>"$TMP/secret.err"; then
    echo "  $n is already stored: kept"; continue
  fi
  grep -q 'ResourceNotFoundException' "$TMP/secret.err" || fail "could not read whether $n is stored (not ResourceNotFoundException; nothing was changed): $(head -c 300 "$TMP/secret.err" | tr -d '\r')"
  new_password > "$TMP/$n"
  aws secretsmanager put-secret-value --region "$REGION" --secret-id "$(out secret_ids "$n")" --secret-string "file://$TMP/$n" --output text --query VersionId >/dev/null || fail "put-secret-value $n"
  rm -f -- "$TMP/$n"
done
curl -fsS -o "$TMP/rds-ca.pem" "https://truststore.pki.rds.amazonaws.com/$REGION/$REGION-bundle.pem" || fail "download of the RDS certificate bundle"
aws secretsmanager put-secret-value --region "$REGION" --secret-id "$(out secret_ids rds-ca-bundle)" --secret-string "file://$TMP/rds-ca.pem" --output text --query VersionId >/dev/null || fail "put-secret-value rds-ca-bundle"
API_REPO=$(out ecr_repositories api); REGISTRY="${API_REPO%%/*}"
aws ecr get-login-password --region "$REGION" | docker login --username AWS --password-stdin "$REGISTRY" || fail "docker login"
docker load -i "$TARBALL" || fail "docker load"
for img in api worker web; do
  docker tag "wrenchwell/$img:$TAG" "$(out ecr_repositories "$img"):$TAG" || fail "docker tag $img"
  docker push "$(out ecr_repositories "$img"):$TAG" || fail "docker push $img"
done
# Gate 4 (CSE-E-3): the fallback instance is arm64 (Graviton); the tag is immutable, so an image already pushed is kept
if [ "$MODE" = "ec2" ] && ! aws ecr describe-images --region "$REGION" --repository-name "$PREFIX/postgres" --image-ids imageTag=18.6 >/dev/null 2>&1; then
  docker pull --platform linux/arm64 postgres:18.6 || fail "docker pull postgres:18.6"
  docker tag postgres:18.6 "$(out ecr_repositories postgres):18.6" || fail "docker tag postgres"
  docker push "$(out ecr_repositories postgres):18.6" || fail "docker push postgres"
fi
run_tools_steps() {
CLUSTER=$(out cluster_name); TASKDEF="$PREFIX-tools" # the family: its newest revision (the image just applied)
NET="awsvpcConfiguration={subnets=[$(out private_subnet_ids)],securityGroups=[$(out app_security_group_id)],assignPublicIp=DISABLED}"
for step in "bootstrap-managed --create-database" migrate bootstrap-verify; do
  echo "tools: $step"
  "${TF[@]}" output -json tools_command_prefix | "$PY" -c "import json,sys; print(json.dumps({'containerOverrides':[{'name':'tools','command':json.load(sys.stdin)+sys.argv[1].split()}]}))" "$step" > "$TMP/overrides.json"
  TASK=$(aws ecs run-task --region "$REGION" --cluster "$CLUSTER" --task-definition "$TASKDEF" --launch-type FARGATE --network-configuration "$NET" --overrides "file://$TMP/overrides.json" --query 'tasks[0].taskArn' --output text) || fail "tools $step did not start"
  # review fix O9a: aws ecs wait gives up after about 10 minutes; a migration can run longer, so poll until STOPPED with its own limit
  DEADLINE=$(( $(date +%s) + TOOLS_TIMEOUT_MIN * 60 ))
  while :; do
    STATUS=$(aws ecs describe-tasks --region "$REGION" --cluster "$CLUSTER" --tasks "$TASK" --query 'tasks[0].lastStatus' --output text) || fail "describe-tasks for tools $step"
    [ "$STATUS" = "STOPPED" ] && break
    [ "$(date +%s)" -lt "$DEADLINE" ] || fail "tools $step still $STATUS after $TOOLS_TIMEOUT_MIN minutes (--tools-timeout-minutes; the task keeps running: see CloudWatch /$PREFIX/tools)"
    sleep 15
  done
  CODE=$(aws ecs describe-tasks --region "$REGION" --cluster "$CLUSTER" --tasks "$TASK" --query 'tasks[0].containers[0].exitCode' --output text)
  [ "$CODE" = "0" ] || fail "tools $step ended with exit code $CODE (CloudWatch log group /$PREFIX/tools)"
done
}
if [ "$APPS_EXIST" = "true" ]; then
  "${TF[@]}" plan -input=false "-var-file=$VARS_ABS" -var enable_apps=true '-target=aws_ecs_task_definition.app["tools"]' "-out=$TMP/tools.plan" || fail "terraform plan (tools task definition)"
  confirm_yes "move the tools task to the new image in the plan above (the services keep running the old one)"
  "${TF[@]}" apply -input=false "$TMP/tools.plan" || fail "terraform apply (tools task definition)"
  run_tools_steps
  "${TF[@]}" plan -input=false "-var-file=$VARS_ABS" -var enable_apps=true "-out=$TMP/phase2.plan" || fail "terraform plan (services)"
  confirm_yes "roll the services to the new image in the plan above (the database is migrated)"
  "${TF[@]}" apply -input=false "$TMP/phase2.plan" || fail "terraform apply (services)"
else
  echo "Add these DNS records so ACM can issue the certificate:"
  "${TF[@]}" output -json certificate_validation_records | "$PY" -c "import json,sys; [print(f\"  {r['type']} {r['name']} -> {r['value']}\") for r in json.load(sys.stdin)]"
  confirm_yes "continue (the records exist and the certificate shows Issued, or will shortly)"
  "${TF[@]}" plan -input=false "-var-file=$VARS_ABS" -var enable_apps=true "-out=$TMP/phase2.plan" || fail "terraform plan (phase 2)"
  confirm_yes "create the services in the plan above"
  "${TF[@]}" apply -input=false "$TMP/phase2.plan" || fail "terraform apply (phase 2)"
  run_tools_steps
fi
echo
echo "Installed. Next (docs/install/aws.md section 4):"
echo "  DNS: CNAME $HOST -> $(out load_balancer_dns_name)"
echo "  First administrator: run the tools task with bootstrap-admin --org <code> --org-name <name> --time-zone <zone> --email <you> --link-file /data/keys/first-admin-link.txt (aws.md section 4)"
