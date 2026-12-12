---
id: RPT-09
title: "Work-management KPIs (backlog, overdue, schedule compliance, planned vs reactive, reopen rate, first-time completion)"
module: "Reporting and KPIs (RPT) - KPI sets"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R2, commits 2d5e314 (backend) and the R2b commit: calculators built to the entry fixtures (red then green R2*KpiTests), library cards, trend and live views; the KPIs deferred by change set section 6 stay Definition only (written there). Disposition: resolved, integration and E2E verified."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md:24 (RPT-09); cmms-phase-assignment.md:245; Runs/Run6/work/grounding_B.md section 3 RPT-09 and section 5 (KPI catalogue); grounding_A.md sections 2.1, 3.1, 3.3; Architecture Addendum Run 6 D4, D5, D7, D8"
parent: "RPT-09 (Module G). Round R2. Depends on RPT-08 (KPI library), RPT-13 (settings), RPT-07 (as-of), RPT-05 (access), all R1."
decisions: ["Addendum D3", "Addendum D4", "Addendum D5", "Addendum D6", "Addendum D7", "Addendum D8", "Addendum D23", "RS1", "RS2", "RS12"]
owner-overlap: "RPT-10 (reliability KPIs, shared exclusion counts), RPT-11 (planned vs reactive cost uses the same classification), RPT-13 (overdue rule and compliance basis), RPT-14 (targets, trend), RPT-15 (PM compliance report reuses schedule compliance), PMS-11 (grace and counting rules), PLN-14"
screens: ["scr-rpt-home", "scr-rpt-viewer", "scr-kpi-library", "scr-kpi-trend", "scr-rpt-ops-leader"]
components: ["WorkManagementKpis (compute, [RuleGoverned], deterministic)", "reporting.v_work_order_facts (M071)", "reporting.v_pm_cycle_facts (M071)", "KpiCard (.ww-kpi, .ww-asof)", "KpiExclusionCounts"]
---

# RPT-09 - Work-management KPIs

## Requirement

Source text (G:24, Must): work-management KPIs with the formula, inclusion rules and time basis on screen (DG2); PM compliance is the only KPI with a written formula (grounding_B section 5); the others are names only. Addendum D7 fixes the Run 6 default set, all "orchestrator default, to confirm with a practitioner" (RS12), stored as version-1 parameter sets of RPT-08.

**Common KPI contract (applies to every KPI in this entry; the same block is repeated in RPT-10, RPT-11, RPT-12).** Each KPI carries: code, name, family, unit, direction (up | down | none), grain, definition version, formula text BUILT from the saved parameters by the code that computes (D4; pattern `PmKpi.FormulaText`, `backend/src/Wrenchwell.Modules.Scheduling/PmRules.cs:38-69`), numerator, denominator, value, an excluded-records line and an "as of" label. Rules:
1. Period and day boundaries are in the time zone of the SITE (`app.site.time_zone`; `Data/BusinessDate.cs`, `SiteDateMath`), never UTC and never the viewer's browser zone. An all-sites rollup SUMS each site's numerator and denominator (never averages percentages), computes each site in its own zone, and is labelled "mixed rules" when the effective versions or settings differ between sites and "periods follow each site's own zone" when zones differ.
2. Excluded records are COUNTED and shown by named reason (for example "Excluded: 2 flagged kpi_excluded, 1 imported, 1 cancelled"). `work_order.kpi_excluded = true` is always excluded from numerator and denominator. `work_order.imported = true` is excluded by default and included only when the version parameter `include_imported` is true (RPT-08; shown on the card). Orders in status draft, pending_approval, cancelled, declined are outside every population below and are not counted as exclusions unless a KPI says so.
3. A denominator of 0 shows "No data in period"; never 0 percent or 100 percent. A KPI whose source is not set up shows "Not set up". A value is stored as full-precision numerator and denominator and displayed rounded half away from zero (1 decimal for percent and hours, whole numbers for counts).
4. Read access: `reports.view` AND `work_orders.view` at the site (D2, D3); rows at sites the caller cannot see are absent from the value and the drill-down (404 on a guessed id). A tile whose source the viewer may not read is not shown. Live lists are never cached; the value is live or a snapshot labelled "as of <computed_at>" (D5, RPT-07).
5. Every result carries the definition version in force at the period end (D4); a new version never restates a stored snapshot.

