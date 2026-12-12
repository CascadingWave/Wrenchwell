---
id: PEN-46
title: "Validation hook at part receipt and issue (warn with a required reason)"
module: "Pack enablement (PEN, Module K)"
priority: Could
phase: run9
slice: "K"
round: "R6"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-K-pack-enablement.md K5 row PEN-46; CG-36; F2 CG7, CG11; FDA-10, 20; grounding K5.md section PEN-46"
tag: NET-NEW
decisions: ["PK12", "Addendum D18", "Addendum D19", "Addendum D28", "Addendum D29", "Addendum D30"]
owner-overlap: "INV-05 (food-grade attribute, AM-18), PEN-39 (pack flags), PEN-40 (storeroom flag, R4), PartLineService issue, ReceivingService, StockService, TransferService, PartLineRules.SafetyWarningFor (warn-only precedent), PLT-55 to 61 (rules, not used)"
screens: ["Part edit: Food-grade field (existing part editor)", "Part checks list and edit dialog under Inventory administration (existing admin list pattern)", "Issue and receipt dialogs: warning with a reason box (existing dialogs)"]
components: ["IPartAttributeCheck (Inventory.Contracts, small fixed hook)", "PartLineService.IssueAsync", "ReceivingService.ReceiveAsync", "StockService.ReceiveAsync", "TransferService receive", "app.part_flag_check", "app.part_check_warning"]
---

# PEN-46 - Validation hook at part receipt and issue

## Requirement

Full source text: "**Validation hook at part receipt and issue.** A deterministic check compares a part attribute (food-grade) with an asset flag or a storeroom location flag, and warns with a required reason. Rules (PLT-55 to 61) are Should and later, so this stays a small fixed hook" Priority: Could (Later). Source: CG-36; F2 CG7, CG11; FDA-10, 20. Open question: none.

## Grounding

Tag: NET-NEW. REUSE: the warn-only precedent (`SafetyWarningFor`), the reason-capture precedent, the receipt and issue entry points, the pack flag registry and the pack-on test. NET-NEW: the part attribute, the check table, the warning record, the hook.

- Issue: `PartLineService.IssueAsync` (Wrenchwell.Modules.Work/WorkOrderPartLinesR2.cs:60). Receipt: `ReceivingService.ReceiveAsync` (Wrenchwell.Modules.Purchasing/ReceivingService.cs:85), stock receive `StockService.ReceiveAsync` (Wrenchwell.Modules.Inventory/StockService.cs:32), transfer receive `TransferService.cs:206` (K5.md).
- Part attributes: `app.part.hazardous boolean`, `shelf_life_days` (M059:126-150); no food-grade attribute; INV-05 is Could (Food pack) and not built (food_grade, FoodGrade, food_contact found in no .cs, .sql or .json).
- Warn-only precedent: `PartLineRules.SafetyWarningFor(reviewFlag, orderSafetyFlag)` (PartLineContracts.cs:38, "never a hard stop"); reason capture precedent `ReviewLinkRequest(PartId, Reason)` (PartReviewService.cs:14).
- `app.stock_location` (M059:337) has no flag columns; storerooms are not location nodes (K5.md PEN-40).
- Flag registry and pack-on test: `platform.pack_flag_definition` (M002 generated:279), `app.asset_pack_flag` (M008 generated:144), `packs.IsActiveAsync` (AssetService.cs:333).

SAF findings:
- SAF-46a: AM-18 makes INV-05 Should when the Food pack is on; the part attribute does not exist in code, so PEN-46 depends on adding it (not just a hook). This entry adds `part.food_grade`.
- SAF-46b: the "storeroom location flag" needs a flag on `stock_location`, which is not a `location_node` (see PEN-40). PEN-40 (Round R4) creates the storeroom flag table (D18). Order dependency: the receipt half of this entry needs that table; the issue half needs only asset flags. If R4 has not delivered it at build time, the receipt half is built against the table name fixed in PEN-40 and its test is held red-first until the table exists; nothing is deferred silently.
- Writer finding (no ruling conflict): the grounding hook proposed a `warning_reason` column on `work_order_part_line`. One append-only warning table covers issue, stock receive, PO receipt and transfer receipt with one design and leaves the ledger and the receipt tables untouched, so this entry uses the table and does not add the column.

## Design

Approach (D19, D30): a small fixed hook in code with its comparisons held as data; no rule engine, no AI.

