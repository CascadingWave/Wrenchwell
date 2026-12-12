# Wrenchwell operations runbooks (PLT-51)

These runbooks are for the IT person who runs Wrenchwell, either at a licensee (installed edition) or at CascadingWave
(hosted edition, DH1). Both editions run the same containers and the same scripts.

| Runbook | Use it when |
|---|---|
| [upgrade.md](upgrade.md) | installing a new Wrenchwell release over an existing one, including rollback |
| [incident.md](incident.md) | something is wrong: detection, triage, an audit chain break, a suspected cross-organization exposure |
| [restore.md](restore.md) | taking backups, and restoring into a clean environment |
| [key-rotation.md](key-rotation.md) | encrypting the Data Protection key ring with a certificate, re-protecting old keys; passkeys and the host name; SAML identity provider certificate rollover |
| [release.md](release.md) | releasing a build: restore test with evidence, then the release gate (C-08) |
| [ci.md](ci.md) | the build and test pipeline: one step list for the workflow and for a local run (C-10) |
| [tenant-offboarding.md](tenant-offboarding.md) | an organization leaves (export, delivery, keep or purge) |
| [walk-records.md](walk-records.md) | the record that each procedure was walked once on a test environment (PLT-51 AC2) |
| [public-intake.md](public-intake.md) | Run 3: rotating or switching off a public request link, a spam wave, restoring a request marked spam |
| [work-order-records.md](work-order-records.md) | Run 3: legal hold on a work order, reopening a closed order, addenda and correction requests, out of service and return to service |
| [comment-moderation.md](comment-moderation.md) | Run 3: hiding and unhiding comments |
| [work-order-import.md](work-order-import.md) | Run 3: historical work order import (R7a, if built) |
| [worker-catch-up.md](worker-catch-up.md) | Run 4: the Worker was down; PM generation and reminder catch-up, the heartbeat banner |
| [clock-template-change.md](clock-template-change.md) | Run 4: changing a deadline clock template (new version; running clocks keep theirs) |
| [automation-kill-switch.md](automation-kill-switch.md) | Run 4: pausing and resuming all automation rules |
| [stock-reconciliation.md](stock-reconciliation.md) | Run 5: ledger versus balance consistency check (on demand and nightly), fixing by reversal or adjustment, never by SQL |
| [stuck-in-transit-transfers.md](stuck-in-transit-transfers.md) | Run 5: a transfer shipped and not received; receive, shortfall or cancel |
| [held-receipts.md](held-receipts.md) | Run 5: over-receipt and price variance held at 0 percent; approve, decline, return to vendor |
| [reorder-job.md](reorder-job.md) | Run 5: the hourly reorder sweep, its advisory lock and its heartbeat (`app.reorder_heartbeat`) |
| [count-posting.md](count-posting.md) | Run 5 R4 (contract): count sheets, blind counts, variance approval and posting |
| [import-undo.md](import-undo.md) | Run 5 R4 (contract): parts, stock levels and vendors import; dry run and undo |
| [kpi-snapshot-catch-up.md](kpi-snapshot-catch-up.md) | Run 6: the nightly KPI snapshot job, how it catches up after the Worker was down, recompute of a closed period with a reason, what never rewrites |
| [report-schedule-failures.md](report-schedule-failures.md) | Run 6: scheduled report delivery, claim rows, a failed run taken over once, skipped recipients, reading the delivery log |
| [bi-readonly.md](bi-readonly.md) | Run 6, installed mode only: a BI read-only login for one organization (create, register, rotate, remove); not offered in hosted mode |
| [bom-orphans.md](bom-orphans.md) | Run 6 (CO-R6-7): asset parts list lines that name no part, before the foreign key is validated |
| [performance-baseline.md](performance-baseline.md) | Run 7 (REL-R7-1): the performance harness, the larger generated set, p50/p95 at demo volume and at the large set, the bundle sizes, how to rerun |
| [inspection-copy-verify.md](inspection-copy-verify.md) | Run 15 R3 (REC-36, REC-37): checking an export or record packet copy offline (`sha256sum` over the manifest files) or online (`POST /api/v1/packets/{id}/verify`) |
| [Security summary](../security/README.md) | the security documentation pack for customer reviews (PLT-07) |

