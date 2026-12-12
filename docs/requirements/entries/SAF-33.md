---
id: SAF-33
title: "Lockout inspection report"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
phase: run12
slice: "F1"
round: "R3"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-33 (Must, Pack-1); core RPT-15, RPT-16, RPT-19"
tag: PARTIAL
decisions: ["Addendum S1", "Addendum S11", "Addendum S25", "Addendum S26", "Addendum S27"]
owner-overlap: "RPT-15 compliance reports, RPT-16 umbrella (new definition), RPT-19 dashboards, SAF-25, SAF-26, SAF-29, SAF-31, SAF-70 (R6)"
screens: ["Report viewer"]
components: []
---

# SAF-33 - Lockout inspection report

## Requirement

Full source text of the row: "**Lockout inspection report.** The pack adds the report "Lockout inspection certificates" (RPT-16): every procedure with its last inspection date, next due, status (current, due soon, overdue, never inspected, event-triggered), inspector, and open deviations. Overdue items also appear in the compliance reports (RPT-15) and the safety and compliance dashboard (RPT-19)."

Priority cell: Must (Pack-1). Source cell: CORE RPT-15, RPT-16, RPT-19; SME:WF. Open question cell: none.

## Grounding

Tag: PARTIAL. REUSE: report runner, site scoping, export, the compliance family. NET-NEW: the RPT-16 report definition, the procedure register source, the RPT-15 join change, the dashboard tiles for this round.

Evidence (G4):
- `ComplianceReports.All` is a static list of ten typed definitions with constant SQL (`ComplianceReports.cs:46-84`); `PermitRegister` and `HoldWorkflow` are `Available: false` (`:68,82`); RPT-15 "Clock breaches" `cmp_clock_breaches` INNER JOINs `app.work_order` (`:140`).
- Report catalog `ReportCatalog.cs:161-183` (`RW-CM-01..07`; "Permit log ... Safety pack, not built" at `:181`). No RPT-16 entry exists in `docs/requirements/entries` (RPT-01 to 09, 15, 17 to 19 only).
- Dashboards: live-list tiles are code (`DashboardService.cs:40-50`; `safety_flagged_open` placeholder `:50`), role defaults for six baseline roles, no Safety role (`:60-67`).
- Reference: report datasets pattern `ReportDatasets.cs` (`R(...)` columns).

SAF findings carried for this row (G4):
- F1 "CORE RPT-16" cites a row that is an umbrella ("pack reports appear with their packs", Should) with no build and no mechanism. Ruling S1/S25: a manifest key `report_definitions` is built once (R1) and this row supplies the definition.
- RPT-19's "each role has a shipped default page" is built only for six roles; the Safety Coordinator role template (S22) gets the page via the manifest tile registry (S25).
- F1 "RPT-15 compliance reports" will not show pack records or review-task clocks until the join changes (ruling S11: RPT-15 becomes a left join).

## Design