Part attribute: `app.part.food_grade boolean NULL` (additive; null means "not recorded", treated as not food-grade by the check, with the message saying so). Edit through the existing part editor (`inventory.edit` area right as for the other part fields; audited by the existing `inventory.part.updated`).

New table `app.part_flag_check` (new migration, number assigned at build; M080 recipe, no DELETE grant, retired not deleted): `org_id, id, pack_id uuid` (FK `platform.pack`), `part_attribute text CHECK IN ('food_grade')` (a closed list; widened only by a later reviewed change), `required_value boolean NOT NULL DEFAULT true`, `target_flag_definition_id uuid` (FK `platform.pack_flag_definition`), `applies_to text CHECK IN ('asset','storeroom')`, `on_events text[]` (subset of `issue`, `receipt`), `message text` (shown to the user, 3 to 300 chars), `active boolean`, `retired_at`, audit columns. The pack loader writes rows when a pack is switched on (D1, data only); an administrator may retire a row.

Hook: `IPartAttributeCheck.EvaluateAsync(partId, targetKind, targetId, event, siteId)` declared in `Inventory.Contracts` (the sanctioned cross-module seam) and implemented in the Inventory module. For an issue, the target is the asset of the order line; for a receipt, the target is the receiving storeroom (`stock_location`), plus the asset when a receipt is directly to an order. It returns zero or more warnings: a check applies only when its pack is active at the site (`packs.IsActiveAsync`), the target carries the live flag, and the part attribute differs from `required_value` (null counts as different). Never a hard stop.

Reason required: the issue and receipt requests accept `warningReason`. If a warning exists and the reason is absent or under 3 characters, the call answers 422 `warning_reason_required` and returns the warning texts; no stock movement is written. With a reason the movement proceeds and one append-only row is written to the new table `app.part_check_warning`: `org_id, id, check_id, part_id, event text CHECK IN ('issue','receipt'), subject_kind, subject_id` (part line, receipt or transfer receipt), `target_kind, target_id, reason text, acknowledged_by, acknowledged_at, client_operation_id`, unique on `(org_id, client_operation_id, check_id)` for idempotent retry; frozen after insert (WW003, no UPDATE of content). The three receive paths and the issue path call the hook; the stock ledger rules (reason, actor kind, no direct edit) are unchanged.

Endpoints reused: the existing issue and receive routes (no new route, field `warningReason` added); administration of checks: `GET/POST /inventory/part-checks`, `PUT /inventory/part-checks/{id}`, `POST /inventory/part-checks/{id}/retire` with `Areas.Inventory, Actions.Administer`. Error codes: `warning_reason_required` (422), `part_check_not_found` (404), `check_attribute_unknown` (422).

Audit events: `inventory.partcheck.created`, `inventory.partcheck.updated`, `inventory.partcheck.retired`, `inventory.partcheck.warned` (written with the movement, in the same transaction; payload part, target, check, reason). Retention record types: `part_flag_check` (reference-like, event `created`, `purge: false`) and `part_check_warning` (event `created`, `purge: false`, follows nothing); both registered in `system-seed.json` with catalog rows in `SchemaCatalogExtras`. Export: both tables in the tenant export automatically.

Protected attributes: the target flags remain protected (AI and imports cannot set them, PEN-39); the check only reads them. `food_grade` is edited by people with `inventory.edit`; the import column for it follows the existing part import rules (a disclosed choice: an import may set food_grade as it sets hazardous today; if Scott rules otherwise it becomes protected).

RS: tenant isolation (two new tenant tables), audit (four events), retention and export (two new types). No role, signature or identity change.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Gwendolyn Hebert [SME]: a storeroom attendant at 3 a.m. must be able to issue the only lubricant on the shelf with a recorded reason; a hard stop makes people borrow stock off the books [SME].
- Rosalie Thibodeaux [SME]: the warning must say which part and which flagged place, in plain words, or the reason box fills with "ok" [INF].

## Acceptance

### PEN-46-AC1: issue of a non-food-grade part to a food-contact asset warns and needs a reason

- **Given** the fixture pack "test_pack" is on at the Baton Rouge plant, a part "Gear oil 220" with food_grade false, asset Filler F-3 with the live flag `food_contact`, and a part_flag_check (attribute food_grade, required true, flag `food_contact`, applies to asset, events issue)
- **When** a technician issues 2 litres of Gear oil 220 to a work order on F-3 without a reason, then again with the reason "food-grade oil out of stock, line down, supervisor informed"
- **Then** the first call answers 422 `warning_reason_required` with the check's message and no stock movement exists; the second succeeds, one `part_check_warning` row stores the reason and the actor, and `inventory.partcheck.warned` is written; issuing food-grade part "Gear oil 220 FG" to F-3 gives no warning

