---
id: INV-14c
title: "Valuation in reports, part detail, counts and the settings screen under the chosen method"
module: "Parts, inventory and purchasing (INV)"
priority: Should
phase: run16
slice: "A"
round: "R1"
status: Resolved
source: "Business requirements D INV-14, INV-31 reports; Run 16 scope A; grounding G1 finding 2 table"
tag: PARTIAL
decisions: ["DD2", "RC2", "SA5"]
owner-overlap: "INV-14, INV-14a, REP stock value KPI and report, INV-28 counts"
screens: ["parts/stock/ledger (settings card, history)", "parts/:id (cost block, layers)", "reports inv.stock_value"]
components: ["app.part_valuation view (M288)", "InventoryKpis", "ReportDatasets valuation_unit_cost", "PartService views", "CountService.ComputeAsync", "GET /inventory/parts/{id}/cost-layers", "prt-detail.ts", "stk-ledger.ts", "parts-r16-strings.ts"]
---

# INV-14c - Valuation and screens

## Requirement

Costs shown on reports and the work order stay consistent with the method in force and with INV-24 rules. Under average the figures are unchanged; under FIFO stock is valued at open layers. Only people who may see costs see them.

## Grounding

Stock value uses `average_unit_cost_usd` (`InventoryKpis.cs:25-50`, `ReportDatasets.cs:378-379`, `ReportCatalog.cs:121`); part views (`PartService.cs:111-117, 596-601`); count value (`CountService.cs:518-530`); cost visibility `CanSeeCostsAsync` = `work_orders.view_costs` (`InventoryAccess.cs:53`).

## Design

View `app.part_valuation` gives the one valuation unit cost (spec 3.6, 4.8); report gains `valuation_unit_cost` and `costing_method`; part detail shows method, next-to-issue cost and a lazy layers table; ledger rows show a FIFO tag; settings card has the radio pair, note and history (4.9). Work order view unchanged (RC2).

## Acceptance

### INV-14c-AC1: values under average and FIFO
- **Given** part SEAL-10 with 10 on hand, average 2.40, layers 5 at 2.00 and 5 at 2.80 after a cut-over
- **When** the stock value report and the KPI run under average before the cut-over and under FIFO after
- **Then** before: value 24.00 at 2.4000; after: the same 24.00 at valuation cost 2.4000 until an issue, then after issuing 5 the value is 14.00 (5 at 2.80), unpriced parts on hand are counted as unpriced, and the average column is still shown

### INV-14c-AC2: cost visibility and tenant isolation
- **Given** Cara with `inventory.view` but not `work_orders.view_costs`, Dev with both, and Beta's part with layers
- **When** each opens part SEAL-10 and `GET /inventory/parts/{id}/cost-layers`, and Dev requests Beta's part id
- **Then** Cara sees no cost fields and gets 403 `costs_not_visible` on the layers route, Dev sees method, layers and valuation cost, and Beta's part id answers 404 with the missing-part body

### INV-14c-AC3: settings screen and count variance
- **Given** the settings card open for administrator Ben and a count line of plus 2 on SEAL-10 under FIFO
- **When** Ben views history, drafts FIFO to average with a reason, and the count review is opened
- **Then** the card shows the history list, the pending draft, the note "nothing already posted or closed changes" and no console error, and the count variance value uses the valuation cost

## Resolution (Run 16 R1, Developer, 2026-12-04)
- Evidence (commits on feature/20261204-wrenchwell-run16): red tests 45347d65 (QA Engineer subagent, before the code; schema M284-M288 by the Database Engineer subagent); code 094f5a94, fixes 449e0b29 (F1827-F1830), 6a855174; release record M284-M288 listed at 7fe28d5d (F1837). Forks F1800-F1807, F1818-F1831 in docs/requirements/run16-decision-register.md.
- Red at 45347d65 (no R1 product code): unit 14 failed of 14, structural 2 failed of 70, integration 58 failed of 59.
- Green: unit Run16FifoMath 14/14 and full unit 3333/3334 (the 1 is an R2 test, fixed F1836); structural R1 shard 70/70; integration Run16 59/59; siblings Run4 inventory 29/29, Run12 stock 9/9, Run5 596/596, Run6 523/523, Run7 444/444, Run8 420/420, Run9 1243/1243; frontend build green (initial 580.12 kB, budget 600 kB); frontend parts-r16.spec 8/8.
- Disposition: resolved, not yet live-verified (the desktop E2E run16-r1-fifo and the walkthrough D1-D7 run with the R2 E2E on the live stack).
