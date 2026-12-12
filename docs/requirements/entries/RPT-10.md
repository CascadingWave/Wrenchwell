---
id: RPT-10
title: "Asset and reliability KPIs (MTTR, MTBF, availability, downtime hours, failures by mode and cause, bad actors)"
module: "Reporting and KPIs (RPT) - KPI sets"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R2, commits 2d5e314 (backend) and the R2b commit: calculators built to the entry fixtures (red then green R2*KpiTests), library cards, trend and live views; the KPIs deferred by change set section 6 stay Definition only (written there). Disposition: resolved, integration and E2E verified."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md:25 (RPT-10); cmms-phase-assignment.md:246; Runs/Run6/work/grounding_B.md section 3 RPT-10 and section 5; grounding_A.md sections 3.1, 3.2; Architecture Addendum Run 6 D3, D4, D5, D6, D7"
parent: "RPT-10 (Module G). Round R2. Depends on RPT-08, RPT-13, RPT-07, RPT-05 (R1) and WOM-19/WOM-47 data (Run 3)."
decisions: ["Addendum D3", "Addendum D4", "Addendum D5", "Addendum D6", "Addendum D7", "Addendum D23", "RS1", "RS12"]
owner-overlap: "RPT-09 (shared exclusion counts and kpi_excluded), RPT-11 (downtime cost and cost per asset use the same downtime intervals), RPT-18 (the failure-code and failure-time exclusions are also data-quality counts), RPT-20 (bad actors tile), AST-15, AST-29, WOM-19, WOM-47"
screens: ["scr-rpt-home", "scr-rpt-viewer", "scr-kpi-library", "scr-kpi-trend", "scr-rpt-ops-leader"]
components: ["ReliabilityKpis (compute, [RuleGoverned])", "reporting.v_asset_downtime_intervals (M071)", "reporting.v_failure_facts (M071)", "BadActorList", "KpiCard (.ww-kpi, .ww-asof)"]
---

# RPT-10 - Asset and reliability KPIs

## Requirement

Source text (G:25, Must): downtime and availability; MTBF; MTTR; failures by mode and cause; bad actors; total cost per asset; PM effectiveness; out-of-service duration; PM coverage on critical assets. MTBF and MTTR use the failure-occurred time (WOM-19) and downtime start and end, NOT the work order open or close dates; the MTBF denominator and exclusions are stated; one downtime record per interval with a source; the reliability engineer confirms the definitions (G:25 open question). Addendum D7 fixes the default set; all formulas are "orchestrator default, to confirm with a practitioner" (RS12).

**Common KPI contract (same block as RPT-09).** Every KPI shows code, name, unit, direction (up | down | none), grain, definition version, a formula text BUILT from the saved parameters by the computing code (D4), numerator, denominator, value, an excluded-records line and an "as of" label. Period and day boundaries use the time zone of the SITE (`app.site.time_zone`), never UTC; the all-sites rollup sums numerators and denominators per site and is labelled "mixed rules" or "periods follow each site's own zone" when they differ. `work_order.kpi_excluded = true` is excluded everywhere and COUNTED; imported records (`work_order.imported`, downtime interval source import) are excluded by default (RPT-08 parameter `include_imported`) and counted. Zero denominator shows "No data in period" or "Not available (no failures in period)", never 0 or infinity. Null is "not available", never 0. Access: `reports.view` AND the source verb at the site (`work_orders.view` for MTTR and failure facts, `assets.view` for downtime and availability); out-of-site records are absent and a guessed id answers 404; no cost column without `work_orders.view_costs` (D3).

**Downtime facts (no downtime table exists).** Downtime is DERIVED from `app.asset_status_event` (columns asset_id, from_status, to_status, effective_at, source in manual | work_order | out_of_service | import, work_order_id, supersedes_event_id): an interval runs from an event to out_of_service until the next event leaving out_of_service. REUSE (confirmed): `DowntimeInterval(Start, End, Hours, Reason)` in `backend/src/Wrenchwell.Modules.Assets.Contracts/AssetContracts.cs:183`, `CostOfOwnershipCalculator` (`Modules.Assets/CostOfOwnership.cs`), `Data/OutOfServiceEpisodes.cs`. NET-NEW: view `reporting.v_asset_downtime_intervals` (security_invoker, no cost columns), the compute code, cards. Rules stated on the card: (a) an interval still open is clipped at the as-of instant (not the period end) and labelled "ongoing"; (b) overlapping intervals of one asset are merged, never double counted; (c) an interval is clipped to the period; (d) PLANNED downtime = an interval whose `work_order_id` points to an order with `planned_work` true and `broke_into_schedule` false; it is removed from both downtime and scheduled time and shown as its own line; (e) intervals with source import are excluded and counted; (f) scheduled time = hours in the period during which the asset status is in_service or out_of_service (standby, retired, disposed hours are not scheduled); calendar hours (24 x 7) are the version-1 basis, from site-local period boundaries (a business-calendar basis is not in version 1).