Report definition `RPT-16` "Lockout inspection certificates" (manifest key `report_definitions`, owner pack `safety`, category compliance, gated by the pack switch, catalog code assigned at build in the RW-CM series):
- Source: dataset `pack_review_register` (generic dataset registered over `app.review_task`, `app.pack_record`, `app.document`, `app.pack_record_link`, `app.work_order_clock`; pack-specific content only in the definition). One row per active procedure: document kind `energy_control_procedure` with an approved revision and a header record in an active family switch.
- Columns: procedure code and title, revision in force, site, last inspection date (`occurred_at` of the latest certified `lockout_inspection` linked to the procedure), certificate record number, next due (clock due date; "when used, maximum <date>" for an active marker with no open use task), hard maximum date, status, inspector (`performed_by`), open deviation count (entries of status open), triggered-by use date.
- Status derivation (site-local date, site time zone): `overdue` when today is after the clock due date (SAF-25-AC2 rule); `never_inspected` when no certified inspection exists and the first clock is not yet overdue; `due_soon` when today is within the first `warn_lead_days` (60 days) of the due date, or a use task is open; `event_triggered` when an active marker exists, no open use task, and the maximum is outside the warn lead; otherwise `current`. Precedence: overdue, never_inspected, due_soon, event_triggered, current. Default sort: precedence then next due.
- Filters: site (user's sites only), status, due before date, has open deviations. Export: CSV through the existing report export (audited). Permission: `reports.view` plus site scope; the register shows no incident detail.
- RPT-15 change (core, additive): `cmp_clock_breaches` becomes a LEFT JOIN from `app.work_order_clock` to `app.work_order` with additional LEFT JOINs through `review_task` to `pack_record` for the subject label and site (`coalesce(work_order.site_id, pack_record.site_id)` for site scope); new columns `subject_kind` and `subject_label`; rows of work-order clocks are byte-for-byte unchanged in their existing columns. Because the subject kind list is widened (SAF-25), the join handles `asset` and `location` subjects as well (label from asset tag or location name).
- Dashboard tiles registered here (manifest key `dashboard_tiles`, S25; the registry and the page are R6/SAF-70): `safety.inspections_overdue`, `safety.inspections_due_soon`, `safety.open_deviations`, `safety.reviews_pending` (SAF-29). A tile with no source shows "not set up". Role template Safety Coordinator carries them.
- Notification types from the manifest: `safety.inspection_due`, `safety.inspection_overdue`, `safety.no_eligible_inspector` (S26; in-app and queued email as built).
- Endpoints: existing report runner and catalog routes (`reports.view`), `GET` catalog lists RPT-16 only when the pack switch is on; otherwise 404, same body as an unknown report. No new route.
- Audit: pack content registration is audited by the loader (R1, `platform.platform_job_record`); report runs and exports use the existing report audit rows; no new event in this row.
- Tables: none new. RS: isolation (site scope on the new join), export, audit.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: this report is what the coordinator hands an auditor; "never inspected" and "overdue" must not be softened, and the wording stays "last recorded inspection".
- Priya Nair [SME]: the left join must carry the same site scope as the work-order rows, or a non-work-order clock becomes a way to see another site's procedure titles.

## Acceptance

### SAF-33-AC1: the register with all five statuses (source acceptance)
- **Given** on 2027-03-10 (America/Chicago) at Plant 1 six procedures: ECP-014 last inspection 2026-03-31 (due 2027-03-31, within 60 days), ECP-020 last inspection 2026-12-01 (due 2027-12-01), ECP-031 marked rarely used with no use, ECP-040 approved 2026-08-01 never inspected (first due 2027-08-01), ECP-050 last inspection 2026-02-01 (due 2027-02-01), and ECP-060 last inspected 2026-12-15 by inspector Bao Tran with 2 open deviations (due 2027-12-15)
- **When** a user with `reports.view` runs "Lockout inspection certificates"
- **Then** the statuses read due soon (ECP-014), current (ECP-020), event-triggered (ECP-031), never inspected (ECP-040), overdue (ECP-050) and current with open deviations 2 (ECP-060); each row shows last date, next due, inspector and deviation count; the overdue row sorts first

### SAF-33-AC2: RPT-15 shows the overdue procedure clock, work-order rows unchanged
- **Given** the overdue clock of ECP-050 (review task subject) and 3 existing overdue work-order clock rows in the RPT-15 baseline
- **When** the compliance report "Clock breaches" runs on 2027-03-10
- **Then** it returns 4 rows: the 3 baseline rows with identical existing columns and one row with `subject_kind` `review_task` and subject label "ECP-050"; the structural test asserts no INNER JOIN on `app.work_order` remains in `cmp_clock_breaches`

### SAF-33-AC3: pack off, no right, other site (negative)
- **Given** organization Bravo without the Safety pack, an Alpha user without `reports.view`, and an Alpha user whose sites do not include Plant 1
- **When** each runs or lists RPT-16
- **Then** Bravo gets 404 with the same body as an unknown report; the user without the right gets 403; the Plant 2 user gets 200 with zero Plant 1 rows and the RPT-15 query also hides the ECP-050 row; control NC1 a Plant 1 `reports.view` user sees all six rows

### SAF-33-AC4: tile and "not set up"
- **Given** the Safety Coordinator role template on a user and a second organization where the register source is absent (pack off)
- **When** each opens the dashboard
- **Then** the coordinator sees `safety.inspections_overdue` with count 1 (ECP-050) and `safety.open_deviations` with count 1; the second organization shows the tile as "not set up", never a zero

### SAF-33-AC5: audit and export
- **Given** the register of AC1
- **When** the user exports it to CSV on 2027-03-10
- **Then** the export audit row is written in the same transaction as the export record, the CSV has the same six rows and columns, and an export refused by failure leaves no audit row for success

### SAF-33-AC6: loader refuses a bad definition (negative)
- **Given** a pack content version whose report definition names a source dataset that is not registered
- **When** the loader runs at pack switch-on
- **Then** it is refused with 422 `report_definition_invalid`, "The report source is not registered.", and nothing of that version is registered

## Deferred

The packet kinds (SAF-69), the full safety and compliance page (SAF-70) and the audit export reference rows are R6. This row registers its own four tiles and one report; R6 completes the registry and the page. Owner: R6.

## Resolution (Run 12 R3)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters 6af8abc2 and 6ddf89b7 before R3; schema f5bfa931 (M122) and M123 in e43952f7; red tests by the QA Engineer subagent before the code 07bd87d3 and 6e4ad124; code e43952f7 (inspection engine), 082b0023 (marker guard, KPI version as a person-approved draft F743, release notes), daeea342 (screens); E2E run12-r3.
- Suites: unit 2481; integration Run12.R3* 69/69, whole INT/Run12 464/465 at the R3 checkpoint then SAF33_AC2 green after F740, Run9/Run6 regression 557/557, KPI/reporting 744/744 and 83/83 on the final calculator; structural sweep of every class scanning the touched files green; frontend 2192/2192; E2E run12-r3 3/3 + slowmo, run12-r1, run12-r2, run3-r4b, route-sweep-r6 green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Register precedence follows the spec (overdue > never inspected > due soon > event triggered > current); the ECP-031 example in AC1 is annotated: with its maximum inside the 60-day lead it reads due soon (Developer ruling on QA14 A12). The clock-breaches KPI counts work-order and review-task clocks only under definition version 2, offered as a draft for a person to approve (F743). The orchestrator closes after merge.
