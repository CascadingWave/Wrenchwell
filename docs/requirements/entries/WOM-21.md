---
id: WOM-21
title: "Parts on a work order: structured consumption (reserve, issue, return, scrap); Run 3 placeholder seam kept as history"
module: "Work orders (WOM)"
priority: Must
phase: run5
slice: S4
status: Closed
resolved: 2026-11-08
reopened: "Run 5, round R2 (structured consumption replaces the placeholder). The Run 3 resolution below is kept as history."
resolution: "R7 (R7a red f66cc0f; R7 code commit); full suite 4111 passed (r7_full) with the one stale count fixed and re-run 47/47, frontend 776/776, E2E 168 (e2e_r7_full2 158 plus r7a/r7b/shell-ux1 re-run in full), 0 failed requests on 41 Run 3 pages, initial bundle 599.96 of 600 kB; on the Developer stack; resolved, not yet live-verified by the orchestrator (Run 3 closure, kept)"
source: "Runs/Run3 s2_rows.md WOM-21; cmms-business-requirements.md line 78; Architecture Addendum v1 D15; round R5. Run 5: Architecture Addendum Run 5 D5, D6, D10, D11, D12, D18; Runs/Run5/work/grounding_A.md section 1.1 and findings 2, 4, 5"
parent: "Row: 'Parts on a work order are a structured list: reserved at planning, issued at execution, returned or scrapped as separate transactions, with scan to issue. Cancelling a work order releases reservations.' Open-question cell: Depends on Module D."
decisions: ["D15", "Q8", "PD5", "Run 5 Addendum D5", "Run 5 Addendum D6", "Run 5 Addendum D10", "Run 5 Addendum D11", "Run 5 Addendum D12", "Run 5 Addendum D18", "RS1", "RS11"]
owner-overlap: "WOM-21 owns the parts list on the order; Module D (INV-10, INV-11, INV-12, INV-15, INV-16, INV-17) owns stock transactions and reservations; WOM-22 (covered by INV-17) owns the non-catalogue part; WOM-18 reads part cost; WOM-62 (R3) rolls part cost into projects"
screens: ["scr-wo-parts-panel", "scr-wom-execute", "scr-wom-detail"]
components: ["parts-panel", "issue-dialog", "part-picker"]
---

# WOM-21 - Parts list on a work order (structured consumption in Run 5)

## Requirement

Full source text (unchanged): "Parts on a work order are a structured list: reserved at planning, issued at execution, returned or scrapped as separate transactions, with scan to issue. Cancelling a work order releases reservations." Priority Must, phase 1a, evidence CMP 4/4; SME:GH; open-question cell: Depends on Module D. Decisions: Q8 GH; PD5 (offline last part accepted at sync); INV-11, INV-12, INV-15.

Run 3 (history, kept): the row was PARTIAL BY DESIGN. Addendum D15 reduced it to a placeholder seam: a `work_order_part_line` table with a clean interface (`IWorkOrderParts`) and no stock logic; the UI said stock was not tracked yet and the parts cost read "not available", never 0. Reuse status then: "NET-NEW `work_order_part_line`" (grounding_A of Run 3, found by search). That statement is historical.

Run 5 (this re-opening). The Run 3 seam is a real table with data and an API: EXTEND, do not rebuild [V grounding_A section 1.1 and finding 2]. REUSE: `app.work_order_part_line` (M039:204-253, widened M043:198 and M049:391-398), `PartLineService : IWorkOrderParts` (`BE/Wrenchwell.Modules.Work/WorkOrderPartLines.cs`), the cancel release (`WorkOrderPartRelease.cs`), the endpoints `GET/POST/PUT /work-orders/{id}/part-lines` and suggest (`Api/Endpoints/ExecutionEndpoints.cs:60-69`), the contracts (`Work.Contracts/PartLineContracts.cs`), the UI panel `FE/features/work-orders/wo-parts.ts` and strings `FE/core/strings/work-orders-r5a.ts:49-57`. NET-NEW: the stock side (Inventory module, D1), the new columns by a NEW migration (D12: nullable `part_id`, `bin_id`, `reservation_id`, `issue_transaction_id`, `substituted_for_part_id`), `IStockService` called by `PartLineService` (D18), the parts panel with reserve, issue, return, scrap and substitute, and the hazard banner (INV-04).

