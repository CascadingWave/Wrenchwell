---
id: INV-14a
title: "FIFO layers from receipts; issue, return, adjustment, transfer, count and reversal costing"
module: "Parts, inventory and purchasing (INV)"
priority: Should
phase: run16
slice: "A"
round: "R1"
status: Resolved
source: "Business requirements D INV-14, INV-10, INV-11, INV-13; Run 16 scope A; grounding G1 findings 2, 4, 5"
tag: NET-NEW on REUSED ledger
decisions: ["DD2", "RS1", "RS2", "RS3", "RC1", "RC4"]
owner-overlap: "INV-14 (setting), INV-14b, INV-14c, INV-15 (reservations unchanged), INV-24 (receipt price)"
screens: ["parts/:id (cost layers)", "parts/stock/ledger (FIFO tag)"]
components: ["StockLedger.PostAsync single cost branch", "FifoCosting helper", "app.part_cost_layer (M286)", "app.part_cost_layer_consumption (M287)", "part_cost additive columns (M284)", "stock_transaction.costing_method"]
---

# INV-14a - FIFO layers and issue costing

## Requirement

Under FIFO, layers come from receipts; an issue or scrap takes its cost from the oldest layers; the work order part line receives that cost through the existing path. Returns, adjustments, transfers, counts, imports, reversals and return to vendor have defined layer effects. The moving average stays maintained.

## Grounding

Single cost branch `StockLedger.cs:119-187`; issue reads the row cost `WorkOrderPartLinesR2.cs:86-101`; costed return and scrap restore `:130-141`, `StockLedger.cs:144-175`; lock order `:48-50, :127`; transfer cost `TransferService.cs:189-192`.

## Design

Spec 4.2 to 4.6: lazy opening layer at the then-current average (stock on hand plus in transit), receive and opening create a layer, issue and manual scrap and negative adjust consume oldest first with a weighted 4-decimal row cost (null if any unpriced), return creates a tail layer at the line cost, the paired scrap consumes it, positive adjust opens a layer at the average, transfers are layer-neutral, reversals undo through consumption rows, negative override shortfall is costed at the last layer cost and covered by the next receipt (RS2).

## Acceptance

### INV-14a-AC1: oldest layer first across layers
- **Given** Alpha on FIFO since its cut-over, part SEAL-10 with layers 10 at 2.00, 5 at 2.50, 5 at 3.00 (receipts in that order)
- **When** a work order issues 12 units, then 3 more
- **Then** the first issue row costs 2.0833 per unit (10 at 2.00 plus 2 at 2.50), the second 2.5000, the layers show remaining 0, 0, 5, the part line cost equals quantity times the row cost, and consumption rows record the exact split

### INV-14a-AC2: return, scrap-mode return, adjustment and reversal
- **Given** the layers above and a work order line that issued 4 units at 2.00
- **When** 2 units are returned to stock, then 1 is returned in scrap mode, a count variance of plus 1 is posted, and the second issue row is reversed
- **Then** the return creates a layer of 2 at the line's 2.00 at the tail, the scrap-mode return nets zero layer effect and keeps the average, the count gain creates a layer at the current average, the reversal restores the consumed quantity to the layers it came from (negative consumption rows), and layers plus uncovered equal on hand plus in transit after each step

### INV-14a-AC3: refusal, tenant isolation and replay
- **Given** 2 units on hand, negative stock refused for Alpha, and organization Beta with a part of the same part number
- **When** a work order issues 5, the same issue of 1 unit is replayed five times with one operation id, and Beta posts an issue of the same part number
- **Then** the issue of 5 is 409 `insufficient_stock` with no layer touched, the five replays consume 1 unit once (one ledger row, one consumption row), Beta's issue never reads or changes Alpha's layers (RLS), and two simultaneous issues of the last units from two storerooms leave no layer below zero

### INV-14a-AC4: negative override shortfall
- **Given** override permission, negative stock allowed, 1 unit left in a layer at 4.00 and a last layer cost 4.00
- **When** an issue of 3 is posted with the override reason, then a receipt of 5 at 4.50 arrives
- **Then** the issue costs 4.0000 per unit with 2 units recorded as uncovered (consumption row with no layer), the posted cost is not revised, and the receipt layer has remaining 3 (5 minus the 2 covered) at 4.50

## Resolution (Run 16 R1, Developer, 2026-12-04)
- Evidence (commits on feature/20261204-wrenchwell-run16): red tests 45347d65 (QA Engineer subagent, before the code; schema M284-M288 by the Database Engineer subagent); code 094f5a94, fixes 449e0b29 (F1827-F1830), 6a855174; release record M284-M288 listed at 7fe28d5d (F1837). Forks F1800-F1807, F1818-F1831 in docs/requirements/run16-decision-register.md.
- Red at 45347d65 (no R1 product code): unit 14 failed of 14, structural 2 failed of 70, integration 58 failed of 59.
- Green: unit Run16FifoMath 14/14 and full unit 3333/3334 (the 1 is an R2 test, fixed F1836); structural R1 shard 70/70; integration Run16 59/59; siblings Run4 inventory 29/29, Run12 stock 9/9, Run5 596/596, Run6 523/523, Run7 444/444, Run8 420/420, Run9 1243/1243; frontend build green (initial 580.12 kB, budget 600 kB); frontend parts-r16.spec 8/8.
- Disposition: resolved, not yet live-verified (the desktop E2E run16-r1-fifo and the walkthrough D1-D7 run with the R2 E2E on the live stack).
