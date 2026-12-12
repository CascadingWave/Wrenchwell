---
id: RPT-20
title: "Operations leader page (full)"
module: "Reporting and KPIs (G) - Dashboards"
priority: Should
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R3, commits ee20b36 (backend) and the R3b commit (K311-K322): built and verified red then green (unit, structural, R3 integration, vitest, E2E run6-r3 4/4 with 0 failed requests per page; affected chains run6-r1, run6-r2 and Run 5 green). Partial items as written in the change set section 6 and the register (no PDF: print view and CSV; report exports above the queue threshold answer 422 export_queue_required). Disposition: resolved, integration and E2E verified."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md:45 (RPT-20), :44 (default page); cmms-phase-assignment.md:256; Runs/Run6/work/grounding_B.md section 3 RPT-20 and RPT-19"
parent: "RPT-20 (Module G). Round R3. Builds on RPT-19."
decisions: ["Addendum D11", "Addendum D5", "Addendum D7", "Addendum D3", "Addendum D2", "Addendum D8", "RS1", "RS12"]
owner-overlap: "RPT-19 (shared component), RPT-14 (targets and trend), RPT-27 (budgets), RPT-11 (cost KPIs), RPT-10 (downtime), RPT-15 (compliance), RPT-21 (executive summary reads the same snapshots, R4)"
screens: ["scr-rpt-ops-leader"]
components: ["fixed ops-leader dashboard definition (code)", "kpi_snapshot reads", "SVG sparkline and line-with-target", "DashboardService"]
---

# RPT-20 - Operations leader page (full)

## Requirement

Source text (G:45): downtime and its cost (customer downtime cost rate, AST-29, effective-dated, snapshotted on each downtime record); maintenance cost versus budget (RPT-27); compliance posture; safety events (until the Safety pack incident log exists, work orders with the safety flag, WOM-08); backlog trend; top bad actors (Raymond wants the top five); everything else drill-down. Builds on the RPT-19 default page. The G:44 short default for the leader is: downtime, overdue regulated items, expiring certificates, backlog trend, cost versus budget when budgets exist. Open question DR3. RPT-20 is Should (1a-S).

**A fixed dashboard (D11).** The page is a fixed `dashboard` definition held in code (not editable tile by tile; an administrator may not add tiles, a person may not copy it: one page, same for every leader, so the numbers mean the same thing everywhere). It is read from SNAPSHOTS (`kpi_snapshot`, D5) with trend and the target line, always labelled "As of <computed_at>". It never caches an operational list. Screen scr-rpt-ops-leader, route under the ONE lazy `reports` parent, phone layout 320 px.

**Tiles, by site (nine tiles; D11 text: backlog, overdue, schedule compliance, PM compliance, downtime, cost and stock tiles by site with trend, plus the G:45 bad actors and safety-flag tiles).**

| Tile | Source KPI (D7) | Detail | Needs |
|---|---|---|---|
| Backlog | backlog by status and age | trend 12 periods, link to WRK-04 | work_orders.view |
| Overdue | overdue under the site rule | count, mixed-rules label | work_orders.view |
| Schedule compliance | schedule compliance (basis setting, RPT-13) | basis shown, exclusions counted | scheduling.view |
| PM compliance | PM compliance (`pm_cycle`) | grace and fixed/floating shown | scheduling.view |
| Downtime and its cost | downtime hours, availability; downtime cost (rate setting x hours) | cost tile "Not set up" if no downtime rate (AST-29 `app.downtime_cost_rate`); "Not available for your role" without view_costs | assets.view; cost: work_orders.view_costs |
| Cost versus budget | budget vs actual (`report_budget`, RPT-27) | a site with no budget reads "No budget set up"; never 0 | work_orders.view_costs |
| Stock | stock value, stockout count | average cost basis, as-of | inventory.view; value: view_costs |
| Top five bad actors | AST-04 | asset, downtime hours, failures; drill to the asset | assets.view |
| Safety-flagged work orders | work orders with the safety flag (WOM-08) | open count, list link; labelled "Safety pack incident log not set up" | work_orders.view |

Compliance posture (overdue regulated inspections, expiring certificates) is two compact counts inside the PM tile row from RPT-15; where certificates are not set up the tile reads "Not set up". Everything else is a drill-down link to the catalog report (RPT-01), never another tile (Raymond: no 30 tiles).

**Per-site view and rollup.** Default scope is "all my sites" with a per-site table (rows = sites, columns = tiles) and a site picker. A rollup across sites with different overdue rules, compliance basis or time zones is labelled "mixed rules" and each site's rule is one tap away (RPT-09, RPT-13). Dates are evaluated in each SITE's time zone. A site with no closed work orders in the period shows "No closed work orders this period" (no 0 percent). A KPI with no target shows the trend only ("no target set"). A site that switched its overdue rule shows the effective date of the switch and the version in force per period (RPT-13; history is never restated).

**Access (D2, D3, RS1).** Needs `reports.view`. Not offered to Technician or Storeroom (D2 "own dashboard only"); offered to Administrator, Supervisor/Approver, Planner/Scheduler and Read-only/Auditor, but every tile follows the viewer's source verb, site scope and cost rule: a tile the viewer may not read is omitted; a cost-only tile shows "Not available for your role". The page is never evaluated as another user (no "view as leader"), and a hosted operator never reads it (Operator boundary, D3). Targets are customer-set only: no benchmark values appear (DG2).

**Audit.** Opening is not audited. Edits to targets and budgets are audited elsewhere (`reporting.kpi.target_set`). Export of a tile's report is RPT-23.