**Version-1 KPIs (RPT-09).** Source tables confirmed against `docs/data-dictionary/app.md`.
| KPI (code) | Unit, direction, grain | Default formula (D7) | Source columns |
|---|---|---|---|
| Backlog (`wm_backlog`) | count, down, site x age bucket | Orders with status in approved, planned, scheduled, in_progress, on_hold, at the as-of instant, by age bucket (0-7, 8-30, 31-90, 91+ days; bucket edges are version parameters). Age = site-local date today minus the site-local date of `created_at` | `app.work_order`: status, site_id, created_at, kpi_excluded, imported |
| Overdue (`wm_overdue`) | count, down, site | Open orders (same status set plus completed-not-closed excluded) with `due_date` earlier than (site-local today minus `grace_days`); the overdue rule is the RPT-13 setting, default grace 0 | work_order: due_date (a date), status, site_id |
| Schedule compliance (`wm_schedule_compliance`) | percent, up, site x week or month | Cycles completed on time / cycles due in the period; on time = `late_days` not above the grace frozen on the cycle (`grace_days_applied`); basis setting "count" (default) or "hours" (weights by `work_order.estimated_hours`). Outcomes cancelled, consolidated, skipped, suspended_excluded are counted per the version values (excluded, not_completed, completed_if_survivor_on_time) read from the org's current `app.pm_kpi_definition` row (RPT-13: grace and counting rules stay there); excluded ones are counted separately | `app.pm_cycle`: due_local_date, completed_local_date, outcome, late_days, grace_days_applied, regulated, kpi_definition_version, site via pm_schedule/work_order |
| Planned vs reactive (`wm_planned_share`) | percent, up (planned), site x period | Of orders completed in the period (`first_completed_at`): planned = `planned_work` true AND `broke_into_schedule` false; reactive = all others. Sub-line: of the planned, those with `source` = pm | work_order: planned_work, broke_into_schedule, source, first_completed_at |
| Reopen rate (`wm_reopen_rate`) | percent, down | Orders first closed in the period with `reopen_count` at least 1 / orders first closed in the period (`first_closed_at`) | work_order: reopen_count, first_closed_at |
| First-time completion (`wm_first_time`) | percent, up | Orders first closed in the period with `reopen_count` = 0 AND no closeout round in state returned / orders first closed in the period | work_order, `app.work_order_closeout`: state, round_no |

Existing facts REUSED (confirmed): `app.pm_cycle` is the compliance fact table ("the Run 6 KPI source", `PmGenerationContracts.cs:17`); the screen `frontend/src/app/features/scheduling/pm-compliance.ts` states "No percentage is computed here (Run 6)" and is extended by RPT-15. `app.pm_kpi_definition` (append-only, versions) stays readable; RPT-08 seeds version 1 of `wm_schedule_compliance` from its latest row so figures match. NET-NEW: the compute code, the views `reporting.v_work_order_facts` and `reporting.v_pm_cycle_facts` (security_invoker, no cost columns, D6), KPI cards. Not found by searches "kpi", "backlog aging", "first time" other than the PM KPI.

Catalogue KPIs named in G:24 that D7 does not put into version 1 (cycle time by priority, response vs target, request volume, labor utilisation, ready backlog): NOT built in Run 6 by the addendum; see Spec-accuracy notes.

## SME lens notes

AI persona lenses, not experts; no certification claims. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified. All formulas are "orchestrator default, to confirm with a practitioner".
- Marcus Delacroix [SME]: "compliance against what?" Every card shows the due-date rule, grace, counting of cancelled and consolidated cycles, and the zone [V persona file, grounding_B RPT-09].
- Marcus [SME]: floating schedules use the due date computed from the previous completion; the cycle fact already stores it, the KPI never recomputes lateness [V pm_cycle.late_days].
- Raymond Guidry [SME]: edge cases are a site with no target (trend only), a month with no closed orders ("No data"), a site that switched the overdue rule (history keeps its version), a rollup across zones [V grounding_B section 2].
- Anil Raman [SME]: say which time each KPI uses; completion of paperwork is not a failure event (applies to RPT-10) [V].
- The reopen rate is live-in-effect: orders closed in the period can be reopened later, so the value can rise after the period; the snapshot is labelled as of its computation [INF].
- Roles, cost and export rows: RS. These KPIs carry no cost.

## Acceptance

### RPT-09-AC1: Backlog by age bucket in the site zone
- **Given** Site A (America/Chicago, today 2026-11-09 site-local) with open orders created at 2026-11-05 (approved), 2026-10-20 (in_progress), 2026-10-20 (on_hold), 2026-08-01 (planned), one created 2026-11-02 04:00 UTC (approved), one draft, one closed, one open order with kpi_excluded true
- **When** a user with reports.view and work_orders.view reads the Backlog card
- **Then** the buckets read 0-7: 1, 8-30: 3, 31-90: 0, 91+: 1, total 5 (the 2026-11-02 04:00 UTC order is site-local 2026-11-01 22:00 CST, age 8 days, so it is in 8-30, not 0-7); the draft and the closed order are outside the population; the line reads "Excluded: 1 flagged kpi_excluded"; the card shows the as-of time and "Version 1"

### RPT-09-AC2: Overdue rule from the setting, history keeps its version
- **Given** version 1 (grace 0) and an approved version 2 (grace 2 days, effective 2026-12-01); open orders due 2026-11-08, 2026-11-09, 2026-11-30 and one completed order due 2026-11-01
- **When** the card is read on 2026-11-09 (site-local) and again on 2026-12-03
- **Then** on 2026-11-09 the count is 1 (due 2026-11-08; due 2026-11-09 is not before today; the completed order is not open) under version 1; on 2026-12-03 version 2 applies (due earlier than 2026-12-01) so the order due 2026-11-30 counts and one due 2026-12-01 would not; the stored snapshot of 2026-11-09 still shows version 1 and value 1; the card text shows the grace in force

