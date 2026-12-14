---
id: RPT-15
title: "Compliance reports (PM, inspections, calibration, clock breaches, expiries, permits, out-of-service log, legal holds)"
module: "Reporting and KPIs (RPT) - Compliance"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R2, commits 2d5e314 and the R2b commit (K299-K310): built and verified red then green (R2 integration, vitest, E2E run6-r2 5/5 with 0 failed requests per page). Partial items stay as the change set section 6 states (Not set up tiles and reports for unbuilt sources). Disposition: resolved, integration and E2E verified."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md:35 (RPT-15); cmms-phase-assignment.md:251; Runs/Run6/work/grounding_B.md section 3 RPT-15 and section 6 gap 13; grounding_A.md sections 2.1, 3.3; Architecture Addendum Run 6 D3, D5, D14, D22, D23"
parent: "RPT-15 (Module G). Round R2. PARTIAL by ruling: Safety-pack and Module K items show 'not set up'; no PDF (print view and CSV). Depends on RPT-09 (PM compliance number), RPT-05, RPT-07, CO-R6-5 (calibration list order, for the list screen only)."
decisions: ["Addendum D3", "Addendum D5", "Addendum D14", "Addendum D22", "Addendum D23", "RS1", "RS4", "RS5"]
owner-overlap: "RPT-09 (schedule compliance is the same fact as PM compliance), RPT-17 (audit packet), RPT-01 (catalog), RPT-19 and RPT-20 (tiles), RPT-23 (export), WOM-50, PMS-11, PLT-18, CO-R6-5, CO-R6-4 (clock facts)"
screens: ["scr-rpt-compliance", "scr-rpt-catalog", "scr-rpt-viewer", "scr-rpt-home"]
components: ["ComplianceReports (catalog ReportDefinitions, code)", "reporting.v_pm_cycle_facts and reporting.v_compliance_facts (M071)", "NotSetUpTile (shared, reason text)", "PrintView (HTML, browser print) and CsvStreamWriter"]
---

# RPT-15 - Compliance reports

## Requirement

Source text (G:35, Must): regulatory inspections due and overdue (WOM-50); certificate and qualification expiries; permit log; out-of-service log with return-to-service sign-offs; records on legal hold. Sources REG 482.41(b)(6), 1910.146(e)(6), 396.21 (read in the requirement, not interpreted here); SME Walter Fontaine. Addendum D14: compliance reports are catalog reports over EXISTING records; Safety-pack and Module K items show "not set up", PARTIAL by ruling. These are record-keeping aids: no report says a person, record or asset is "compliant", "certified" or "legal"; rows say "on time", "overdue", "expires", "held" (the existing screens follow the same rule: `pm-compliance.ts` header, `CalibrationService` class doc).

**Report list (each is a typed `ReportDefinition` in the catalog, D10; source tables confirmed against `docs/data-dictionary/app.md`).** Source area and verb are both required with `reports.view` (D2, D3); every list is LIVE (never cached, D5); only trend values are snapshots labelled "as of". "Today" and every due comparison use the time zone of the SITE.
| # | Report (code) | Source and REUSE | Rule | Source verb |
|---|---|---|---|---|
| 1 | PM schedule performance (`cmp_pm`) | `app.pm_cycle` (due_local_date, completed_local_date, outcome, late_days, grace_days_applied, regulated, kpi_definition_version, hard_max_breached_at); extends screen `frontend/src/app/features/scheduling/pm-compliance.ts` and `GET /scheduling/pm/cycles` (`PmEndpoints.cs:64`) | Percentage = RPT-09 `wm_schedule_compliance` under the version in force at the period end, split regulated and not; cancelled, consolidated, skipped, suspended counted per the version values and listed | scheduling.view |
| 2 | Regulated inspections due and overdue (`cmp_inspections`) | `app.inspection_instance` (tier, state due, scheduled, performed, passed, failed, sealed; authority, requirement_name, citation, due_local_date, hard_max_local_date, performed_local_date, result, certificate_expiry_local_date, next_due_local_date, site_tz_id); REUSE `IInspectionService.ListAsync` tiles (`InspectionEndpoints.cs:20`) | Overdue = state due or scheduled and due_local_date earlier than site-local today; "past hard maximum" = hard_max_local_date earlier than today and not performed; due today is NOT overdue | scheduling.view |
| 3 | Calibration due and overdue (`cmp_calibration`) | Status per instrument from `IInstrumentCalibration.StatusAsync` (`Inventory.Contracts/InventoryR4Contracts.cs:71-75`, via Contracts only) for assets with `measuring_instrument`; counts current, due_soon, overdue, never | Built from the status function, NOT from the 2000-capped list (grounding_C 2.12); never calibrated is listed with overdue as urgent (D24, RS11) | inventory.view |
| 4 | Clock breaches (`cmp_clock_breaches`) | `app.work_order_clock` (rule_type, deadline_status, breached_at, due_local_date, regulated, satisfied_at, site_tz_id) and extensions `work_order_clock_extension` (status) ; `pm_cycle.hard_max_breached_at`; breached and later satisfied late stay listed | A breach = breached_at set in the period; pending extension requests listed with state (CO-R6-4 O3 closes dangling ones) | work_orders.view |
| 5 | Certificate and qualification expiry (`cmp_qualifications`) | `app.qualification` (user_id, qualification_type_id, certificate_number, issued_on, expires_on, status valid, expired, revoked); status derived by `QualificationStatus` with window rule `qualification.expiring_days` ("expiring" is never stored) | Expired = expires_on before today; expiring = within the window, today counts; revoked is listed apart, never as expiring | qualifications.view on all sites (personal data, conservative, RS) |
| 6 | Work-order permit expiry (`cmp_permits`) | `app.work_order_permit` (permit_number, issued_at, expires_at, status current, expired, cancelled) with `app.permit_template` (name, legally_required, validity_hours, pack_id); expiry job exists (`OrganizationJobs.cs:49`) | Current permits expiring within the window parameter, expired while the order was in progress, cancelled with reason | work_orders.view |
| 7 | Out-of-service log with return-to-service sign-offs (`cmp_oos_log`) | `app.asset_status_event` (from_status, to_status, effective_at, reason_text, signoff_ref, source, work_order_id) | Each interval with start, end, reason and the sign-off reference; "no sign-off recorded" when signoff_ref is null on the return event | assets.view |
| 8 | Records on legal hold (`cmp_legal_holds`) | `rules.legal_hold` (scope_kind, scope_record_type_id, scope_record_id, date_from, date_to, reason, placed_by, placed_at, released_by, released_at, release_reason); REUSE `GET /records/holds` (`RecordsEndpoints.cs:65`, records.view) | Active and released holds with who and when; the record's content is never shown | records.view |

