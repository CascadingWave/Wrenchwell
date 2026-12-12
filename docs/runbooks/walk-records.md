# Runbook walk records (PLT-51 AC2)

Each runbook is followed once, step by step, on a test environment. One row per walk. A walk that needed a fix to the
runbook or a script lists the fix; the runbook is corrected in the same change.

| Runbook | Date | Who | Environment (database name, host) | Result | Fixes made |
|---|---|---|---|---|---|
| upgrade.md (incl. rollback) | 2026-10-31 | builder R6a | `wrenchwell_20261030_run1_restore`, container wrenchwell-pg18 (127.0.0.1:5435), host mode, `--no-containers` | Rehearsal passed for the database half: refused upgrade (backup failure), and automatic rollback after a simulated partial migration and after a simulated failure before the health check; row counts equal the pre-upgrade backup, audit chains intact, register entries written (evidence E3). Container steps (stop, image switch, start, health) logged only: **to walk with the built images** | `upgrade.sh`: register rows recorded again after the rollback (the register lives in the restored database); restore prelude quietened |
| restore.md (backup and restore into a clean database, decision D75) | 2026-10-31 | builder R6a | source `wrenchwell_20261030_run1`, target `wrenchwell_20261030_run1_restore` (new), container wrenchwell-pg18, host mode | **Passed** (evidence E1): checksums, one-transaction restore, 120 tables / 2,310 rows equal, 35/35 files, 1/1 key, migrate, audit chains intact (3 organizations), register "restore test passed"; tampered backup refused before anything was applied. Sign-in and API smoke on the restored copy: **owed (integrator, packaged stack)** | `backup.sh`: GNU tar on Windows needs `--force-local` for archive names; the archive is now counted against the folder |
| incident.md (audit chain break drill; cross-organization drill as a tabletop) | pending R6 integration | | | | |
| tenant-offboarding.md (export and the move to another installation) | 2026-10-31 | builder R6a | export from `wrenchwell_20261030_run1_restore` (acme), import into `wrenchwell_20261030_run1_tenant` (clean; then again beside organization northwind) | **Passed** (evidence E2): every organization table imported "n of n" except the authentication tables (by design), 9 stored files with SHA-256 checked, audit chain 232 events intact, other organization untouched; tampered exports refused. Console steps 2-6 (offboarding states) not walked here | `tenant-import`: an export's own manifest row is completed with its file count (database check) |

Notes:
- The restore walk is the same run as the real restore test (O4, D75): record its row-count comparison, audit verify
  result and API smoke here.
- A tabletop walk (reading the steps against the live test environment without causing the incident) is acceptable for
  the cross-organization exposure section; say so in the Result column.

## Evidence of the R6a walks (2026-10-31, builder R6a)

All commands ran from the build worktree in host mode (`--pg-container wrenchwell-pg18 --tools-cmd "dotnet
<worktree>/backend/src/Wrenchwell.Tools/bin/Debug/net10.0/Wrenchwell.Tools.dll"`) because builders may not start
containers (D74); the PostgreSQL commands ran inside the run's PostgreSQL 18.6 container. Env files (KEY=value) and
logs are in the run folder `dev_scratch/r6a/` (`env/`, `logs/`); passwords were read from files only and never shown.

### E1 - Backup and restore into a clean database (PLT-03, D75)

