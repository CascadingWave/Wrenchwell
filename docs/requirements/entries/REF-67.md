---
id: REF-67
title: "Reports show their formula and rules; no ranking of sites"
module: "Pack C Refrigerant (REF)"
priority: Should
phase: run14
slice: "F5"
round: "R7"
status: Resolved
source: "F5 file row REF-67; grounding G5 (REF-67); Run 14 Addendum RR25"
tag: PARTIAL
decisions: ["RR25", "RR7", "RR9", "DG2", "RPT-19"]
owner-overlap: "REF-23/24 (rate results, R3), REF-25 (shadow result, R3), REF-33/39 (clock display, R3/R4), REF-48 (inspection schedule, R5), REF-68 (data quality source), KPI registry formula text"
screens: ["Reports (existing)", "Dashboard tiles (existing)"]
components: ["report_definitions handler (formula_text, rules_text keys)", "IPackReportSource: pack_appliance_rates, pack_clock_board, pack_inspections_due, pack_refrigerant_additions", "export header line", "refrigerant.pack.json report_definitions and dashboard_tiles"]
---

# REF-67 - Reports show their formula and rules; no ranking of sites

## Requirement

Reports per site or organization: appliances with the latest rate against the threshold; open clocks with days left; overdue items; inspections due in 30, 60 and 90 days; appliances with unknown full charge; additions by period, refrigerant and appliance; annual loss; time from exceedance to follow-up test. Each report shows its formula and rules (DG2). Reports on the shadow method are labeled. No report ranks sites with "world-class" claims.

Priority (F5 file): Should (Pack-1). Source (F5 file): DG2; RPT-19; SME:CL. Open question: none.

## Grounding

Tag: PARTIAL (RR25). Report and tile handlers and the Fleet source pattern are reused; the formula key and the refrigerant sources are net-new.

- `report_definitions` and `dashboard_tiles` handlers validate against registered pack sources (`Modules.Reporting/PackReportingHandlers.cs:71-90, 101-120`); Fleet sources `pack_fleet_board`, `pack_files_in_retention`, `pack_certifications`, `pack_pm_coverage` (`FleetR4BoardSources.cs`, `PackSourceReports.cs`) with `board_columns` as data. KPI formulas already carry text and inclusion rules (`KpiComputeRegistry.cs:17`, `KpiApiReads.cs:29`). Tile "Not set up" rule `PackR6Rules.cs:250-262`.
- F5-REF-67-1: definition items are `{code,name,source,family,citation}`; no formula text. Add optional `formula_text` and `rules_text` to the validator, the runner response and the export header. Additive. If stored definitions are typed columns, conditional migration M282 (otherwise jsonb, no migration).
- F5-REF-67-2: the reports read stored calculation results and clocks created by R2 to R5; sources must be generic reads: `pack_appliance_rates` (calc series results plus appliance attributes), `pack_clock_board`, `pack_inspections_due`, `pack_refrigerant_additions`. The shadow label is a column `method_label`.
- F5-REF-67-3: "no ranking" is a design rule: no rank column, no ordering that implies score; structural scan like the Fleet FLT-62 guards.
- Reconciliation: G1 floated `pack_refrigerant_appliances` (R1 incomplete-appliance tile); R7 adds, never renames, it. Sources named by R3 to R5 are reused if they exist.

## Design

