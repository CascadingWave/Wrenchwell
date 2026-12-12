---
id: RPT-03
title: "Scheduled report delivery (CSV and print link, per-recipient access, delivery log)"
module: "Reporting and KPIs (RPT) - Scheduled delivery"
priority: Should
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R4, commits 6baaf00 (backend) and the R4b commit (K323-K334): built and verified red then green (R4 integration, structural, vitest, E2E run6-r4 4/4 with 0 failed requests on 16 page checks; affected chains run6-r1/r2/r3 and Run 5 green). Partial items as written in the change set section 6 and the register (no PDF; webhook push disabled by design (RS6); BI views installed mode only and organization-wide (RS8); sandbox created by the operator only (RS7); people not imported (invitations manual)). Disposition: resolved, integration and E2E verified; owed manual check: the webhook create in a real browser (K334)."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md:13 (RPT-03); Runs/Run6/work/grounding_B.md section 3 RPT-03, section 4; grounding_A.md 2.3, 3.5; Addendum Run 6 D12, D13, D21, D22, D26"
parent: "RPT-03 (Module G). Round R4. PARTIAL by ruling RS3 and RS4 (no PDF, no outbound delivery beyond the org's own mail server)."
decisions: ["D12", "D3", "D13", "D21", "D22", "D26", "RS1", "RS3", "RS4", "RS9"]
owner-overlap: "RPT-01 and RPT-02 (saved reports are the content), RPT-19/22 (dashboards as content), RPT-23 and PLT-31 (the CSV writer and the cap), RPT-05 (one ReportAccess gate), RPT-21 (uses this scheduler), PLT-27 and PLT-28 (INotifier, org mail server), INV-24 (recorded-send precedent)"
screens: ["scr-rpt-schedules", "scr-rpt-schedule-form", "scr-rpt-deliveries"]
components: ["ReportScheduleService", "ReportScheduleJob (Worker)", "ReportDeliveryService", "ReportAccess", "CsvStreamWriter", "IAccessEvaluator.ForUserAsync", "INotifier", "IFileService", "ReportingEvents"]
---

# RPT-03 - Scheduled report delivery

## Requirement

Source text (Module G, controlling): "**Scheduled delivery** by email as PDF or CSV; delivery log. **Recipients must be active users with current permission** for the content: the recipient list is checked at each send, a deactivated user or one who lost the permission is dropped, the drop is logged, and the content is limited to what that recipient may see (PD12). Files are produced by the export service (PLT-31) and **sanitized** (formulas neutralized, no secrets). Each scheduled delivery is written to the audit service (PLT-22)."

**PARTIAL by ruling (RS3, RS4).** No PDF engine exists (D58, `docs/prebuild/FunctionalSpec_Wrenchwell_Purchasing_v1.md:10`) and no outbound mail beyond the org's own mail server; email carries no attachment (grounding_A 2.6: `MailTransport` has no attachment path, not found by attachment, BodyBuilder). Delivered: a schedule, a CSV file stored in the product, the print view of the saved report or dashboard, an in-app notification, an ENQUEUED email carrying a LINK (not an attachment), and the delivery log. "By email as PDF" is NOT delivered; it is listed in the Gate 5 package and the not-walked list. Recipients are USERS only (no external address, no vendor address).

Screens: scr-rpt-schedules (list, pause, resume, retire), scr-rpt-schedule-form (single-section form, not a wizard per UI Standard 10.1; data-ww-form `rpt-schedule`), scr-rpt-deliveries (delivery log). Routes live under the ONE lazy parent `reports` (D23; child paths are proposals). Permission area `reports` (D2): create and edit schedules need `reports.create` / `reports.edit`; reading the log needs `reports.view` (own schedules) or `reports.administer` (all). Phone layout 320 px for the list and the log.

REUSE (confirmed paths): Worker job loop `backend/src/Wrenchwell.Worker/Program.cs` (JobLoop) and `Hosting/OrganizationJobs.cs:31-60` (a schedule job is one more line in the per-org list, grounding_A 3.5); claim-row dedupe `app.reminder_log` with `uq_reminder_log_dedupe` (`Data/HandWritten/Run4PmGeneration.cs:10,114`) and the per-source unit of work and catch of `Hosting/ReminderJobs.cs` (CSE-R5-19); `IAccessEvaluator.ForUserAsync` (`Access.Contracts/AccessContracts.cs:223-227`); `INotifier` and `OutboxDelivery` (`Notifications.Contracts/NotificationContracts.cs:8-39`, `Modules.Notifications/OutboxDelivery.cs`); `Modules.Files` for the stored file with a retention stamp; `CsvText` neutralisation (`SharedKernel/CsvText.cs`). NET-NEW: `report_schedule`, `report_schedule_recipient` (or a `recipients` array; Developer decides), `report_schedule_claim`, `report_delivery` (M070), `ReportScheduleJob`, notification type `report_delivered` (seed entry plus template), the three screens. Grounded by search: scheduled report, subscription, cron, NextRunAt, Quartz, Hangfire: only planning digests exist (`IPlanningService.RunDigestsAsync`), no cron scheduler.

