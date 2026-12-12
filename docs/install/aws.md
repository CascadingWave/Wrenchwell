# Installing Wrenchwell on AWS

**For:** an adopter who installs Wrenchwell in their own AWS account. **Run 18 (roadmap E1, workstream E).** The kit is `deploy/aws` (Terraform, `install.ps1` and `install.sh`). **It was proven by `terraform fmt`, `terraform validate` (without a backend), `tflint` and dry runs with FAKE inputs only; it has never been applied by the project** (docs/install/kit-verification.md lists what is still owed to a live deployment). No price is given here: see section 9 for where to look.

## 1. What gets created

| Piece | AWS service | Notes |
|---|---|---|
| Entry | Application Load Balancer | the only public entry; HTTP redirects to HTTPS; TLS 1.2+ policy with an ACM certificate for your host name; `/api/*` to the API, the rest to the web app |
| Web | ECS Fargate service `<prefix>-web` (Caddy, edge mode) | serves the web build; 2 tasks |
| API | ECS Fargate service `<prefix>-api` | 1 to `api_max_count` tasks (CPU target tracking; docs/install/scaling.md) |
| Worker | ECS Fargate service `<prefix>-worker` | exactly one task |
| Tools | ECS task definition `<prefix>-tools` | bootstrap-managed, migrate, bootstrap-verify, bootstrap-admin, files-archive, backup-put ... run on demand |
| Database | Amazon RDS for PostgreSQL 18 | private subnets, encrypted, TLS forced (`rds.force_ssl`) and verified (VerifyFull with the region's RDS certificate bundle); the administrator password is managed by RDS in Secrets Manager; or the EC2 fallback (section 8) |
| Secrets | Secrets Manager | the three product role passwords (and the fallback's PostgreSQL password), put by the script; written into each task as files under /run/ww by a small start wrapper, never task-definition environment values |
| Files and backups | S3 buckets `<prefix>-files-*` and `<prefix>-backups-*` | versioning, encryption, no public access, TLS-only bucket policy; Storage:Provider S3 with the task role (docs/install/storage.md) |
| Key ring | EFS file system with one access point | shared by every task, encrypted at rest and in transit, IAM-authorized |
| Images | ECR repositories | immutable tags, scan on push; the script pushes the release images |
| Network | one VPC over two zones | public subnets for the load balancer only; private subnets without an internet route; VPC endpoints for ECR, Secrets Manager, CloudWatch Logs, Systems Manager and S3 |
| Logs | CloudWatch Logs `/<prefix>/<app>` | 30 days by default; the product never logs secrets |

## 2. Prerequisites
- An AWS account where you may create VPCs, IAM roles, ECS, RDS, EFS, S3, ECR, ACM, Secrets Manager and load balancers (an administrator-level role for the install).
- **The AWS CLI v2**, signed in by you (for example `aws sso login --profile <p>` and `AWS_PROFILE=<p>`); the script checks the account id you give and never signs in.
- **Terraform** 1.6 or later (the kit was checked with 1.17.3 and the AWS provider 6.75.0), **Docker**, the release tarball `wrenchwell-images-<version>.tar`.
- PowerShell 5.1 or later (`install.ps1`) or bash with python3 and curl (`install.sh`).
- A DNS name you control for users (for example `cmms.example.com`).
- **PostgreSQL 18.6 or later on RDS.** The "Release calendars for Amazon RDS for PostgreSQL" page (docs.aws.amazon.com/AmazonRDS/latest/PostgreSQLReleaseNotes/postgresql-release-calendar.html) lists minor version 18.6 (community release August 13, 2026; RDS release August 25, 2026; end of standard support "September 2027", approximate) and 18.7 (RDS release November 26, 2026); major version 18 has standard support until 28 February 2031. The page states no regional limits. **Status: documentation read on 2026-12-08, not verified by deployment.** Check your region with `aws rds describe-db-engine-versions --engine postgres --engine-version 18.6 --region <region>`. If it is not offered, use the fallback: `postgres_mode` = `ec2` (section 8). Both clouds side by side: [managed-postgres-versions.md](managed-postgres-versions.md). A later 18.x (`postgres_engine_version`) works too; RDS applies minor upgrades in the maintenance window (`auto_minor_version_upgrade`).

## 3. Install
1. Copy `deploy/aws/terraform.tfvars.example.json` outside the repository and fill it: `name_prefix`, `region`, `public_hostname`, `image_tag`, `postgres_mode` (`rds`), `postgres_engine_version`, `db_instance_class`, `api_min_count` (1 at the first install), `api_max_count`, `default_organization`, `vpc_cidr`. Never put a password in it: the script refuses a file that names one.
2. Dry run first (nothing is called, nothing is created):
   `.\deploy\aws\install.ps1 -VarFile <file> -AccountId <12 digits> -WhatIf`
   or `bash deploy/aws/install.sh --var-file <file> --account-id <12 digits> --dry-run`.
3. Install: the same command without the dry-run switch, plus `-ReleaseTarball <tar>` / `--release-tarball <tar>`. The script:
   checks you are signed in to that account; runs `terraform init` and the **plan** of phase 1 (network, registries, database,
   buckets, EFS, empty secrets, the certificate request) and asks you to type **yes**; applies it; generates the passwords and puts
   them into Secrets Manager from a private temporary file (never shown, never a Terraform variable, so never in the plan or state);
   puts the region's public RDS certificate bundle into its secret; loads and pushes the images to ECR; prints the ACM validation
   CNAME records and waits for your yes; shows the plan of phase 2 (services, HTTPS listener, tools task) and asks again; applies it;
   runs the tools task: `bootstrap-managed --create-database` (roles without a superuser, docs/install/database-bootstrap.md),
   `migrate`, `bootstrap-verify` (every line must say PASS), each waited for with its exit code checked.
4. Non-interactive runs are refused unless they are dry runs.
5. **Terraform state.** By default the state is `deploy/aws/terraform.tfstate` on your machine (git-ignored). It holds resource ids and ARNs, no password. Move it to an S3 backend with locking for a team (add a `backend "s3"` block to `versions.tf` and run `terraform init -migrate-state`) and keep it private.

## 4. DNS, first start and first administrator
5. Point your host name at the load balancer: a CNAME to `load_balancer_dns_name` (printed), or a Route 53 alias record.
6. Check: `https://<your host>/healthz` answers `{"status":"healthy"}`; the About page later names the storage provider "S3 object storage".
7. **First administrator** (once): run the tools task (the same `aws ecs run-task` the script used, see `tools_command_prefix` in `terraform output`) with
   `bootstrap-admin --org <code> --org-name <name> --time-zone <zone> --email <you> --link-file /data/keys/first-admin-link.txt`.
   The invitation link is written to the key ring file system. **Never print it from a task** (`cat` in a task writes it into CloudWatch Logs, readable by anyone with log access for 30 days). The kit has no safe hand-back for it on AWS yet (known issue, Gate 4 CSE-F-1): until one exists, mount the file system (through its access point, with TLS) from a short-lived, locked-down instance in the private subnet reached by Session Manager, read the file, delete it and terminate the instance. The link expires after the time bootstrap-admin printed. It is a one-time credential.

## 5. Backup and restore
- **Database:** RDS automated backups (`db_backup_retention_days`, default 14) and point-in-time restore are the primary database backup; deletion protection is on and a final snapshot is taken on deletion. A restore creates a new instance: restore it, then set the new address (a Terraform change of the database host) and redeploy.
- **Stored files:** S3 versioning keeps previous versions. For a portable copy run the tools task `files-archive --out <path>` and `backup-put --from <folder>` (docs/install/storage.md section 4); restore with `backup-get` and `files-restore`.
- **The key ring:** EFS automatic backups are on (AWS Backup). Without it stored secrets (mail and sign-in provider settings) cannot be read.
- Rehearse a restore before going live (docs/runbooks/restore.md describes the checks).

## 6. Upgrade and rollback
- **Upgrade:** set the new `image_tag` and run the install script again with the new release tarball. The script reads the Terraform state first (an unreadable state stops it; review fix O1). When the services already exist it follows the **safe order** (review fix round 2): the passwords already in Secrets Manager are **kept** (the script never rotates them; Gate 4, CSE-E-2); the new images are pushed first (tags are immutable: a new tag per release); then only the tools task definition moves to the new image (`terraform apply -target`, the services keep running the old image) and the tools task runs `bootstrap-managed`, `migrate` and `bootstrap-verify`; only then does the script plan and apply the change that rolls the services to the new image (read that plan: it shows the task definition change and any other change of this release). No new application code runs against an older schema, and the services, the HTTPS listener, the certificate validation and the EC2 fallback database are never planned away. Migrations are additive (docs/runbooks/upgrade.md). With the EC2 fallback the instance and its data volume are never replaced by a rerun (lifecycle protection, Gate 4, CSE-E-1).
- **Rollback:** set `image_tag` back and apply phase 2 again. A database migrated forward is not migrated back: restore the snapshot or point in time taken before the upgrade if the old release must run on old data.
- ECS keeps the previous task definition revisions.

## 7. Scaling
API tasks scale between `api_min_count` and `api_max_count` on CPU; the request limits are set per task from the intended totals (`auth_requests_total`, `anonymous_requests_total`; docs/install/scaling.md 3.3). The API trusts `X-Forwarded-For` only from the VPC range, one hop (the load balancer). The Worker stays one task. A bigger database: change `db_instance_class` (and `db_multi_az` for a standby) and apply.

## 8. PostgreSQL on EC2 (fallback, `postgres_mode` = `ec2`)
Use it only when RDS does not offer PostgreSQL 18.6 or later to you. A private Amazon Linux 2023 instance (no public IP, no SSH key; maintenance through Systems Manager Session Manager) runs `postgres:18.6` from the kit's own ECR repository (the script pushes it) with its data on an encrypted EBS volume; it reads its password from Secrets Manager with its own role at boot. **You** then own the operating system patches, the PostgreSQL minor upgrades and the database backups, and TLS between the tasks and the instance is not verified (traffic stays inside the VPC). The tools task still runs `bootstrap-managed` (it works with a superuser too).

## 9. Cost drivers (no prices here)
The main drivers are: the RDS instance class, Multi-AZ (doubles the instance), storage and backup retention; Fargate vCPU and memory hours (API tasks above one, the always-on Worker and two web tasks); the load balancer (hours and capacity units); the VPC interface endpoints (hours per endpoint per zone, and data); S3 storage including kept versions and the backups bucket; EFS storage; CloudWatch Logs ingestion and retention; ECR storage; Secrets Manager secrets. Use the AWS Pricing Calculator (calculator.aws) and Cost Explorer for your region and currency; prices change and are not repeated here.

## 10. Troubleshooting
| Symptom | Look at |
|---|---|
| The script says INVALID | each line names the variable; fix the variables file |
| REFUSED: not signed in to account | sign in (`aws sso login`) and check `aws sts get-caller-identity` |
| Phase 2 waits on the certificate | the ACM validation CNAME records (section 3); `aws acm describe-certificate` |
| Tasks stop at start: "ResourceInitializationError" | the VPC endpoints and the execution role's access to the secrets and ECR |
| The API stops: "missing settings" | CloudWatch log group `/<prefix>/api`; the setting is named, never its value |
| The API cannot reach the database: TLS errors | the `rds-ca-bundle` secret holds the region's bundle; `WW_Db__SslMode` VerifyFull |
| bootstrap-verify shows FAIL | the failing line names the role or table; docs/install/database-bootstrap.md |
| Stored files cannot be read | the task role's S3 permissions; the bucket names in the task definition |
| Stored secrets cannot be read after a redeploy | the EFS key ring was replaced; restore it from its backup |
| PostgreSQL 18.6 is not offered in your region | `postgres_mode` = `ec2` (section 8) |
