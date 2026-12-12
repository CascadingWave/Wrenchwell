---
id: PEN-43
title: "Attach a checklist automatically by asset flag; required steps already enforced"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R6"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-K-pack-enablement.md K5 row PEN-43; CG-35; F2 CG2; FDA-07, 13, 14; grounding K5.md section PEN-43"
tag: PARTIAL
decisions: ["PK12", "Addendum D18", "Addendum D19", "Addendum D28", "Addendum D29"]
owner-overlap: "WOM-13 (template, attach rules, step copy), WOM-27 (start gate; closing rule), C10 (required steps at completion), AST-12 and PEN-39 (pack flags, R4), PEN-40 (location flags, not used for attach here), PEN-44, PEN-45"
screens: ["Checklist template editor: attach rules list gains the option 'Asset flag' (existing editor, no new screen)"]
components: ["ChecklistResolver.Resolve and Matches (extended)", "WorkOrderChecklists copy at creation (loads asset flags)", "checklist_template_attachment (additive column)"]
---

# PEN-43 - Attach by flag and required steps

## Requirement

Full source text: "**Attach by flag and required steps.** A pack checklist can be **attached automatically** to any work order on an asset with a given flag. Required steps must be completed or skipped with a reason before Completed (WOM-13, WOM-27 closing rule stays: finished work can always close). Workaround: attach by asset class" Priority: Should (Run 2). Source: CG-35; F2 CG2; FDA-07, 13, 14. Open question: none.

## Grounding

Tag: PARTIAL. REUSE (already built, only tests named): the required-step rule at completion and the skip with a reason. NET-NEW: the attach rule kind "asset flag" and its resolver branch.

- Attach rules: `checklist_template_attachment.target_kind CHECK IN ('work_order_type','asset_class','asset')` with exactly one typed target `ck_checklist_template_attachment_target` and `auto_attach` (M037:342-355); `ChecklistResolver.Resolve` selects `live.Where(t => t.Rules.Any(r => r.AutoAttach && Matches(r)))`, `Matches` switches on the three kinds (ChecklistContracts.cs:268-300); copy at creation in WorkOrderChecklists.cs:28.
- Required steps: `checklist_template_step.required boolean DEFAULT true` (M037:224), `work_order_step.required` (:449); completion refused while a required step has no result, naming the steps (WorkOrderChecklists.cs:130-135; `PendingRequiredStepsAsync`, WorkOrderCloseoutSupport.cs:103); skip needs a reason and is recorded (`step.SkipReason`, WorkOrderStepService.cs:122; result `skipped`, M037:36).
- Pack flags: `app.asset_pack_flag` (M008 generated:144, `uq_asset_pack_flag_live`, `cleared_at`), definitions in `platform.pack_flag_definition` (M002 generated:279); flag set only when the pack is on for the site (`AssetService.SetPackFlagAsync`, AssetService.cs:326-345).
- No flag-based attach exists (K5.md: not found by pack_flag, PackFlag in the Work module or ChecklistTemplate*.cs).

SAF findings:
- SAF-43a: the "required steps completed or skipped with a reason before Completed" half of PEN-43 and FDA-14 is already built (C10). Only attach by asset flag is new. The entry therefore asks for named tests that pin the existing behaviour, not new code.
- SAF-43b: the K text says "WOM-27 closing rule stays: finished work can always close". In code, Completed is blocked while a required step is pending (WorkOrderChecklists.cs:130) and WOM-27 gates start only (WorkOrderService.cs:320 comment "Never on complete or close"). The two coexist (complete versus close). The wording to write into the entry and AM-24 is: "completion is blocked by an unanswered required step; a skip with a reason is always available; closing is never blocked by a permit or flag gate".

## Design

Schema (additive, new migration, number assigned at build; the M037 table is not rewritten): on `app.checklist_template_attachment` add nullable `pack_flag_definition_id uuid` with FK to `platform.pack_flag_definition (id)` (a platform table, so no org_id in this FK; the definition is read-only reference data); drop and re-add `target_kind` CHECK as `IN ('work_order_type','asset_class','asset','pack_flag')` (NOT VALID then VALIDATE, M029 and M066 pattern); extend `ck_checklist_template_attachment_target` so exactly one typed target column is set including the new one; extend the `ux_..._target` COALESCE unique index with the new column. Existing rows are untouched.

Code: add kind `PackFlag` to `AttachmentRule` in ChecklistContracts.cs and a branch in `Matches`: true when the work order has an asset line whose asset holds a live (not cleared) `asset_pack_flag` for that definition AND the flag's pack is active for the work order's site (`packs.IsActiveAsync`). `WorkOrderChecklists` loads the live flag definition ids of the order's assets once per creation. Attach happens at creation exactly as for the other kinds; each matching template attaches once however many rules match it (de-duplicated by template id). A cleared flag later does not detach a copy already made (the copy is the order's own record).

Admin: the existing checklist template editor's attach-rule list offers "Asset flag" with a picker of flag definitions for packs that are switched on in the organization; permission `checklists.administer` (existing route `PUT` of the template). No new screen, no new route. Unknown definition id: 422 `flag_definition_not_found`; definition whose pack is off at every site of the organization: accepted but never matches (message on the editor "This pack is switched off for all sites; the rule has no effect until it is on").

