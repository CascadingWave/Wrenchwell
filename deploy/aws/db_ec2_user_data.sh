#!/bin/sh
# EC2 fallback boot script (rendered by Terraform; holds no secret). Reads the PostgreSQL password from Secrets Manager with the
# instance role, mounts the data volume and runs PostgreSQL 18.6 from the kit's ECR repository.
# shellcheck disable=SC2154  # region, secret_arn, registry, image, volume_id and volume_id_nodash are Terraform templatefile variables
set -eu
dnf install -y docker
systemctl enable --now docker
# code review (CR2-1): the data volume is attached by Terraform after the instance runs, so wait for it (by its volume id; at most 10
# minutes) and never format anything that is not that block device
DEV=""
i=0
while [ "$i" -lt 120 ]; do
  for d in "/dev/disk/by-id/nvme-Amazon_Elastic_Block_Store_${volume_id_nodash}" /dev/sdf; do
    if [ -b "$d" ]; then DEV=$(readlink -f "$d"); break 2; fi
  done
  i=$((i + 1))
  sleep 5
done
[ -n "$DEV" ] && [ -b "$DEV" ] || { echo "the data volume ${volume_id} was not attached within 10 minutes; PostgreSQL not started" >&2; exit 1; }
if ! blkid "$DEV" >/dev/null 2>&1; then mkfs.ext4 -L wwpg "$DEV"; fi
mkdir -p /var/lib/wwpg
grep -q wwpg /etc/fstab || echo 'LABEL=wwpg /var/lib/wwpg ext4 defaults,nofail 0 2' >> /etc/fstab
mount -a
install -d -m 0700 /etc/wrenchwell
umask 077
aws secretsmanager get-secret-value --region "${region}" --secret-id "${secret_arn}" --query SecretString --output text > /etc/wrenchwell/pg.pw
aws ecr get-login-password --region "${region}" | docker login --username AWS --password-stdin "${registry}"
docker rm -f wrenchwell-pg >/dev/null 2>&1 || true
docker run -d --name wrenchwell-pg --restart unless-stopped -p 5432:5432 \
  -v /var/lib/wwpg:/var/lib/postgresql -v /etc/wrenchwell/pg.pw:/run/secrets/pg.pw:ro \
  -e POSTGRES_PASSWORD_FILE=/run/secrets/pg.pw -e POSTGRES_INITDB_ARGS='--auth-host=scram-sha-256 --data-checksums' \
  "${image}"