## Rules that apply to every procedure

- **The database name is always given explicitly.** No script and no setting has a default database name (decision
  D04). A command without a database name refuses to run. This prevents a command meant for a test database from
  touching production.
- **Secrets are files, never command-line values.** Passwords for the database roles `ww_owner`, `ww_app`, `ww_operator`
  and the PostgreSQL superuser are read from files named by `*PasswordFile` settings (for example
  `WW_Db__AppPasswordFile`). Never type a password on a command line, never put one in a URL, never paste one into a
  ticket.
- **Three things make up a Wrenchwell installation's data**, and a backup or restore always covers all three:
  1. the PostgreSQL database (`WW_Db__Name`);
  2. the stored files folder (`WW_Files__Root`: documents, export outputs, photos);
  3. the Data Protection key folder (`WW_DataProtection__KeyPath`). Without the keys, encrypted values (for example
     notification bodies that carry a one-time link, decision D44) and existing sign-in cookies cannot be read.
     Protect this folder like a password.
- **Nothing is deleted to fix a problem.** Users and assets are deactivated or retired; records inside their retention
  period cannot be deleted; audit rows cannot be changed. If a procedure seems to need a delete, stop and escalate.
- **Every operator action is recorded.** Operator console actions write to the platform operations ledger; actions in
  an organization write to its audit trail.

## The operations scripts