Design (D12): the line state table becomes Planned > Reserved > Issued > Returned | Not used (Run 3 states planned, used, not_used map: planned stays, `used` is read as Issued for lines with an issue transaction and as "Used (recorded)" for text lines). Existing text lines stay valid as non-catalogue lines (no migration of data); every transition writes its three-segment audit event in the same unit of work. Costing (D6): the issue writes `unit_cost_usd` from the current moving average; `CostRollup` includes part cost for orders CLOSED after this run when every used line has a cost, else "Not available" as today; orders closed in Run 3 and 4 stay "Not available" (sealed records are never altered); part cost is visible only with `work_orders.view_costs`.

Screens: scr-wo-parts-panel (the parts panel on the work order execute screen: add by part picker, reserve, issue by typed number or scan, return, scrap, substitute, hazard banner, shortfall flag), existing scr-wom-execute and scr-wom-detail (edit only; keep existing accessible names). Permission area: work_orders (view, edit, execute, view_costs); inventory.view for stock detail; Technician issues and returns through this panel on work_orders.execute with no inventory area needed (D23).

Amended tests, on purpose and with a decision-register entry (not silently): `Tests.Structural/Run3RoundR5aTests.cs:118` (forbids stock, on_hand, available, reserved, reservation words in the `work_order_part_line` CREATE TABLE text) and `:187-191` (requires the copy "Parts are listed here for the record. Stock is not tracked yet."); `Tests.Integration/Run3/R5aQa.cs` ("Not tracked" asserts) and `Run3/R6aQa.cs:55` (`partsCost` null and `partsText "Not available"` for a closed order now becomes cost-known when every used line has a cost); `Run3/PartPlaceholderTests.cs` and `PartReleaseTests.cs` are extended (the cancel release now frees real reservations). The new migration does not touch M039 text, so the :118 regex over M039 still passes; the amendment adds a check over the later migration and removes the obsolete copy rule. Each edit is disclosed in the status file and the Gate 5 package.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

Run 3 (kept):
- Gwendolyn Hebert [SME]: the real issue must be a stock transaction, not a note; Run 3 therefore labels lines as planned or noted, not issued [V grounding_B1 WOM-21].
- Gwendolyn Hebert [SME]: cancel must release reservations in the same transaction; the seam call is made in the cancel transaction so Run 5 only fills it [V grounding_B1 WOM-05].
- Rosalie Thibodeaux [SME]: a part line must be addable in a few taps on a phone with gloves [INF from grounding_B1].
- Raymond Guidry [INF]: a placeholder list must never contribute a number to cost.

Run 5 additions:
- Gwendolyn Hebert [SME]: "parts used" as free text means on hand never changes; the panel issues from a named bin, with return and scrap as separate transactions [V persona sample voice].
- Rosalie Thibodeaux [SME]: scan or type, confirm, next; at 320 px the issue step is one screen with large targets and typed entry always available (Code 128 camera decode is not built, D21) [V D21; INF].
- Raymond Guidry [SME]: cost on the order is the cost at issue; a closed order's cost is never altered by a later price or average change (RS11) [V D6].
- Marcus Delacroix [SME]: suggestions from the asset's bill of materials save planning time; they are suggestions, not reservations (INV-06, R1) [INF].
- How existing Run 3 and 4 text lines display (kept, labelled "Recorded text, not stock") is [U]; lean as stated.

## Acceptance

### WOM-21-AC1: Add a part line (placeholder) [Run 3, kept as history; amended in Run 5]

- **Given** a technician with work_orders.edit on an In progress order
- **When** they add a part line with description and quantity on scr-wom-execute
- **Then** the line saves with the technician and time, the panel states that stock is not tracked yet, and no stock transaction or availability is shown

Run 5 note: the Run 3 wording holds only for a text line (non-catalogue); a catalogue line now shows availability and stock (see the Run 5 acceptance). The copy "Stock is not tracked yet." is removed from the panel; Run3RoundR5aTests.cs:187-191 is amended on purpose.