Audit: the template update event already exists (`checklists.template.updated`, payload gains the flag code); new event `workorders.checklist.attached_by_flag` written in the creation transaction with the template, flag code and the matching asset. Retention: no new table, no new record type. Export: unchanged table, new column exported with it.

Required-step tests (no code change): named tests pin that completion is refused naming the pending required steps and that a skip with a reason satisfies the rule, for a step attached by flag as for any other.

Protected attributes: pack flags stay protected (AI and imports cannot set them, PEN-39); this entry only reads them. Not a role, signature or identity change.

RS: tenant isolation (an attach rule is tenant data; flag definitions are reference data and carry no tenant information) and audit (one new event).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Walter Fontaine [SME]: the hygiene or lockout checklist must land on every order for a flagged asset without a planner remembering; attach by asset class misses a flagged one-off [INF].
- Rosalie Thibodeaux [SME]: a required step she cannot do must be skippable with a reason, or she will tick it falsely; the skip path already exists and must stay [SME].

## Acceptance

### PEN-43-AC1: a flagged asset gets the checklist automatically

- **Given** the fixture pack "test_pack" is on at the Baton Rouge plant, asset Mixer M-12 holds the live flag `food_contact`, and the template "Hygiene release" has an auto-attach rule of kind Asset flag = `food_contact`
- **When** a planner creates a corrective work order on M-12 on 2026-03-10
- **Then** the order holds a copy of "Hygiene release" with its steps, a `workorders.checklist.attached_by_flag` row names the template, the flag and M-12, and a work order on unflagged asset M-13 gets no copy

### PEN-43-AC2: required steps block Completed, a skip with a reason satisfies it (built behaviour, pinned)

- **Given** the order of AC1 with step "Verify allergen wash" required and unanswered
- **When** the technician completes the order, then skips the step with the reason "wash done by sanitation crew, see their log", then completes again
- **Then** the first attempt is refused with 422 naming "Verify allergen wash" ("These required steps have no result: Verify allergen wash."), the skip is stored with the reason and the actor, the second attempt succeeds, and closing is not blocked by any flag gate

### PEN-43-AC3: pack off, flag cleared, unknown definition (negative paths)

- **Given** the rule of AC1
- **When** the pack is switched off for the plant and a new order is created on M-12; and when the flag is cleared and another order is created; and when an administrator saves a rule naming a definition id that does not exist
- **Then** the first two orders get no copy and no `attached_by_flag` event (an order created earlier keeps its copy), and the save answers 422 `flag_definition_not_found` "That asset flag does not exist." with nothing stored

### PEN-43-AC4: one template attaches once

- **Given** "Hygiene release" has a rule by asset class Mixers and a rule by flag `food_contact`, and M-12 is a Mixer with the flag
- **When** an order is created on M-12, and the same creation request is retried with the same client operation id
- **Then** exactly one copy of the template exists on the order and the retry returns the same order (idempotent); the attach is recorded once, by the first matching rule in the resolver's fixed order (work order type, asset class, asset, flag), so the flag event is written only when the flag rule is the one that attached the template

### PEN-43-AC5: tenant isolation with a negative control

- **Given** organization A has the flag rule of AC1; organization B has an asset with the same flag code and its own template
- **When** an order is created in B on its flagged asset, and an administrator of B requests A's template id
- **Then** B's order never receives A's template, A's template id answers 404 for B, and an out-of-site user of A sees the same 404 for a template editor of a site they cannot reach; control (NC1_, NC2_): the owner context reads and writes A's rule and is not refused

### PEN-43-AC6: audit is written in the same transaction

- **Given** the creation of the order of AC1
- **When** the audit writer is forced to fail
- **Then** the order is not created and no copy exists; on success the `workorders.checklist.attached_by_flag` row exists with the actor and the order id

## Deferred

Attaching by a location flag (PEN-40 location flags) is not built here; the K row names asset flags only.

## Resolution (Run 9 R6)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 7aa9047d (QA, before the code; WIP d89cf392); code 6200dda0 and e30c2845 (M100 and the R6 backend), 45c70b07 and dd07ffb1 (screens), dccd6bbe (QA fixes of its own red tests).
- Suites: unit 2211/2211; structural Run9RoundR6 64/76 red -> 76/76, regression slices 138/138, 19/19, 101/101; integration R6 120/120 red -> every R6 class green (Checklist 15, PartCheck 10, Coupling 7, Validity, Instrument, TimedEntry 10, Sweep 2, Isolation 61), regression Checklist|Step 213/214 (the then test-side PEN44_AC3, fixed), Timeline|Meter 65, Calibration|Instrument|Inspection 73, Part|Stock|Inventory|Purchas 268/270 (the two then test-side PEN46 tests, fixed), Reminder|Notification 51, Isolation 1527, Run9.R5|R5Fix|R5K684 82; frontend R6 specs 18 red -> 19/19, full 2021/2021; ng build initial 599.00 kB of 600 kB; E2E run9-r6 first pass 3/3, then 3/3 twice; route sweep 2/2 (staff 104/112, operator 10/11, 0 errors); run9-r1..r5 + assets-r4 + locations-r4 21/21 (covers the E2E owed since R5-FIX and K684); 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Couplings, derived validity, limit sets, instruments, part checks and timed entries are RS for Scott (Gate 5: K704-K716). Deferred UI recorded in finding R9-F21. The orchestrator closes after merge.
- This entry: the template editor's asset-flag rule picker has no flag list route yet (R9-F21); existing pack_flag rules are kept.
