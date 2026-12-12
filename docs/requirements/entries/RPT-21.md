---
id: RPT-21
title: "Monthly executive summary (print view and recorded send)"
module: "Reporting and KPIs (RPT) - Executive summary"
priority: Should
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R4, commits 6baaf00 (backend) and the R4b commit (K323-K334): built and verified red then green (R4 integration, structural, vitest, E2E run6-r4 4/4 with 0 failed requests on 16 page checks; affected chains run6-r1/r2/r3 and Run 5 green). Partial items as written in the change set section 6 and the register (no PDF; webhook push disabled by design (RS6); BI views installed mode only and organization-wide (RS8); sandbox created by the operator only (RS7); people not imported (invitations manual)). Disposition: resolved, integration and E2E verified; owed manual check: the webhook create in a real browser (K334)."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md:46 (RPT-21); Runs/Run6/work/grounding_B.md section 3 RPT-21, section 4; Addendum Run 6 D5, D11, D12, D21"
parent: "RPT-21 (Module G). Round R4. PARTIAL by ruling RS3 and RS4 (no PDF, no outbound delivery)."
decisions: ["D12", "D5", "D7", "D11", "D3", "D21", "RS1", "RS3", "RS4", "RS12"]
owner-overlap: "RPT-03 (the scheduler and delivery log, built first), RPT-20 (the operations-leader tiles it reuses), RPT-19, RPT-08 and RPT-14 (definitions, targets), RPT-27 (budget vs actual), INV-24 (print view plus recorded send precedent)"
screens: ["scr-rpt-exec-summary", "scr-rpt-schedule-form"]
components: ["ExecSummaryDefinition (catalog report with print template)", "ExecSummaryBuilder", "ReportScheduleJob (RPT-03)", "ReportDeliveryService", "KpiSnapshotReader", "ReportAccess", "ReportingEvents"]
---

# RPT-21 - Monthly executive summary

## Requirement

Source text (Module G, controlling): "**Monthly executive summary** generated and emailed on a schedule as PDF, with the same numbers as the dashboard. **Sent only to active users with current permission** (same rules as RPT-03: checked at each send, content limited to the recipient's scope, output sanitized, delivery audited; PD12)."

**PARTIAL by ruling (RS3, RS4).** No PDF engine (D58) and no outbound mail beyond the org's own mail server. Delivered: a print-ready HTML view (scr-rpt-exec-summary, `@media print`, same approach as `purchasing/po-print.ts` and `Labels/LabelDocuments.cs:9`), a stored delivery record of that view per recipient, an in-app notification and an ENQUEUED email carrying a link (RPT-03 mechanics; no attachment). "Emailed as PDF" is NOT delivered; listed in the Gate 5 package and the not-walked list.

Screens: scr-rpt-exec-summary (the view; also opened from a notification link; route under the one lazy parent `reports`, child path a proposal) and scr-rpt-schedule-form (RPT-03; a schedule of kind `exec_summary`, frequency monthly only). Permission: `reports.view` to open, `reports.create` to schedule; the content is limited to the viewer's own access (D3). Phone layout 320 px (tiles stack); print layout A4 or Letter, one to two pages.

Content (fixed layout, orchestrator default, to confirm with a practitioner): period header (calendar month in the org zone), as-of line, then tiles built from the SAME `kpi_snapshot` rows that the role dashboard and the operations-leader page read (D5, D11): backlog (open orders by age bucket), overdue count (rule in force shown), PM compliance and schedule compliance, downtime hours and availability, maintenance cost and cost vs budget (only with `view_costs` and a budget set), stock value and slow movers, data-quality open count, top five assets by downtime. Each tile shows value, target and trend direction where a target exists, the KPI definition version and a one-line definition. A tile whose source is not set up says "not set up" (never blank or zero); a tile the viewer may not see is OMITTED for the cost family and replaced by "Not available for your role" (D3). A mixed-rules rollup is labelled "mixed rules" (RPT-09). Month-end values come from the snapshot of the last day of the month; if that snapshot is missing the tile says "No snapshot for this month" and the summary is still produced (conservative: never recomputed live and presented as month-end).

"Same numbers as the dashboard": the view reads snapshot rows and the stored `definition_version`; it never recomputes a KPI with a second derivation (stack-rules.md:38). A structural test fails if the builder contains its own KPI arithmetic.

