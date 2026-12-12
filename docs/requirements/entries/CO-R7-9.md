---
id: CO-R7-9
title: "CSE-R6-13 a,b (and CSE-R5-27 amount half): held-value approval applies category bands by PO line category and sums open held value under the order lock (carry-over)"
module: "Purchasing (receiving, held receipt lines, requisition approval bands)"
priority: Should
phase: run7
slice: S6
status: Resolved
source: "Run 6 Gate 5 report s2 (CSE-R6-13 a,b); Run 5 Gate 5 report s2 (CSE-R5-27 amount half, ReceivingService.cs:217-226); Runs/Run6 CO-R6-7 item 2 (held-value level, built); Runs/Run7/work/carryover_candidates.md A2; code Purchasing/RequisitionApprovals.cs:183-200 (RequiredLevelAsync), :210-230 (HeldValueLevelAsync); Purchasing/ReceivingService.cs:182-222 (ApproveHeldAsync), :235-263 (HeldForDecisionAsync, HeldLevelAsync), :420-425 (LockOrderAsync), :514; Data/HandWritten/Run5Purchasing.cs:305-330 (PurchaseOrderLine), :212-213 (RequisitionLine.CategoryId)"
parent: "Run 5 CSE-R5-27 (amount half) re-surfaced by Run 6 as CSE-R6-13 a,b after CO-R6-7 built only the 'held-value level'. Round R1."
decisions: ["Addendum D24", "RS11 (held-value approval level)", "spec 5.3 (approval rows by category)", "RS (roles, approval separation)"]
owner-overlap: "RL3 (approve held), RQ approval bands, K223 (direct purchases), purchasing.approval rule rows"
screens: ["Receipts: held lines (approve, decline)"]
components: ["RequisitionService.HeldValueLevelAsync", "ReceivingService.HeldForDecisionAsync", "ReceivingService.ApproveHeldAsync", "ReceivingService.HeldLevelAsync", "RequisitionService.RequiredLevelAsync (category matching, reused)", "ReceiptView held level display"]
---

# CO-R7-9 - Held-value approval: category bands and the summed open held value

## Requirement

Re-read on main aa4bbb2 (2026-11-11). Run 6 CO-R6-7 item 2 built the held-value level but only for rows with category "any" and only for the one line being decided; the two gaps below remain.

### (a) category bands are skipped (OPEN, Low)

- `RequisitionService.HeldValueLevelAsync` (`RequisitionApprovals.cs:218-230`) loops the `purchasing.approval` rows and does `if (category is not null && category != "any") continue;` (`:226`): every category-specific row is ignored for a held receipt line. `RequiredLevelAsync` (`:183-200`) for requisitions applies category rows by the SUBTOTAL OF LINES of that category (`:195`, matching either the category id string or the category code through `ConfigListValue`). So a held line of, say, a "Safety" category part whose row requires the administer level above a lower amount is approved with an approve-level person: the held-value path under-applies the same rule data (no second set of numbers: D24).
- Fix: `HeldValueLevelAsync` takes the held line's category and the amount to test. Category source (confirmed path): a PO receipt line has `PurchaseOrderLineId`; `PurchaseOrderLine.RequisitionLineId` (`Run5Purchasing.cs:310`) points to the requisition line, which carries `CategoryId` (`:213`). For a direct-purchase receipt (no PO) use the category of the requisition's live line (`LiveLinesAsync`, one line by RQ11). A row applies when it is "any" OR its category matches the PO line's category by id string or code (the exact matching of `RequiredLevelAsync` `:195`; extract that matcher into one private static helper used by both, no behaviour change for requisitions). No category found (a null `CategoryId`): only "any" rows apply (as today).

### (b) open held value on a PO line is not summed, and the check is not under the order lock (OPEN, Low)

- `ReceivingService.ApproveHeldAsync` (`:182`) calls `HeldForDecisionAsync(lineId, true, ct)` (`:184`), which computes `HeldLevelAsync(line)` (`:250`, `:260-263`) from `line.Quantity * price` of THIS line alone (`requisitions.HeldValueLevelAsync(line.Quantity * price, ct)`), and only afterwards, in the non-direct branch, takes the order lock `LockOrderAsync(receipt.PurchaseOrderId!.Value, ct)` (`:199`; the lock is `SELECT ... FOR UPDATE` on `app.purchase_order`, `:420-425`). Two consequences: (1) a PO line with three held lines of 400 each (total 1,200) where the approval row is "over 1,000 needs administer" lets an approve-level person approve each 400 line, never meeting the band; the same goods received in one piece would have needed the administer level (the split rule for requisitions, spec 5.5, counts siblings; the held path does not); (2) two approvers deciding two held lines of the same PO line at the same moment each see a below-band value and both pass, because the sum is neither computed nor protected by the lock.
- Fix: compute the level AFTER taking the order lock, for the PO branch inside `ApproveHeldAsync`: `HeldValueLevel` of the SUM of the open held value of the PO line, i.e. every `PoReceiptLine` of the same `PurchaseOrderLineId` with `State == Held` (this line included), each valued `Quantity * (ReceivedUnitPriceUsd ?? OrderedUnitPriceUsd)`; if any held line of the group has neither price, the sum is unknown and needs the administer level (the existing R4_04 rule, `:257-258`). The amount tested against each row is `max(this line's value, the summed open held value)`, so one large line behaves as today and several small lines cannot slip under (the same shape as `RequiredLevelAsync` `overall`, `:194`). A decline is still not level-gated (`:225`). Direct-purchase (no PO) held lines have one line per receipt: unchanged except for (a).
- Where the existing pre-lock guard at `:250` stays: keep a cheap pre-check for the duty-separation order of errors (receiver conflict, requester conflict) and MOVE only the level decision under the lock; the 403 `needs_administer` is thrown from inside the locked section. The held-level display (`ReceiptView`, `:514`) uses the same function with the summed value so the screen and the decision agree.
- Ruling (RS, conservative): summing is by PO line (not by PO or vendor) and counts only lines currently `Held`; accepted and returned lines do not count. Recorded in `rulings_A_part1.md`.