**Not set up tiles (PARTIAL by ruling, D14, G:44 pattern).** A tile whose source record type does not exist shows "Not set up", the reason and the module, never a blank, 0 or a green state: (a) Safety-pack permit log (the Safety pack permit register, grounding_B: Module K/F1, Run 12; only per-order permits, report 6, exist); (b) Module K items (hold workflow items such as custodian notices and release approvals, Run 9; only the `rules.legal_hold` list, report 8, exists); (c) pack reports of the Fleet and Safety packs (RPT-16, not S5). Tiles of enabled-pack data that exists are shown normally.

**Cross-cutting.** Export of any report: CSV through `CsvStreamWriter` (D13) with `reports.export` PLUS the source area's export verb or, where the area has none, its view verb at the site (RS5); neutralised, capped before the first byte, one `reporting.export.created` with filter and row count; the print view is a self-contained HTML page (no PDF engine, RS4). Scheduled delivery is RPT-03. Hosted operators never read these (D3). Zero rows reads "Nothing due in this window", not "Not set up". Excluded records (`kpi_excluded` orders in clock and PM rows) are listed and counted, never silently dropped.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off, no certification claim. Tags: [V] read, [SME], [INF], [U].
- Walter Fontaine [SME]: "can you produce it, and can anyone have edited it?" Each row links to the sealed source record; the reports never alter a record [V persona file].
- Walter [SME]: a coordinator should answer an auditor for one machine in under a minute; the audit packet (RPT-17) does that, these reports find what is due [V persona file Gate 5 question].
- Walter [SME]: a return-to-service without a sign-off is itself a finding, shown as "no sign-off recorded" [INF].
- Marcus Delacroix [SME]: PM performance states its grace and counting rules next to the percentage (RPT-09) [V].
- Raymond Guidry [SME]: overdue regulated items belong on the leader page as a short list, not a wall [V grounding_B RPT-19].
- The expiry windows, "past hard maximum" wording and the choice to count a breached-then-satisfied clock are orchestrator defaults, to confirm. Roles and personal data: RS.

## Acceptance

### RPT-15-AC1: PM performance under the version in force
- **Given** October at Site A with 3 regulated cycles all on time and 5 non-regulated cycles (3 on time, 1 late over the grace, 1 missed), plus 4 cancelled or consolidated or skipped or suspended cycles counted as excluded by version 1
- **When** a user with reports.view and scheduling.view opens report 1
- **Then** regulated 3 of 3 = 100.0 percent, non-regulated 3 of 5 = 60.0 percent, all 6 of 8 = 75.0 percent, the excluded line reads "Excluded: 4", every row shows the version it was recorded under, the screen never uses the word compliant, and a stored snapshot is not restated by a later version

