---
id: FDA-09
title: "Lubricant and consumable record; food_grade as a protected attribute"
module: "Pack D Food (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R5"
status: Resolved
source: "F2 file row FDA-09 (F2.2); grounding G4 (FDA-09); Addendum PD22"
tag: PARTIAL
decisions: ["PD22 (RS)", "FD5 (food-grade is the customer's term)", "RS-19 (INV-05 built)", "PMS-16 pattern (explicit none)", "PEN-08 (decimal quantity)"]
owner-overlap: "FDA-10 (warning on the same parts), FDA-11 (shares the template), FDA-13 (R6 clean-and-release template), FDA-54 (R8 reports), INV-05"
screens: ["work-orders/:id (checklist, parts)", "inventory/parts/:id (food grade)", "assets/:id (timeline)"]
components: ["checklist template food.lubricant_and_removed_parts", "POST /parts/{id}/food-grade", "PartService.EditAsync (foodGrade read-only)", "step keys choices and attach_flags", "pack_food_part_warnings (not evaluated rows)"]
---

# FDA-09 - Lubricant and consumable record

## Requirement

**Lubricant and consumable record.** A work order on a food-contact or in-food-area asset records each lubricant, grease, fluid, adhesive or sealant used: the stock item (a part), quantity, and where applied (free text). The part carries a customer-set food-grade attribute (INV-05, raised by the pack from Could to Should). Where the item is not a stock part, the user enters name and supplier. Acceptance (F2): the closeout of such a work order shows a lubricant line, with "none used" as an explicit one-tap choice; the asset timeline lists lubricants used. Priority: Must (Pack-1). The meaning of "food-grade" is the customer's term; the pack does not define it.

## Grounding

Tag: PARTIAL. REUSE: part lines, the built attribute, explicit none, the asset timeline. NET-NEW (small): the declaration step, "where applied", name and supplier for non-stock items, and protection of the attribute. Source: G4 FDA-09, re-verified.

- INV-05 is built: `app.part.food_grade boolean` null = not recorded (`Data/Migrations/Sql/M100_...sql:254`); the general `PUT /parts/{id}` sets it under `inventory.edit` with no reason and no person-only guard (`Inventory/PartService.cs:173`; `Api/Endpoints/InventoryEndpoints.cs:39-40`); an import update keeps it (`Inventory/PartImport.cs:132`). F2 raise to Should is already satisfied (CG12).
- Gwendolyn's "set by a storeroom lead with a reason, protected like FDA-06" is not built (P15).
- A part line has decimal quantity (a fraction of a cartridge is exact) and, for a non-catalogue line, a description only: no supplier, no "where applied" (`Data/HandWritten/ExecutionData.cs:106-128`; P17). The "none used" explicit choice exists for PM findings and required-value steps, not as a core closeout field.
- The asset timeline carries `parts_used` events (per grounding, not re-read).

## Design

- Template `food.lubricant_and_removed_parts` attached by `attach_flags` of the two contact flags (create-time only, spec 4.3): step 1 pick_list "Lubricant, grease, fluid, adhesive or sealant used" required and `skippable false` with the first choice "None used" and the choices "Used: recorded as a part issued to this work order" and "Used: not a stock part, enter name and supplier below"; step 2 "Where applied" text; step 3 "Non-stock item: name and supplier" text. A stock lubricant is recorded by issuing the part to the work order as today; no new table.
- Protected attribute: `POST /api/v1/parts/{id}/food-grade` `{value, reason}` (`inventory.edit`, operation id, `RowVersion`), person only, reason 3 to 500, audit `inventory.part.foodgrade_changed` (old, new, actor kind, reason); a non-person is refused 403 with `inventory.part.foodgrade_refused`. `PUT /parts/{id}` with `foodGrade` answers 422 `food_grade_dedicated_route`; omitted is unchanged (deviation D2, RS). Help text names the term as the customer's.
- A free-text lubricant on a food-contact asset is not evaluated; `pack_food_part_warnings` lists it with evaluation "not evaluated" (shared with FDA-10).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Storeroom lens (Gwendolyn Hebert persona): issue to the work order, not to a person, or the record will not match stock; a cartridge used on two pumps needs a fraction [SME]. Floor lens (Rosalie Thibodeaux persona): "none used" must be one tap and a scan of the item the only other step [SME].

## Acceptance

### FDA-09-AC1: the closeout shows the lubricant step; "none used" is one tap; the timeline lists the part
- **Given** Prairie Foods (organization Alpha, synthetic), asset Filler pump FP-12 flagged food-contact, a corrective work order created after the flag, and part Grease NSF-2 issued as 0.25 cartridge
- **When** Dana Ortiz opens the closeout, answers step 1 "Used: recorded as a part issued", then on a second order picks "None used"
- **Then** the first order shows the step with its answer and the issued part at quantity 0.25 on the FP-12 timeline, the second completes with "None used" as one explicit choice, and an order whose step 1 is unanswered is refused 409 `closeout_missing` naming the step

### FDA-09-AC2: food_grade changes only through the dedicated route (negative)
- **Given** part Grease NSF-2 with `food_grade` null and Amara Okafor (storeroom lead) with `inventory.edit`
- **When** Amara calls `PUT /parts/{id}` with `foodGrade true`, then `POST /parts/{id}/food-grade` with no reason, then with value true and the reason "Supplier sheet reviewed"
- **Then** the first answers 422 `food_grade_dedicated_route`, the second 422 asking for a reason, the third writes `inventory.part.foodgrade_changed` with old null, new true, actor kind `user` and the reason, and an omitted `foodGrade` on `PUT` leaves it unchanged

### FDA-09-AC3: rules, import, sync, API key and AI cannot change food_grade (negative)
- **Given** an automation rule, an import batch, a sync caller, an API key and an AI caller acting for Alpha
- **When** each calls the dedicated route, and the import updates an existing part row
- **Then** each route call answers 403 `regulated_action_person_only` with one `inventory.part.foodgrade_refused` row naming the actor kind, the import update keeps the stored value, and nothing changes

### FDA-09-AC4: replay and a concurrent change give one effect
- **Given** two changes by Amara and a second storeroom lead at the same instant with different `RowVersion` handling, and one call replayed with operation id OP-91
- **When** the calls run
- **Then** one wins and the other answers 409, the replay writes one audit row, and the audit shows the winner's old and new values

### FDA-09-AC5: tenant isolation and the non-stock "not evaluated" list, with a control
- **Given** Alpha's Grease NSF-2, a non-catalogue line "Acme white grease" (supplier typed in step 3) on FP-12, Nadia Cole (Bravo administrator) and Ravi Menon scoped to Plant 2
- **When** Nadia calls the dedicated route for the Alpha part, and Ravi and Priya Nair run `food.part_warnings`
- **Then** Nadia gets 404 with the same body, Ravi's list never shows the Plant 1 line, Priya's list shows the "Acme white grease" line as "not evaluated" and does not call it food grade or not, and control: Amara at Plant 1 reads the part, 200

## Resolution (Run 15 R5)
Resolved in the Run 15 R5 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R5 STOP IDLE); evidence: tests FDA09_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
