# Runbook: KPI snapshot catch-up and recompute

**Date:** 2026-11-10 (Run 6 R4c docs, O4). **Applies to:** the Run 6 build. **Who:** the IT person who runs Wrenchwell for
the Worker checks; an organization administrator (`reports.administer`) for a recompute. Requirements: RPT-07, RPT-14
(Addendum D5, A3; forks K281, K287). Code: `backend/src/Wrenchwell.Hosting/KpiSnapshotJob.cs`,
`Wrenchwell.Modules.Reporting/KpiSnapshotService.cs`. Related: [worker-catch-up.md](worker-catch-up.md).

## What the job does

KPI trend lines, dashboards, the operations page and the executive summary read stored **snapshots** (`app.kpi_snapshot`),
always labelled "As of <computed time>". Live tiles and operational lists are computed on request and never cached.

The Worker runs `KpiSnapshotJob` in the organization job cycle (`OrganizationJobs`), per organization, in its own unit of
work, as the system actor:

1. **Once per organization business day**, after the hour in rule data `reporting.snapshot` `hour` (default 2, organization
   time zone), so late entries for the closed day settle first. The day's marker is a `background_job_record` of kind
   `kpi_snapshot`; it is the job's heartbeat and is written only after the work ran.
2. **One worker at a time:** a per-organization advisory try-lock
   (`pg_try_advisory_xact_lock(hashtextextended('reporting.kpi_snapshot:<organization id>', 0))`). A second Worker writes
   nothing for that organization in that cycle.
3. **Closed periods only**, per site in the site's own time zone. A period that has not ended at the site is never stored.
4. Threshold alerts (RPT-04) are evaluated after the snapshots in the same unit of work, inside a savepoint: an alert failure
   is logged and never undoes the snapshots.

## How it catches up

For each KPI that has a calculator (definition-only and live-only KPIs are skipped) and each site:

- **First run for an organization:** writes the last closed day, the last closed week and the last closed month. There is
  **no back-fill**: history starts with the first snapshot.
- **Later runs:** write every closed day since the last stored day snapshot, at most rule `reporting.snapshot`
  `catchup_days` (default 31) days back, plus the last closed week and the last closed month.
- **Organization roll-up** (scope "all"): written only when every site has a row for the period; it is the sum of the site
  rows (ratios are recomputed from the summed parts, never averaged).
- **Repair pass:** the trailing `repair_days` (default 7) closed days that already have a row are recomputed; a new row
  (`compute_reason = late_entry`) is written only when the figure changed, and never across a KPI version change.
- **Idempotent:** inserts use `ON CONFLICT DO NOTHING` on the unique key (KPI, scope, site, period kind, period start), so a
  re-run or a second worker writes nothing twice.

**What is not caught up automatically after a long outage** (Worker down for longer than the windows above):

- days older than `catchup_days` before the restart;
- weeks and months other than the last closed week and month (each run writes only the latest one).

These periods show "No data" in the trend. Fill them, if wanted, with a recompute (below); each one needs a reason.

## Checks

1. **Is the job running?** The Worker is healthy (`GET /healthz` on port 5401) and the organization has a
   `background_job_record` of kind `kpi_snapshot` for today's business date after the snapshot hour (read-only query, database
   name explicit). The Worker log line on success is "KPI snapshot run for organization {OrgId}: {Written} row(s) written,
   {Repaired} repaired" (only when something was written).
2. **A failure** is logged as "KPI snapshot job failed for organization {OrgId} ({ErrorType})": the organization id and the
   error type only. The cycle carries on with the other organizations and jobs. Fix the cause (database reachable, rule data
   present); the next cycle catches up within the limits above.
3. **A KPI shows "No history yet"** the day after onboarding: expected until the first run after the snapshot hour.
4. **A KPI shows "Definition only, not yet computed":** it has no calculator in this release (K280); nothing to fix.
5. **The organization roll-up is missing but site rows exist:** one site has not closed the period yet (a later time zone)
   or has no row; it appears on a later cycle.

## Recompute a closed period (with a reason)

Use this when source records for a closed period were corrected and the stored figure should be restated, or to fill a
period the job did not write.

- **Screen:** Reports, KPI library, open the KPI's trend, **Recompute this period** (or **Compute now** for a period without
  a value). Enter the period start (a Monday for a week, the 1st for a month), optionally a site, and the reason.
- **API:** `POST /api/v1/reports/kpis/{code}/snapshots/recompute` with `X-Client-Operation-Id`; body `periodKind`
  (`day`, `week` or `month`), `periodStart`, optional `siteId`, `reason` (5 to 300 characters).
- **Who:** `reports.administer`, plus the KPI's source permission at the site; the organization roll-up (no `siteId`) needs
  the source permission at every site (403 `report_source_forbidden` otherwise).
- **Refusals:** 422 `snapshot_period_open` (the period has not ended), 422 `kpi_not_computed` (no calculator), 422 reason
  or period errors, 409 when someone recomputed the same period at the same moment (reload and retry).
- **What it writes:** a NEW snapshot row computed under the KPI version in force at the period end, naming the row it
  supersedes (`supersedes_id`), with the reason, and the audit event `reporting.snapshot.recomputed` (old and new value,
  kind `initial` or `recompute`; a cost value is left out when the person may not see cost).

## What never rewrites

- A stored snapshot row is never updated or deleted: `ww_app` holds SELECT and INSERT only on `app.kpi_snapshot`, and the
  delete and truncate triggers refuse every role. A correction is a new row; the superseded row stays in the history.
- A new KPI definition version never restates a stored period: versions take effect from a date that is not in the past,
  each row keeps the version it was computed with, and the repair pass skips a period whose version changed. A trend that
  spans two versions is marked "Mixed rules".
- Never fix a figure with SQL, and never delete the day marker to force a run.