REUSE (confirmed): `CostOfOwnershipCalculator` and `DowntimeDefinition` (`Wrenchwell.Modules.Assets/CostOfOwnership.cs:25,48`), `app.downtime_cost_rate`, `asset_status_event` source `out_of_service` (`Data/OutOfServiceEpisodes.cs`), `pm_cycle`, `.ww-kpi` and `.ww-asof` CSS. AST-29 downtime rate: the table `app.downtime_cost_rate` is found on disk (grounding_A 3.2). NET-NEW: the fixed page definition, line-with-target SVG, per-site table.

## SME lens notes

AI persona lenses, not experts. Tags: [V] read, [SME], [INF], [U].

- Raymond Guidry [SME]: can a director open one page and state the top three problems in a minute, and trace each number to records? Top five bad actors, not twenty [V persona file Gate 5 question].
- Raymond Guidry [SME]: edge cases to test: a site with no budget, a KPI with no target, a month with no closed work orders, a site that switched overdue rules, a multi-site rollup where one time zone differs [V persona file line 37].
- Anil Raman [SME]: bad actors rank by downtime, cost or frequency; the ranking basis is shown on the tile [V grounding_B RPT-10].
- Walter Fontaine [SME]: the compliance numbers are record-keeping aids; the page makes no compliance claim [V domain rule].
- Marcus Delacroix [SME]: the page must say which overdue rule each site uses [V RPT-13].
- Tile choice is an orchestrator default, to confirm with Raymond's lens (RS12).

## Acceptance

### RPT-20-AC1: The page shows the tiles by site with trend and as-of

- **Given** two sites with 12 months of snapshots, targets on PM compliance only, and a leader with reports.view and view_costs at both sites
- **When** the leader opens scr-rpt-ops-leader
- **Then** nine tiles show per the table with a 12-period trend, the PM compliance tile shows its target line, other tiles say "no target set", every figure shows "As of <computed_at>", and each tile links its KPI definition (RPT-08)

### RPT-20-AC2: No budget, no rate, no data are stated, never zero

- **Given** Site C with no budget, no downtime cost rate and no closed work orders this month
- **When** the page is opened for Site C
- **Then** the cost tile reads "No budget set up", the downtime cost reads "Not set up", the ratio KPIs read "No closed work orders this period", and no 0, 0 percent or blank value appears

### RPT-20-AC3: Cost needs the verb (negative)

- **Given** a Planner with reports.view but not work_orders.view_costs
- **When** the Planner opens the page
- **Then** downtime cost, cost versus budget and stock value show "Not available for your role" with no number, the non-cost tiles show, and the same request through the API (a key can never hold view_costs) omits the cost fields

### RPT-20-AC4: Site scope and mixed rules

- **Given** Site A (overdue rule 0 grace days, time zone America/Chicago) and Site B (2 grace days, America/New_York), and a leader with both sites
- **When** the rollup is shown, then Site B is removed from the leader's access
- **Then** the rollup is labelled "Mixed rules" with each site's rule one tap away, counts use each site's own rule and time zone, and after the removal Site B figures vanish and a Site B drill-down answers 404

### RPT-20-AC5: Rule switch is shown, history kept

- **Given** a site that changed its overdue rule on 2026-12-01 (draft and approval by two administrators, RPT-13)
- **When** the leader looks at the November and December periods
- **Then** November shows the old version's value, December the new, the switch date and version are shown, and no earlier snapshot is rewritten

### RPT-20-AC6: Not offered to Technician and Storeroom (negative)

- **Given** a Technician and a Storeroom user with reports.view
- **When** each opens the leader route directly
- **Then** each is refused with 403 and the menu does not list it, while the Technician's own role dashboard (RPT-19) works

### RPT-20-AC7: Top five bad actors and drill-down

- **Given** 40 assets with downtime in the period
- **When** the leader opens the tile and taps an asset
- **Then** the tile lists exactly five with the ranking basis and the period, the asset opens only where the leader may view it, and "see all" opens AST-04 in the viewer with the same filters

### RPT-20-AC8: Isolation and the hosted operator (negative)

- **Given** a user of organization B and a hosted platform operator session
- **When** each requests organization A's leader page or its snapshots
- **Then** B gets 404, the operator console has no route to the data, the OperatorBoundaryTests name the Reporting module, and the isolation test for the snapshot reads has a failing negative control

### RPT-20-AC9: Sibling and regression

- **Given** the RPT-19 role dashboards and the existing `scr-pm-compliance` screen
- **When** the leader page is added
- **Then** the role dashboards and `scr-pm-compliance` are unchanged, the PM compliance figure on the leader tile equals the figure on RPT-19 for the same site and period, and the page loads without raising the initial bundle

## Out of scope here

Editing the page's tiles, a personal copy, pack-based safety event tiles (Safety pack, Run 12), the monthly executive summary (RPT-21, R4), natural-language questions (RPT-26).

## Open questions

- DR3 (open question in the BR on leader tile choice): resolved here by default to the table above; Scott or Raymond's lens may trim.
- Whether the safety-flag tile should link to a work order list or the Safety pack placeholder (lean: the list).

## Test notes

unit: tile resolver (omit, not available, not set up, no data), rank by downtime. structural: fixed definition lists only sources with an access rule, OperatorBoundaryTests extended to the Reporting module, rule-governed functions carry no literal thresholds. integration: every AC above using seeded snapshots, cost and site matrix, mixed time zones. frontend unit: per-site table and states. e2e (desktop and 320 px): open the page as leader, Planner and Technician.
