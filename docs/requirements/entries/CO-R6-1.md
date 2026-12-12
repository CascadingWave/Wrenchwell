---
id: CO-R6-1
title: "Scrap-mode return books the scrap leg at the return's cost (carry-over, Confirmed Medium)"
module: "Parts, inventory and purchasing (INV) - stock ledger; Work orders (part lines)"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R1, commit a2312f5 (K272): scrap leg at the issued cost, KeepAverage removed; red then green RF2ReviewFixTests D1 + siblings; AC7 and AC9 held by the existing cost-visibility and isolation tests (Run 5 regression 596/596); AC8 KPI note owed with the scrap-cost KPI definition text (R2). Disposition: resolved, statically and integration verified; live-auth-owed: none."
source: "Runs/Run6/work/grounding_C.md section 2.1; Runs/Run5/work/reviews/verify_1d8b578.md (finding 3); Run 5 Gate 5 report s.2-3; Overseer ruling 5.1 (Owner, 2026-11-09); scope.md 'MUST CARRY IN'; code Work/WorkOrderPartLinesR2.cs:104-139, Inventory/StockLedger.cs:141-153, Inventory.Contracts/InventoryContracts.cs:195-197"
parent: "Run 5 carry-over (review fix round 2 D1). Round R1, FIRST item, test-first. Feeds RPT-11 (cost KPIs) and RPT-12 (stock value, scrap cost)."
decisions: ["Addendum D24", "Addendum D6", "Addendum D7", "RS12"]
owner-overlap: "Run 5 part-line, return, scrap and moving-average rows (Module D and the WOM part-line rows), RPT-11, RPT-12, CO-R6-2 (same ledger file region untouched), CSV ledger export (Unit cost column)"
screens: []
components: ["StockLedger.PostAsync", "PartLineService.ReturnAsync (WorkOrderPartLinesR2.cs)", "StockPost contract (KeepAverage removed)", "RF2ReviewFixTests.D1"]
---

# CO-R6-1 - Scrap-mode return books the scrap leg at the return's cost

## Requirement

**Defect (re-read on main 04482a9, 2026-11-09).** Returning an issued part line in scrap mode posts two ledger rows. The return row is booked at the line's weighted average issued cost, the scrap row is booked at the part's current moving average. When the two differ the work order line is credited the return cost while the stock ledger books a different scrap cost. Stock quantity, the moving average and the valuation are right; the cost of the scrapped unit is wrong on the scrap row.

**Grounded code (confirmed by reading, relative to backend/src):**
- `Wrenchwell.Modules.Work/WorkOrderPartLinesR2.cs:123` `decimal? averageCost = line.LineCostUsd is { } issuedCost && outstanding > 0 ? StockMath.RoundHalfAway(issuedCost / outstanding, StockMath.UnitCostScale) : null;`
- `:124-126` the return post passes `UnitCostUsd: averageCost, KeepAverage: scrap`.
- `:127-129` `if (scrap) await stock.PostAsync(new StockPost(LedgerKinds.Scrap, partId, binId, qty, null, LedgerSources.WorkOrderPartLine, line.Id, WorkOrderId: w.Id, ReasonCodeId: ..., ReasonText: ...), key, 2, ct);` carries NO cost.
- `Wrenchwell.Modules.Inventory/StockLedger.cs:141-153` the return branch (`post.Kind == LedgerKinds.Return && post.UnitCostUsd is { } returnCost`) with `if (!post.KeepAverage)` around the moving-average update; the final `else { unitCost = cost.AverageUnitCostUsd; }` is where the scrap row lands.
- `Wrenchwell.Modules.Inventory.Contracts/InventoryContracts.cs:195-197` the flag `bool KeepAverage = false` with its comment ("review fix round 2 D1").
- `Wrenchwell.Modules.Work/WorkOrderPartLinesR2.cs:134` the line is credited with `StockMath.LineCostUsd(qty, c)` where `c` is the RETURN row's unit cost.
- `Wrenchwell.Modules.Inventory/StockService.cs:46` the manual route passes a cost only for `kind == LedgerKinds.Receive && CanSeeCostsAsync`; `StockService.cs:39` `ScrapAsync` therefore posts scrap with no cost and must keep booking at the average.

**Ruling (closing line for the Run 6 register).** "The scrap leg of a work-order return books the return's cost; the moving average is untouched by the pair." Owner's ruling 5.1 (2026-11-09) already says carry into Run 6 with the scrap row at the issued cost; this entry records the closing form. Spec 7.5 is inconsistent for the pair (verify_1d8b578): this entry is the resolution.

