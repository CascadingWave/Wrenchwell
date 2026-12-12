---
id: CO-R6-3
title: "PM catalogue line unit derivable (C10) and Run 5 nits D5, D6, D7, D8, D9, D10 (carry-over)"
module: "Scheduling (PM schedules); Parts, inventory and purchasing (INV) - part lines, calibration, purchase order documents"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R1, commit 1be2139 (K274-K276): C10, RF-D5..D10 (reason_invalid retired, allow-list price projection); the PM form still marks the part-line unit as required (no acceptance item asks to change it; listed as a Low nit in dev_status.md). Disposition: resolved, integration verified."
source: "Runs/Run6/work/grounding_C.md sections 2.5, 2.8, 2.9, 2.10, 2.11; Run 5 verifiers verify_fd24899.md, verify_92c35e7.md, verify_1d8b578.md; code Scheduling/PmScheduleR4.cs:88-111 and :172-174, Work/WorkOrderPartLinesR2.cs:30-37, Inventory.Contracts/InventoryR4Contracts.cs:26, Purchasing/PurchaseOrderDocuments.cs:182-211, Inventory/InventoryR4Jobs.cs:272-278, Inventory/CalibrationService.cs"
parent: "Run 5 carry-overs C10, D5, D6, D7, D8, D9, D10. Round R1 (Low batch)."
decisions: ["Addendum D24", "Addendum D6", "RS1 (D7 is a price-disclosure hardening)"]
owner-overlap: "PMS-17 (PM part lines), Run 5 unreserve and calibration reminder rows, INV-24 (PO revisions, price visibility K250), CO-R6-7 (also names D7 in the addendum round plan: see Spec-accuracy note)"
screens: []
components: ["PmScheduleR4 part-line validation", "PartLineService.UnreserveAsync", "InventoryR4Errors.ReasonInvalid", "PurchaseOrderDocuments.Snapshot", "InventoryR4Jobs calibration reminder", "CalibrationService"]
---

# CO-R6-3 - PM catalogue line unit (C10) and nits D5 to D10

## Requirement

Seven small Run 5 findings batched because each is a few lines and each has its own red test. All re-read on main 04482a9 (2026-11-09).

**C10 - a PM part line picked from the catalogue is refused without a unit although the unit is known (OPEN, Low).**
- `Wrenchwell.Modules.Scheduling/PmScheduleR4.cs:91` `var unit = Clean(l.Unit);` and `:95` `if (unit is null || unit.Length > PartUnitMax) e[$"partLines[{k}].unit"] = ["Give the unit in 1 to 20 characters."]`. The catalogue branch (`:98-109`, `l.PartId is { } pickedPart`) defaults the item code and description from the part but not the unit. `{ partId, quantity: 2 }` answers 422 on `partLines[k].unit`. The saved line already reads the part's `BaseUnitId` (`:172-174`).
- Fix: in the catalogue branch read the base unit code (join the unit of measure of `BaseUnitId`), `unit ??= code` (truncate to `PartUnitMax`, 20) and remove the unit error key; the same default applies to an unchanged line whose part has since been retired. A supplied unit still wins. A non-catalogue line without a unit still answers 422.
- Check before changing: whether `PmScheduleImport` shares this validation (grep `PartLines` in `Scheduling/PmScheduleImport.cs` found no direct use at the time of grounding; confirm) and relax the required marker on the frontend PM form for catalogue lines (the unit becomes optional there).

**D5 - unreserve validates the body before the line (OPEN, Low).**
- `Wrenchwell.Modules.Work/WorkOrderPartLinesR2.cs:34-37` checks the reason length (3 to 500 after trimming) and throws 422 before `CatalogueLineAsync` (`:38`), so a bad reason on a missing line answers 422 instead of 404 and on a planned line 422 instead of 409. `SubstituteAsync` orders it state first. Fix: move the reason check after `CatalogueLineAsync`.