### WOM-21-AC2: Cancel calls the release seam [Run 3, kept; extended in Run 5]

- **Given** an order with two part lines
- **When** a permitted user cancels the order with a reason
- **Then** the lines are marked not used in the same transaction, the seam release call is made once per line, and one audit event workorders.partline.released is written per line

### WOM-21-AC3: No cost from the placeholder (SME edge) [Run 3, kept as history; superseded for new orders by R5-AC8]

- **Given** an order with part lines and a quantity entered
- **When** the cost roll-up (WOM-18) is read
- **Then** the parts cost line shows 'not available', not 0, and no part price is computed

### WOM-21-AC4: Permission and tenant isolation (negative) [Run 3, kept; still applies]

- **Given** a Read-only/Auditor and a user of organization B
- **When** the auditor tries to add a line and organization B requests a line by id
- **Then** the auditor has no add action (403 on the API), organization B gets 404, and no line is created

### WOM-21-AC5: Phone, 320 px [Run 3, kept; still applies]

- **Given** a technician on a 320 px screen
- **When** they add a line with the keypad and save on a slow link that fails once
- **Then** the form shows 'Not saved' and Retry, the typed values are kept, and one line exists after the retry

## Run 5 acceptance

### WOM-21-R5-AC1: Structured line from the catalogue (happy path)

- **Given** an In progress order, a technician with work_orders.edit, and a catalogue part
- **When** they pick the part in the part picker (search by number or description) and enter quantity 2 in the part's unit
- **Then** the line stores `part_id`, the base-unit quantity (exact decimals, factors from data), the line state is Planned, availability for the order's site shows on the line (INV-16), and `workorders.partline.added` is audited

### WOM-21-R5-AC2: Reserve at planning

- **Given** a Planned line with the part available
- **When** a planner reserves it, or the order is planned with it
- **Then** the line is Reserved with a reservation id, available falls, and `workorders.partline.reserved` and `inventory.reservation.created` are audited; a short quantity stores a backorder-flagged line (INV-15)

### WOM-21-R5-AC3: Issue by typed number or scan

- **Given** a Reserved line and a technician with work_orders.execute at 320 px
- **When** they type the part number or scan its QR label, confirm the bin and quantity
- **Then** a ledger `issue` row is written with order, asset, actor and an idempotency key, the line is Issued with `issue_transaction_id` and `unit_cost_usd`, the hazard banner and sheet link were shown before the confirm (INV-04), and `workorders.partline.issued` is audited; a lost response retried with the same X-Client-Operation-Id returns the first result with one ledger row

### WOM-21-R5-AC4: Return and scrap are separate transactions

- **Given** an Issued line of 3 with 2 used
- **When** the technician returns 1 (restock) and scraps 1 with a reason
- **Then** a `return` row and a `scrap` row are written and linked to the issue, the line shows used 1, returned 1 and scrapped 1, `workorders.partline.returned` and `inventory.stock.scrapped` are audited, and the line state follows the table (Issued > Returned when fully accounted for)

### WOM-21-R5-AC5: Substitute at issue

- **Given** a line planned for A and an approved alternate B (INV-02)
- **When** the technician issues B
- **Then** the line records A in `substituted_for_part_id`, the reservation on A is released, `workorders.partline.substituted` is audited, and an unapproved B is refused without inventory.override (INV-02, INV-03)

### WOM-21-R5-AC6: Cancel and close release real reservations

- **Given** an order with Reserved lines
- **When** it is cancelled or closed
- **Then** reservations are Released in the same transaction, lines become Not used, available is restored, and Issued lines are not changed; a closed order's lines are sealed and any later correction is an addendum, never a line edit (use the sealed check, not a status list)

### WOM-21-R5-AC7: Refusals (negative)

- **Given** a Cancelled order, a Closed order, a retired part, a part unsuitable for the asset's class, and 0 stock
- **When** an issue is attempted for each
- **Then** each is refused (409 use_addendum for a closed order, 409 for cancelled, retired part refused, suitability reason, negative stock refused unless the RS1 override applies), and no ledger row is written

