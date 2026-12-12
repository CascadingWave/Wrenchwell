---
id: RPT-12
title: "Inventory KPIs (stock value, turns, stockout count, reservation fill rate, slow movers, scrap cost)"
module: "Reporting and KPIs (RPT) - KPI sets"
priority: Should
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R2, commits 2d5e314 (backend) and the R2b commit: calculators built to the entry fixtures (red then green R2*KpiTests), library cards, trend and live views; the KPIs deferred by change set section 6 stay Definition only (written there). Disposition: resolved, integration and E2E verified."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md:27 (RPT-12); cmms-phase-assignment.md:248; Runs/Run6/work/grounding_B.md section 3 RPT-12 and section 6 gap 12; grounding_A.md section 3.4; grounding_C.md sections 2.1, 2.3; Architecture Addendum Run 6 D3, D4, D5, D6, D7"
parent: "RPT-12 (Module G). Round R2. Depends on CO-R6-1 (scrap-return cost fix, R1), CO-R6-2 (reorder cluster C8, R1), RPT-08, RPT-13, RPT-07, RPT-05."
decisions: ["Addendum D3", "Addendum D4", "Addendum D5", "Addendum D6", "Addendum D7", "RS1", "RS12"]
owner-overlap: "CO-R6-1 (scrap cost and ledger-versus-average consistency), CO-R6-2 (C8: availability excludes closed bins, stock value does not), RPT-11 (scrap cost), INV-16, INV-21 (slow movers; INV-21 is Could, Later, so the threshold is a setting here), INV-28, RPT-20 (stock tile)"
screens: ["scr-rpt-home", "scr-rpt-viewer", "scr-kpi-library", "scr-kpi-settings", "scr-kpi-trend", "scr-rpt-ops-leader"]
components: ["InventoryKpis (compute, [RuleGoverned])", "reporting.v_stock_facts and reporting.v_stock_movement (M071; value columns only through ReportAccess)", "StockValueSnapshot (via KpiSnapshotJob)", "KpiCard"]
---

# RPT-12 - Inventory KPIs

## Requirement

Source text (G:27, Should): turns; stockout rate; parts available at work order start; stocked value as percent of replacement value; slow movers; cycle-count accuracy; PO cycle time; vendor lead-time performance. Formulas are not written (grounding_B). Addendum D7 fixes version 1: stock value, turns (issues at cost over average stock value, period), stockout count, fill rate (issue lines fully satisfied from stock), slow movers (no issue in N days, N a setting). All are "orchestrator default, to confirm with a practitioner" (RS12).

**Common KPI contract (same block as RPT-09).** Every KPI shows code, name, unit, direction (up | down | none), grain, definition version, formula text BUILT from the saved parameters (D4), numerator, denominator, value, an excluded-records line and an "as of" label. Boundaries use the time zone of the SITE (`app.site.time_zone`); the site of a stock fact is the storeroom's site (bin `app.stock_location` to storeroom to site; ledger rows carry `site_id`). Rollups sum per site. Zero denominator: "No data in period". Null is "not available", never 0. Records are excluded and COUNTED by reason. `kpi_excluded` and `imported` are work-order flags: they apply to the order-linked facts here (scrap and issues linked to an order with kpi_excluded true are excluded and counted); ledger rows of kind opening are never counted as issues.

**Access and cost (D3, RS1).** `reports.view` AND `inventory.view` at the site for quantity KPIs (fill rate, stockout count, slow-mover COUNT). Value KPIs (stock value, turns, slow-mover value, scrap cost) additionally need `work_orders.view_costs` at the site (the one cost gate, `Modules.Inventory/InventoryAccess.cs:50` is org-wide; reports apply the stricter per-site check, RS); without it the value is absent ("Not available for your role"), never 0, and CSV/API omit the columns. API keys never see value columns (D16). Purchasing prices are a separate gate (purchasing.order or approve, K250) and are not read by these KPIs.