| Step | Command | Result | Time |
|---|---|---|---|
| Backup | `scripts/ops/backup.sh --database wrenchwell_20261030_run1 --out dev_scratch/r6a/backups --env-file .../source.env --log .../backup-run1.log --no-register --label "D75 restore test source"` | `wrenchwell-backup-wrenchwell_20261030_run1-20261031T102237Z`: dump 900,788 bytes (database 21.3 MB), 120 tables, 2,310 rows, counts equal before and after the dump, 35 stored files, 1 key file, 0 file rows without a file; SHA-256 of SHA256SUMS `9b502fe766d29e9afcf9eeda861a6941ec0e2f914ba66d8fd170dc85db2cef39`. `--no-register`: nothing was written to the run database | 4 s |
| Tampered copy (PLT-03 AC3) | one byte flipped at offset 450,394 of `database.dump` in a copy; `restore.sh --execute` into the same target name | `checksum database.dump: FAILED`, "Nothing was applied"; the target database was not created | <1 s |
| Dry run | `scripts/ops/restore.sh --database wrenchwell_20261030_run1_restore --from <backup> --env-file .../restore.env --log ...` | checksums ok; backup at M023, this release adds 1 migration (M024 from R6c); target does not exist, folders empty | 2 s |
| Restore | the same with `--execute --test` | step 3 database created (bootstrap); step 4 restored in one transaction (1 s); step 5 **120 tables, 2,310 rows, every table equal to the backup**; step 6 files 35/35, keys 1/1, 0 rows without a file; step 7 migrate applied `20261030000024_M024_TeamRoleAssignment` and listed its changes (`app.team_role_assignment` new with 0 rows, `__ef_migrations_history` 17 to 18, `rules.rule_set` 7 to 8, `rules.rule_value` 45 to 47: the R6c rule set `platform.identity_defaults`); step 8 audit chains **acme intact (225 events), birch intact (21), e2e-mvw5gcqd intact (28)**; step 9 register `restore_test succeeded` (01a1917c-4197-7e30-92c1-62befdc4d8f3). RESTORE PASSED | 13 s |
| Direct comparison | `scripts/ops/compare-counts.sh --source wrenchwell_20261030_run1 --target wrenchwell_20261030_run1_restore ...` (read only) | differences only where explained: the M024 table and its seed (above), `audit.audit_chain_verification` 4 to 7 (the three verifications of step 8), `platform.backup_restore_record` 0 to 1 (the register row); migration history equal for the 17 source migrations, the target has M024 in addition. Source chains (read from `audit.audit_chain_verification`; nothing written to the source): latest result intact for all three organizations | 1 s |

### E2 - Per-organization export and import (PLT-41 AC2, PLT-46 AC4/AC5)

| Step | Command | Result | Time |
|---|---|---|---|
| Export | `scripts/ops/tenant-export.sh --database wrenchwell_20261030_run1_restore --org acme --out dev_scratch/r6a/exports/acme-final --env-file .../restore.env --log ...` | manifest 01a1917f-583a-749f-8b63-d5ec420967ca, 1,032 rows, 104 zip entries with SHA-256, audit chain intact at export; folder SHA256SUMS verified | 3 s |
| Target | `Wrenchwell.Tools bootstrap --create-database` and `migrate` with `WW_Db__Name=wrenchwell_20261030_run1_tenant` | 18 migrations (same release as the export) | 1 s |
| Import 1 (clean database) | `scripts/ops/tenant-import.sh --database wrenchwell_20261030_run1_tenant --org acme --from .../acme-final --execute --admin-email admin@acme.test --admin-password-file <file>` | first attempt stopped on a database check of the export's own manifest row and **rolled back completely** (0 organizations, 0 files afterwards); fixed; second attempt: 888 rows, every organization table "n of n" (for example app.asset 18 of 18, app.role_permission 266 of 266, audit.audit_event 230 of 230, app.meter_reading 63 of 63); not imported by design: app.session 32, app.mfa_factor 3, app.recovery_code 30 rows; installation-wide rows the target has itself: notification templates 24, rule sets 8, rule values 47; 9 stored files written and SHA-256 checked; 5 passwords replaced (must change); acme audit chain **intact, 232 events** (230 imported + organization.imported + security.import_admin_password_set) | 5 s |
| Import 2 (beside another organization) | database recreated and migrated, `scripts/ops/bootstrap-admin.sh --org northwind ...` (first administrator invited, link written to a file), then the same import | same 888 rows and 9 files; audit-verify: acme intact (232), **northwind intact (20 events before and after: untouched)** | 4 s |
| Tampered exports | (a) one byte of the zip changed: `tenant-import.sh` "checksum MISMATCH ... nothing was applied"; (b) one asset tag changed inside the zip with SHA256SUMS recomputed: `Wrenchwell.Tools tenant-import` "The export does not match its manifest (1 entries, first data/app.asset.jsonl). Nothing was applied." | refused | <2 s |
| bootstrap-admin refusal | second `bootstrap-admin.sh` with another code | "This installation already has an organization; bootstrap-admin runs only once"; no link file written | 2 s |