**REUSE (confirmed paths):** `purchasing.approval` rule rows via `rules.JsonAsync(PurchasingRules.ApprovalSet, PurchasingRules.ApprovalRows)`, `ApprovalLevels.Rank`, `DecisionReasons.NeedsAdminister`, `LockOrderAsync`, `HeldLevelAsync`, the R4_04 unknown-price rule, `RequisitionLine.CategoryId`, `PurchaseOrderLine.RequisitionLineId`. **NET-NEW:** the extracted category matcher, the summed held-value query, the lock-ordered level check. No migration, no permission, no new table, no new audit event (the approved-held audit `PurchasingEventKinds.HeldApproved` is unchanged).

**Blast radius.** Approving held lines (RL3), the held-level shown on the receipt screen, Run 6 CO-R6-7 tests (`R1CarryOverTests`, `G4CseTests.R4_04`). No effect on requisition approval (the extracted matcher keeps its results), receipts that are not held, declines, or stock posting. Risk Low.

**Permissions.** No new verb. `purchasing.approve` at the receipt's site and (for administer-level values) `purchasing.administer` at the site, as today.

## Acceptance

### CO-R7-9-AC1: (a) red test, a category row governs a held line
- **Given** `purchasing.approval` rows `{category: "<Safety code>", over_amount_usd: 100, required_level: administer}` and `{category: "any", over_amount_usd: 5000, required_level: administer}`, a PO line whose requisition line has the Safety category, a held line valued 300, and an approve-only user
- **When** the user approves the held line
- **Then** 403 `needs_administer`, the line stays held; a purchasing administrator approves it; and the test fails on main aa4bbb2 (the approve-only user succeeds because the category row is skipped)

### CO-R7-9-AC2: (b) red test, three small held lines sum into the band
- **Given** an `any` row `over_amount_usd: 1000, required_level: administer` and three held lines of 400 on one PO line (total 1,200), an approve-only user
- **When** the user approves the first line
- **Then** 403 `needs_administer` (the open held value 1,200 reaches the band); after one line is declined (open held value 800) the same user can approve; the test fails on main (the first approval succeeds)

### CO-R7-9-AC3: (b) the sum is evaluated under the order lock (concurrency)
- **Given** two held lines of 600 on one PO line, band over 1,000 needs administer, and two approve-only users approving one line each concurrently (`Task.WhenAll`, barrier), repeated 10 times
- **When** both decide
- **Then** neither approves (both 403), never one or two successes; a control with an administrator approving both sequentially succeeds; the order lock is taken before the level is read (asserted by the outcome, not by string match)

### CO-R7-9-AC4: unknown price and direct purchases
- **Given** a held line group where one line has neither received nor ordered price, and a held direct-purchase receipt line
- **When** an approve-only user approves
- **Then** the unknown-price group needs administer (403 for approve-only, as R4_04 today); the direct-purchase line is tested against its own value and its requisition line category

### CO-R7-9-AC5: sibling paths unchanged
- **Given** the existing CO-R6-7 tests: below-band approve by an approve-only user, administer approves, receiver cannot approve own held line, requester cannot decide goods held on their requisition, decline is not level-gated
- **When** run after the change
- **Then** all pass unchanged; requisition approval bands (`RequiredLevelAsync`) give the same levels as before for category and "any" rows (a table test over the shared matcher)

### CO-R7-9-AC6: display agrees with decision, tenant isolation
- **Given** the receipt view of a held group
- **When** loaded by an approve-only user and by an administrator, and by a user of another organization with the line id
- **Then** the shown level equals the decision's level, and the other organization gets 404

## Out of scope here

The requester half of CSE-R5-27 (done in Run 6); a split rule across POs or vendors; changing the `purchasing.approval` rule data or its units; the cost/price disclosure rules.

## Open questions

- Spec-accuracy notes: the candidate list cites `RequisitionApprovals.cs:226` (confirmed: the `continue` for non-"any" rows is at `:226`) and `ReceivingService.cs:260` (confirmed: `HeldLevelAsync` at `:260-263`; Run 5's `:217-226` is the older location of the same check, now `:235-251`). The candidate says "evaluate sum under the order lock": on main the lock is taken at `:199`, after the level check at `:184`/`:250`, so moving the check is part of the fix. "PO line category" is not a column of `purchase_order_line`: the category comes through `requisition_line_id` to `requisition_line.category_id`.
- Owner: summing by PO line only (not PO or vendor) is the conservative minimum and an orchestrator default (RS11); confirm.

## Test notes

integration (T-I): Run7 `HeldValueBandTests` (AC1 to AC4, AC6) with `purchasing.approval` rows set through the rule-data helper the Run 6 tests use (`R1CarryOverTests`); AC5 re-runs `R1CarryOverTests` and `G4CseTests.R4_04`. Unit (T-U): the extracted category matcher over id and code cases. Run the Run 5 purchasing and receiving groups whole.

## Resolution (Run 7 Developer)

- Evidence: commit f41d5fa. Run7 HeldValueBandTests AC1-AC4, AC6 red first then green (AC3 read as neither succeeds plus an administrator control, SF-R7-10); Run5 purchasing and receiving classes green.
- Disposition: resolved, verified by the targeted integration suites (not yet live-verified on a running stack; the Gate 4 full regression is owed)