### State tables

Schedule (retire only, no DELETE route or grant, D11 pattern): Active > Paused > Active | Retired (any state to Retired with a reason; `retired_at` set; a retired schedule is kept, D21).

| From | To | Who | Event |
|---|---|---|---|
| (new) | Active | `reports.create`, content visible to the creator | `reporting.schedule.created` |
| Active | Paused | owner, `reports.edit`, or `reports.administer` | `reporting.schedule.paused` |
| Paused | Active | same | `reporting.schedule.resumed` |
| Active or Paused | Retired | owner or `reports.administer`, reason | `reporting.schedule.retired` |
| (system) | Paused | job, when the content is retired or the owner loses `reports.view` (logged, owner notified) | `reporting.schedule.paused` (actor system job) |

Delivery run, per schedule and period (the claim row is the dedupe, D26): Claimed > Completed | Failed. Per recipient the `report_delivery` row ends `delivered`, `skipped_no_access`, `skipped_inactive` or `failed`. A period is the org-zone date for daily, the ISO week for weekly, the calendar month for monthly; time of day is in the org zone (`Data/BusinessDate.cs`), a missed period (worker down) is delivered once for the latest due period only (orchestrator default, to confirm), never one run per missed period.

### Recipient-access evaluation (RS3)

For EACH recipient, at EACH run, the job evaluates THAT user with `IAccessEvaluator.ForUserAsync(userId)` (system jobs bypass per-user access, so nothing is inherited from the owner or the job): (1) user active; (2) `reports.view` (print link) or `reports.view` plus `reports.export` (CSV file) held; (3) for every dataset in the content the source-area verb at the site (D2, D3) and, for the CSV, the source area's export or view verb (D13, conservative); (4) rows limited to the recipient's sites; (5) cost columns present only where the recipient holds `work_orders.view_costs` at that site, otherwise ABSENT (never zero); purchasing prices only with purchasing.order or approve (K250). A recipient failing (1) or (2) or holding no source verb is skipped: no file, no notification, one `report_delivery` row `skipped_*` with the reason code, never the content. The schedule owner sees a "N recipients skipped" line; the skipped user is not told what the report contained. A schedule never widens data: the owner's view is not the recipient's view (D11).

### Output and delivery (D12, D13)

Per delivered recipient: (a) a CSV written through `CsvStreamWriter` (cap check before the first byte, 50 000 rows, 422-equivalent logged as `failed` with `export_too_large`, never a truncated file) stored by `IFileService` with a retention stamp, readable only by that recipient (and not by the owner); (b) the print-view link to the saved report (HTML, `@media print`, the as-of label), which re-evaluates the viewer's access on open; (c) an in-app notification; (d) an ENQUEUED email through `INotifier` (type `report_delivered`; subject and body hold the report title, period and a link; no rows, no attachment, no cost value; sent only by the org's own mail server, and sandbox orgs suppress it, D19). The link needs sign-in and the recipient's access at the time of opening (a revoked user gets 404). `report_delivery` stores who, when, method (`in_app`, `email_enqueued`, `csv_file`), status, row count and the content hash; never the rows (D12, D21). Retained 400 days, then purgeable (RS9). One `reporting.delivery.recorded` audit event per recipient delivery attempt (payload: schedule, period, recipient id, method, status, row count; no content) and one `reporting.export.created` for each CSV file produced (D13).

Not built: PDF files, delivery to non-users, attachments, per-recipient custom filters, hourly frequency, custom cron. Frequency set: daily, weekly, monthly (grounding_B: no list stated).

## SME lens notes

AI persona lenses, not experts; no certification claim. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified. Defaults are "orchestrator default, to confirm with a practitioner".

- Raymond Guidry [SME]: the monthly leader summary must arrive without anyone remembering to run it, and must say what it is as of; a late or missing delivery must be visible in the log, not discovered at the meeting [INF].
- Priya Nair [SME]: a scheduled file is the classic leak; re-checking the recipient at every send, not at creation, is the control [V Module G RPT-03 text].
- Walter Fontaine [SME]: the delivery log is a record that a person received a figure; keep who, when, count and hash, never the content [INF].
- Marcus Delacroix [SME]: a weekly backlog file to planners is the use case; skipped recipients must show on the schedule so the owner fixes the list [INF].
- Email goes through the org's own server only and carries a link; if the org has no mail server the in-app notification and the file still exist and the log says `email_enqueued` was not possible (PARTIAL, as today) [V grounding_A 2.6].
- Roles, retention, export, cost disclosure: RS; the stricter option is taken in every line above (tag RS1, RS3, RS5, RS9).

## Acceptance

### RPT-03-AC1: Create a weekly schedule