**Required behaviour.**
1. The return row (+qty) and the scrap row (-qty) of one scrap-mode return carry the SAME unit cost (the line's weighted average issued cost, 4 decimals, half away from zero), so the pair sums to zero in value.
2. The moving average and the valuation (on hand x average) are unchanged by the pair.
3. The `KeepAverage` flag is REMOVED from `StockPost` (design smell, verify_1d8b578 finding 3). The behaviour is expressed in the ledger, not by a caller flag. Recommended shape for the Developer: one ledger operation for the scrap-return pair (the ledger posts both rows under the one operation key, neither moves the average), or a rule inside `StockLedger.PostAsync` keyed on `SourceType == LedgerSources.WorkOrderPartLine` plus a supplied cost. Whatever the shape, no boolean on the contract, and the ledger honours a supplied cost for a scrap row ONLY for the internal work-order scrap post. `StockService.MoveAsync` must keep passing no cost for scrap (a manual scrap books at the average; this is pinned by a test).
4. The restock-mode return keeps the C6 rule: re-enters at the weighted average issued cost and moves the average as for a receipt at that price.

**Exact expected ledger rows for the red test (RF2ReviewFixTests D1 arithmetic).** Receive 1 at 20.0000 (average 20.0000), issue it to the order (line cost 20.00), receive 10 at 10.0000 (average (0 x 20 + 10 x 10) / 10 = 10.0000), then return the unit in SCRAP mode:

| kind | quantity_base | unit_cost_usd |
|---|---|---|
| return | +1.0000 | 20.0000 |
| scrap | -1.0000 | 20.0000 |

Average unchanged 10.0000; on hand 10; valuation 10 x 10.0000 = 100.00; ledger sum per bin equals stock_balance (mismatch count 0); sum of quantity_base x unit_cost_usd over the return and scrap rows is 0; the line cost credit is 20.00 and `LineCostUsd` ends at 0.00 for a fully returned line.

**History is not rewritten.** The ledger is append-only. Scrap rows already booked at the average stay. No data migration. Run 6 cost and stock KPIs (RPT-11, RPT-12) state in their definition notes that scrap rows posted before the fix (source work_order_part_line, kind scrap, with a paired return row of a different cost) may be valued at the average; the KPI does not restate them. This is an RS-tagged disclosure item (cost data).

**REUSE (confirmed paths):** `StockLedger.PostAsync`, `StockMath.RoundHalfAway`, `StockMath.UnitCostScale`, `StockMath.LineCostUsd`, `LedgerKinds`, `LedgerSources.WorkOrderPartLine`, the existing return flow in `WorkOrderPartLinesR2.cs`. **NET-NEW:** the scrap-return rule in the ledger; nothing in the schema. Not found by `KeepAverage` outside the two files above and the test comment, so removal is a two-file change plus tests.

**Blast radius.** `StockLedger.PostAsync` is on every posting path (receive, issue, adjust, count, transfer, opening, return, scrap): the sibling tests below are the net. `PartLineService.ReturnAsync` is the only caller that set `KeepAverage`. `stock_transaction.unit_cost_usd` for scrap rows is read by the ledger CSV export (Unit cost column, view_costs only) and will be read by RPT-11/RPT-12 read models. The work order cost roll-up is unchanged (it uses line cost, already right). The audit payload of `inventory.stock.scrapped` keeps its shape (cost stays gated by view_costs). Risk Low-Medium: money logic, about six lines, reversible.

**Permissions and audit.** No new permission. No new event names. Cost visibility unchanged: ledger cost appears only with `work_orders.view_costs` (K250 rule untouched).

## SME lens notes

AI persona lenses, not experts; no certification claims. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.
- Gwendolyn Hebert [SME]: a scrapped part must leave stock at the cost it entered the order at, otherwise the write-off in the ledger and the credit on the order disagree and the stock value story cannot be audited [INF from grounding_B RPT-12].
- Raymond Guidry [SME]: a cost KPI built on a ledger that books one value on the work order and another in the write-off cannot be defended in front of finance; fix before any cost number ships [INF].
- Defect confirmed by reading code and the existing test that locks in the wrong row (`["-1.0000|10.0000"]`) [V].
- The ruling wording and the decision not to rewrite history are orchestrator defaults, to confirm [U].

## Acceptance

### CO-R6-1-AC1: Red first, scrap row at the return's cost
- **Given** the D1 arithmetic of `RF2ReviewFixTests.D1_GivenScrapModeReturn_WhenPosted_ThenAverageAndValuationUnchanged` and the assertion changed to expect the scrap row `["-1.0000|20.0000"]` (the test fails on main 04482a9 with `-1.0000|10.0000`)
- **When** the unit is returned in scrap mode with a reason text
- **Then** the return row is `["1.0000|20.0000"]`, the scrap row is `["-1.0000|20.0000"]`, the average is 10.0000, on hand is 10, valuation is 100.00, ledger and balance mismatches are 0, the sum of quantity_base x unit_cost_usd over the two rows is 0, and the line cost credit is 20.00 (LineCostUsd 0.00)

### CO-R6-1-AC2: KeepAverage is gone
- **Given** the repository after the change
- **When** a structural check searches the source for `KeepAverage` and the `StockPost` record is reflected
- **Then** no member named KeepAverage exists on `StockPost` and no source file references it, and the red test of AC1 still passes

### CO-R6-1-AC3: Sibling, restock-mode return keeps the weighted average credit
- **Given** stock 1 at 10, a line of 2: issue 1 at 10, receive 1 at 20 (average 20), issue 1 at 20
- **When** one unit is returned in restock mode
- **Then** the return row is credited at 15.0000, the line cost is 15.00, the average becomes (0 x 20 + 1 x 15) / 1 = 15.0000, and the ledger sum per bin equals stock_balance (`D1_Sibling_GivenRestockModeReturn_WhenPosted_ThenWeightedAverageCredit` stays green, plus the two C6 two-issue tests)

### CO-R6-1-AC4: Sibling, partial scrap return of a two-issue line
- **Given** a line issued twice (1 at 10.0000 then 1 at 20.0000, line cost 30.00, weighted average 15.0000) and an unrelated average of 12.0000 for the part
- **When** one unit is returned in scrap mode
- **Then** the return row is +1 at 15.0000, the scrap row is -1 at 15.0000, the average stays 12.0000, the line cost becomes 15.00, and returning the second unit in scrap mode books +1 and -1 at 15.0000 and leaves LineCostUsd 0.00

### CO-R6-1-AC5: Sibling, manual scrap still books at the average
- **Given** a part with average 10.0000 and 5 on hand
- **When** a user with inventory.adjust posts a manual scrap of 1 through `StockService.ScrapAsync` and, separately, a request body that supplies `unitCostUsd` is sent to the manual scrap route
- **Then** the scrap row is -1 at 10.0000 in both cases (a supplied cost is ignored for the manual route), the average is unchanged, and `inventory.stock.scrapped` is audited

### CO-R6-1-AC6: Negative, a cost cannot be forged on a scrap row through the API
- **Given** a caller without work_orders.view_costs and a caller with it
- **When** each posts a manual scrap with a unit cost, and a work-order scrap-return is attempted with a negative supplied cost by an internal test double
- **Then** the manual route books at the average for both, the internal path refuses a negative cost with 422 `unitCostUsd` "A unit cost cannot be negative.", and no row is stored on refusal

### CO-R6-1-AC7: Cost stays hidden without view_costs
- **Given** a scrap-mode return posted as in AC1 and a viewer without work_orders.view_costs
- **When** the viewer reads the ledger list and the ledger CSV export
- **Then** the unit cost column and the cost field are absent (not zero) for both rows, quantities are present, and the export is audited once with the row count

### CO-R6-1-AC8: History is not rewritten and reports can tell
- **Given** a scrap row booked at the average before the fix (fixture row, source work_order_part_line, paired return row at a different cost)
- **When** the fix is deployed and the stock ledger is read
- **Then** the old row is unchanged (append-only; the update is refused for ww_app), a new scrap-mode return books the new pair, and the KPI definition note for scrap cost states that earlier scrap rows may be valued at the average

### CO-R6-1-AC9: Isolation and site (regression)
- **Given** a scrap-mode return on an order of Site A by a user holding the execute right at Site A only, and a user of organization B
- **When** the Site B user and the organization B user attempt the same return
- **Then** both get 404 with the missing-record body, nothing is stored, and no ledger row is posted

## Out of scope here

Rewriting historic scrap rows; FIFO costing (moved to 1.1); changing the restock rule (C6, already fixed); a cost column for scrap on the manual route.

## Open questions

- Whether the Developer prefers a single paired ledger operation or a rule keyed on the work-order source: either is accepted if AC1, AC2 and AC5 pass (lean: the paired operation, fewer implicit rules).

## Test notes

integration (T-I Run5\RF2ReviewFixTests.cs): amend D1 first and watch it fail on 04482a9, then fix; add the partial two-issue scrap sibling and the manual-scrap sibling in the same class; unit (T-U): `StockMath` rounding is unchanged; structural (T-S): no `KeepAverage` member. Verify sums by SQL on stock_transaction, never by the view.
