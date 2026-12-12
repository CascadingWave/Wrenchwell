# Runbook: back up and restore Wrenchwell

**Applies to:** installed and hosted editions. **Who:** the installation's IT administrator. **Walk record:**
[walk-records.md](walk-records.md). **Consistency:** the commands here must agree with the tested restore procedure of
PLT-03 and PLT-46 (PLT-51 AC3); the integrator checks this at release.

## What a backup contains

One dated backup folder holds all three parts of the installation's data, plus a manifest with a SHA-256 checksum of
every file:

| Part | Setting | Why it must be in the backup |
|---|---|---|
| PostgreSQL database | `WW_Db__Name` | all records, audit trail, rule data |
| Stored files folder | `WW_Files__Root` | documents, photos, export outputs; the database holds their hashes |
| Data Protection keys | `WW_DataProtection__KeyPath` | needed to read encrypted values (decision D44) and to keep sign-in cookies valid |

The key ring certificate (C-15, `WW_DataProtection__CertificateFile` and its password file) is **not** in the backup:
keys.tar holds only the key files, encrypted with that certificate when one is configured. Back the certificate and
its password file up separately (for example in the licensee's password manager or key vault), never in the same
folder or medium as the backups. Without the certificate the keys in a backup cannot be read.

The database part does not carry role passwords: the roles `ww_owner`, `ww_app` and `ww_operator` are created or
updated by `Wrenchwell.Tools bootstrap` from the password files (`backend/src/Wrenchwell.Data/Setup/DatabaseSetup.cs`;
all three are `NOSUPERUSER NOBYPASSRLS`). The database part is a `pg_dump` custom-format archive (`-Fc`, compression 6)
taken as the PostgreSQL superuser inside the database container, so row-level security hides no row; it is one
consistent snapshot. The folder also holds `rowcounts.tsv` (exact count of every table, taken before and after the
dump; `manifest.json` says whether they were equal), `migrations.txt`, `config-inventory.txt` (setting names and
non-secret values; password file paths are not recorded), `missing-files.txt` (stored-file rows without a file in
the archive, PLT-03 AC4), `manifest.json` and `SHA256SUMS`.

## Take a backup

1. Command:
   `scripts/ops/backup.sh --database wrenchwell_prod --out /var/backups/wrenchwell --env-file /etc/wrenchwell/wrenchwell.env --log /var/log/wrenchwell/backup.log`
   (options: `--label <text>`, `--no-register`, `--min-free-mb N`). It refuses to start when the out folder lacks room
   for the dump plus a margin, and it checks that the archives hold as many files as the folders.
2. Check the script's summary and last line `BACKUP_DIR=<folder>`: tables, rows, stored files, key files, and the
   SHA-256 of `SHA256SUMS` (the backup's checksum, also in the register).
3. Copy the backup folder off the host to storage the licensee controls. **The backup contains every organization's
   data and the encryption keys: store it encrypted and restrict who can read it.**
4. Schedule it: at least daily, and always before an upgrade (the upgrade script does this itself).

The script records each backup in the operations register (`platform.backup_restore_record`, shown on the operator
console's operations register, `GET /api/v1/operator/tenants/{id}/backups` for organization scope) through
`Wrenchwell.Tools ops-record`; `--no-register` skips it (used for the R6 rehearsal against the run database).

## Restore into a clean environment

A restore always goes into an **empty** database and empty folders. The script refuses a target that already has
tables or files. To restore over an existing installation, first move the old database aside under a new name; never
drop a production database to make room.

0. When the installation encrypts its key ring (C-15), restore the certificate first: put the PFX and its password
   file under the target's `WW_SECRETS_DIR` and set `WW_DataProtection__CertificateFile` and
   `WW_DataProtection__CertificatePasswordFile` before any service starts. A service started without it cannot read
   the restored keys (sign-in cookies, stored secrets and protected email bodies stop working).
1. Prepare the target host or the target database name. For a rehearsal, use a name that makes the purpose obvious,
   for example `wrenchwell_restore_test` (decision D75 used `wrenchwell_20261030_run1_restore`).
2. Dry run (changes nothing): `scripts/ops/restore.sh --database wrenchwell_restore_test --from <backup folder> --env-file <target env> --log <file>`.
   It verifies every checksum of `SHA256SUMS`, refuses a backup from a newer release (a migration this release does
   not know, PLT-02 AC5), and reports whether the target database and folders are empty.
3. Restore: the same command with `--execute` (and `--test` to record it as a restore test). The script creates the
   roles and the database when missing (`Wrenchwell.Tools bootstrap --create-database`), restores the dump in one
   transaction (all or nothing), extracts files and keys, runs `Wrenchwell.Tools migrate` (applies nothing on a
   same-release backup; brings an older backup up to this release and lists what changed) and verifies the audit
   chains (`Wrenchwell.Tools audit-verify`). A target that is not empty is refused unless the name is repeated with
   `--confirm <target>`; then a safety copy of the current target is written first (`--safety-dir`, default next to
   the backup) and the target's schemas are replaced inside the same transaction. A database is never dropped.
4. Point the application at the target (`WW_Db__Name`; in the compose set the files and keys are the project's
   volumes) and start it.

## Verify the restore

All of these must pass before the restored environment is used:

1. **Row counts:** step 5 of the restore compares every table with the backup's `rowcounts.tsv` and fails on any
   difference. To compare a restored copy with a live source directly: `scripts/ops/compare-counts.sh --source <db>
   --target <db> --env-file <env> --log <file>` (read only; lists every table that differs and the migration history).
2. **Audit chain:** the restore runs `Wrenchwell.Tools audit-verify` for every organization ("intact" required). In the
   application: each organization, Audit trail, Seals and verification, Verify; `reporting.v_audit_chain_health` shows
   the last result per organization.
   **Signatures (Run 15 R1, REC-12):** the same command prints a second line per organization, `signatures verified
   (<n> checked, <n> verified, 0 mismatched)`, after re-checking every signature of both stores (work orders and
   records) against its stored content and the live record; it writes one signature verification run (trigger
   `restore`) per organization and exits 1 when any signature mismatches, so the restore script fails the same way as
   on a chain break (step 8b below runs the signature check on its own as well). A mismatch line names counts only; open the
   organization's Audit trail and run Verify signatures (`POST /api/v1/audit/verify-signatures`, audit.view) to see
   which signatures (ids only, at the sites you can see). Do not use the restored environment until both lines pass.
   **Step 8b, signature verify (Run 15 R3, REC-38):** right after the chain check, `scripts/ops/restore.sh` (and the
   `restore.ps1` wrapper, which runs it) runs `Wrenchwell.Tools audit-verify --signatures`. A mismatch fails the restore
   (non-zero exit, "RESTORE FAILED") and the log carries the tool's first-mismatch line (record, signer, signing time).
   Do not use the restored environment until step 8b passes.
3. **Files:** the number of files in `WW_Files__Root` equals the backup manifest; open one document of an asset and
   one export and confirm they download. (The database stores each file's SHA-256; exports can be re-verified with the
   export Verify action, `POST /api/v1/exports/{id}/verify`.)
4. **Sign-in:** an administrator can sign in; MFA still works (the TOTP secrets are in the database).
5. **API smoke:** `GET /healthz` healthy; the asset browser lists assets.

## Single-organization restore

A whole-database restore brings back every organization. One organization's data moves with the per-organization
export and import: `scripts/ops/tenant-export.sh` and `scripts/ops/tenant-import.sh` (see
[tenant-offboarding.md](tenant-offboarding.md)). The import goes only into a database that does not have that
organization (for example a clean installation, or one with other organizations: they are not touched); it keeps the
organization's ids and its audit chain, which is verified after the import, and records the import as an event of
that chain (`organization.imported`). **Not provided in this release:** replacing one organization's data in place in
a live multi-organization installation (PLT-46 AC1, AC6 and AC7: restore of A from its own backup while B keeps
working, with A held in maintenance). Until then: restore the whole-installation backup into a separate database,
export the organization from it, and import it into a clean installation; or ask CascadingWave.

## Evidence

The restore procedure was run for real on 2026-10-31 (decision D75); commands, counts, timings and results are in
[walk-records.md](walk-records.md). Still to do in a packaged environment: sign-in and API smoke against the restored
copy (step 4 and 5 of "Verify the restore"), done by the integrator with the built images.
