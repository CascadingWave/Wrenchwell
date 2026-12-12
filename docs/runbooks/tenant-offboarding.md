# Runbook: offboard an organization (tenant)

**Applies to:** installations with more than one organization, mostly the hosted edition. **Who:** a platform operator
(operator console). **Requirement:** PLT-47. **Walk record:** [walk-records.md](walk-records.md).

The operator console never shows an organization's business records. The export is produced by the application under
the organization's own context; the operator sees its status and manifest reference only
(`backend/src/Wrenchwell.Modules.Platform/TenantRegistryService.cs`).

## Steps

1. **Confirm the request** in writing with the organization (who asked, the date the service ends, where the export is
   to be delivered). Check there is no legal hold the organization's administrators know of; holds are honored by the
   application regardless.
2. **Start offboarding.** Operator console, organization, Start offboarding, with the reason. The organization must be
   active or suspended. All its sessions end. (`POST /api/v1/operator/tenants/{id}/offboarding/start`.)
3. **Request the complete export.** Operator console, organization, Exports, Request export. The job runs in the
   background; wait until its status is succeeded. The export contains every record of the organization with a
   manifest of SHA-256 hashes. (`POST /api/v1/operator/tenants/{id}/exports`.) One table is left out by name: each
   person's own interface settings (`app.person_preference`: menu, favorites, recent items, view options, saved filters)
   are not tenant records (Orchestrator ruling 2026-11-01; `ExportExclusions.PersonalTables`).
   - Alternative for very large organizations or a move to another installation (same content, produced on the
     server, written to a folder): `scripts/ops/tenant-export.sh --database wrenchwell_prod --org <code> --out
     /var/backups/wrenchwell/<code>-export --env-file /etc/wrenchwell/wrenchwell.env --log <file>`. The folder holds the
     export zip, `organization.json`, `globals.json` and `SHA256SUMS`; the request and completion are audit events of
     the organization, and the export appears in its export list.
4. **Deliver the export** to the organization by the agreed secure route, then record the delivery: to whom and how
   (up to 300 characters). (`POST /api/v1/operator/tenants/{id}/offboarding/export-delivery`.) Keep or purge cannot be
   chosen before the delivery is recorded.
5. **Choose keep or purge**, with a reason. (`POST /api/v1/operator/tenants/{id}/offboarding/decision`.)
   - **Keep** (the default) changes nothing: the records stay, protected as before.
   - **Purge** runs the organization's approved purge policies through the retention engine. Records inside their
     retention period or under legal hold are **refused** and stay. Each purge is recorded with its rule version and a
     manifest hash, referenced from the platform ledger without business content. Users and assets are never
     hard-deleted.
6. **Complete offboarding.** Operator console, organization, Mark offboarded, with the reason.
   (`POST /api/v1/operator/tenants/{id}/offboarding/complete`.)
7. **Backups:** older backups still contain the organization's data. They age out with the backup rotation; note the
   last backup date that contains the organization in the offboarding record.

## Moving an organization to another installation

1. Steps 1 to 4 above in the source installation, with `scripts/ops/tenant-export.sh` (the import needs its folder).
2. The target installation must be at the **same release** (same migrations) and must **not** have an organization
   with that code: do not provision it in the console; the import creates the organization itself, with its original
   identifiers.
3. Dry run, then import: `scripts/ops/tenant-import.sh --database <target db> --org <code> --from <export folder>
   --env-file <target env> --log <file>`, then the same with `--execute` (optionally `--admin-email <administrator>
   --admin-password-file <file>`). The import checks `SHA256SUMS`, then every entry against the export manifest, the
   schema version, the migration list and the chain result at export; any mismatch applies nothing. It loads the
   organization in one transaction (an interrupted import leaves nothing behind), writes its stored files with their
   SHA-256 checked, records `organization.imported` in the organization's own audit trail and verifies the chain.
   Other organizations of the target are not touched.
4. What does not travel (decision A7: no authentication material in an export): sessions, second factors, recovery
   codes and reset requests are not imported; every password is replaced by one that matches nothing and must be
   changed (users use "forgot password", which needs the organization's mail settings; the mail server password is
   cleared and must be entered again); invitation, API key and badge tokens are replaced (re-issue them). The
   administrator named with `--admin-email` gets the password from the file, must change it at first sign-in and
   enrols the second factor again (audited as `security.import_admin_password_set`).
5. Compare: the import prints, per table, "n of n rows"; the only tables with fewer rows are the authentication
   tables above and installation-wide reference rows (rule sets, templates) that the target has itself.
   `scripts/ops/compare-counts.sh --source <db> --target <db> --org <code>` compares the two databases directly.
6. Then choose keep or purge in the source.

## Evidence

The export and import were walked on 2026-10-31 (organization acme into a clean database and again into a database
holding another organization); see [walk-records.md](walk-records.md). The import keeps the organization's audit
history and continues the same chain with an import event; it does not start a new chain.
