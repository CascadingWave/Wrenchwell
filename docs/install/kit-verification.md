# Cloud install kit: verification record (Run 18)

**What this is.** Every template and script of the cloud kits (`deploy/azure`, `deploy/aws`) with the check that proves it, the tool and version, the result and the date. **No cloud account was used:** no sign-in to Azure or AWS, no `az login`, no `aws configure`, no key, no token, no spend; no command reached a cloud API with credentials. Everything below is a build, a lint, a local behaviour test or a dry run with FAKE inputs. The lists "Not provable without a live account" say plainly what a real deployment must still prove (live-proof owed: it needs Owner's approval and a real subscription or account).

Tools were downloaded from their public releases without sign-in into a folder outside the repository (%LOCALAPPDATA%\ww-run18-tools, decision F1957); they are not part of the product.

| Tool | Version | Source | Integrity |
|---|---|---|---|
| Bicep CLI | 0.49.2 (b34271ac51) | github.com/Azure/bicep releases, bicep-win-x64.exe | release asset over HTTPS |
| ShellCheck | 0.12.0 | github.com/koalaman/shellcheck releases | release asset over HTTPS |
| Caddy | 2.11.9 | github.com/caddyserver/caddy releases, windows_amd64 zip | SHA-512 equals the release checksums file |
| PSScriptAnalyzer | 1.25.0 | PowerShell Gallery package (no sign-in) | package as published |
| Terraform | 1.17.3 | releases.hashicorp.com, windows_amd64 zip | SHA-256 equals the release SHA256SUMS |
| hashicorp/aws provider | 6.75.0 | registry.terraform.io (downloaded by `terraform init -backend=false`, no credentials) | hashes pinned in deploy/aws/.terraform.lock.hcl |
| TFLint | 0.66.0 (bundled terraform ruleset, recommended preset) | github.com/terraform-linters/tflint releases | SHA-256 equals the release checksums file |

## Azure kit (`deploy/azure`), Run 18 R3, 2026-12-08

| # | What | Command | Result |
|---|---|---|---|
| A1 | Templates build | `bicep build deploy/azure/main.bicep` (Bicep 0.49.2; main plus 10 modules) | exit 0, no warning, ARM JSON produced |
| A2 | Template lint | `bicep lint deploy/azure/main.bicep` (default linter rules) | exit 0, no finding (the one finding on the first draft, a hard-coded Key Vault host, was fixed with `environment()`) |
| A3 | PowerShell installer lint | `Invoke-ScriptAnalyzer -Path deploy/azure/install.ps1` (PSScriptAnalyzer 1.25.0, all severities) | 0 findings |
| A4 | bash installer lint | `shellcheck -S style deploy/azure/install.sh` (ShellCheck 0.12.0) | 0 findings |
| A5 | Dry run, PowerShell | `install.ps1 -ParametersFile main.parameters.example.json -ResourceGroup rg-fake-wrenchwell -SubscriptionId 00000000-0000-0000-0000-000000000000 -WhatIf` | exit 0; inputs valid; template build ok; 11 PLAN lines (two phases, what-if before each create, images before apps, tools job steps); passwords shown only as `<generated, not shown>`; "DRY RUN complete: nothing was deployed and nothing was signed in." |
| A6 | Dry run, bash | `install.sh --parameters-file ... --resource-group rg-fake-wrenchwell --subscription 00000000-... --dry-run` | same result as A5 |
| A7 | Refusals | non-interactive without dry run | exit 3 REFUSED (both scripts); a parameter file holding a password parameter, a bad prefix, host name or replica range: exit 2 with one INVALID line per problem |
| A8 | Script tests | `node --test scripts/ops/tests/azure-kit-r18.test.mjs` (a fake `az` first on PATH records any call) | see the round report (dev_status R3) for counts; the fake `az` is never called in a dry run |
| A9 | Kit structural checks | `Run18RoundR3KitTests` (structural test class) | see the round report |
| A10 | Web proxy edge mode | `caddy validate --config deploy/Caddyfile --adapter caddyfile` with WW_TLS_MODE edge and internal, and `caddy adapt` in files, internal and edge (Caddy 2.11.9; the web image pins 2.10.2) | "Valid configuration" for edge and internal (files needs real certificate files to validate; it adapts); the HTTPS site block is byte-identical to trunk; the packaging lint of scripts/ops/egress-scan passes (admin off, local_certs, ocsp_stapling off, no ACME) |
| A11 | Edge mode behaviour | caddy run with the Caddyfile on 8080 in edge mode against a local echo upstream (dev_scratch caddy_edge_probe.mjs) | /healthz 200 without headers; no or wrong X-Azure-FDID 403; the right one proxied 200 with HSTS; the API receives X-Forwarded-For = the X-Azure-ClientIP value, a spoofed incoming X-Forwarded-For is dropped |
| A12 | Internal mode unchanged | the same probe in internal mode on the new and the trunk Caddyfile | identical: /healthz 200, plain HTTP 308 to the public URL |
| A13 | API behind the edge | `Run18RoundR3ForwardedTests` (Web:TrustedProxies with CIDR networks, Web:ForwardLimit 2) | see the round report |
| A14 | PostgreSQL 18.6 (E1d) | documentation read on 2026-12-08: learn.microsoft.com/en-us/azure/postgresql/configure-maintain/concepts-supported-versions (updated 2026-12-07): "The current minor release is 18.6", "New servers are created with this minor version"; no regional limit stated for 18 | **documentation read on 2026-12-08, not verified by deployment**; fallback flag `postgresMode` = `vm` |

### Azure: not provable without a live account (live-proof owed)
1. The what-if and the two deployments themselves: resource provider registration, quota, API versions accepted by the region, role assignment propagation (managed identity to Key Vault, registry, storage) before first use.
2. PostgreSQL flexible server 18.6 actually offered in the chosen region and SKU; private access and DNS resolution from Container Apps; `bootstrap-managed` with the real `azure_pg_admin`-member administrator (proven only against a local restricted role, FX18-10); TLS VerifyFull against the server certificate chain in the image's trust store.
3. Container Apps: Key Vault secret references mounted as files with the user-assigned identity; the Azure Files mount of the key ring shared by several API copies; internal ingress name `<prefix>-api` reachable on port 80 from the web app; the tools job command line set with `job update --container-name tools --args` and started without overrides; probes.
4. Front Door: origin health over HTTPS to the Container Apps host, managed certificate issuance after the TXT record, the X-Azure-FDID and X-Azure-ClientIP headers as documented, HTTP to HTTPS redirect.
5. Blob storage through the managed identity (Storage:Provider AzureBlob was proven against an in-process fake, R2) and soft delete / versioning behaviour.
6. The VM fallback: cloud-init on the current Ubuntu 24.04 image, reading the password from Key Vault through the instance metadata endpoint, the data disk at LUN 0, PostgreSQL 18.6 from Docker Hub.
7. Image push to the registry and the pull by the apps; Log Analytics ingestion; costs.
8. Data Protection key ring certificate protection (C-15) is not wired in the kit (the key ring is on the Azure Files share, encrypted at rest by the platform); a certificate from Key Vault needs a product or image change (known issue, Run 18).

## AWS kit (`deploy/aws`), Run 18 R4, 2026-12-08

| # | What | Command | Result |
|---|---|---|---|
| W1 | Format | `terraform fmt -check -recursive deploy/aws` (Terraform 1.17.3) | exit 0, no file to reformat |
| W2 | Validate | `terraform init -backend=false` then `terraform validate` (TF_DATA_DIR outside the repository; provider hashicorp/aws 6.75.0 from the public registry, no credentials) | "Success! The configuration is valid." |
| W3 | Lint | `tflint` with deploy/aws/.tflint.hcl (TFLint 0.66.0, terraform ruleset recommended) | exit 0, no finding |
| W4 | PowerShell installer lint | `Invoke-ScriptAnalyzer -Path deploy/aws/install.ps1` (PSScriptAnalyzer 1.25.0, all severities) | 0 findings (two drafts findings fixed: a function verb and a ShouldProcess rule) |
| W5 | bash lint | `shellcheck -S style deploy/aws/install.sh deploy/aws/db_ec2_user_data.sh` (ShellCheck 0.12.0) | 0 findings (the boot script declares its Terraform template variables) |
| W6 | Dry run, PowerShell | `install.ps1 -VarFile terraform.tfvars.example.json -AccountId 000000000000 -WhatIf -NonInteractive` | exit 0; inputs valid; 13 PLAN lines: phase 1 plan and apply (enable_apps=false), secrets put from a private file, CA bundle, images pushed, ACM records, phase 2 plan and apply (enable_apps=true), tools bootstrap-managed, migrate, bootstrap-verify; passwords only `<generated, not shown>`; "DRY RUN complete: nothing was deployed and nothing was signed in." |
| W7 | Dry run, bash | `install.sh --var-file ... --account-id 000000000000 --dry-run --non-interactive` | same as W6 |
| W8 | Refusals | non-interactive without dry run: exit 3; bad prefix, host name, region, account id, replica range, or a variable named like a password, secret or token: exit 2 naming the input, the value never printed | as expected (script tests) |
| W9 | Script tests | `node --test scripts/ops/tests/aws-kit-r18.test.mjs` (fake aws, terraform and docker first on PATH record any call) | 24/24; no tool called in any dry run |
| W10 | Kit structural checks | `Run18RoundR4KitTests` | see the round report |
| W11 | No password in Terraform | review and structural check: no password variable, no `random_password`, no `aws_secretsmanager_secret_version`; RDS `manage_master_user_password = true` | holds; the state carries no password |
| W12 | PostgreSQL 18.6 (E1d) | documentation read on 2026-12-08: docs.aws.amazon.com/AmazonRDS/latest/PostgreSQLReleaseNotes/postgresql-release-calendar.html: 18.6 RDS release August 25, 2026 (end of standard support September 2027, approximate), 18.7 RDS release November 26, 2026, major 18 standard support to 28 February 2031; no regional statement | **documentation read on 2026-12-08, not verified by deployment**; fallback flag `postgres_mode` = `ec2` |

### AWS: not provable without a live account (live-proof owed)
1. `terraform plan` and `apply` themselves (they need credentials): service quotas, the provider's checks against the account, the order of creation and deletion, and `terraform destroy` (deletion protection is on by design).
2. RDS for PostgreSQL 18.6 offered in the chosen region and instance class; parameter group family `postgres18`; `bootstrap-managed` with the real `rds_superuser`-member administrator (proven only against a local restricted role, FX18-10); TLS VerifyFull with the region bundle from the `rds-ca-bundle` secret.
3. ECS Fargate: secrets injected from Secrets Manager (including the JSON key `password` of the RDS-managed secret), the start wrapper writing them as files on a read-only root file system, EFS access point mounts with IAM authorization and transit encryption, the tools task command override, the VPC endpoints being enough without a NAT gateway.
4. The load balancer: the ACM DNS validation, the HTTPS listener and TLS policy, the `/api/*` rule, health checks, `drop_invalid_header_fields`, and the client address the API derives (one hop from the VPC range, F1997; proven by the integration tests only).
5. S3 through the task role (Storage:Provider S3 was proven against an in-process fake, R2), the TLS-only bucket policy and versioning.
6. The EC2 fallback: the Amazon Linux 2023 boot script, Systems Manager access, the image pull from ECR through the endpoints, PostgreSQL 18.6 on the EBS volume.
7. Image push to ECR (immutable tags, scan on push); CloudWatch Logs; costs.
8. Data Protection key ring certificate protection (C-15) is not wired in the AWS kit either (F2002): the key ring sits on encrypted EFS.

## Product changes behind the kits (Run 18 R1 to R3)

| Change | Tests (red first, then green) |
|---|---|
| bootstrap-managed and bootstrap-verify (managed PostgreSQL without a superuser; restricted-admin test on the local container) | Run18RoundR1BootstrapTests, Run18RoundR1Tests (structural) |
| Database TLS settings Db:SslMode, Db:RootCertificateFile | Run18RoundR1UnitTests |
| No per-server state (intake QR token in the database, quarantine window, nightly start lock, TOTP step claim) | Run18RoundR1IntakeQrTests, Run18RoundR1IntakeQrIsolationTests, Run18RoundR1PerCopyStateTests |
| Storage providers Local, AzureBlob, S3 (real SDKs against in-process fake endpoints), backups, About line | Run18RoundR2UnitTests, Run18RoundR2ProviderTests, Run18RoundR2HostingUnitTests, Run18RoundR2StorageMaintenanceTests, Run18RoundR2IsolationTests, Run18RoundR2AboutTests, Run18RoundR2Tests, about-storage-r18.spec.ts, run18-r2-storage.spec.ts |
| Forwarded client address (Web:TrustedProxies networks, Web:ForwardLimit) and the web proxy edge mode | Run18RoundR3ForwardedTests; caddy probe (A11, A12) |

## Live-proof owed (needs Owner's approval and a real subscription or account)

One list for the approval; each item needs a real Azure subscription or AWS account: everything below was NOT proven by Run 18 and needs a live deployment. Details per cloud are in the two "not provable" lists above.
1. Azure: the two-phase deployment (what-if and create), role assignment propagation, PostgreSQL 18.6 flexible server in the chosen region, bootstrap-managed with the real azure_pg_admin administrator, Container Apps secrets as files and the Azure Files key ring shared by several copies, the internal API address from the web app, Front Door certificate, X-Azure-FDID and X-Azure-ClientIP behaviour, blob storage through the managed identity, the VM fallback boot.
2. AWS: terraform plan and apply with credentials, RDS 18.6 in the chosen region, bootstrap-managed with the real rds_superuser member, Fargate secrets written as files on a read-only root, EFS mounts with IAM, the VPC endpoints without a NAT gateway, ACM validation and the ALB rules, S3 through the task role, the EC2 fallback boot.
3. Both: image push and pull, the tools task or job runs end to end (bootstrap-managed, migrate, bootstrap-verify, bootstrap-admin), a first sign-in through the public host name, a backup and restore rehearsal (point-in-time restore, files-archive/backup-put/backup-get/files-restore against the real storage), an upgrade and a rollback, costs.
4. Mobile: an adopter's own builds on real phones (docs/install/mobile-verification-checklist.md).
5. Key ring certificate protection in the cloud kits (F2002) once built.
6. Azure tools steps: `az containerapp job update --container-name tools --args "<one command line>"` keeps the job's image, settings and mounts, and the job's shell (`sh -c ... eval`) splits the value into the tools arguments (code review CR1-3).
7. Gate 4 review fix round: the AWS rerun plan with existing services (enable_apps=true in phase 1), the Azure job execution status poll, and the AWS describe-tasks wait beyond 10 minutes.
8. Review fix round 2: the Front Door to Container Apps path with `header_up Host {upstream_hostport}`, an S3 multipart backup over 100 MiB on real S3, and an upgrade rerun on both clouds in the safe order (tools on the new image and migrated before the apps roll).
9. Carried from the final delta review (F2038): a cloud-provider backup taken while files are uploaded, then files-restore; and bootstrap-managed rerun on the managed server (CREATEDB on PostgreSQL 16+).