### WOM-21-R5-AC8: Cost on the order (replaces the Run 3 "not available" rule for new orders)

- **Given** an order whose used lines are all catalogue lines issued at an average cost, and a user with work_orders.view_costs
- **When** the order is closed and the cost roll-up (WOM-18) is read
- **Then** `PartsUsd` is the sum of issued quantity times line cost rounded to cents half away from zero, `PartsIncluded` is true, and a user without view_costs sees no part cost or unit cost anywhere (print, CSV, API)

### WOM-21-R5-AC9: Cost stays "Not available" when unknown, and sealed history is untouched

- **Given** an order with one used text line with no cost, and an order closed in Run 3 or 4
- **When** each is closed or read
- **Then** the first shows "Not available" for parts (never 0), and the Run 3 or 4 order is unchanged; no price or average change alters a closed order's cost

### WOM-21-R5-AC10: Run 3 and 4 text lines remain valid

- **Given** existing text lines (source entered or pm, no part id)
- **When** the panel loads after the upgrade
- **Then** they show as "Recorded text, not stock", can be linked to a part by the review queue (INV-17) or left alone, and no migration alters their quantity or description

### WOM-21-R5-AC11: BOM suggestions

- **Given** an asset whose bill of materials lists linked parts (INV-06)
- **When** the user opens Add part on an order for that asset
- **Then** the BOM parts are offered as suggestions, none is reserved until chosen, and a retired part is not offered

### WOM-21-R5-AC12: Permission, site scope and isolation (negative)

- **Given** an Auditor, a Technician at Site A, and a user of organization B
- **When** the auditor tries to reserve or issue, the Site A technician issues on a Site B order, and B requests a line or reservation by id
- **Then** 403 for the auditor, 404 for the Site B order and for B, with the body of a missing record

### WOM-21-R5-AC13: Phone, 320 px, issue

- **Given** a technician at 320 px with a line to issue
- **When** they open the panel, type a part number and confirm, then repeat on a slow link that fails once
- **Then** the panel has no horizontal scroll (including the D1 header defect of the Run 4 walk), tap targets are large, typed values are kept and one issue row exists after the retry

## Out of scope here

Offline issue and accept-at-sync (Run 8); Code 128 camera decode (typed entry is the fallback, D21); consumable bulk issue (A17); FIFO and invoices (Run 16); project parts roll-up (WOM-62, R3); the non-catalogue review queue itself (INV-17).

## Open questions

- The shape of the Run 5 seam (interface and event names) is for the Developer to record; the table is EXTENDED, not renamed.
- Display of old text lines: lean "Recorded text, not stock".

## Test notes

Run 3 backend: seam interface with a store-only implementation. api: 403/404. isolation: `work_order_part_line` isolation class with negative control. Traceability: WOM-21 was partial; Run 5 removes that mark when the Run 5 acceptance is green.

Run 5: unit: line state table, cost arithmetic and rounding. structural: Run3RoundR5aTests.cs:118 and :187-191 amended on purpose and registered; R5aQa and R6aQa amended on purpose; new columns come from a NEW migration (M001 to M058 frozen); audit names in the registry. integration: issue, return, scrap, substitute, release, parallel double issue, idempotent retry, closed-order refusal, view_costs hiding, isolation class covering the new columns. E2E: parts panel on desktop; issue at 320 px phone (`@phone`).

## Closure (Run 3)

R7 (R7a red f66cc0f; R7 code commit): resolved as the placeholder seam; see the resolution field above. Re-opened for Run 5 round R2; the Developer adds a Run 5 closure section at resolution.

## Closure (Run 5)

Resolved in Run 5 (R2 and R3): work order part lines pick catalogue parts, reserve, issue, return and substitute against the ledger (R2), and their costs reach the work order close-out and the project roll-up under the cutover rule (R3, K219).

Evidence: Run 5 round R3 on branch feature/20261107-wrenchwell-run5 (R3 commit; red against e00159b, green R3 integration 173/173, structural 88/88, E2E run5-r3 on the Developer stack). Disposition: resolved, verified by automated tests; not yet live-verified in an orchestrator walk (Gate 5).
