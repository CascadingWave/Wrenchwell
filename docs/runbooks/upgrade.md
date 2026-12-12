# Runbook: upgrade Wrenchwell (and roll back)

**Applies to:** installed and hosted editions. **Who:** the installation's IT administrator. **Time:** plan for a
maintenance window; the application is stopped while migrations run. **Walk record:** [walk-records.md](walk-records.md).

## What an upgrade changes

- New container images for the API, the background worker, the web front end and the reverse proxy (Caddy, decision D76).
- Database migrations: only additive ones. Applied migrations are never rewritten (a checksum test,
  `backend/tests/Wrenchwell.Tests.Structural/migrations.lock.json`, guards this in every build). The migrate step runs
  as the owner role `ww_owner` through `Wrenchwell.Tools migrate`; the API never holds owner credentials (decision D35).
- The idempotent system seed (rule data, templates, baseline lists) is re-applied by every migrate run (decision D19).
- Pack content is reloaded by `Wrenchwell.Tools load-packs` when the release includes pack changes.

What an upgrade never does: delete records, change audit rows, or change retention periods. Any release note that
says otherwise is wrong; stop and contact CascadingWave.

## Before the window

1. Read the release notes for the target version: the migrations it adds and any manual step.
2. Confirm you have a **recent, verified backup** and that restore has been rehearsed ([restore.md](restore.md)).
3. Run the preflight check against the production database:
   - command: `scripts/ops/preflight.sh --installed --database wrenchwell_prod --env-file /etc/wrenchwell/wrenchwell.env --log /var/log/wrenchwell/preflight.log`
   - It must report: container runtime available, disk space for a full backup plus the new images, the ports in use
     by the current installation only, every required setting present (`WW_Db__Name`, `WW_Files__Root`,
     `WW_DataProtection__KeyPath`, the `*PasswordFile` settings, and `WW_Web__SecureCookies=true` behind TLS: it defaults to false, see `docs/security/authentication-and-mfa.md`), every secret file readable, the database reachable, the new release's images loaded (`docker load -i
     wrenchwell-images-<version>.tar` first).
4. Tell the organizations' administrators the window (the application signs everyone out when it stops).
5. Check that no export or import is running (operator console, job monitor).

## Upgrade

1. Dry run (checks and prints the plan): `scripts/ops/upgrade.sh --database wrenchwell_prod --version <release tag>
   --backup-dir /var/backups/wrenchwell --env-file /etc/wrenchwell/wrenchwell.env --log /var/log/wrenchwell/upgrade.log`
2. The same command with `--execute` (add `--images <tar>` to load the images in the same run). It takes a
   **pre-upgrade backup first** (database, files folder, Data Protection keys, with `scripts/ops/backup.sh`); if the
   backup fails the upgrade is refused, nothing is changed and the operations register shows the upgrade as refused
   (PLT-02 AC1).
3. The script then, in order: stops web, worker and api (`docker compose stop`); loads the images when `--images` is
   given; sets `WW_VERSION` to the new tag in the env file (a copy `<env>.before-upgrade-<time>` is kept); runs
   `Wrenchwell.Tools migrate` (migrations, audit partitions ahead, system seed, packs); starts the services
   (`docker compose up -d`: api first and healthy, then worker and web); waits for all three to be healthy and for
   `GET <WW_PUBLIC_URL>/healthz` (`--health-timeout`, default 240 s); verifies every organization's audit chain
   (`Wrenchwell.Tools audit-verify`); writes the upgrade to the operations register.
4. Any failure in step 3 starts the rollback automatically (below), unless `--no-auto-rollback` was given.
5. Record the pre-upgrade backup folder name it prints. You need it for a manual rollback.

## Smoke checks after the upgrade

The script runs these; repeat them by hand if it reports a failure:

1. `GET /healthz` through the reverse proxy returns healthy (the script checks it, and the container health of api,
   worker and web).
2. Operator console, About and diagnostics: the version shown is the target version; migrations applied lists the new
   migrations; no migration is pending.
3. Sign in as an administrator of one organization; open the asset browser and one asset.
4. Audit chains: the script runs `Wrenchwell.Tools audit-verify` for every organization. In the application: Audit
   trail, Seals and verification, Verify; the result must be "intact". A break here is an incident
   ([incident.md](incident.md), audit chain break).
5. Job monitor: background jobs (notifications outbox, seals, retention) run on their schedule within one cycle.

## Roll back

Roll back when a smoke check fails and the cause is not a simple configuration slip you can correct in minutes.

1. Do not let users back in.
2. The upgrade script rolls back by itself when one of its steps fails. By hand (after `--no-auto-rollback`, or when a
   problem shows up later): `scripts/ops/upgrade.sh --rollback --database wrenchwell_prod --from <pre-upgrade backup
   folder> --previous-version <tag> --env-file /etc/wrenchwell/wrenchwell.env --log <file> --execute`. Either way it
   stops the containers, puts the previous `WW_VERSION` back, restores the pre-upgrade backup into the same database
   with `scripts/ops/restore.sh --confirm` (migrations are not reversed in place: a safety copy of the failed state is
   written next to the backup, then the database's schemas are replaced from the backup in one transaction; the
   database is never dropped), restores files and keys, checks row counts against the backup, verifies the audit
   chains, starts the previous images and checks health. The register shows the attempt as rolled back (the
   pre-upgrade backup and the rollback restore are recorded again, because the register lives in the restored
   database).
3. Run the smoke checks again against the previous version.
4. Anything recorded by users between the upgrade and the rollback is lost by the restore. That is why users stay out
   until the smoke checks pass.
5. Open an incident record ([incident.md](incident.md)) with the failure and send it to CascadingWave.

## Rehearsal

`--simulate-failure <point>` fails the upgrade on purpose at `backup`, `after-backup`, `mid-migration` (first creates
the table `platform.zz_simulated_partial_migration` so the rollback is seen to remove a partial migration),
`before-health` or `health`. With `--no-containers` the docker compose steps are logged and not run while the backup,
migrate, restore, audit verification and register steps run for real (host mode: `--pg-container`, `--tools-cmd`).
The R6 rehearsal (O4: rollback shown working) is recorded in [walk-records.md](walk-records.md); the container steps
(stop, image switch, start, health) are still to be walked once with the built images.

## Tested: upgrading to a second release (Run 2 C-09)
`scripts/ops/tests/upgrade-second-release.test.sh` performs a real upgrade from release N (92a428e, 18 migrations)
to N+1 (this branch) on a throwaway database in host mode (`--no-containers`): row counts kept, the applied migration
list equals the new release's list, the upgrade register row records from and to, the audit chains verify. It also
restores a backup taken after the upgrade with release N's own tools and sees the refusal ("the backup is from a newer
release", nothing applied), and restores an N backup with N+1 (the extra migrations are applied). The cheap variant
`scripts/ops/tests/newer-backup-refusal.test.sh` (no database, no container) runs in CI. From Run 2 the refusal names
both versions (the backup's last migration and the last one this release knows). Not walked: the container steps
(stop, image switch, start, health) of a real installation.

A change of the public host name during an upgrade invalidates every passkey (docs/install/README.md).

## Upgrading to the Run 2 release: what it adds

- **Migrations M026 to M028, all additive** (`backend/src/Wrenchwell.Data/Migrations/Sql/`, locked in
  `backend/tests/Wrenchwell.Tests.Structural/migrations.lock.json`): M026 adds five columns and an installation-wide
  unique index on credential ids to `app.passkey`; M027 adds five SAML columns to `app.identity_provider` and the table
  `app.saml_assertion_seen`; M028 adds `app.asset_class.is_portable` (default false, so no existing class becomes
  portable) and the table `app.custody_record`. No column is dropped or renamed; existing OIDC providers and passkey
  rows keep their values (the new columns take their defaults). The migrate step applies them with the system seed
  (new: the custody permission area, four custody notification types and templates, the `assets.custody` rule set,
  the `custody_record` record type).
- **One-time baseline upgrade by the Worker.** Migrate does not change existing organizations' roles. When the
  Worker starts (after the API, in the upgrade script's start order), before its first job cycle, it gives every active
  or suspended organization's baseline roles the default custody grants and creates the "Custody condition" list
  (`TenantBaselineUpgrades.RunAsync`, `TenantProvisioning.EnsureBaselineUpgradesAsync`). A role that ever held a
  custody grant, and every custom role, is left alone; each changed role gets a `role.updated` audit event by the
  system actor. It runs at every Worker start and changes nothing the second time. A failure for one organization is
  logged (`Baseline upgrade failed for organization {OrgId}`) and the others continue; the next Worker start retries
  it. Smoke check: in an existing organization, an administrator sees **Custody** in the Assets menu; the Planner,
  Supervisor, Technician and Auditor roles list custody permissions (Roles page).
- **Settings to review** (all optional): `WW_DataProtection__CertificateFile` and `WW_DataProtection__CertificatePasswordFile`
  (key ring encryption, [key-rotation.md](key-rotation.md); unset, every start logs a warning);
  `WW_Web__AuthRequestsPerWindow` and `WW_Web__AuthWindowSeconds` (credential route limit, defaults 20 per 60 s; see the
  compose note in docs/security/authentication-and-mfa.md); the public address `WW_PUBLIC_URL`, which SAML uses for
  the SP entityID and the ACS address and passkeys use as relying party id.
- **Old links** (invitation, password reset, operator setup issued before the upgrade) keep working for this release
  with a `Deprecation: true` header; the next release removes them.
- **Rehearsed by** the C-09 test above (`scripts/ops/tests/upgrade-second-release.test.sh`, dev machine only, not in
  CI): release N+1 is the built worktree it runs in, so re-run it on the release candidate to cover M028 and the
  Worker's baseline upgrade (the Worker is not started by that test; the baseline upgrade itself is covered by the
  integration test `GivenOrganizationWithoutCustodyGrants_WhenUpgradeRuns_*`).

