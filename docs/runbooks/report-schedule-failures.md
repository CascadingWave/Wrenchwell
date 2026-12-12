# Runbook: report schedule failures and the delivery log

**Date:** 2026-11-10 (Run 6 R4c docs, O4). **Applies to:** the Run 6 build. **Who:** the IT person who runs Wrenchwell for
the Worker checks; a schedule owner or an organization administrator (`reports.administer`) for the delivery log.
Requirements: RPT-03, RPT-21 (Addendum D12, D26; rulings RS3, RS5; forks K327, K329, K332). Code:
`backend/src/Wrenchwell.Hosting/ReportScheduleJob.cs`, `Wrenchwell.Modules.Reporting/ReportScheduleService.cs`; tables
`app.report_schedule`, `app.report_schedule_recipient`, `app.report_schedule_run`, `app.report_delivery` (M072).

## What the job does

`ReportScheduleJob` runs in every Worker cycle after the KPI snapshot job. Per organization it takes the active schedules
whose next slot (organization wall time) has come, oldest first, at most rule `reporting.schedule` `max_per_cycle` (20).
Each schedule runs in its own units of work and its own catch, so one failing schedule never stops the others:

1. **Claim.** One row in `app.report_schedule_run` per schedule and period (`uq_report_schedule_run_period`), inserted and
   **committed first**. A missed period is delivered once, for the latest due slot only.
2. **Each recipient, as that user.** The job evaluates the recipient's own access (`IAccessEvaluator.ForUserAsync`) before
   building anything: the content is that person's sites and cost right only. Nothing is inherited from the owner.
3. **Complete.** The run is marked `completed` with recipient, delivered, skipped and failed counts, and the next slot is
   stored.

A delivery is an in-app notification plus an **enqueued** email through the organization's own mail server (a link, never
rows or an attachment), and for CSV schedules a stored file readable by that recipient only. Wrenchwell sends nothing
anywhere else; there is no PDF.

## Claim rows

`app.report_schedule_run.status` is `claimed`, `completed` or `failed`; `attempt` is 1 or 2.

| Situation found on the next cycle | What happens |
|---|---|
| `completed` | nothing is delivered again; only the next slot moves on |
| `claimed`, claimed less than `claim_timeout_minutes` (15) ago | another worker holds it; left alone |
| `claimed`, older than the timeout (a worker died) | taken over: the claim time is refreshed and the run continues |
| `failed`, attempt 1 | **taken over once**: attempt 2; only recipients without a delivery row are processed |
| `failed`, attempt 2 | not retried; the next slot moves on |

A retried run never delivers to a recipient who already has a delivery row for that run (K332). A schedule whose saved
report or dashboard was retired is paused by the system, its owner is told, and the run is failed with reason
`source_retired`.

## Skipped recipients and why

| `report_delivery.status` | `reason_code` | Meaning | Removed from the schedule? |
|---|---|---|---|
| `skipped_inactive` | `recipient_inactive` | the user is deactivated | yes; the owner gets one notice |
| `skipped_no_access` | `access_lost` | no longer holds `reports.view`; or `reports.export` for a CSV or the executive summary; or fails the export rule of the report (`reports.export` plus the source area's export verb, K327) | yes; the owner gets one notice |
| `skipped_no_access` | `no_source_access` | lacks the source permission of the content at every site | no (it may come back) |
| `failed` | `export_too_large` | the recipient's rows exceed the export cap (`reporting.export`); a truncated file is never sent | no |
| `failed` | `schedule_retired`, `source_retired`, `file_failed` | the schedule or its source was retired, or the file could not be stored | no |

To restore a removed recipient, fix their access first, then add them to the schedule again (recipients are checked again
at save).

## How to read the delivery log

- **Screen:** Reports, Schedules, **Delivery log** (`/reports/schedules/deliveries`); a delivery opens at
  `/reports/schedules/deliveries/{id}`, with **Download CSV** for the recipient's own file.
- **API:** `GET /api/v1/reports/deliveries?scheduleId=<id>` (or `mine=true`). A person sees their own deliveries and those of
  the schedules they own; `reports.administer` sees the whole organization. At most 500 rows, newest first.
- **One row per recipient and method:** `csv_file`, `in_app`, `email_enqueued`. A recipient with `in_app` but no
  `email_enqueued` row had no email enqueued (for example no mail server configured); the Worker logs "the email to a
  recipient was not enqueued (<outcome>)".
- **What a row holds:** who, when, period, method, status, reason, row count, content hash and whether cost was included.
  **Never the rows.** The file link is shown only to the recipient and only while they still have the access the content
  needs (404 otherwise).
- Every recorded delivery or skip writes the audit event `reporting.delivery.recorded`.

## Checks when deliveries stop

1. **Worker healthy?** `GET /healthz` on port 5401; see [worker-catch-up.md](worker-catch-up.md).
2. **Worker log** (organization id and error type only, never content): "Report schedule job failed for organization
   {OrgId} ({ErrorType})", "Report schedule {ScheduleId} failed for organization {OrgId} ({ErrorType})", "a recipient
   delivery failed ({ErrorType})".
3. **Schedule state:** Active (not Paused or Retired), and the next run time shown on the schedule is in the past.
4. **Run row** for the period (read-only query, database name explicit, tenant scope set as for any `app` read):

   ```sql
   SELECT period_key, status, attempt, claimed_at, finished_at, error_type,
          recipient_count, delivered_count, skipped_count, failed_count
   FROM app.report_schedule_run WHERE schedule_id = '<schedule id>' ORDER BY claimed_at DESC LIMIT 5;
   ```

5. **Mail:** in-app rows present but no email rows: check the organization's mail settings and the outbox.

There is no manual trigger for a schedule run and no "Send now" for a schedule (K327, K329): wait for the next Worker
cycle. The monthly executive summary has its own recorded send (Reports, Monthly executive summary, **Record the send**),
which writes the same kind of delivery rows.

## Do not

- Do not edit or delete `report_schedule_run` or `report_delivery` rows to force a re-send. The delivery log is
  append-only (no UPDATE or DELETE grant); a hand-edited claim row would bypass the once-only rule. Delivery rows are kept
  400 days (`reporting.schedule` `delivery_retention_days`; the purge is left to a later owner-run path, RS9).
- Do not add a non-user (an outside address or a distribution list) as a recipient; recipients are users of the
  organization only.