**D6 - two error codes for one rule (OPEN, Low).**
- `Wrenchwell.Modules.Inventory.Contracts/InventoryR4Contracts.cs:26` `ReasonInvalid = "reason_invalid"` is used once (`WorkOrderPartLinesR2.cs:37`); `InventoryErrors.ReasonRequired` ("reason_required") carries the same 3 to 500 character rule elsewhere. Decision for this entry (lean of grounding_C, conservative: fewer codes): drop `InventoryR4Errors.ReasonInvalid`, answer `reason_required` with the message "The reason is 3 to 500 characters; leave it empty for a manual release." The wire code of the unreserve route changes once, with D5, in one commit. Note: the string `reason_invalid` is also a different constant in the Work module (`WorkOrderCodes.ReasonInvalid`, `WorkOrderStateTable.cs:202`, "choose a reason from the list"), so the string stays in the product; only the unreserve route moves. A frontend search of `frontend/src` for `reason_invalid` found no hit at the time of reading, so the frontend map needs no change (confirm; demo scripts in Runs/Run1/demo and the E2E specs are searched before the rename).

**D7 - the PO revision price strip is a key-name heuristic (OPEN, hardening; correct at this head).**
- `Wrenchwell.Modules.Purchasing/PurchaseOrderDocuments.cs:182-211` (`Snapshot`, `IsPriceKey`, `StripPrices`): a key ending in `usd` or containing `price`, `amount` or `total` is removed. The only writer is `PurchaseOrderService.LineSnapshot` (shape `{ lines: [ { id, lineNo, quantityOrdered, unitPriceUsd, amountUsd, expectedDate, cancelled } ] }`), so nothing retained matches today. A future field named `cost` or `rate` would leak price to a view-only user (K250).
- Fix: an ALLOWLIST projection `{ id, lineNo, quantityOrdered, expectedDate, cancelled }` for callers without price visibility, drop-by-default for any unknown key (typed projection, not a name test). The Run 6 purchasing reports that read revisions must not use this projection for cost views.

**D8 - the snapshot is re-serialised (OPEN, nit).** `PurchaseOrderDocuments.cs:186-189`: `JsonNode.Parse` then `ToJsonString` then `JsonDocument.Parse`. Replace with `JsonSerializer.SerializeToElement(node)`. Behaviour identical; the S1 test covers it.

**D9 - calibration reminder ternary (MOSTLY FIXED, nit).** `Wrenchwell.Modules.Inventory/InventoryR4Jobs.cs:276-278` already has `var left = failed ? -1 : SiteDateMath.DaysBetween(today, due);` and `if ((failed ? CalOverdue : Threshold(left, lead, CalPrefix, CalOverdue)) is not { } threshold) continue;`. The nit: call `Threshold` always (a negative `left` yields the overdue threshold) and drop the ternary. No new test; the failed-record reminder test (`R4JobTests`) is the net. If `Threshold(-1, ...)` does not return `CalOverdue`, leave the ternary and close the item with a comment.

**D10 - mixed 422 literal and constant (OPEN, nit).** `Wrenchwell.Modules.Inventory/CalibrationService.cs:52` declares `UnprocessableStatus = 422` (used at `:327`) while lines 180, 216, 218, 220, 297, 304, 312, 320, 321 and 410 use the literal. Use the constant everywhere. Compile-only.

**REUSE (confirmed paths):** all files above; the PM form and its strings in the frontend (`features/scheduling`, not re-read here). **NET-NEW:** none. No migration, no permission, no new audit event (the PM save audit and the unreserve audit are unchanged).

**Blast radius.** C10: PM create/update API, PM generation to part lines (uses the line unit text), the PM form hint. D5/D6: the unreserve route and its error contract only. D7: the PO view of a view-only user. D8-D10: none observable. Risk Low; D6 is a contract rename, done once with D5.

**Permissions and audit.** No change. D7 protects the K250 price rule: callers without purchasing.order or purchasing.approve at the site never receive a price key, now by construction.

## SME lens notes

