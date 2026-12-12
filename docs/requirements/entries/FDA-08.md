---
id: FDA-08
title: "Replacement part and material suitability (hard stop kept, approvals reported)"
module: "Pack D Food (FDA)"
priority: Should
phase: run15
slice: "F2"
round: "R5"
status: Resolved
source: "F2 file row FDA-08 (F2.2); grounding G4 (FDA-08); Addendum PD22"
tag: PARTIAL
decisions: ["PD22 (RS)", "INV-02 and INV-03 (built)", "DD6", "RS-19"]
owner-overlap: "FDA-54 (R8 report 8 reads pack_food_part_approvals), FDA-09 and FDA-10 (parts on flagged assets)"
screens: ["food (part approvals list)", "work-orders/:id (parts)", "inventory/parts/:id (suitability)"]
components: ["CatalogueService.SuitabilityRefusalAsync (unchanged)", "WorkOrderPartLinesR2 substitute override (unchanged)", "IPackRowSource pack_food_part_approvals", "report definition food.part_approvals"]
---

# FDA-08 - Replacement part and material suitability

## Requirement

**Replacement part and material suitability.** A part may carry an approved-for flag by asset class (INV-03). On a food-contact asset, issuing a part not approved for that class, or a substitute that is not an approved alternate (INV-02), needs a recorded approval from a named role and a reason. Acceptance (F2): the issue screen shows the warning; the approval is stored on the work order; the report FDA-54 counts these. Priority: Should (Pack-1).

## Grounding

Tag: PARTIAL. The two F2 sentences conflict with the core; the ruling keeps the core. Source: G4 FDA-08, re-verified.

- INV-03 is a hard refusal with no override: `SuitabilityRefusalAsync` (`Inventory/CatalogueService.cs:292`), 422 `part_not_suitable_for_class` at add, reserve, issue and substitute (`Work/WorkOrderPartLinesR2.cs:237-244`); a part with no suitability rows passes everywhere.
- INV-02: a substitute that is not an approved alternate needs `inventory.override` and a reason of 3 to 500 characters; approver and time are stored on the part line (`WorkOrderPartLinesR2.cs:156-197`).
- Neither check is flag-aware: they apply to every asset of the class (P14).

## Design

- Ruling PD22 (RS, conservative): the class mismatch stays a hard 422 on a regulated-adjacent record; the F2 approval applies only to the INV-02 alternate substitute. Food adds NO code to the two checks.
- The F2 "approved-for flag by asset class" is the existing part suitability; the Food settings screen says so and tells the licensee to set it.
- Row source `pack_food_part_approvals` (part lines with `SubstitutionApprovedBy` and the `StockSubstituted` under-override audit rows, on assets carrying a Food flag; columns in spec 4.8) and report definition `food.part_approvals` with formula text. R8 reuses the source for FDA-54 (8).
- Option for Scott, not recommended: a PEN-46 style hook that turns the refusal into a warn-with-reason on flagged assets (weakens a hard stop).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Storeroom lens (Gwendolyn Hebert persona): the right part must be the only part the screen lets through; an override on a class mismatch would be the wrong door [SME]. Food safety lens (Walter Fontaine persona): the report of substitutes with who approved them is what an inspector would ask for [SME].

## Acceptance

### FDA-08-AC1: a class mismatch stays refused, a substitute needs override and reason
- **Given** Prairie Foods (organization Alpha, synthetic), part Gasket G-77 suitable only for class "Pumps, sanitary", asset Conveyor CV-3 of class "Conveyors" carrying `food.food_contact_surface`, and Dana Ortiz
- **When** Dana adds and issues G-77 to CV-3, then substitutes a non-approved alternate G-80 with no override, then with the override and the reason "Vendor out of stock"
- **Then** the first answers 422 `part_not_suitable_for_class` on add and issue (no override exists), the second answers a refusal for the missing override, the third stores approver, time and reason on the part line, and the existing hard stop is unchanged

### FDA-08-AC2: the approvals report lists the caller's sites only; cross-org control
- **Given** two overrides at Plant 1 and one at Plant 2, Ravi Menon scoped to Plant 2, and Nadia Cole (Bravo administrator)
- **When** each runs `food.part_approvals`
- **Then** Priya Nair (all sites) sees three rows with approver and reason, Ravi sees only the Plant 2 row, Nadia gets 404 for the Alpha report and sees only Bravo's own rows, and the report states its definition text

## Resolution (Run 15 R5)
Resolved in the Run 15 R5 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R5 STOP IDLE); evidence: tests FDA08_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
