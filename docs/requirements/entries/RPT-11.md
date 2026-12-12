---
id: RPT-11
title: "Cost KPIs (cost by labor, parts and other, cost per work order, cost per asset, planned vs reactive cost, downtime cost, maintenance cost vs replacement value, scrap cost)"
module: "Reporting and KPIs (RPT) - KPI sets"
priority: Should
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R2, commits 2d5e314 (backend) and the R2b commit: calculators built to the entry fixtures (red then green R2*KpiTests), library cards, trend and live views; the KPIs deferred by change set section 6 stay Definition only (written there). Disposition: resolved, integration and E2E verified."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md:26 (RPT-11); cmms-phase-assignment.md:247; Runs/Run6/work/grounding_B.md section 3 RPT-11; grounding_A.md sections 3.1, 3.2, 3.4, 4.2; grounding_C.md section 2.1 (scrap-return cost); Architecture Addendum Run 6 D3, D4, D5, D7, D16"
parent: "RPT-11 (Module G). Round R2. Depends on CO-R6-1 (scrap-return cost fix, R1, red first), RPT-27 (budgets), RPT-08, RPT-13, RPT-05."
decisions: ["Addendum D3", "Addendum D4", "Addendum D5", "Addendum D6", "Addendum D7", "Addendum D16", "Addendum D24", "RS1", "RS12"]
owner-overlap: "CO-R6-1 (scrap cost is correct only after the fix), RPT-27 (budget vs actual), RPT-10 (downtime intervals, bad actors cost column), RPT-12 (stock value and scrap), WOM-21, WOM-62, AST-18, AST-29, INV-14 (FIFO is NOT here: average and issued cost only)"
screens: ["scr-rpt-home", "scr-rpt-viewer", "scr-kpi-library", "scr-kpi-trend", "scr-rpt-budgets", "scr-rpt-ops-leader"]
components: ["CostKpis (compute, [RuleGoverned])", "reporting.v_work_order_costs (M071, cost view, used only through ReportAccess)", "DowntimeCostReuse (CostOfOwnershipCalculator)", "KpiCard"]
---

# RPT-11 - Cost KPIs

## Requirement

Source text (G:26, Should): cost by labor, parts and external; cost per work order; planned vs reactive cost; budget vs actual (RPT-27); maintenance cost as percent of replacement asset value; USD only. Seeing cost needs its own permission (view cost, PLT-16): without it cost columns are hidden or shown as restricted. FIFO costing is absent (INV-14 moved to 1.1), so only frozen order costs and the moving average are used. Addendum D7 defaults, "orchestrator default, to confirm with a practitioner" (RS12).

**Common KPI contract (same block as RPT-09).** Every KPI shows code, name, unit, direction (up | down | none), grain, definition version, formula text BUILT from the saved parameters (D4), value, an excluded-records line and an "as of" label. Boundaries use the time zone of the SITE (`app.site.time_zone`); a cost belongs to the site-local month of `work_order.cost_frozen_at` (first close). Rollups sum per site. `work_order.kpi_excluded` is excluded and counted; imported orders are excluded by default and counted (RPT-08 `include_imported`). A zero denominator shows "No data in period". Null is "not available", never 0.

**Disclosure (D3, RS1).** Every cost KPI needs `reports.view` AND `work_orders.view_costs` AT THE SITE (the conservative site-level rule; the inventory helper `InventoryAccess.CanSeeCostsAsync`, `Wrenchwell.Modules.Inventory/InventoryAccess.cs:50`, is org-wide and is not used). A rollup includes only the sites where the caller holds the verb and says "N sites not included (no cost permission)". Without the verb the tile shows "Not available for your role" and the API/CSV omit the columns (absent, never zero). API keys never hold `view_costs` (`ServiceAccountService.MachineActions`, `Modules.Identity/ServiceAccounts.cs:43`): cost columns are absent for keys. Cost views are separate from the fact views (D6) and read only through `ReportAccess`. Sharing, schedules and exports re-evaluate the viewer or recipient.

**Parts-cost cutover caveat (confirmed).** Rule `inventory.costing` key `parts_cost_cutover` = 2026-11-07T00:00:00Z (`system-seed.json:490-491`). `PartsCostCutover.EligibleAsync` (`Modules.Work/CloseoutService.cs:898-906`) compares the clock with the cutover at COMPUTE time; `CostRollup.Compute` (`Modules.Work.Contracts/CloseoutContracts.cs:145-151`) returns parts null ("Not available") when the order is not eligible, has no used/issued/returned part line, or any such line has no cost. The close freezes `work_order.parts_cost` as that value (`CloseoutService.cs:744, 764`) and `total_cost` WITHOUT parts when null. Therefore: KPIs read the frozen columns; a null `parts_cost` is "not available", never 0; the parts figure sums only known values and says "from N of M orders"; a null `parts_cost` on an order with at least one used, issued or returned `app.work_order_part_line` is counted as "parts not available" (before the cutover or a line without cost); a null on an order with no such line is "no parts recorded" (counted separately, not an unavailability); any total that excludes parts for N orders is labelled "partial: parts not available for N orders". Orders with `app.work_order_closeout.incomplete_cost` (labour rate missing) are counted as "labour partial".

