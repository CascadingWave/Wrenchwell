---
id: FDA-10
title: "Non-food-grade warning with notice to the food safety role"
module: "Pack D Food (FDA)"
priority: Should
phase: run15
slice: "F2"
round: "R5"
status: Resolved
source: "F2 file row FDA-10 (F2.2); grounding G4 (FDA-10, CG7 refuted); Addendum PD22"
tag: PARTIAL
decisions: ["PD22 (RS)", "D4 (warn, never block closing finished work)", "PEN-46 (D29, the sanctioned hook seam)", "D8 (no SMS)"]
owner-overlap: "FDA-09 (the attribute and the free-text rule), FDA-05 and FDA-06 (the live flag it reads), FDA-54 (R8 report 7), FDA-20 (deferred: receipt into a flagged storeroom is already covered by the hook)"
screens: ["work-orders/:id (parts, warning dialog)", "inventory/part-checks", "food (part warnings list)"]
components: ["manifest key part_checks and PartChecksPackHandler", "M301 part_flag_check.notice_type_code and pack_item_code", "PartCheckService.RecordAsync notice", "notification type food_part_warning", "IPackRowSource pack_food_part_warnings"]
---

# FDA-10 - Non-food-grade warning

## Requirement

**Non-food-grade warning.** If an item without the food-grade attribute is recorded on a food-contact-surface asset, the technician sees a warning, must give a reason, and the food safety role is notified (in-app and email). The warning never blocks closing finished work. Acceptance (F2): with a non-attributed lubricant on a food-contact asset, the work order can still close, and the reason, user and time are stored and listed in a report. Priority: Should (Pack-1). F2 "core gap CG7: a part-issue validation hook" is refuted: the hook is built.

## Grounding

Tag: PARTIAL. REUSE: `IPartAttributeCheck`, `app.part_flag_check`, `part_check_warning`. NET-NEW (small): a pack-provided check, the notice, the report, wording per target. Source: G4 FDA-10, re-verified.

- `PartCheckService` evaluates at issue and receipt only for a pack that is on at the movement's site, against LIVE flags (`Inventory/PartChecks.cs:141-171`); a warning with no reason of 3+ characters answers 422 `warning_reason_required`; with a reason the issue goes ahead and each warning is stored and audited `inventory.partcheck.warned` (:187-240). Checks are tenant rows administered at `/inventory/part-checks` (`Api/Endpoints/R6Endpoints.cs:72-82`, `inventory.administer`).
- Gaps (P16, P17): no notice to the food safety role; the pack cannot provision a check (no `part_checks` handler, `Packs.Contracts/PackManifestValidation.cs:34`); a non-catalogue line has no `part_id` so it is never evaluated (`Work/WorkOrderPartLines.cs:94-106`); the unknown-grade text speaks of a storeroom even for an asset target (`Inventory.Contracts/PartCheckContracts.cs:27`); a report source is missing.
- The manual stock issue route has no work order or asset and is not evaluated (per grounding, not re-read).

## Design

- Manifest key `part_checks` (spec 3.7) with a provisioner (switch-on and adopt additions; found by `(pack_code, pack_item_code)`; a retired row is not recreated; never edits an existing row) and migration M301 (`notice_type_code`, `pack_item_code`, partial unique index). The shipped check targets `food.food_contact_surface` only; a check for `food.food_area_no_contact` is the licensee's choice on the existing screen.
- `PartCheckService.RecordAsync` sends the check's `notice_type_code` (`food_part_warning`) per stored warning through `IAudienceNotifier.SendAsync`, dedupe key the warning id, same unit of work, audit `inventory.partcheck.noticed`.
- Wording by target kind: asset target "Food-grade is not recorded for this part and the asset is a food-contact surface"; storeroom wording unchanged.
- Row source `pack_food_part_warnings` (stored warnings with check, part, asset, site, user, reason, notice sent; plus the "not evaluated" non-catalogue lines of FDA-09) and report definition `food.part_warnings`.
- The warning never blocks closing the work order (it sits on the issue movement).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Food safety lens (Walter Fontaine persona): the notice must state the fact, "part recorded without a food-grade attribute on a food-contact asset", and never that anything was contaminated [SME]. Storeroom lens (Gwendolyn Hebert persona): a warning with a reason is right; blocking the dock or the repair is not [SME].

## Acceptance

### FDA-10-AC1: warning, reason, completion and one notice
- **Given** Prairie Foods (organization Alpha, synthetic), asset Filler pump FP-12 with `food.food_contact_surface`, part Grease X-9 with `food_grade` false, the shipped check provisioned, and Dana Ortiz
- **When** Dana issues X-9 to the order with no reason, then with the reason "Only grease on hand, line down", then completes the order
- **Then** the first answers 422 `warning_reason_required` with the warning text, the second goes ahead and stores the warning with reason, user and time, the order completes, one `food_part_warning` notice reaches the food safety role (or the site Administrators), and the warning lists in `food.part_warnings`

### FDA-10-AC2: no warning when the flag, pack or check does not apply (negative)
- **Given** the same issue on FP-15 (flag cleared yesterday), on an asset at Plant 2 (Food off), and after a tenant admin retires the check
- **When** Dana issues X-9 in each case
- **Then** no warning, no reason prompt, no stored warning and no notice occur in any case, and a retired provisioned check is not recreated on a re-switch

### FDA-10-AC3: replay, cross-org and the "not evaluated" free-text line
- **Given** the issue of AC1 sent with operation id OP-101 and replayed three times, organization Bravo (Nadia Cole) with its own part and asset using the same flag code, and a non-catalogue line "Acme white grease" on FP-12
- **When** the calls run and Nadia and Priya Nair run `food.part_warnings`
- **Then** one stored warning and one notice exist, Bravo never warns from Alpha's check and Nadia gets 404 for the Alpha report, and the free-text line is listed as "not evaluated" with no food-grade verdict

## Resolution (Run 15 R5)
Resolved in the Run 15 R5 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R5 STOP IDLE); evidence: tests FDA10_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