The scripts live in `scripts/ops/` (POSIX `sh`; each also has a `.ps1` entry point for Windows evaluation hosts that
runs the same script through Git Bash). Each prints its parameters with `--help`. Every script needs `--env-file`
(the installation's env file, `deploy/env.example` format) and `--log <file>` (appended); everything that touches data
needs `--database <name>` (no default). Anything destructive is a dry run unless `--execute` is given. By default the
scripts work on the compose set (`deploy/compose.yaml`, `--compose-file` to change it); `--pg-container <name>` and
`--tools-cmd "<command>"` run the same steps against an existing PostgreSQL container and a Wrenchwell.Tools on the
host (rehearsals; this is how the R6 walks below were run). Installation steps: [docs/install/README.md](../install/README.md).

| Script | Purpose | Parameters |
|---|---|---|
| `scripts/ops/preflight.sh` | checks the host and env file before install or upgrade: runtime and compose versions, every setting present and filled, secret files, certificate (expiry, host name, key), ports, disk, memory, clock, images, compose file. Changes nothing | `--database <name>`, `--env-file`, `--log`; `[--installed] [--min-disk-gb N] [--min-memory-gb N] [--clock-tolerance S]` |
| `scripts/ops/bootstrap-admin.sh` | once: the first organization and its first administrator's one-time sign-up link (written to a file) | `--database`, `--org <code>`, `--org-name <name>`, `--time-zone <zone>`, `--email <e>`, `--link-file <new file>`, `--env-file`, `--log`; `[--name <n>]` |
| `scripts/ops/backup.sh` | database (pg_dump custom format) + files + Data Protection keys, row counts, migrations, configuration inventory, SHA-256 manifest, in one dated folder; recorded in the operations register | `--database`, `--out <parent folder>`, `--env-file`, `--log`; `[--label <text>] [--no-register] [--min-free-mb N]` |
| `scripts/ops/restore.sh` | checksums first, version check, then one-transaction restore into a named database, row counts compared, files and keys, migrate, audit chain verification, register. Dry run by default; a non-empty target needs `--confirm <same name>` and gets a safety copy first | `--database <target>`, `--from <backup folder>`, `--env-file`, `--log`; `[--execute] [--confirm <target>] [--test] [--safety-dir <folder>] [--no-register]` |
| `scripts/ops/upgrade.sh` | pre-upgrade backup, stop, image tag switch, migrate, start, health, audit verify; automatic rollback (previous tag + pre-upgrade backup) on failure. Dry run by default | `--database`, `--version <tag>`, `--backup-dir <folder>`, `--env-file`, `--log`; `[--execute] [--images <tar>] [--health-timeout S] [--no-auto-rollback] [--simulate-failure backup\|after-backup\|mid-migration\|before-health\|health] [--no-containers]`; rollback by hand: `--rollback --from <pre-upgrade backup> --previous-version <tag> --execute` |
| `scripts/ops/tenant-export.sh` | one organization's complete export (the application's own export service) plus `organization.json`, `globals.json`, `SHA256SUMS` | `--database`, `--org <code>`, `--out <new folder>`, `--env-file`, `--log` |
| `scripts/ops/tenant-import.sh` | loads such an export into a database without that organization, in one transaction, audit chain verified. Dry run by default | `--database`, `--org <code>`, `--from <export folder>`, `--env-file`, `--log`; `[--execute] [--admin-email <e> --admin-password-file <f>]` |
| `scripts/ops/compare-counts.sh` | read-only comparison of two databases: exact row count per table (or one organization's rows) and migration history | `--source <db>`, `--target <db>`, `--env-file`, `--log`; `[--org <code>]` |
| `scripts/ops/egress-scan.sh` | release check (build host, Node.js): no hard-coded external address in the publish output, web build or image filesystem; packaging lint (compose, Caddyfile, Dockerfiles) | `--log`, `--path <folder>`...; `[--allowlist <file>] [--exclude <regex>] [--packaging <repo>]` |
| `scripts/ops/release-scan.sh` | release check: .NET and npm vulnerability scan (blocks at High and above by default), outdated packages, package list for the licence check; fail closed | `--report <file.md>`; `[--exceptions <file>] [--threshold high\|critical]` |
| `scripts/ops/restore-test-evidence.sh` | release check (C-08): a real restore test into a throwaway database, then, only when it passed, the evidence file `restore-test-<sha>.json` for the candidate commit | `--database <throwaway>`, `--from <backup folder>`, `--env-file`, `--evidence-dir`, `--log`; `[--tools-cmd <cmd>] [--pg-container <name>]` |
| `scripts/ops/release-gate.sh` (and `.ps1`) | release check (C-08): clean tree, passed evidence for exactly HEAD with the same migration list, not older than 30 days, release scan passed; see [release.md](release.md) | `--evidence-dir`; `[--env-file] [--max-age-days N] [--tools-cmd <cmd>] [--scan-cmd <cmd>] [--report-dir <folder>] [--package-dir <folder>] [--release-record <file>]` (step 6, Run 15 R3: a release naming REC/FDA items needs its validation package) |

The application's own maintenance commands are in `Wrenchwell.Tools` (`backend/src/Wrenchwell.Tools/Program.cs`; in
the compose set: `docker compose -f deploy/compose.yaml --env-file <env> run --rm tools <command>`):
`bootstrap [--create-database]`, `migrate`, `partitions [--ahead N]`, `load-packs`, `create-operator --email <e> --name <n>
--password-file <path>`, `break-glass-unlock --org <code> --email <e> --reason <text> [--clear-ip-allow]`, and (R6a)
`bootstrap-admin`, `audit-verify [--org <code>]`, `migrations [--applied]`, `ops-record`, `tenant-export`,
`tenant-import`, and (Run 2 C-15) `dp-keys-rotate --backup-dir <folder outside the key folder>`
([key-rotation.md](key-rotation.md)). They read the database name from `WW_Db__Name`, which has no default.

## Where things are checked

- **Health:** the API answers `GET /healthz` (`backend/src/Wrenchwell.Api/Program.cs`, port 5400), the Worker on 5401;
  the packaged proxy answers its own `/healthz` (`deploy/Caddyfile`); the compose health checks call all three
  (`docker compose ps` shows `healthy`). In development the static server has its own `/healthz` (`scripts/serve-static.mjs`). The operator console's "About and diagnostics" and job monitor screens show versions,
  migrations applied and background job state (`backend/src/Wrenchwell.Modules.Operations/`).
- **Operations ledger:** operator console, Operations (`GET /api/v1/operator/operations`, `OpsRegisterService`).
- **Audit chain health:** in each organization, Audit trail, Seals and verification (`POST /api/v1/audit/verify` in
  `backend/src/Wrenchwell.Api/Endpoints/RecordsEndpoints.cs`; view `reporting.v_audit_chain_health`).