- **Given** a saved report "Open work orders by site" owned by a Supervisor with reports.create and reports.view, and two active users with reports.view and reports.export
- **When** the Supervisor saves a schedule: weekly, Monday 06:00 in the org zone, format csv plus print link, recipients those two users
- **Then** the schedule is Active, `reporting.schedule.created` is audited with the recipients' ids, the next run is shown in the org zone, and a recipient without reports.view is refused at save with 422 `recipient_no_access` naming the person

### RPT-03-AC2: Run delivers per recipient, link not attachment

- **Given** the schedule above and period 2026-W46
- **When** `ReportScheduleJob` runs at Monday 06:00
- **Then** one claim row exists for (schedule, 2026-W46), each recipient has a stored CSV, an in-app notification, an enqueued email whose body holds the report title, the period and a link and no attachment and no rows, one `report_delivery` row per recipient (methods `csv_file`, `in_app`, `email_enqueued`, status delivered, row count), and `reporting.delivery.recorded` is audited per recipient

### RPT-03-AC3: Content limited to the recipient

- **Given** recipient R1 with work_orders.view at Site A only and no view_costs, and recipient R2 with all sites and view_costs, and a report with a cost column
- **When** the job runs
- **Then** R1's CSV holds Site A rows only and has NO cost column (absent, not zero), R2's CSV holds all sites with the cost column, and R1 cannot open R2's file or link (404)

### RPT-03-AC4: Lost access or deactivated recipient is skipped and logged (negative)

- **Given** R3 deactivated and R4 whose reports.view was removed after the schedule was saved
- **When** the next run executes
- **Then** no file, notification or email is created for R3 or R4, two `report_delivery` rows record `skipped_inactive` and `skipped_no_access`, the other recipients are still delivered, the schedule page shows "2 recipients skipped", and the skipped rows hold no content

### RPT-03-AC5: A retried run delivers nothing twice

- **Given** a completed run for (schedule, 2026-W46), then a worker restart and a second worker running the same cycle
- **When** the job executes again
- **Then** the claim row blocks it, no second file, notification, email or delivery row is created, and a run that crashed after the claim but before the last recipient resumes only the recipients without a delivery row

### RPT-03-AC6: One failing schedule does not stop the others

- **Given** schedule S1 whose saved report was retired and schedule S2 healthy
- **When** the job runs
- **Then** S1 is Paused by the system with a notification to its owner and a logged reason, S2 is delivered, the failure log holds the org id and error type only, and no request or row content is logged

### RPT-03-AC7: Export cap and empty case

- **Given** a schedule whose report returns 50 001 rows for one recipient and another whose report returns 0 rows
- **When** the job runs
- **Then** the first recipient's delivery is `failed` with code `export_too_large`, no partial file exists, the owner is notified; the empty report delivers a file with the header row only and row count 0 (not skipped), and both show the as-of time in the notification

### RPT-03-AC8: Pause, resume, retire and no delete (negative)

- **Given** an Active schedule
- **When** the owner pauses it, resumes it, then retires it, and a client calls DELETE on it
- **Then** each change audits the matching `reporting.schedule.*` event with actor and reason, a paused schedule delivers nothing, a retired schedule never runs again and stays listed, and DELETE is refused (no route, no grant)

### RPT-03-AC9: Tenant, site and permission isolation (negative)

- **Given** a user of organization B, a user without reports.view, and a Site A user asking for a schedule whose content is Site B only
- **When** each requests, edits or reads the log of an organization A schedule
- **Then** B gets 404, the user without the verb gets 403, the Site A user gets 404 for Site B content, nothing is stored, and the isolation class for `report_schedule`, `report_schedule_claim` and `report_delivery` has NC1_ and NC2_ methods that fail on a deliberately unisolated copy

### RPT-03-AC10: Sibling regression, the Run 4 reminders and digests

- **Given** the existing reminder and planning-digest jobs
- **When** the schedule job is added to the cycle and all three run
- **Then** reminder dedupe (`uq_reminder_log_dedupe`) and the digests behave as before, no reminder is sent twice, and a failure in the schedule job does not stop them

## Out of scope here

PDF files (PARTIAL RS4); email to non-users; attachments; vendor or external recipients; the report content itself (RPT-01, RPT-02); the executive summary layout (RPT-21); KPI threshold alerts (RPT-04).

## Open questions

- Whether a missed period should deliver the latest only (lean: yes) or all missed periods.
- Whether monthly should offer "last business day" (lean: day-of-month 1 to 28 only).

## Test notes

unit: period key by frequency and org zone (including a DST change), recipient evaluation matrix. structural: event names registered in `ReportingEvents` with three segments, no `HttpClient` or mail package added (NoEgressAndNoLicenceTests), no DELETE grant on the new tables, migration lock entry, isolation class coverage test. integration: every AC above with a second Worker instance for AC5, per-recipient cost column absence, cap behaviour, recipient removal between runs. frontend unit: form validation (recipients, frequency), skipped-count banner. e2e: create, pause, run via the test hook, read the log at 320 px.