### PEN-46-AC2: receipt into a flagged storeroom warns; unknown food-grade counts as not food-grade

- **Given** storeroom "Packaging store" carries the storeroom flag `food_contact` (PEN-40) and a check for event receipt; part "Lubricant X" has food_grade null
- **When** a clerk receives 12 units of Lubricant X into the Packaging store through a purchase receipt without a reason, then with the reason "supplier sheet shows food-grade, record not yet updated"
- **Then** the first attempt is refused with 422 `warning_reason_required` and the text "Food-grade is not recorded for this part and the storeroom holds food-contact material." and no receipt line is stored; the second stores the receipt and the warning row; a transfer receipt and a stock receive into the same storeroom behave the same

### PEN-46-AC3: no pack, no flag, no warning (negative control of the hook)

- **Given** the pack is switched off at the plant, or the asset has no `food_contact` flag, or the flag was cleared on 2026-03-05
- **When** the same non-food-grade part is issued on 2026-03-10
- **Then** no warning is returned, no `part_check_warning` row is written, and the issue behaves exactly as before the hook existed

### PEN-46-AC4: idempotent retry and concurrency

- **Given** the issue of AC1 with reason, sent with client operation id op-2026-03-10-0042 twice, and two storeroom users issuing the last 2 litres at once
- **When** both retries and both users run
- **Then** the retry creates one movement and one warning row (unique on operation id and check) and returns the first result; the concurrent issue is decided by the existing stock rules (the second gets the existing insufficient-stock refusal) and no warning row is written for a refused issue

### PEN-46-AC5: tenant isolation with a negative control

- **Given** organization A with the check, the warning row and a flagged asset; organization B with a part and asset of the same names
- **When** an administrator of B lists part checks, requests A's check id, and issues B's part to B's asset; and a user of A at another site queries the warning of the Baton Rouge issue
- **Then** B sees none of A's checks, A's id answers 404 `part_check_not_found` as an unknown id does, B's issue is not warned by A's check, and the out-of-site user gets the same 404; control (NC1_, NC2_): the owner context reads and writes A's rows and is not refused

### PEN-46-AC6: audit in the same transaction

- **Given** the second issue of AC1
- **When** the audit writer is forced to fail
- **Then** neither the stock movement nor the warning row exists; on success `inventory.partcheck.warned` carries part, asset, check and reason

## Deferred

The storeroom flag table is created by PEN-40 (Round R4); see SAF-46b for the order dependency. Pack content (the actual food-contact flag definitions and check rows) is shipped by no run here; tests use the fixture pack only (D1).

## Resolution (Run 9 R6)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 7aa9047d (QA, before the code; WIP d89cf392); code 6200dda0 and e30c2845 (M100 and the R6 backend), 45c70b07 and dd07ffb1 (screens), dccd6bbe (QA fixes of its own red tests).
- Suites: unit 2211/2211; structural Run9RoundR6 64/76 red -> 76/76, regression slices 138/138, 19/19, 101/101; integration R6 120/120 red -> every R6 class green (Checklist 15, PartCheck 10, Coupling 7, Validity, Instrument, TimedEntry 10, Sweep 2, Isolation 61), regression Checklist|Step 213/214 (the then test-side PEN44_AC3, fixed), Timeline|Meter 65, Calibration|Instrument|Inspection 73, Part|Stock|Inventory|Purchas 268/270 (the two then test-side PEN46 tests, fixed), Reminder|Notification 51, Isolation 1527, Run9.R5|R5Fix|R5K684 82; frontend R6 specs 18 red -> 19/19, full 2021/2021; ng build initial 599.00 kB of 600 kB; E2E run9-r6 first pass 3/3, then 3/3 twice; route sweep 2/2 (staff 104/112, operator 10/11, 0 errors); run9-r1..r5 + assets-r4 + locations-r4 21/21 (covers the E2E owed since R5-FIX and K684); 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Couplings, derived validity, limit sets, instruments, part checks and timed entries are RS for Scott (Gate 5: K704-K716). Deferred UI recorded in finding R9-F21. The orchestrator closes after merge.
- This entry: the part import does not yet read a food_grade column (K715, open; RS-19 says an import may set it).