**Version-1 KPIs.**
| KPI (code) | Unit, direction, grain | Default formula | Source columns |
|---|---|---|---|
| Cost by category (`cost_by_category`) | USD, none, site x period | Sum of frozen `labor_cost`, `parts_cost` (known only), `other_cost` (external and other costs; no separate external column exists, see notes) of orders with `cost_frozen_at` in the period | `app.work_order`: labor_cost, parts_cost, other_cost, total_cost, cost_frozen_at, site_id |
| Cost per work order (`cost_per_wo`) | USD, down | Sum of `total_cost` / count of orders with `cost_frozen_at` in the period; labelled partial when any total excludes parts | work_order.total_cost |
| Cost per asset (`cost_per_asset`) | USD, down, asset | Order cost allocated EQUALLY across the order's non-removed `app.work_order_asset` lines in cents (remainder cent to the lowest `sequence`), summed per asset | work_order_asset: asset_id, sequence, removed_at |
| Planned vs reactive cost (`cost_planned_share`) | percent, up | Planned cost (planned_work true, broke_into_schedule false) / total cost, same classification as RPT-09 | work_order: planned_work, broke_into_schedule |
| Downtime cost (`cost_downtime`) | USD, down | EXACTLY the existing definition `CostOfOwnershipCalculator.DowntimeDefinition` (`Modules.Assets/CostOfOwnership.cs:23-26`): each COMPLETED out-of-service interval, hours to two decimals x the rate per hour in force on the interval's start day (asset rate, else class rate from `app.downtime_cost_rate`), rounded to the cent, added; an open interval or one with no rate is listed, not counted, and shown as "N intervals without a rate" | asset_status_event, downtime_cost_rate: rate_per_hour, effective_from/to, applies_to |
| Maintenance cost % of replacement value (`cost_pct_rv`) | percent, down, site | Trailing 12 months of frozen `total_cost` / sum of `asset.replacement_value` of in-service assets at the site; assets with null value are excluded and counted | asset: replacement_value, status |
| Scrap cost (`cost_scrap`) | USD, none | Sum of |`quantity_base`| x `unit_cost_usd` of ledger rows kind scrap in the period (site-local `recorded_at`); correct only after CO-R6-1 | `app.stock_transaction`: kind, quantity_base, unit_cost_usd, source_type, site_id |

Budget vs actual lives in RPT-27 and reuses `cost_by_category`. NOT built (not in D7): cost by work order type, labor-rate drilldowns.

**CO-R6-1 dependency (scrap).** After the fix the scrap leg of a work-order return is booked at the return's cost (`WorkOrderPartLinesR2.cs:123-128`, `StockLedger.cs:141-153`; red test `RF2ReviewFixTests` D1 expects the scrap row `-1.0000|20.0000`). Historic scrap rows are append-only and are NOT rewritten: the scrap card flags "N scrap rows booked before the fix" (a scrap row with source work_order_part_line whose return row of the same line and recorded instant has a different unit cost). A manual scrap (`StockService`) stays at the average.

## SME lens notes

AI persona lenses, not experts; no certification claims. Tags: [V] read, [SME], [INF], [U].
- Raymond Guidry [SME]: no number without its definition one tap away; a cost card that silently mixes orders with and without parts is the failure to avoid, hence the partial label and counts [V persona file].
- Gwendolyn Hebert [SME]: scrap is a transaction with a cost; a return and its scrap leg must net to zero value [V grounding_C 2.1].
- Marcus Delacroix [SME]: planned vs reactive uses the same flags as the work KPIs so the two pages agree [INF].
- Cost per asset allocation (equal split across asset lines) is an orchestrator default, to confirm [INF].
- Roles, cost disclosure, export: RS; the stricter per-site rule is chosen over the org-wide inventory helper.

## Acceptance

### RPT-11-AC1: Cost by category with the cutover caveat
- **Given** three orders at Site A (America/Chicago) with cost_frozen_at in November: WO-1 (closed 2026-11-08) labor 200.00, parts 50.00, other 25.00, total 275.00; WO-2 (closed 2026-11-05, before the cutover, one issued part line) labor 100.00, parts null, other 0.00, total 100.00; WO-3 (no part lines) labor 80.00, parts null, other 20.00, total 100.00
- **When** a user with reports.view and work_orders.view_costs at Site A reads the cost card
- **Then** labor 380.00, parts 50.00 labelled "from 1 of 3 orders; not available for 1 order (closed before the cost cutover); none recorded for 1 order", other 45.00, total of known components 475.00 labelled "partial: parts not available for 1 order"; parts is never shown as 0.00 for WO-2