### E3 - Upgrade rehearsal with rollback (PLT-02 AC1/AC3, O4), `--no-containers`

Database `wrenchwell_20261030_run1_restore`, env file copy `upgrade.env` (`WW_VERSION=0.1.0`), target tag `0.2.0`.
Exercised for real: pre-upgrade backup, env file tag switch and its reversal, the simulated partial migration,
`migrate`, the rollback restore (safety copy, one-transaction schema replacement, row counts, files and keys, audit
chains) and the register. **Not exercised** (logged as "SKIPPED (no containers)"): `docker compose stop`,
`docker load`, `docker compose up -d`, the container health waits and `GET /healthz` through the proxy; and no second
release exists, so the "previous" and "new" versions are the same binaries.

| Run | Result | Time |
|---|---|---|
| A `--simulate-failure backup` | step 1 failed: "the upgrade is REFUSED and nothing was changed"; register: backup `failed` and upgrade `failed` "Refused: the pre-upgrade backup failed" (the console shows it as refused); `WW_VERSION` still 0.1.0 | 4 s |
| B `--simulate-failure mid-migration` | pre-upgrade backup (121 tables, 2,344 rows, 38 files); `WW_VERSION=0.2.0`; table `platform.zz_simulated_partial_migration` created; failure; ROLLBACK: `WW_VERSION=0.1.0`, safety copy of the failed state, schemas replaced in one transaction, **121 tables / 2,344 rows equal to the pre-upgrade backup**, files 38/38, keys 1/1, migrate 0 applied, audit chains intact (acme 231, birch 21, e2e 28), the simulated table is gone; register upgrade `rolled_back` | 23 s (rollback 11 s) |
| C `--simulate-failure before-health` | backup, tag switch, real `migrate` (0 applied), failure before health; rollback as in B: 121 tables / 2,350 rows equal to its backup, chains intact; register `rolled_back` | 24 s (rollback 11 s) |

### E4 - Preflight (PLT-01 AC2) and packaged-artifact egress scan (PLT-04 AC3)

- Preflight with a test env file (`WW_HTTPS_PORT=5435`, already used by PostgreSQL; no certificate files): the FAIL
  lines name the problem and the fix ("certificate file ... is missing or unreadable. Fix: put the PEM chain ... or set
  WW_TLS_MODE=internal", "port 5435 (WW_HTTPS_PORT) is already in use on this host. Fix: ...", images not loaded);
  exit 1, PREFLIGHT FAILED. With a self-signed test certificate for cmms.example.com and a free port: certificate,
  host name and key-match checks OK; only the image checks fail (images are built by the integrator). Clock: the Docker
  engine clock was compared (0 s); `timedatectl` is not available on the Windows build host (WARN).
- `scripts/ops/egress-scan.sh --exclude '\.pdb$|\.exe$' --path <Api bin> --path <Worker bin> --path <Tools bin>
  --path frontend/dist/wrenchwell-web`: 264 files, 1,004 allow-listed address occurrences, **0 not allowed**;
  packaging lint all OK (compose: images from the tarball names, pull_policy never on 5 services, internal backend
  network, no DNS entries, no hard-coded address; Caddyfile: admin off, local_certs, ocsp_stapling off, no ACME,
  self-only CSP that allows the build's one inline script by hash; Dockerfiles pinned and non-root). Control: a page
  with a Google Fonts link is flagged. The development build output was scanned with `.pdb` and app host files
  excluded: the `.pdb` files carry source-link addresses of the GitHub repository, so the Dockerfiles publish with
  `DebugType=none`, `EnableSourceLink=false`, `UseAppHost=false`. **Owed by the integrator:** the same scan on the real
  publish output and on the exported image filesystems, and the runtime proof (D74).

## E5 API smoke on the restored copy (integrator, 2026-10-31)

Build f75d2a3 API run from its DLL on port 5402 against `wrenchwell_20261030_run1_restore` with the restored Data Protection keys and files: `/healthz` 200; `GET /api/v1/auth/organization?org=acme` 200 "Acme Facilities"; sign-in with the restored password 200 `mfa_required` (the restored credential verifies; the second factor is required); a wrong password 401. Process stopped by its recorded PID.
