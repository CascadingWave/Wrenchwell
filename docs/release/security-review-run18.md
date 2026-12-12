# Run 18 Gate 4: Compliance/Security Engineer review of the install-kit diff

**Date:** 2026-12-08. **Scope:** `git diff main...HEAD` (base main 4c498ee7), every area: A host state, B database bootstrap, C storage and backups, D Azure kit, E AWS kit, F/G docs, and a secrets scan of every added line (169 files, 12,332 lines). Three Compliance/Security Engineer subagents, read-only, each read docs/podium/roles/compliance-security-engineer.md first. Findings are reported factually; tiering is the Orchestrator's. Fixes were made red-first (QA Engineer tests Run18Gate4UnitTests, Run18Gate4FixTests, Run18Gate4KitTests, scripts/ops/tests/kit-g4-r18.test.mjs).

**Secrets scan: no real secret, credential, account id or personal email in the diff** (fake values are FAKE-marked; planted negative controls in tests; public Azure built-in role ids; documentation and private IP ranges). The Orchestrator's first name appears in three places in the record of who approves live proof, as on trunk.

## Findings and dispositions

| Id | Sev | Finding | Disposition |
|---|---|---|---|
| CSE-E-1 | High | EC2 fallback: a rerun could replace the instance (moving AMI) and delete its inline data volume | **fixed**: lifecycle ignore_changes [ami, user_data] + prevent_destroy + disable_api_termination; data on a separate aws_ebs_volume with prevent_destroy and an attachment |
| CSE-B-1 | Medium | bootstrap-verify passed a role that can act as ww_owner or a product role inside another | **fixed**: "owner membership" (INHERIT or SET in ww_owner) and "product roles" membership lines; red-first G4_B1 |
| CSE-A-1 | Medium | Azure: the web app's own address accepted requests with a forged X-Azure-FDID (the id is not secret) | **fixed**: Front Door rule set adds X-WW-Edge-Key from a generated secret (Key Vault); Caddy edge mode refuses requests without it |
| CSE-C-1 | Medium | files-restore could write back content cleared by retention | **fixed**: refused "content cleared by retention; never restored"; red-first G4_C1 |
| CSE-C-2 | Medium | Local backup tars ("./{org}/...") refused by files-restore (documented migration path broken) | **fixed**: leading "./" stripped; red-first G4_C2 |
| CSE-C-3 / E-5 / D-7 | Medium | versioned buckets/containers kept removed bytes forever | **fixed**: S3 noncurrent-version expiration (30 days) on the files bucket; Azure management policy deleting old versions in the files container after 30 days |
| CSE-C-4 | Medium | large backups loaded into memory (S3 open, hashing) | **fixed**: S3 response stream returned (no buffering), hashes computed from file streams; single PUT limit (5 GB per object on S3) carried as known issue |
| CSE-D-1 | Medium | Azure: one identity for all apps could read the owner and admin passwords | **fixed**: separate tools identity; Key Vault roles scoped to single secrets (app: app, operator, edge key; tools: owner, admin, app, operator) |
| CSE-D-2 | Medium | Azure VM fallback could start PostgreSQL with the password "null" | **fixed**: curl -fsS --retry, a 30-minute retry loop, PostgreSQL not started without a real password |
| CSE-D-3 / E-2 | Medium | every rerun rotated the database passwords (outage) | **fixed**: a rerun reuses the stored secrets (Azure: the resource group's Key Vault; AWS: existing Secrets Manager values); docs section 6 corrected |
| CSE-E-3 | Medium | EC2 fallback image pulled for the workstation's architecture (arm64 instance) | **fixed**: docker pull --platform linux/arm64; an existing immutable tag is kept |
| CSE-F-1 | Medium | AWS: no safe way given to collect the first-admin link | **documented, carried**: aws.md warns never to print it from a task (CloudWatch) and gives a short-lived-instance method; a safe hand-back is a follow-on (known issue) |
| CSE-B-2 | Low | "holds no ww_owner membership" overstated (ADMIN option stays) | **fixed**: message says no SET or INHERIT membership; verify shows any INHERIT/SET holder |
| CSE-B-3 | Low | a failed revoke hid the original error | **fixed**: AggregateException naming both, "membership may remain" |
| CSE-B-4 | Low | plain role passwords in managed-server statement logs | **fixed**: the managed path sends a SCRAM-SHA-256 verifier computed client-side |
| CSE-B-5 | Low | PUBLIC grants by other grantors invisible to verify | **fixed**: read from pg_class.relacl (aclexplode) |
| CSE-B-6 | Info | invalid Db:SslMode found only at first connection | **fixed**: named by DatabaseOptions.Validate |
| CSE-C-6 | Low | backup-get SHA256SUMS check lenient | **fixed**: every line parses, names are plain file names, every copied file listed |
| CSE-C-8 | Low | scripts compared the provider name case-sensitively | **fixed**: lower-cased |
| CSE-C-9 | Low | metadata allow-list entries without a path anchor | **fixed**: exact base address and exact credential paths only; egress.md names 169.254.170.2 |
| CSE-C-10 | Low | a failed delete during tenant-import compensation hid the import error | **fixed**: per-key catch, the import error is rethrown |
| CSE-C-11 | Info | http accepted for the Azure service address | **fixed**: https only (http for a loopback emulator); S3 custom endpoints may be http (documented) |
| CSE-D-4 | Low | PowerShell installer printed a lost link path | **fixed**: /data/keys/first-admin-link.txt |
| CSE-D-6 / C-5 | Low | blob role at account scope | **fixed**: scoped to the two containers per identity; time-based immutability of backups carried (known issue) |
| CSE-D-8 | Low | no delete lock on the database or storage account | **fixed**: CanNotDelete locks |
| CSE-D-9 | Info | tools job arguments passed as one value | **fixed**: separate values (live behaviour of `--args` still live-proof owed) |
| CSE-E-4 | Low | EFS without a file-system policy | **fixed**: deny without TLS; mount only by the task role through the access point |
| CSE-E-6 | Info | RDS minor upgrade would make the next plan try to downgrade | **fixed**: lifecycle ignore_changes [engine_version] |
| CSE-F-2 | Low | scaling.md implied certificate protection in the cloud | **fixed**: caveat (F2002) |
| CSE-A-5 | Info | compose does not pass WW_Web__ForwardLimit | **fixed** (documented in env.example) |
| CSE-A-2 | Low | loopback might stay trusted (obsolete KnownNetworks) | **no change, reviewed reason**: on ASP.NET Core 10.0.14 KnownNetworks and KnownIPNetworks are one list; clearing one empties both (QA checked); guard test G4_A2 kept green |
| CSE-A-3 | Low | quarantine re-sends of held envelopes not counted; count query without a created_at index | **carried** (known issue): the anonymous per-address limits still apply; suggested fix: count requests in a small table and add (org_id, device_id, created_at) |
| CSE-A-4 | Info | raw UPDATEs leave updated_by stale | **carried**: the audit events name the actor; suggested fix: set updated_by in each raw UPDATE |
| CSE-C-7 | Low | S3-compatible endpoints must honour If-None-Match | **documented** in storage.md (requirement) |
| CSE-C-12 | Info | SDK exception messages | no leak found by reading; live check owed |
| CSE-D-5 | Low | Key Vault and storage data planes reachable publicly (RBAC/keys still required) | **carried**: private endpoints are a follow-on (known issue) |
| CSE-D-10 | Info | resource group created before the first yes; Front Door default domain enabled; no NSGs | **carried**: the plan line says so; listed for a hardening follow-on |

Disclosed edits of this round's QA test (F2014, F2015) are in the decision register.

## Code review round 1 (self-close, medium) at ede5fded

| Id | Finding | Disposition |
|---|---|---|
| CR1-1 | Caddy edge mode: /api said to skip the Front Door id and edge-key checks (handler order) | **false positive, live evidence**: the repo's deploy/Caddyfile in edge mode, probed with caddy 2.11.9 (dev_scratch caddy_edge_probe.mjs): no X-Azure-FDID 403, wrong id 403, right id without the edge key 403 on /api and on the web build, wrong key 403, right id and key proxied (200, HSTS), healthz 200 |
| CR1-2 | managed bootstrap: a failed revoke in the cleanup discarded the error that ended the bootstrap | **fixed**: the original error is kept and both are reported (AggregateException of both) |
| CR1-3 | Azure tools job: `--args` values starting with `--` are taken by az as its own options; a start with overrides builds a new container (named after the job, not `tools`) and replaces its settings (azure-cli source, start_containerappsjob) | **fixed**: the tools command line is one value, set on the stored job with `job update --container-name tools --args "<verb> --flag ..."` (the job's shell splits it), then `job start` without overrides; live behaviour owed (kit-verification.md) |
| CR1-4 | tools job: the identity client id appeared twice (shared settings and tools identity) | **fixed**: each container names its own identity; no duplicate names (checked for every container) |
| CR1-5 | restore.sh in provider mode reported retention-cleared files as missing | **fixed**: missing_files skips rows whose content was cleared |
| CR1-10 | files-archive left a partial tar at --out on failure | **fixed**: written to <out>.partial and moved into place only when complete; removed on failure |
| CR1-6 | Local restore writes cleared content back | **pre-existing, carried** (known issue) |
| CR1-7..9 | S3 http endpoints accepted; updated_by stale; quarantine re-sends not counted | already dispositioned above (CSE-C-11, CSE-A-4, CSE-A-3) |

## Code review round 2 (self-close, medium, the last round) at 95806457

| Id | Finding | Disposition |
|---|---|---|
| CR2-1 | AWS EC2 fallback: the boot script could run before the separate data volume is attached (and fall back to a device name that is not a block device) | **fixed**: waits up to 10 minutes for the volume by its id, never formats anything that is not that block device, fails loudly otherwise (Terraform passes the volume id) |
| CR2-2 | Azure rerun: an unreadable Key Vault secret silently became a new password | **fixed** (RS, credentials): the vault lookup and the secret-name list must succeed; a listed secret must be read; only an absent one is generated; otherwise the script stops and changes nothing; azure.md names Key Vault Secrets Officer for reruns |
| CR2-3 | managed bootstrap: RESET ROLE on a broken connection threw InvalidOperationException past the revoke | **fixed**: caught like the revoke; both errors still reported |
| CR2-4 | provider backups dropped the files-archive missing-object list | **fixed**: kept as provider-missing-files.txt, counted, warned, and covered by SHA256SUMS |
| CR2-5 | the PostgreSQL VM identity could read every Key Vault secret | **fixed**: its role is scoped to pg-admin-password |
| CR2-6 | the tools job's shell reads the --args value (quoting, apostrophes) | **documented** (azure.md: quoting; the value is the operator's own command line in the operator's own job) |
| CR2-7 | plan lines and docs still described the start override and one identity | **fixed** |
| CR2-8 | the blob lifecycle comment said "after they stop being current" for a creation-age rule | **fixed** (comment corrected) |
| CR2-9 | files-archive partial file shared between runs; a failed delete could hide the error | **fixed**: unique partial name opened CreateNew; the delete is guarded |

Code review is closed after this round (two rounds, the maximum).

## Orchestrator review fix round (code review medium on 39762ee8, independently verified)

| Id | Finding | Disposition |
|---|---|---|
| O1 | AWS rerun planned phase 1 with enable_apps=false (would destroy the services and hit prevent_destroy) | **fixed**: the state is read first (`terraform show -json`; `state list` fails before the first apply); existing services keep enable_apps=true; an unreadable state stops the script; aws.md section 6 corrected |
| O2 | restore --from-store downloaded in the dry run, so the following --execute failed | **fixed**: an existing copy that verifies against its SHA256SUMS is reused; one that does not stops with a message |
| O3 | quarantine limit counted only inserted rows (RS identity) | **fixed**: M295 per-device counter under the advisory lock; every envelope counts, an empty batch as one (CSE-A-3 closed) |
| O4 | backup-put partial failure blocked the rerun | **fixed**: identical objects already stored are skipped, different ones refused; SHA256SUMS goes last; a complete backup (SHA256SUMS stored) is still refused (write-once, FX18-16 AC4) |
| O5 | backup-get failure left a partial folder | **fixed**: copied into a .partial sibling, renamed after the SHA256SUMS check, removed on failure |
| O6 | Azure tools steps gated only by a prompt | **fixed**: the scripts poll the execution until Succeeded (Failed, Stopped, Degraded or the time limit stop them; -ToolsTimeoutMinutes / --tools-timeout-minutes, default 60) |
| O7 | backup.sh exited before the register row on a failed store copy | **fixed**: the row is written with outcome failed and the script exits 1 at the end |
| O8 | raw UPDATEs left updated_by stale | **fixed** (CSE-A-4 closed) |
| O9a | aws ecs wait tasks-stopped gives up after about 10 minutes | **fixed**: describe-tasks lastStatus loop with its own limit (default 60 minutes) |
| O9b | files-archive .missing.txt written in place | **fixed**: written beside it and moved into place |

Live proof owed for O1, O6 and O9a (kit-verification.md).

## Orchestrator review fix round 2 (code review pass 2 on 7426c8b9, independently verified; the last review-driven round)

| Id | Finding | Disposition |
|---|---|---|
| A | quarantine counter rolled back with the intake on a later error (400/422, 413, audit), so failing requests never counted (RS identity) | **fixed**: the counter is committed in its own scope before the envelopes are checked; an over-limit request is still refused 429 without counting further (F2028) |
| B | edge reverse_proxy kept the public Host (Container Apps ingress routes by Host) | **fixed**: `header_up Host {upstream_hostport}`; the active health check already used the upstream address; caddy adapt and the live probe show the API receives its own address; live proof on Container Apps owed |
| B2 | /api/* said to skip the Front Door gates | **false positive** (caddy adapt shows the 403 gates first); a comment in the Caddyfile says the order is deliberate and a kit test (caddy-edge-orch2-r18.test.mjs) keeps the adapted order |
| C | S3 backup put failed over 5 GB | **fixed**: multipart over 100 MiB (64 MiB parts), completed with If-None-Match: * (write-once), aborted on any failure; the backups bucket aborts incomplete uploads after 7 days (CSE-C-4 closed) |
| D | a rerun rolled the services to the new image before the push and migrate | **fixed**: AWS skips phase 1 on a rerun, pushes, moves only the tools task definition (-target), migrates, then rolls the services; Azure moves the tools job image, migrates, then deploys phase 2; aws.md and azure.md section 6 state the safe order (F2029); live proof owed |
| E | files-archive could leave a tar when the .missing.txt path was taken | **fixed**: both paths are checked before anything is written |
| F | files-restore reported database errors as "no file row" | **fixed**: its own refusal text naming the key and the error type |
| G | stale first summary on EnforceRateAsync | **fixed** (one summary) |

## Scope 0 fixes after code review pass 3 (on e99f2c02)

| Id | Finding | Disposition |
|---|---|---|
| S1 | rowcounts.before.tsv left out of SHA256SUMS made stored backups unrestorable | **fixed** (F2032) |
| S2 | AWS rerun overwrote a secret on any read error (RS credentials) | **fixed**: only ResourceNotFoundException generates; also the Windows PowerShell 5.1 stderr exception (F2033) |
| S3 | restore reuse branch lacked backup-get's checks | **fixed** (F2035) |
| S4 | -target quoting differs between PowerShell 5.1 and 7.3+ | **fixed** by version (F2034); 7.3+ live check owed |
| S5 | raw cleanup UPDATE without org_id | **fixed** (F2036) |
| S6 | no s3:AbortMultipartUpload grant | **fixed** (F2037) |
| S7 | operator TOTP claim commits before the session is issued | **carried** (nit; known issue) |