REUSE (confirmed paths): `.ww-kpi` tile CSS (`frontend/src/styles/ww.css:113-115`), `.ww-asof` (`ww.css:312`), print CSS (`ww.css:288,515`), print-view precedent `frontend/src/app/features/purchasing/po-print.ts`, the RPT-03 scheduler and delivery log (D12), recorded-send precedent `purchase_order_send_record` (grounding_A 3.4). NET-NEW: the exec-summary definition and builder, the stored summary (`report_delivery` row with format `print_link`; the rendered HTML is NOT stored, only the snapshot ids and a content hash, so a later view is rebuilt from the same snapshot rows and the viewer's access), the screen. Grounded by search: executive, summary, scorecard, KPI tiles: only operator tenant detail uses `.ww-kpi`; no summary exists.

### State table (delivery of one summary period)

| From | To | Rule |
|---|---|---|
| (claim) | Claimed | claim row per (schedule, month), unique (D26) |
| Claimed | Delivered | per recipient: access evaluated, view stored as a delivery, notification and enqueued email |
| Claimed | Skipped | recipient inactive or without access: `skipped_inactive` / `skipped_no_access`, logged, no content |
| Claimed | Failed | build error (for example no snapshot for any tile): logged, owner notified, retried next cycle once |

Events: `reporting.delivery.recorded` (per recipient), `reporting.schedule.created/paused/resumed/retired` (RPT-03), `reporting.report.saved` when the layout is saved as a definition. Retention: delivery rows 400 days then purgeable, schedules retained (RS9, D21).

Recipient rule (RS3, same as RPT-03): users only; the recipient is evaluated at each send with `IAccessEvaluator.ForUserAsync`; the summary built for a recipient contains only the sites and cost families that recipient may see, so two recipients of one schedule may open two different summaries. The delivery record stores who, when, method (`in_app`, `email_enqueued`, the D12 set) with format `print_link`, status and the hash, never the figures.

## SME lens notes

AI persona lenses, not experts; no certification claim. Tags: [V] [SME] [INF] [U].

- Raymond Guidry [SME]: the leader wants the same numbers as the dashboard he already trusts, one page, with the as-of time; a summary whose figures differ from the dashboard destroys trust [V Module G RPT-21 text].
- Raymond Guidry [SME]: top five bad actors and cost vs budget are the lines he reads first; "not set up" is better than a blank [V grounding_B RPT-20].
- Priya Nair [SME]: the summary is sent to a short list of leaders; the access re-check at each send matters more here than anywhere because the content is the most aggregated [INF].
- Walter Fontaine [SME]: the print view is the readable record; the delivery log proves who was given it [INF].
- KPI formulas, the tile set and the "last snapshot of the month" rule are orchestrator defaults, to confirm with a practitioner (RS12) [SME].
- Roles, retention, cost disclosure: RS; stricter option taken (RS1, RS3, RS9).

## Acceptance

### RPT-21-AC1: Summary built from snapshot rows

- **Given** snapshots for 2026-10 for 12 KPIs at Site A and a Supervisor with reports.view
- **When** the Supervisor opens scr-rpt-exec-summary for October 2026
- **Then** each tile shows the value, the KPI definition version stored on its snapshot row, the "as of" time of the snapshot, and the same value as the role dashboard tile for the same period, and a print preview fits two pages

### RPT-21-AC2: Monthly schedule delivers a view, not a PDF

- **Given** a monthly schedule of kind `exec_summary` for two Administrators, run on the 1st at 07:00 in the org zone
- **When** the job runs for period 2026-10
- **Then** two `report_delivery` rows (methods `in_app` and `email_enqueued`, format `print_link`, status delivered, content hash), two in-app notifications, two enqueued emails with a link and no attachment, `reporting.delivery.recorded` audited twice, no PDF generated and no outbound send

### RPT-21-AC3: Recipient scope and cost omission

- **Given** recipient R1 with Site A only and no view_costs, and recipient R2 with all sites and view_costs
- **When** each opens the October summary
- **Then** R1 sees Site A figures and "Not available for your role" in place of the cost and budget tiles (no zero, no hidden number in the markup), R2 sees all sites and cost tiles, and R1 opening R2's link gets the R1 view or 404, never R2's figures

### RPT-21-AC4: Inactive or unpermitted recipient dropped (negative)

- **Given** R3 deactivated and R4 who lost reports.view
- **When** the November run executes
- **Then** neither gets a notification, email or stored view, two `skipped_*` rows are logged without content, and the schedule page shows two skipped recipients

### RPT-21-AC5: Missing snapshot and not-set-up tiles (empty case)

- **Given** an organization with no 2026-10 snapshot for downtime and no budget for any site
- **When** the October summary is built
- **Then** the downtime tile says "No snapshot for this month", the budget tile says "not set up", the summary is still produced with the as-of line, nothing is recomputed live, and no tile shows 0 for missing data

### RPT-21-AC6: A re-run delivers once

- **Given** a completed run for (schedule, 2026-10) and a second worker cycle
- **When** the job executes again
- **Then** the claim row blocks it and no second delivery, notification or email exists

### RPT-21-AC7: No second KPI derivation (structural)

- **Given** the source of `ExecSummaryBuilder`
- **When** the structural test scans it
- **Then** it contains no KPI arithmetic or threshold literal (reads `KpiSnapshotReader` only), and the negative control (a builder with an inline percentage) fails the scan

### RPT-21-AC8: Tenant and permission isolation (negative)

- **Given** a user of organization B, a user without reports.view and a hosted platform operator
- **When** each opens an organization A summary link
- **Then** B gets 404, the user without the verb gets 403, the operator has no path (OperatorBoundaryTests names the Reporting module), and nothing is stored

### RPT-21-AC9: Sibling regression, the role dashboard

- **Given** RPT-19 and RPT-20 tiles on the same snapshot rows
- **When** the summary tile set is added
- **Then** the dashboards render unchanged and a snapshot recompute that supersedes a row changes the summary only for months after the recompute is recorded (the superseded row stays readable)

## Out of scope here

PDF generation and emailed PDF (PARTIAL RS4); external recipients; custom layouts per tenant; charts beyond sparkline and the target line; narrative text written by a model (KPIs are deterministic code, domain-rules.md ruling 8).

## Open questions

- Whether the summary should include the compliance posture tile when the Safety pack is absent (lean: show "not set up").
- Whether a second schedule kind with a quarterly period is wanted (lean: no).

## Test notes

unit: month and as-of selection in the org zone, tile omission rules. structural: builder has no KPI arithmetic or literal, event names registered, no PDF or mail package added. integration: every AC above, recipient matrix, snapshot-missing case, parallel workers, cross-org negative control. frontend unit: print stylesheet class presence and the "not set up" tile. e2e: open the summary at desktop and 320 px and use the browser print preview.