**Version-1 KPIs.**
| KPI (code) | Unit, direction, grain | Default formula | Source columns |
|---|---|---|---|
| Downtime hours (`rel_downtime_hours`) | hours, down, asset, class, site | Unplanned downtime hours in the period after rules (a)-(e) | asset_status_event: effective_at, from_status, to_status, source, work_order_id; work_order.planned_work |
| Availability (`rel_availability`) | percent, up, asset, site | (scheduled hours minus unplanned downtime hours) / scheduled hours | as above plus asset.status history |
| MTBF (`rel_mtbf`) | hours, up, asset, class, site | (scheduled hours minus unplanned downtime hours) / failure count; failure = a non-removed `work_order_asset` line of an order with `closeout_level` breakdown and a known `failure_occurred_at` inside the period (site-local). Failure count 0 gives "Not available (no failures in period)" | work_order_asset: failure_occurred_at, failure_time_unknown, removed_at; work_order: closeout_level, kpi_excluded |
| MTTR (`rel_mttr`) | hours, down, asset, class, site | Mean of (completion instant minus failure start) over breakdown order asset lines COMPLETED in the period (site-local). Completion = `work_order_closeout.completed_at` of the first round (equal to `work_order.first_completed_at`; a test asserts equality). Failure start = `work_order_asset.failure_occurred_at`; if null and `failure_time_unknown` is false, fall back to `work_request.submitted_at` of the order's request; else the line is excluded | work_order_asset, work_order_closeout, work_request.submitted_at |
| Failures by mode and cause (`rel_failures_by_code`) | count, none, code | Failure lines in the period grouped by `observed_failure_id`, `mechanism_id` or `cause_id` (user picks one); lines with no code form a counted "Not specified" group | work_order_asset code columns, app.failure_code |
| Bad actors (`rel_bad_actors`) | ranked list, top five (configurable), site | Assets ranked by unplanned downtime hours, ties broken by failure count then asset tag; the cost column (cost per asset, RPT-11) appears only with `work_orders.view_costs` | the above |

Excluded and counted for MTTR and MTBF: failure time unknown (`failure_time_unknown`), no failure time and no request, completion before the failure start (invalid, shown as "time order invalid"), `kpi_excluded`, imported. Not built in Run 6 (G:25 names them, D7 does not): PM effectiveness from findings, PM coverage on critical assets, out-of-service duration beyond downtime hours; see Spec-accuracy notes.

## SME lens notes

AI persona lenses, not experts; no certification claims. Tags: [V] read, [SME] persona judgment, [INF] inferred, [U] unverified.
- Anil Raman [SME]: "what time are you using?" MTBF from close dates is wrong; the card states failure time for MTBF (failures occurring in the period) and completion time for MTTR (orders completed in the period) [V persona file, grounding_B RPT-10].
- Anil [SME]: downtime that spans midnight or a shift change is clipped to the period; an asset out of service for weeks must not read 100 percent available, hence an open interval counts up to the as-of instant [INF].
- Anil [SME]: two failures on one order are two lines; a failure on a component below the tracked level counts against the tracked asset [INF].
- Raymond Guidry [SME]: bad actors are a top five with a definition one tap away; no 30-tile page [V grounding_B RPT-20].
- Planned downtime and imported records are excluded by default and counted so nobody wonders where hours went [V G:25].
- Roles, cost columns: RS; cost per asset is RPT-11's number and is omitted without `view_costs`.

## Acceptance

### RPT-10-AC1: MTTR with fallback and counted exclusion
- **Given** Site A (America/Chicago, November 2026) with breakdown orders completed in the month: WO-000101 failure 2026-11-02 08:00 completed 11:30; WO-000102 failure 2026-11-03 14:00 completed 2026-11-04 08:00; WO-000103 with failure_time_unknown true; WO-000104 with no failure time and a request submitted 2026-11-05 09:00, completed 13:00; one order with kpi_excluded true
- **When** MTTR is computed
- **Then** the lines give 3.5, 18.0 and 4.0 hours, MTTR = 25.5 / 3 = 8.5 hours; the excluded line reads "Excluded: 1 failure time unknown, 1 flagged kpi_excluded"; the basis line reads "failure time recorded on 2 lines, request time used on 1"; version and as-of label show

