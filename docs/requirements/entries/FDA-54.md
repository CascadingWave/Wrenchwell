---
id: FDA-54
title: "Pack reports (eight)"
module: "Pack D Food F2 (FDA)"
priority: Should
phase: run15
slice: "F2"
round: "R8"
status: Resolved
source: "F2 row FDA-54; grounding G5 (FDA-54); Addendum PD24, PD27, PD16; spec R8 3.6, 4.6"
tag: PARTIAL
decisions: ["PD24","PD27","PD16","RR25 formula text","RPT-08","DG2","PLT-31"]
owner-overlap: "FDA-24 (R6 instruments with no schedule), FDA-14 and FDA-17..18 (R6), FDA-08 and FDA-10 (R5), FDA-36 and FDA-39 (R7), FDA-53 (imported excluded)"
screens: ["reports/food", "reports/:code"]
components: ["six IPackRowSource classes","report_definitions (food_reports.pack.json)","latest_result column and filter on RW-CM-02","FormulaText and definition_version","report export (PLT-31)"]
---

# FDA-54 - Pack reports (eight)

## Requirement

Each report shows its formula and rules: (1) calibration due, overdue and out-of-tolerance by instrument; (2) calibration history per instrument; (3) sanitation tasks done against due, with the grace window shown; (4) open and aged corrective actions and corrections; (5) review tasks due and late; (6) skipped release steps; (7) non-food-grade lubricant exceptions; (8) part suitability approvals. Acceptance (F2): each report shows its definition version and exports through PLT-31. The 7-working-day review clock uses the source figure labeled with its citation. Priority: Should (Pack-1). Source: 21 CFR 117.165(a)(4) (citation only); RPT-16, RPT-08, DG2. Open: the definition of sanitation completion (cancelled and consolidated tasks), set with a planner.

## Grounding

- Reports 1 and 2 exist in core (`Reporting/ReportCatalog.cs:165-168`; `ComplianceReports.cs:29,68-70`, per grounding). Pack reports are code sources: `IPackRowSource` (`Reporting.Contracts/PackRowSources.cs:11-40`, re-read), fifteen implementations by grep; `FormulaText` and `RulesText` are carried on compliance report items (`ComplianceReports.cs:321`, re-read).
- Sources 3, 6, 7, 8 read data stored by R5 and R6; sources 4 and 5 read R7 records and review tasks (columns in spec 3.6; field codes are the Developer's to map, RC5).

## Design

- Six sources: `pack_fda_sanitation_vs_due`, `pack_fda_corrective_actions`, `pack_fda_review_tasks`, `pack_fda_release_skips`, `pack_fda_lubricant_exceptions`, `pack_fda_part_suitability_approvals`; core reports 1 and 2 extended (a `latest_result` text column and filter, the appended facility columns).
- Every definition carries `definition_version` and `formula_text`; no report states a verdict.
- Report 5 computes due and late from instants at read and prints the clock label with its citation and the tag `unverified` (PD27). Report 3 shows cancelled and consolidated orders in their own columns and states the counting rule; optional setting `food.sanitation_report_counts` (no default).
- Report 4 age bands are data `food.report_age_bands` (ruling for Owner). Imported rows are excluded (`include_imported` false).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Planner lens (Marcus Delacroix persona): compliance against what; show the grace window and the cancelled and merged counts or two plants will show different numbers for the same work [SME]. Calibration lens (Anil Raman persona): out-of-tolerance by instrument must be a column, not a note [SME].

## Acceptance

### FDA-54-AC1: each report shows its definition version and exports
- **Given** Cedar Valley Foods (organization Alpha, synthetic), site Plant 1 (America/Chicago), the Food pack on, data in each of the eight reports, and Aisha Khan with `reports.view` and `reports.export`
- **When** Aisha opens each report and exports its CSV
- **Then** each shows its name, definition version and formula text, the rows of her sites only, and exports through the report export route with an export audit row; report 5 labels the clock "working days, source figure, unverified" with its citation

### FDA-54-AC2: sanitation report counts cancelled and consolidated orders openly
- **Given** ten sanitation orders due in the window: six done on time, one within grace, one late, one cancelled, one consolidated
- **When** Aisha runs report 3
- **Then** the rows show on_time 6, within_grace 1, late 1, not_done 0, cancelled 1, consolidated 1, the grace window used, and the counting rule footnote; no order is removed from the list

### FDA-54-AC3: excluded and refused rows, tenant isolation (negative)
- **Given** imported records, a pack-off site, an Auditor with `reports.view` only, Alpha's open corrective action and Nadia Cole (Administrator of organization Bravo) with a similar one at Bravo
- **When** the reports run for each, the Auditor calls export, and Nadia runs report 4 and requests Alpha's report by site id
- **Then** imported rows never appear; the pack-off site returns an empty report with the standard notice; the Auditor reads but export without `reports.export` is 403; Nadia sees only her own rows and Alpha's site id gives 404 (same body as unknown); control: Aisha's report 4 shows Alpha's row

## Resolution (Run 15 R8)
Resolved in the Run 15 R8 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R8 STOP IDLE); evidence: tests FDA54_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