AI persona lenses, not experts. Tags: [V] read, [SME], [INF], [U].
- Marcus Delacroix [SME]: a planner who picks a part from the catalogue expects the unit to follow; asking again is noise on a form used all day [INF].
- Gwendolyn Hebert [SME]: a price must not leak because someone adds a field named differently next year [INF].
- Priya Nair [SME]: precedence of 404 before 409 before 422 is a contract; a client must not learn that a line exists from a body error [INF; code read V].
- D9 is a style nit; D10 is compile-only [V].

## Acceptance

### CO-R6-3-AC1: C10 red test, catalogue line without a unit
- **Given** a part whose base unit code is EA and a PM schedule save with part line `{ partId, quantity: 2 }` and no unit
- **When** the PM is created and then updated through the API
- **Then** both answer 200, the stored line unit is EA, the stored UnitId equals the part's base unit, and no `partLines[0].unit` error is returned (`R2PmPartsTests`)

### CO-R6-3-AC2: C10 siblings
- **Given** the same part, then a custom (non-catalogue) line with no unit, then a catalogue line with unit "BX"
- **When** each is saved
- **Then** the first stores BX over EA (supplied unit wins), the custom line answers 422 on `partLines[k].unit`, and a catalogue line of a retired part that was already on the PM and is unchanged keeps saving with its unit defaulted

### CO-R6-3-AC3: D5 precedence on unreserve
- **Given** a reason "x" (too short) sent to unreserve
- **When** it is sent for a line that does not exist, for a planned line, and for a reserved line
- **Then** the answers are 404, 409 and 422 `reason_required` in that order, and an empty reason on a reserved line releases it with the manual default

### CO-R6-3-AC4: D6 one code
- **Given** the structural and integration suites
- **When** unreserve is sent a 501-character reason
- **Then** the answer is 422 with code `reason_required`, no constant `InventoryR4Errors.ReasonInvalid` exists, and the Work module's own `reason_invalid` code on the work order approval path is unchanged (sibling test stays green)

### CO-R6-3-AC5: D7 allowlist drops unknown keys
- **Given** a revised PO and a revision row inserted through SQL with an extra field `costRate` and a nested `{ lines: [ { rate: 9.99, unitPriceUsd: 5.0000 } ] }`
- **When** a purchasing.view-only user reads the PO revisions
- **Then** no key in any revision JSON matches usd, price, amount or total and neither `costRate` nor `rate` is present, quantities, line numbers, expected date and cancelled remain, and a user with purchasing.order at the site still sees the prices (`RF1ReviewFixTests`, the S1 test extended)

### CO-R6-3-AC6: D7 negative, other sites and tenants
- **Given** a PO shipped to a Site B storeroom read by a Site A user, and a user of organization B
- **When** each reads the revisions
- **Then** both get 404 with the missing-record body and no JSON is returned

### CO-R6-3-AC7: D8 and D9 behaviour unchanged
- **Given** the S1 revision test and the failed-calibration reminder test
- **When** they run after the nit changes
- **Then** both pass unchanged, the revision JSON is byte-equal to the earlier output, and a failed record still reminds as overdue once per day per recipient (dedupe unchanged)

### CO-R6-3-AC8: D10 constant
- **Given** the source of `CalibrationService.cs`
- **When** a structural grep searches for the literal `CodedException(422,`
- **Then** no hit remains in the file and all 422 answers use `UnprocessableStatus`

## Out of scope here

Rebuilding the PO revision view; D3, CSE-R5-25 and other migrations (CO-R6-7); calibration list ranking (CO-R6-5).

## Open questions

- Spec-accuracy note: the Addendum round plan lists D7 under both R1 (CO-R6-3) and R4 (CO-R6-7). It is authored here (R1, registry binding) and CO-R6-7 should refer to this entry rather than repeat it.
- Whether the PM form should show the part's unit as a read-only hint once a part is picked (lean: yes, text only).

## Test notes

integration (T-I Run5): R2PmPartsTests (C10), RF1ReviewFixTests or R2PartLineTests (D5, D6, D7), R4JobTests (D9). frontend vitest: the PM form no longer marks unit required for a catalogue line. structural: the literal 422 grep (D10) and the no-constant check (D6).