- Definition keys: `formula_text` (<= 1000 chars) and `rules_text` (<= 1000 chars) required for every refrigerant definition (a structural test, not a loader requirement for other packs). Text names parameters by reference and never carries a number or a section cite from Parts 82 or 84 (tripwire `\b8[24]\.\d{3}` plus a digit-with-percent scan); citations live in the `citation` property only. Example: "Rate = pounds added in the window divided by the full charge, annualized by the site's method, compared with the limit from the approved parameter set. A blank full charge shows unknown, never zero."
- Sources (all read under the caller's RLS and site scope, `refrigerant.view`): rows carry state labels `exceeds | does_not_exceed | unknown | needs_review | not_required`; display value plus a link to the result; `rate_percent_exact` is not shown. Imported rows count only when accepted (REF-69); imported rows are excluded from totals by default (PLT-22) with a column `includes_imported` and a filter.
- Report set (content): `ref.appliance_rates`, `ref.open_clocks`, `ref.overdue_items`, `ref.inspections_due_30_60_90`, `ref.unknown_full_charge`, `ref.additions_by_period`, `ref.annual_loss`, `ref.exceedance_to_followup_time`.
- Shadow method rows: `method_label` = "shadow, not the record"; the shadow calculation (RR9) is a separate registered calculation.
- Export: CSV and print views write the header line "Formula: ... Rules: ..." and the unverified marker for content not yet released.
- Audit: existing report run and export events; no new event. RS: isolation (site scoping on every source), reports never expose appliances of other sites or organizations.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Refrigerant coordinator [SME:CL, INF]: the first thing an auditor asks is how the number was made; the formula on the report ends the argument and the label on shadow rows prevents quoting the wrong one.
- Compliance manager [SME:WF, INF, U]: a league table of sites invites people to stop recording; show each site on its own terms.

## Acceptance

### REF-67-AC1: each report lists its formula (source acceptance)
- **Given** the pack on at Alpha with the eight definitions loaded
- **When** Dev Patel (compliance manager) opens each definition on the reports screen and exports `ref.appliance_rates` as CSV
- **Then** each shows a "Formula and rules" panel with non-empty `formulaText` and `rulesText`, and the CSV's first line begins "Formula:"

### REF-67-AC2: latest rate against the threshold, with unknown and shadow rows
- **Given** appliance RTU-4 (full charge 120.000 lb) whose latest `leak_rate_annualized` result is state `exceeds` (illustrative test parameter set, limit 10), appliance RTU-7 with blank full charge, and a shadow result for RTU-4
- **When** Dev runs `ref.appliance_rates` for Plant 1
- **Then** RTU-4 shows its display rate and "exceeds", RTU-7 shows "unknown" and not zero, the shadow row carries "shadow, not the record", and a default run has no rank or score column

### REF-67-AC3: inspections due in 30, 60 and 90 days
- **Given** three appliances with next inspection dates 2027-04-10, 2027-05-20 and 2027-06-25 and today 2027-03-15 at Plant 1
- **When** `ref.inspections_due_30_60_90` runs
- **Then** the first falls in the 30-day bucket, the second in 60, the third in 90, using site-local dates, and an appliance with no schedule is absent (it appears on the data-quality list instead)

### REF-67-AC4: no ranking, no claims (structural, negative)
- **Given** the loaded pack content and the frontend strings
- **When** the structural scan walks every refrigerant definition, tile and string
- **Then** no definition has a rank, score, or `order_by` that sorts sites by a quality measure, and no string contains "world-class", "best", "compliant" or "certified"; a seeded definition with a `rank` column makes the scan fail

### REF-67-AC5: isolation with negative control
- **Given** appliances at Plant 1 and Plant 2 of Alpha, an Alpha user with `refrigerant.view` at Plant 1 only, and an administrator of Bravo
- **When** each runs `ref.appliance_rates`
- **Then** the Plant 1 user sees Plant 1 rows only, the Bravo administrator sees none of Alpha, and a request naming an Alpha appliance id returns 404 with the unknown-id body; NC1 (Plant 1 user sees Plant 1, 200) and NC2 (Alpha admin sees both, 200)

### REF-67-AC6: imported rows do not count until accepted, and replay-safe export
- **Given** a pending imported addition of 18.000 lb for RTU-4 and an accepted one of 6.000 lb
- **When** `ref.additions_by_period` runs, and the same export is requested five times with one `X-Client-Operation-Id`
- **Then** the totals include the 6.000 lb only (the 18.000 lb is listed as "not yet accepted for calculation"), and the repeated export request writes one export audit row and returns the first answer

## Deferred

Charts beyond the existing tile kinds; per-technician reports; any benchmark across customers (never built). Sources owned by R3 to R5 keep their names if registered earlier.
