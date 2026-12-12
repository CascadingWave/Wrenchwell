---
id: FDA-14
title: "Release rule: complete with every step done or skipped with a reason, skip noticed"
module: "Pack D Food (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R6"
status: Resolved
source: "F2 file row FDA-14 (F2.3); grounding G4 (FDA-14); Addendum PD23; R5 spec 4.3"
tag: PARTIAL
decisions: ["PD23", "D4", "D5", "FD2", "WOM-27 pattern"]
owner-overlap: "FDA-13 (the checklist), FDA-15 (second person), FDA-07 and FDA-11 (R5 skip notice glue, reused), FDA-54 and R8 report 6 (release skips), FDA-31 (R7 ReleasePending)"
screens: ["work-orders/:id (checklist and closeout)", "reports/food.skipped_release_steps"]
components: ["WorkOrderStepService (R5 skip notice, existing skip rules)", "CloseoutService (409 closeout_missing, existing)", "IPackRowSource pack_fda_release_skips", "report definition food.skipped_release_steps", "notification type food_step_skipped (R5)"]
---

# FDA-14 - Release rule

## Requirement

A work order with the FDA-13 checklist cannot be set to Completed until every step is done or skipped with a reason; a skip is recorded, shown on the work order and notified to the food safety role (as skipped safety steps are, WOM-27). The rule never blocks closing finished work already done; it applies at Completed, not at start. Acceptance (F2): with one step skipped, Completed is allowed once a reason is entered, and the skip shows in the report FDA-54. Priority: Must (Pack-1). Source: WOM-27 pattern; D4; open question (Marcus and Walter differ on whether skip with a reason is enough): working default skip with reason plus notice, second person per setting (FDA-15).

## Grounding

Tag: PARTIAL. Source: G4 FDA-14, re-verified.

- The gate is at Completed: pending required steps and missing items give 409 `closeout_missing` listing every missing item (`Work/CloseoutService.cs:230-232,271-278`); a skip is a result needing a reason, audited `checklists.step.skipped` (`WorkOrderStepService.cs:152-200`; `ChecklistContracts.cs:146`); a pack step with `skippable false` cannot be skipped, 422 `step_not_skippable` (`WorkOrderStepService.cs:99-102,794-805`).
- No skip notice existed (WOM-27 has no code; only a failed or out-of-range step notifies, `NotifyFailedAsync`, `WorkOrderStepService.cs:701-719`). R5 builds the notice and the M300 `notify_on_skip` columns (R5 spec 4.3); R6 reuses them and adds no column.
- No report source lists skipped steps (`PackReportSources.Served`, `Reporting/PackReportingHandlers.cs:170-180`).

## Design

- Behaviour on the release steps (R5 glue, R6 semantics): the first time a step with `notify_on_skip` is recorded `skipped` the notice `food_step_skipped` goes to the food safety audience (roles on the step, else the role template holders, else site Administrators) once per step, in the same transaction, audit `workorders.checklist.skip_noticed`. Data: order number, asset, step label, reason, person. Wording "skipped step recorded", never "release failed". A revision of a skipped step sends nothing; a notice failure rolls the skip back.
- The gate never blocks finished work and never applies at start: an order may start and run with every step pending.
- Walter's position is data: `skippable false` on a step of the licensee's copy, or FDA-15.
- Report source `pack_fda_release_skips` (work order, asset, step, reason, person, time, notice sent and count, `verification_state`): steps with `result = skipped` of templates carrying `release_gate true`, for the caller's sites; permission `work_orders.view`; formula text states the filter. Definition `food.skipped_release_steps`.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Safety and records lens (Walter Fontaine persona): a skipped release step on a food-contact surface needs a second person to see it before the asset runs; accepted as the default only because FDA-15 exists [SME]. Planner and floor lens (Marcus Delacroix and Rosalie Thibodeaux personas): never block finished work; skip with a reason is enough on its own for most plants [SME]. The disagreement is recorded, not merged (Rulings for Scott).

## Acceptance

### FDA-14-AC1: Completed is allowed once the skipped step has a reason, and the skip is reported
- **Given** Alpha (Bayou Foods, synthetic), Plant 1, work order WO-2041 on FILL-04 carrying the clean-and-release checklist, steps 1, 2 and 4 passed, step 3 pending, and Dana Ortiz
- **When** Dana skips step 3 with the reason "Sanitizer not on site, redo at next shift" and completes the order
- **Then** the order completes, the step shows skipped with the reason and Dana's name, one notice `food_step_skipped` reached the food safety audience (Lena Hart), and the row appears in `food.skipped_release_steps` with the reason and notice count 1

### FDA-14-AC2: refusals (negative)
- **Given** WO-2042 with step 2 pending and no skip, and a pack step marked `skippable false` on WO-2043
- **When** Dana completes WO-2042; skips step 3 of WO-2041 with no reason; skips the `skippable false` step on WO-2043
- **Then** WO-2042 answers 409 `closeout_missing` naming step 2 and nothing changes; the empty-reason skip answers 422 and nothing is stored or noticed; the not-skippable skip answers 422 `step_not_skippable` and nothing is stored

### FDA-14-AC3: the order may start and run with every step pending (the rule is at Completed only)
- **Given** WO-2044 on FILL-04 with all four steps pending
- **When** Dana starts the order and records time on it
- **Then** both succeed with no checklist refusal, and only the Completed action asks for the steps

### FDA-14-AC4: one notice under replay and concurrency
- **Given** the skip of step 3 on WO-2041 sent with the row version the screen holds
- **When** the same request is replayed, and a second device sends the skip at the same instant
- **Then** one request wins and the others answer 409 (stale row version), exactly one `food_step_skipped` notice and one `skip_noticed` audit row exist (dedupe key the step id), and a later revision of the same skipped step sends no second notice

### FDA-14-AC5: tenant and site isolation with a control
- **Given** Alpha's skipped step, Nadia Cole (administrator of Bravo) and Ravi Menon (Alpha, Plant 2 only)
- **When** each opens `food.skipped_release_steps` and reads WO-2041
- **Then** Nadia sees no Alpha row and gets 404 on the order, Ravi sees no Plant 1 row and gets 404 on the order, no notice reached anyone outside Alpha; control: Lena at Plant 1 sees the row (200)

## Resolution (Run 15 R6)
Resolved in the Run 15 R6 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R6 STOP IDLE); evidence: tests FDA14_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