### RPT-11-AC2: Cost per work order
- **Given** the three orders above
- **When** cost per work order is computed
- **Then** the value is 475.00 / 3 = 158.33 USD, labelled partial for 1 order, with the as-of label and Version 1; a month with no frozen orders shows "No data in period"

### RPT-11-AC3: Cost per asset allocation in cents
- **Given** WO-4 total 300.00 on two asset lines and WO-5 total 100.00 on three asset lines (sequence 1, 2, 3), one removed line ignored
- **When** cost per asset is computed
- **Then** WO-4 gives 150.00 and 150.00, WO-5 gives 33.34 (sequence 1), 33.33, 33.33, the allocated sum equals the order total exactly, and a closed order's frozen cost is unchanged by any later reopen round (the first close's cost stands)

### RPT-11-AC4: Planned vs reactive cost
- **Given** orders with frozen total cost 400.00 planned and 600.00 reactive (including one order with broke_into_schedule true, counted reactive)
- **When** the KPI is computed
- **Then** planned share 400.00 / 1000.00 = 40.0 percent, with the same classification line as RPT-09

### RPT-11-AC5: Downtime cost reuses the existing definition
- **Given** completed intervals of 12.00 hours starting 2026-11-10 (asset rate 85.00 per hour in force) and 6.00 hours (class rate 40.00), one open interval, one interval with no rate in force
- **When** downtime cost is computed
- **Then** 1020.00 + 240.00 = 1260.00 USD, the open interval and the unrated one are listed with "not counted" and counted as "2 intervals not costed"; the figure equals the asset detail cost-of-ownership downtime line for the same asset

### RPT-11-AC6: Maintenance cost as percent of replacement value
- **Given** a site with 12 months of frozen cost 18000.00 and in-service assets with replacement values 100000.00, 50000.00 and null
- **When** the KPI is computed
- **Then** 18000.00 / 150000.00 = 12.0 percent with "1 asset without a replacement value excluded"

### RPT-11-AC7: Scrap cost after the CO-R6-1 fix and a manual scrap sibling
- **Given** a work-order return in scrap mode of 1 unit issued at 20.0000 with the average 10.0000, and a manual scrap of 1 unit at the average 10.0000, plus one historic scrap pair booked before the fix
- **When** the scrap card is read for the period
- **Then** the new scrap row is -1.0000 at 20.0000 and the pair nets to zero value, the manual scrap row stays at 10.0000, scrap cost = 20.00 + 10.00 + the historic row's booked cost, and the line reads "1 scrap row booked before the fix (at the average)"; the red test D1 passes only after the fix

### RPT-11-AC8: Cost disclosure and site rule (negative)
- **Given** a Supervisor with reports.view and view_costs at Site A only, a Planner with reports.view but no view_costs, a service-account key, and an all-sites rollup request by the Supervisor
- **When** each reads cost KPIs
- **Then** the Supervisor's rollup covers Site A and says "1 site not included (no cost permission)"; the Planner sees "Not available for your role" and the CSV/API response has no cost column; the key response has no cost column; none shows 0.00

### RPT-11-AC9: Tenant isolation and period attribution
- **Given** an order frozen at 2026-12-01 05:30 UTC (2026-11-30 23:30 CST) and a user of organization B
- **When** November cost is computed and B requests A's cost snapshot
- **Then** the order belongs to November (site-local); B gets 404 for the snapshot and nothing is stored; the snapshot row carries the version and numerator and denominator

## Spec-accuracy notes
- G:26 says "cost by labor, parts and external"; `app.work_order` has labor_cost, parts_cost, other_cost only (`work_order_other_cost.category_id` is a configuration list). Version 1 shows "other (external and other)"; an external split needs an org-defined category and is a later refinement.
- A null `work_order.parts_cost` is ambiguous (pre-cutover, uncosted line, or no parts). The part-line join above separates them; the Developer should confirm cost freezing never writes 0 for parts.
- Addendum section 1 says the cutover is "evaluated at compute time, not at the order's close instant": that holds for the freeze, which runs at close; a KPI never re-evaluates it and only reads the frozen columns.

- RPT-08 defines direction as up|down only. This entry writes up (higher is better), down (lower is better) and none (no good direction, for example stock value or cost totals); `none` must be added to RPT-08 or those KPIs show no RAG status.

## Out of scope here
FIFO and variance posting to a closed order (INV-14, 1.1); GL posting; cost by external vendor; budgets entry (RPT-27); PDF.

## Test notes
unit: allocation rounding, partial labels, cutover classification, downtime reuse equality, percent math. integration: every AC, red-first CO-R6-1 test, site/role/key, tenant, DST month boundary. structural: cost view not readable except through ReportAccess, compute `[RuleGoverned]`.