### RPT-15-AC2: Inspections overdue use the site-local day
- **Given** today 2026-11-09 at Site A (America/Chicago) and inspection instances: due 2026-11-01 state due, due 2026-11-09 state scheduled, due 2026-11-20 state due, one passed, one failed with a follow-up order, one due 2026-10-28 state due with hard_max_local_date 2026-11-05 not performed
- **When** report 2 is read, also at an instant of 2026-11-10 04:00 UTC (still 2026-11-09 local)
- **Then** overdue is 2 (due 2026-11-01 and due 2026-10-28; the latter is also counted under "past hard maximum" 1), due today 1 (not overdue), upcoming 1, performed 1 passed and 1 failed, and the 04:00 UTC read gives the same counts (a UTC date would have counted the 11-09 row overdue)

### RPT-15-AC3: Calibration counts do not depend on the list cap
- **Given** 2001 measuring instruments at Site A: 3 overdue, 1 never calibrated, 20 due soon, 1977 current
- **When** report 3 is read
- **Then** the counts are exactly 3, 1, 20, 1977 (from the status function), never and overdue are listed first as urgent, and the capped screen list (CO-R6-5) does not change these counts; a user without inventory.view sees no calibration tile

### RPT-15-AC4: Clock breaches and pending extensions
- **Given** in October one regulated clock breached then satisfied late, one breached and still open, one non-regulated breach, and one pending extension request on the open breach
- **When** report 4 is read
- **Then** 3 breaches are listed (the satisfied-late one stays), regulated is flagged, the pending extension is shown with its state, counts match the clock rows, and `kpi_excluded` orders are listed as excluded and counted

### RPT-15-AC5: Qualification expiry windows and personal-data gate
- **Given** window 30 days (rule data), today 2026-11-09, qualifications expiring 2026-11-08, 2026-11-09, 2026-12-09, 2026-12-10 and one revoked
- **When** a user with qualifications.view on all sites and a user with it at Site A only each open report 5
- **Then** the first sees expired 1 (11-08), expiring 2 (11-09 and 12-09; 12-10 is valid), revoked listed apart; the second is refused (403, the area needs all sites for this report) and sees no tile

### RPT-15-AC6: Permits and out-of-service log
- **Given** a current permit expiring in 6 hours, an expired permit on an in-progress order, and an asset interval whose return event has no signoff_ref
- **When** reports 6 and 7 are read
- **Then** the first appears under "expiring within the window", the second under "expired while in progress", the interval shows "no sign-off recorded", and the existing permit expiry job's behaviour and asset history are unchanged

### RPT-15-AC7: Legal holds list shows holds, not records
- **Given** one active and one released hold in `rules.legal_hold`, and a user with reports.view and records.view
- **When** report 8 is read and a user without records.view requests it
- **Then** the first sees scope, reason, placed by and when, release by and when, and no record content; the second gets 403 and the report is absent from their catalog; the existing `GET /records/holds` returns the same rows

### RPT-15-AC8: Not set up tiles are explicit
- **Given** an organization without the Safety pack permit register and the Module K hold workflow
- **When** the compliance page is read
- **Then** the Safety-pack permit log and the Module K items each show "Not set up" with the module and reason, no count, no 0 and no green state; the pack-less tiles do not hide existing reports 1 to 8

### RPT-15-AC9: Site, tenant and export scope (negative)
- **Given** a user with scheduling.view at Site A only, a user of organization B, and an export request over the 50 000 row cap
- **When** the first requests a Site B inspection and exports report 2, B requests organization A's report rows, and the oversize export runs
- **Then** the first gets 404 for Site B and a CSV of Site A rows only (UTF-8 BOM, neutralised, one `reporting.export.created` with filter and count, no rows); B gets 404; the oversize export answers 422 `export_too_large` before the first byte; no PDF is produced and the print view renders

## Spec-accuracy notes
- G:35 lists the out-of-service log; D14's report list omits it. It is included (report 7) because the data and sign-off reference exist; the orchestrator should confirm.
- grounding_B says the legal-hold record belongs to Module K and is unbuilt; the disk has `rules.legal_hold` and `/records/holds` (Retention), so report 8 is real and only the Module K workflow items are "not set up".
- Qualification and permit lists carry personal data; the conservative gates above are RS and may be relaxed by Owner.

## Out of scope here
Interpretation of REG 482.41, 1910.146 or 396.21; permit register of the Safety pack; hold custodian workflows; vehicle and permit audit packets (packs); certification wording; PDF.

## Test notes
unit: overdue and window predicates, rounding. integration: every AC, site/tenant 404, export audit and cap, status-function parity with the asset detail. structural: every report declares source area and verb, no bypass of `ReportAccess`, no module reference to another module's implementation (`IInstrumentCalibration` is a Contracts interface). e2e: compliance page, print view.