### RPT-10-AC2: Availability and MTBF with planned downtime and a 721-hour month
- **Given** asset P-101 at Site A, November 2026, intervals out_of_service 2026-11-10 06:00-18:00 (breakdown order) and 2026-11-20 00:00-06:00 (breakdown order), and 2026-11-15 08:00-12:00 linked to an order with planned_work true; two breakdown lines with failure times in the month
- **When** availability and MTBF are computed
- **Then** scheduled hours = 721 (site-local 1 November 00:00 CDT to 1 December 00:00 CST; the clock change adds an hour) minus 4 planned = 717, downtime 18, availability 699 / 717 = 97.5 percent, MTBF 699 / 2 = 349.5 hours; planned downtime 4 hours is shown as its own line

### RPT-10-AC3: Open, overlapping, imported and out-of-period intervals
- **Given** an asset out of service since 2026-11-28 20:00 (not yet returned, as-of 2026-11-30 18:00 CST), two overlapping intervals on another asset 08:00-12:00 and 10:00-14:00, an interval with source import, and an interval from 2026-10-30 22:00 to 2026-11-01 06:00 site-local
- **When** November downtime is computed
- **Then** the open interval counts 46.0 hours labelled "ongoing", the overlapping pair counts 6.0 hours (merged), the import interval is excluded and counted, and the cross-period interval counts only its November part, 2026-11-01 00:00 CDT to 06:00 CST = 7.0 hours (the repeated clock hour is real elapsed time)

### RPT-10-AC4: No failures in the period
- **Given** an asset with downtime but no breakdown line in November
- **When** MTBF is read
- **Then** it shows "Not available (no failures in period)", not 0 and not infinity, while availability still computes; an empty site shows "No data in period"

### RPT-10-AC5: Failures by cause with a counted "Not specified" group
- **Given** 6 failure lines in November: 3 with cause seal leak, 2 with cause bearing, 1 with no cause code
- **When** grouped by cause
- **Then** the groups read seal leak 3, bearing 2, Not specified 1 (total 6); picking mode groups the same 6 lines by `mechanism_id`; the totals equal the MTBF failure count

### RPT-10-AC6: Bad actors, ties and cost visibility
- **Given** assets P-101 (18.0 h, 2 failures), P-102 (18.0 h, 3 failures), P-103 9.0 h, P-104 4.5 h, P-105 3.0 h, P-106 1.0 h, and a viewer with reports.view and assets.view but not work_orders.view_costs
- **When** the Bad actors list is read
- **Then** the order is P-102, P-101, P-103, P-104, P-105 (tie broken by failures), P-106 is not listed, and no cost column exists in the response (absent, not zero); with view_costs the column shows RPT-11 cost per asset or "Not available" per asset where parts are not available

### RPT-10-AC7: Site, role and API key scope (negative)
- **Given** a user with assets.view at Site A only, a user with reports.view but no assets.view, and a service-account key with reports.view
- **When** each reads availability and requests a Site B asset's interval list
- **Then** the first sees Site A assets only and gets 404 for Site B, the second sees no downtime tile (absent), the key receives the values without any cost column (API keys never hold view_costs, D16)

### RPT-10-AC8: Tenant isolation and the as-of label
- **Given** a user of organization B and a nightly snapshot of organization A
- **When** B requests A's MTTR snapshot, and an A user reads the card
- **Then** B gets 404; the A card shows "as of <computed_at>" for the snapshot value and no label on a live list; a superseded snapshot row is kept with the reason

### RPT-10-AC9: Sibling regression, derived downtime unchanged
- **Given** an order downtime read (`WorkOrderDowntimeService`, `ExecutionEndpoints.cs:50-56`) and the asset cost-of-ownership downtime line
- **When** the new view and KPI code ship
- **Then** both return the same interval hours as before for the same fixture; the new view only reads `asset_status_event`; no downtime table is created

## Spec-accuracy notes
- G:25 lists PM effectiveness, PM coverage on critical assets and out-of-service duration; D7 does not. Not built here; recommend the orchestrator confirm deferral. Bad actors and failures by code are not in D7 either but the row text and RPT-20 need them and they use the same facts, so they are included.
- The D5 snapshot needs the excluded counts (see RPT-09 note) and, for MTBF, the failure count as the denominator.
- "Operating time" has no stored meaning; version 1 uses calendar hours, which the reliability engineer should confirm (G:25).

- RPT-08 defines direction as up|down only. This entry writes up (higher is better), down (lower is better) and none (no good direction, for example stock value or cost totals); `none` must be added to RPT-08 or those KPIs show no RAG status.

## Out of scope here
Root cause analysis; meter-based MTBF (operating hours from meters); business-calendar availability; benchmarks; PDF.

## Test notes
unit: interval merge, clip, planned removal, DST month (721 h), rounding, zero denominators. integration: every AC, site, tenant, key. structural: compute is `[RuleGoverned]`, view has no cost column. e2e: card definition link, bad actors list.