**Definitions (version 1).** Stock value is average-based: sum over parts of on-hand at the site x `app.part_cost.average_unit_cost_usd` (the org-wide moving average; `InventoryExports.cs:94-95` computes the same product). It is NOT a sum over ledger costs; CO-R6-1 keeps ledger and average consistent so the two reconcile. Closed bins still hold stock: their on-hand IS in the stock value (shown as "N units in closed bins") although availability excludes them (C8, CO-R6-2).
| KPI (code) | Unit, direction, grain | Default formula | Source columns |
|---|---|---|---|
| Stock value (`inv_stock_value`) | USD, none, site, part category | Sum of on_hand x average cost; a part with on-hand but no `part_cost` row (never received) is "unpriced", counted with its units and left out of the sum; labelled partial when any unpriced part has stock | `app.stock_balance`: part_id, bin_id, on_hand; `app.part_cost`: average_unit_cost_usd; `app.stock_location` |
| Turns (`inv_turns`) | ratio, up, site | Net issue cost in the period / average of opening and closing stock value. Net issue cost = sum |`quantity_base`| x `unit_cost_usd` of kind issue minus kind return (restock) rows; transfers, adjust, opening and scrap are excluded (scrap is its own line). Opening and closing values come ONLY from stored snapshots (D6: no as-of valuation exists); with no opening snapshot the KPI is "Not available (no opening snapshot)". Shown for the period and annualised (x 365 / days in the site-local period) | `app.stock_transaction`: kind, quantity_base, unit_cost_usd, site_id, recorded_at; `kpi_snapshot` |
| Stockout count (`inv_stockouts`) | count, down, site | Reservations created in the period whose `backorder_quantity` is above 0 (the shortfall written at creation, `Modules.Inventory/ReservationService.cs:42`; no other writer exists); distinct parts shown as a sub-line | `app.stock_reservation`: part_id, storeroom_id, quantity, backorder_quantity, created_at |
| Reservation fill rate (`inv_fill_rate`) | percent, up, site | Reservations created in the period with `backorder_quantity` = 0 / all reservations created in the period | stock_reservation |
| Slow movers (`inv_slow_movers`) | count and USD, down, site | Parts with on-hand above 0 at the site and no ledger row of kind issue in the last N days (N = the slow-mover days setting of RPT-13, parameter key `slow_movers`, default 180; never-issued parts are measured from `app.part.first_transaction_at`); count needs inventory.view, value needs view_costs | stock_balance, stock_transaction (kind issue), part.first_transaction_at |
| Scrap cost (`inv_scrap_cost`) | USD, none | As in RPT-11 (`cost_scrap`), shown here per site and part; "N rows booked before the CO-R6-1 fix" | stock_transaction kind scrap |

Not built in Run 6 (G:27 names them, D7 does not): parts available at work order start (INV-16), stocked value as percent of replacement value, cycle-count accuracy (inputs exist: `app.count_line` variance), PO cycle time and vendor lead-time performance (inputs exist: `app.purchase_order`, `po_receipt`). See Spec-accuracy notes.

REUSE (confirmed): `StockMath`, ledger kinds `receive issue return scrap adjust transfer_out transfer_in opening` (`app.stock_transaction.kind` CHECK), `AvailabilityService`, the reorder service (read only). NET-NEW: views, compute, snapshots of stock value (nightly `KpiSnapshotJob`, D5), cards. Not found by "turns", "fill_rate", "stock_valuation" in the repo (grounding_A 3.4).

## SME lens notes

AI persona lenses, not experts; no certification claims. Tags: [V] read, [SME], [INF], [U].
- Gwendolyn Hebert [SME]: "where did it go?" Stock value must reconcile to transactions; a scrap leg booked at a different cost than its return breaks that, hence CO-R6-1 first [V grounding_C 2.1].
- Gwendolyn [SME]: stock in a closed bin is still stock on the books and in the value, but it cannot be reserved; the card says so instead of hiding it [INF].
- Gwendolyn [SME]: low-value consumables taken in bulk never appear as a reservation, so fill rate reads reserved demand only and says so [INF].
- Raymond Guidry [SME]: a KPI with no history (no opening snapshot) must say so, not show a made-up turns figure [V persona file].
- Slow-mover days (180), turns basis and the reservation proxy for stockouts are orchestrator defaults, to confirm with a storeroom practitioner [SME].
- Roles and cost disclosure: RS.

## Acceptance

### RPT-12-AC1: Stock value with an unpriced part and closed-bin stock
- **Given** Site A storeroom parts P1 on hand 10 (6 in an active bin, 4 in a closed bin) average 12.5000, P2 on hand 4 average 3.2500, P3 on hand 3 with no part_cost row, and a viewer with reports.view, inventory.view and work_orders.view_costs at Site A
- **When** stock value is read
- **Then** 125.00 + 13.00 = 138.00 USD labelled "partial: 1 part unpriced (3 units)", with "4 units in closed bins" shown; the value is on_hand x average, not a ledger sum; the as-of label and Version 1 show

