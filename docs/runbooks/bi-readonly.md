# Runbook: BI read-only access (installed mode)

**Date:** 2026-11-10 (Run 6 R4c docs, O4). **Applies to:** the Run 6 build, **installed edition only**. **Who:** the
licensee's database administrator (PostgreSQL superuser or the `ww_owner` role). Requirement: RPT-24 part B (Addendum D27
as revised by A1; ruling RS8; fork K323). SQL: `backend/src/Wrenchwell.Data/Migrations/Sql/M072_ReportingDeliveryPlatform.sql`
section 12.

**Hosted edition: not offered.** `reporting.register_bi_login` refuses an organization whose deployment mode is not
`installed`. Hosted customers use CSV exports and the API (`/api/v1/reports/{code}/rows`, `/api/v1/kpis/...`; see
[../api/versioning.md](../api/versioning.md)).

## What a BI login can read

Five views in schema `reporting`, each limited to the one organization the login is registered to:

| View | Content |
|---|---|
| `reporting.bi_work_orders` | work order ids, number, site, type, priority, status, flags, dates, reopen count |
| `reporting.bi_pm_cycles` | PM cycle ids, asset, site, due and completed dates, outcome, flags, KPI definition version |
| `reporting.bi_assets` | asset ids, tag, class, location, site, criticality, status, install and retire dates |
| `reporting.bi_downtime` | out-of-service intervals per asset with start, end and hours |
| `reporting.bi_kpi_snapshots` | stored KPI snapshots (value, numerator, denominator, version, as of), cost KPIs excluded |

Column grants hold ids, codes, status, dates, flags and counts only: **no cost, personal, free-text or audit column**. The
views are **organization-wide: site scope is not enforced** (RS8). Give a BI login only to people who may see every site.

## How the isolation works

- `ww_reporting` is a NOLOGIN role (not superuser, not BYPASSRLS; migration M072 refuses otherwise). The bootstrap step
  creates it (`Wrenchwell.Tools bootstrap`, because `ww_owner` cannot create roles).
- Row-level security policies `ww_bi_read ... FOR SELECT TO ww_reporting` on the base tables call
  `reporting.current_bi_org()`, which looks up the organization registered for the login in `reporting.bi_login` (keyed by
  the role's oid). An unregistered login reads no rows.
- No session setting is involved: a `SET app.org_id = ...` in a BI session changes nothing (tested,
  `R4ApiTests.RPT24_AC7_NC1_GivenRegisteredLogins_WhenSelecting_ThenOwnOrganizationOnlyAndSetDoesNotWiden`). Do **not** use
  `ALTER ROLE ... SET app.org_id`; it is not the mechanism and grants nothing.
- One login role per organization. A role registered to one organization cannot be registered to another until it is
  unregistered.

## Create a BI login

Run as a superuser (or `ww_owner` where noted), with the database name explicit. Read the password from a file; never type
it on a command line or paste it into a ticket. Replace `bi_acme` and the organization id.

1. **Find the organization id** (read-only):

   ```sql
   SELECT id, code, deployment_mode, status FROM platform.organization WHERE code = '<org code>';
   ```

   `deployment_mode` must be `installed` and `status` `active`.

2. **Create the login role** (superuser; a role must not be superuser, CREATEROLE or BYPASSRLS):

   ```sql
   CREATE ROLE bi_acme LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
   ```

   Set its password with `\password bi_acme` in psql (prompted, not echoed), or from the password file.

3. **Grant membership of `ww_reporting` only** (not `ww_app`, `ww_owner` or `ww_operator`; registration refuses those):

   ```sql
   GRANT ww_reporting TO bi_acme;
   ```

4. **Allow connection to the Wrenchwell database:**

   ```sql
   GRANT CONNECT ON DATABASE <database name> TO bi_acme;
   ```

   and add a `pg_hba.conf` line for the BI host only, with `scram-sha-256` and TLS (`hostssl`).

5. **Register the login to the organization** (superuser or `ww_owner`):

   ```sql
   SELECT reporting.register_bi_login('bi_acme', '<organization id>');
   ```

   It returns the registration id. Refusals: the role does not exist (42704); the role is not a plain login member of
   `ww_reporting` (WW001 `ck_bi_login_role`); the organization does not exist (`fk_bi_login_org_id`); the organization is
   not installed mode (`ck_bi_login_installed_only`); the role is registered to another organization
   (`ck_bi_login_one_org`). Registering again to the same organization returns the existing id.

6. **Check** as the BI login: `SELECT count(*) FROM reporting.bi_work_orders;` returns the organization's rows; a direct
   `SELECT` of a base column outside the grant, or any write, answers 42501.

Record the creation in the operations register (`ops-record`) with who asked and for which organization.

## Rotate the password

```sql
ALTER ROLE bi_acme PASSWORD NULL;   -- optional: lock first
\password bi_acme                   -- set the new one (prompted)
```

The registration is unchanged. Update the BI tool's stored credential.

## Remove access

1. **Unregister** (superuser or `ww_owner`); the registry row is kept with `revoked_at`, never deleted:

   ```sql
   SELECT reporting.unregister_bi_login('bi_acme');
   ```

   From then on the login reads no rows (fail closed).

2. **Drop the role** when it is no longer needed:

   ```sql
   REVOKE CONNECT ON DATABASE <database name> FROM bi_acme;
   REVOKE ww_reporting FROM bi_acme;
   DROP ROLE bi_acme;
   ```

   A new role created later with the same name is a different oid and is **not** registered: register it explicitly.

3. Remove the `pg_hba.conf` line and record the change in the operations register.

## Do not

- Do not grant `ww_app`, `ww_owner` or table-level SELECT to a BI login; do not grant the BI views to `PUBLIC`.
- Do not register one login for several organizations, or a login for a hosted organization.
- Do not edit or delete rows of `reporting.bi_login` by hand; use the two functions.
