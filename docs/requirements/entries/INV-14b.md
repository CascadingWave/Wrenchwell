---
id: INV-14b
title: "Closed work order cost never altered; consistency with INV-24 price variance"
module: "Parts, inventory and purchasing (INV)"
priority: Should
phase: run16
slice: "A"
round: "R1"
status: Resolved
source: "Business requirements D INV-14, INV-24; PR03 5.6; Run 16 scope A; grounding G1 findings 6, 7, SA1"
tag: REUSE (guards exist) plus tests
decisions: ["DD2", "SA1", "RS3"]
owner-overlap: "INV-14, INV-14a, INV-24 (receiving hold), WOM-31 (closeout cost snapshot), INV-25 (invoice difference is information)"
screens: ["work order cost view (unchanged)", "purchasing/receiving"]
components: ["CloseoutService cost freeze (CloseoutService.cs:850-883)", "EnsureTakesExecutionData (use_addendum)", "ReceivingService price hold", "structural test: no update path to unit_cost_usd"]
---

# INV-14b - Closed order freeze and INV-24 consistency

## Requirement

The cost on a closed work order is never altered. Switching the method, receiving at a new price, approving a held price variance or recording a vendor invoice never changes it; a price difference is information outside the closed record. FIFO layer cost for a receipt is the received price after any INV-24 variance approval.

## Grounding

Closed order issue and return refused 409 `use_addendum` (`WorkOrderPartLinesR2.cs:212-224`; `WorkOrderExecutionSupport.cs:24-29`); closeout keeps the first close's cost and freezes it (`CloseoutService.cs:850-883`); receiving hold and approval (`ReceivingService.cs:151-160, 216-250`). No price-correction function exists (SA1).

## Design

No new behaviour: layers are created only at posting, never updated in cost; no code path rewrites `unit_cost_usd` of a layer, ledger row, consumption row, part line or closeout round. Held price-variance lines get their layer when approved, at the approved price. Spec 4.7. This entry is mostly tests that pin the rule.

## Acceptance

### INV-14b-AC1: closed order is byte-identical after a method switch and a new receipt
- **Given** work order WO-2201 closed with parts cost 18.50 and a closeout round, Alpha on average
- **When** Alpha switches to FIFO (approved by a second administrator), a receipt of the same part at a higher price is accepted, and another order issues the part
- **Then** WO-2201's parts cost, total cost, `cost_frozen_at`, part lines and closeout round are byte-identical (hash before and after), and an issue or return posted to WO-2201 is 409 `use_addendum`

### INV-14b-AC2: price variance approval and layer cost
- **Given** PO line priced 10.00 with tolerance 5 percent, a receipt at 11.00 held by INV-24
- **When** a different `purchasing.approve` holder approves the held line
- **Then** no layer existed while it was held, a layer is created at approval at 11.00 (per base unit), the receipt line keeps its variance percent, and the stock value rises by quantity times 11.00 only for the approved quantity

### INV-14b-AC3: no rewrite path and cross-org
- **Given** the structural scan of the Inventory and Purchasing modules and organization Beta with its own closed orders
- **When** the scan and a cross-org probe run
- **Then** no code outside `StockLedger`/`FifoCosting` creation updates a layer, ledger or line unit cost, `part_cost_layer` rejects a change to `unit_cost_usd` (WW001), the ledger rejects updates, and Beta's closed orders are unaffected by Alpha's cut-over

## Resolution (Run 16 R1, Developer, 2026-12-04)
- Evidence (commits on feature/20261204-wrenchwell-run16): red tests 45347d65 (QA Engineer subagent, before the code; schema M284-M288 by the Database Engineer subagent); code 094f5a94, fixes 449e0b29 (F1827-F1830), 6a855174; release record M284-M288 listed at 7fe28d5d (F1837). Forks F1800-F1807, F1818-F1831 in docs/requirements/run16-decision-register.md.
- Red at 45347d65 (no R1 product code): unit 14 failed of 14, structural 2 failed of 70, integration 58 failed of 59.
- Green: unit Run16FifoMath 14/14 and full unit 3333/3334 (the 1 is an R2 test, fixed F1836); structural R1 shard 70/70; integration Run16 59/59; siblings Run4 inventory 29/29, Run12 stock 9/9, Run5 596/596, Run6 523/523, Run7 444/444, Run8 420/420, Run9 1243/1243; frontend build green (initial 580.12 kB, budget 600 kB); frontend parts-r16.spec 8/8.
- Disposition: resolved, not yet live-verified (the desktop E2E run16-r1-fifo and the walkthrough D1-D7 run with the R2 E2E on the live stack).