### RPT-09-AC3: Schedule compliance with counted exclusions
- **Given** October at Site A with 12 PM cycles due: 6 completed on time, 1 completed with late_days 3 over a grace of 1, 1 missed, 1 cancelled, 1 consolidated, 1 skipped with an approved reason, 1 suspended_excluded, and version values cancelled, consolidated, skipped and suspended = excluded
- **When** the KPI is computed
- **Then** numerator 6, denominator 8, value 75.0 percent; the line reads "Excluded: 1 cancelled, 1 consolidated, 1 skipped, 1 suspended"; after a new approved version sets cancelled to not_completed, a fresh computation of October would read 6 of 9 = 66.7 percent while the stored October snapshot stays 75.0 percent under version 1 (history is never restated); the formula text names grace and each outcome rule

### RPT-09-AC4: Planned vs reactive
- **Given** 11 orders completed in November at Site A: 6 with planned_work true and broke_into_schedule false (4 of them source pm), 1 planned_work true with broke_into_schedule true, 3 with planned_work false, 1 with kpi_excluded true
- **When** the KPI is computed
- **Then** planned 6 of 10 = 60.0 percent, reactive 4 of 10 = 40.0 percent, sub-line "of the planned, 4 PM-generated", excluded line "1 flagged kpi_excluded"

### RPT-09-AC5: Reopen rate and first-time completion
- **Given** 20 orders first closed in November, 2 with reopen_count 1, 1 with a closeout round in state returned and no reopen, 17 clean
- **When** both KPIs are computed
- **Then** reopen rate 2 of 20 = 10.0 percent, first-time completion 17 of 20 = 85.0 percent; for a month with no closed orders both show "No data in period"; the card notes "can change after the period ends"

### RPT-09-AC6: Zone boundary across sites (negative on UTC thinking)
- **Given** Site A (America/Chicago) and Site B (America/Los_Angeles), an open order at each due 2026-11-09, and an instant of 2026-11-10 07:00 UTC
- **When** Overdue is computed for each site and for the rollup
- **Then** Site A (local 2026-11-10 01:00) counts its order, Site B (local 2026-11-09 23:00) does not, the rollup shows 1 labelled "periods follow each site's own zone"

### RPT-09-AC7: Site and role scope (negative)
- **Given** a Planner with reports.view and work_orders.view at Site A only, and another with reports.view but no work_orders.view
- **When** each reads the KPIs and the first requests a Site B work order from a drill link
- **Then** the first sees Site A values only, labelled with the site, and gets 404 for Site B; the second sees no work-management tile (absent, not zero)

### RPT-09-AC8: Tenant isolation (negative)
- **Given** a user of organization B and a snapshot id of organization A
- **When** B requests the KPI value, the snapshot and the drill list
- **Then** each answers 404 with the missing-record body and nothing is returned or stored; the isolation class names `kpi_snapshot` with NC1_ and NC2_ methods

### RPT-09-AC9: Definition text equals computation, and the PM sibling is unchanged
- **Given** a draft version with grace 2 and a regression check on the existing PM screens
- **When** the formula text is rendered and `GET /scheduling/pm/cycles` and `/scheduling/pm/kpi-definitions` are called
- **Then** the text contains grace 2 because it is built from the saved parameters; the PM endpoints return the same rows and versions as before; no second ad hoc derivation of the figure exists (structural test: compute methods are `[RuleGoverned]` and hold no literal other than 0 or 1)

## Spec-accuracy notes
- D5 lists kpi_snapshot columns without the excluded counts; this entry needs them stored (add `excluded jsonb`, reason to count) so a snapshot can show the same exclusion line later. Recommend adding to D5.
- G:24 and the catalogue name more KPIs than D7 sets for version 1 (listed above): recommend the orchestrator confirm that these are deferred, not dropped; cycle time by priority is cheap from `work_order_status_event`.
- D7 "schedule compliance" and RPT-15 "PM compliance" are the same fact (pm_cycle); this entry owns the number, RPT-15 owns the report.

- RPT-08 defines direction as up|down only. This entry writes up (higher is better), down (lower is better) and none (no good direction, for example stock value or cost totals); `none` must be added to RPT-08 or those KPIs show no RAG status.

## Out of scope here
Benchmarks (DG2); targets and trend (RPT-14); alerts (RPT-04); labor utilisation and response-time KPIs (not in D7 version 1); PDF.

## Test notes
unit: each formula with the fixtures above, bucket edges, grace, rounding half away, zero denominator. integration: every AC, site/role/tenant 404, version in force at period end, kpi_excluded and imported counts. structural: `[RuleGoverned]` on compute, views have no cost columns and are security_invoker, event registry. e2e: card shows definition link, as-of label.