### RPT-12-AC2: Turns from snapshots, period and annualised
- **Given** November (30 site-local days) with issue rows 3 x 12.5000 and 2 x 3.2500, a return (restock) row 1 x 12.5000, a scrap row of 1 x 3.2500, a transfer, and stock-value snapshots 130.00 (opening) and 138.00 (closing)
- **When** turns are computed
- **Then** net issue cost = 37.50 + 6.50 - 12.50 = 31.50, average stock value 134.00, turns 0.24 for the period and 2.86 annualised (31.50 / 134.00 x 365 / 30); scrap and the transfer are not in the numerator

### RPT-12-AC3: No opening snapshot
- **Given** a new site with no snapshot at the period start
- **When** turns are read
- **Then** the card reads "Not available (no opening snapshot)", not 0 and not an estimate; stock value still shows the live value labelled live

### RPT-12-AC4: Stockouts and fill rate from reservations
- **Given** 10 reservations created in November at Site A, 8 with backorder_quantity 0 and 2 with backorder_quantity above 0 for two different parts
- **When** the KPIs are computed
- **Then** fill rate 8 / 10 = 80.0 percent, stockout count 2 (2 distinct parts); a month with no reservations shows "No data in period"; the formula text says "reserved demand only"

### RPT-12-AC5: Slow movers with a setting
- **Given** N = 180, today 2026-11-09: P4 on hand 5, average 10.0000, last issue 2026-04-01; P5 last issue 2026-10-01; P6 on hand 3, average 4.0000, never issued, first_transaction_at 2026-02-01; P7 on hand 0
- **When** slow movers are read with and without view_costs
- **Then** the count is 2 (P4, P6; P5 recent, P7 nothing on hand) for both viewers; the value 62.00 USD (50.00 + 12.00) shows only with view_costs and is absent without it; changing N to 90 after an approved version (RPT-13 pattern) changes only later results

### RPT-12-AC6: Scrap cost and ledger consistency after CO-R6-1
- **Given** a scrap-mode return of 1 unit issued at 20.0000 with average 10.0000 after the fix, and a manual scrap of 1 unit
- **When** scrap cost and stock value are read
- **Then** the work-order scrap row is -1.0000 at 20.0000 and the return row +1.0000 at 20.0000 net to zero, the manual scrap stays at the average, stock value equals on-hand x average, and one historic pre-fix pair is flagged "booked before the fix"

### RPT-12-AC7: Site, role and cost scope (negative)
- **Given** a Storeroom user with reports.view and inventory.view at Site A only (no view_costs), and a user with no inventory.view
- **When** each reads inventory KPIs and the first requests Site B part facts
- **Then** the first sees fill rate, stockouts and slow-mover count for Site A, no value column anywhere (absent), and 404 for Site B; the second sees no inventory tile

### RPT-12-AC8: Tenant isolation and sibling regression
- **Given** a user of organization B, and the existing stock/ledger exports and the reorder screen
- **When** B requests organization A's stock-value snapshot and the exports and reorder are run after the views ship
- **Then** B gets 404; the exports and reorder suggestions return exactly the rows they returned before (the new views are read-only); `kpi_snapshot` stock-value rows are never rewritten

## Spec-accuracy notes
- D7 says "fill rate (issue lines fully satisfied from stock)". No issue-line shortfall is persisted; the only persisted shortfall is `stock_reservation.backorder_quantity` at creation, so version 1 is reservation-based. Direct issues (no reservation) are not in the rate. Orchestrator to confirm.
- D7 turns need an opening value and D6 says as-of value comes from snapshots only: turns are unavailable until two snapshots exist; the first snapshot should be written at deploy.
- G:27 KPIs not in D7 (listed above) are recommended as a follow-up; their inputs exist.

- RPT-08 defines direction as up|down only. This entry writes up (higher is better), down (lower is better) and none (no good direction, for example stock value or cost totals); `none` must be added to RPT-08 or those KPIs show no RAG status.

## Out of scope here
FIFO and valuation by lot; vendor performance scorecards; reorder logic changes (CO-R6-2); stock value as of an arbitrary past date; PDF.

## Test notes
unit: value, net issue cost, annualisation, slow-mover predicate, rounding. integration: every AC, closed-bin and unpriced cases, snapshot idempotency, site/role/key, tenant. structural: value columns absent from non-cost views, `[RuleGoverned]` compute.
