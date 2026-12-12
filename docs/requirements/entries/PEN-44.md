---
id: PEN-44
title: "Numeric limits with an action: flag, notify and optional follow-up work order"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R6"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-K-pack-enablement.md K5 row PEN-44; CG-35; F6 HG9, F1 G2b; HCF-43, 44; grounding K5.md section PEN-44"
tag: PARTIAL
decisions: ["PK12", "Addendum D19", "Addendum D28", "Addendum D29", "Addendum D30"]
owner-overlap: "WOM-13 (step copy, snapshot columns immutable), WOM-14 (follow-up and notify), WOM-48 (inspection reading tolerance), PEN-07 (calculated steps, R1), PEN-45 (instrument), PEN-43, AST class defaults"
screens: ["Limit sets list and edit dialog under Checklists administration (existing admin list and dialog pattern)", "Checklist template step editor: 'On out of range' option (existing editor)"]
components: ["WorkOrderChecklists copy at creation (limit resolution)", "WorkOrderStepService (range action)", "app.checklist_limit_set", "StepRules.OutOfTolerance (reused)"]
---

# PEN-44 - Numeric limits with an action

## Requirement

Full source text: "**Numeric limits with an action.** A reading step has stored limits; an out-of-range reading creates a flag and can create a follow-up work order (WOM-14). Limits come from pack data or the asset class" Priority: Should (Run 2). Source: CG-35; F6 HG9, F1 G2b; HCF-43, 44. Open question: none.

## Grounding

Tag: PARTIAL. REUSE: step limits, the out-of-tolerance flag, the follow-up routine and its idempotency. NET-NEW: limits sourced from pack data or the asset class, and the action fired by an out-of-range reading (notify and optional automatic follow-up).

- Limits per template step: `checklist_template_step.min_value/max_value numeric` (M037:229-230; `ck_checklist_template_step_tolerance` :255); snapshot on the order `work_order_step.min_value/max_value` (:453-454) and `out_of_tolerance boolean` (:471); `StepRules.OutOfTolerance(decimal value, decimal? min, decimal? max)` (ChecklistContracts.cs:396); reading copy `inspection_reading.tolerance_min/tolerance_max/in_tolerance` (M037:759-761); inspection result Flagged when any scoped step is out of tolerance (WorkOrderInspections.cs:46).
- Action column: `on_fail IN ('none','follow_up','notify','follow_up_and_notify')` on the template step and the order step (M037:238, :462). Follow-up work order from a step: `WorkOrderStepService.FollowUpAsync` (about :246-263; bypass for `!step.OutOfTolerance` at :259), idempotent through `work_order_origin_step`. Meter reading from a number step: `meters.RecordFromStepAsync` (:148).
- Snapshot copy at creation: WorkOrderChecklists.cs:93-121.
- Not found: limits from pack data or asset class (K5.md searched asset_class limit, class_default_field with numeric limit, pack limit rows); `class_default_field` (M008 about :90) holds default custom field values only.

SAF findings:
- SAF-44a: the notify action fires only when `step.Result == StepResults.Failed` (WorkOrderStepService.cs:152). A number step out of range records result `done` with `out_of_tolerance = true`, so `on_fail` notify does not fire for an out-of-range reading, and the follow-up is manual (a route), not automatic. K says an out-of-range reading "creates a flag and can create a follow-up work order": the flag exists today; the automatic creation and the notify do not. This entry builds both, behind an explicit setting that defaults to none so existing templates behave exactly as before.
- SAF-44b: the step snapshot columns are immutable (WW003, M037 header), so a change to a limit set affects only work orders created after the change. This is intended and shown on the limit set screen.

## Design

Approach (D19: additive, deterministic, data-driven, no pack branch).

New table `app.checklist_limit_set` (new migration, number assigned at build; M080 recipe, no DELETE grant, retired not deleted). Columns: `org_id, id, source_kind text CHECK IN ('asset_class','pack')`, `asset_class_id uuid NULL` (composite FK to the asset class), `pack_id uuid NULL` (FK to `platform.pack`), `limit_key text NOT NULL` (1 to 60 chars, matches a template step's `limit_key`), `min_value numeric(18,4) NULL`, `max_value numeric(18,4) NULL`, `unit_value_id uuid NULL`, `effective_from date NOT NULL`, `retired_at timestamptz NULL`, `citation text NULL` (source reference for pack data), audit columns. `ck_checklist_limit_set_source` requires the matching target column for each kind; `ck_checklist_limit_set_range CHECK (min_value IS NOT NULL OR max_value IS NOT NULL)` and `min_value <= max_value` when both are set. Partial unique index on live rows per (org, source_kind, target, limit_key, effective_from).

Additive columns: `limit_key text NULL` and `on_out_of_range text DEFAULT 'none' CHECK IN ('none','notify','follow_up','follow_up_and_notify')` on `checklist_template_step`; the same two on `work_order_step` as snapshot columns added to the immutable list. Existing rows get the defaults; `on_fail` is untouched and keeps its meaning (failed result only).

Limit resolution at order creation (WorkOrderChecklists copy): for a number step, the template step's own min and max win when set; otherwise the live limit set for the step's `limit_key` for the asset's class (most recent effective_from not after today, site-local), otherwise a live pack set for a pack that is on at the site, otherwise no limit. The resolved values are copied to the snapshot columns with `out_of_tolerance` evaluated at result time by the existing `StepRules.OutOfTolerance` (inclusive bounds: a value equal to a bound is in range).

Action: in `WorkOrderStepService` after a number result is recorded and `out_of_tolerance` is true, apply `on_out_of_range` in the same transaction: `notify` sends the existing failed-step notification to the designated people; `follow_up` calls the existing `FollowUpAsync` (idempotent through `work_order_origin_step`, so a repeated save makes one order); `follow_up_and_notify` does both; `none` does nothing beyond the existing flag. The step result stays `done` (a reading is recorded as read; it is not turned into a failure). The existing `on_fail` branch is not changed.

Endpoints (reuse `Areas.Checklists`, `Actions.Administer`): `GET /checklists/limit-sets`, `POST /checklists/limit-sets`, `PUT /checklists/limit-sets/{id}` (new row with the same key supersedes by effective_from; the old row is retired), `POST /checklists/limit-sets/{id}/retire`. Error codes: `limit_range_invalid` (422), `limit_unit_mismatch` (422, the set's unit differs from the step's unit), `limit_set_not_found` (404). Validation message for range: "Give a minimum, a maximum, or both; the minimum cannot be above the maximum."

Audit events (module Events class, `docs/audit/event-catalog.md`): `checklists.limitset.created`, `checklists.limitset.updated`, `checklists.limitset.retired`, and `workorders.step.range_actioned` (written with the step result when notify or follow-up runs; payload: step, value, limit, action, follow-up order id). Retention record type `checklist_limit_set` (reference-like content, event `created`, `purge: false`, registered in the seed); catalog row in `SchemaCatalogExtras`. Export: tenant export automatic. Limit sets are pack content that a customer can change only through the admin route above; the pack loader writes the `pack` kind rows when a pack is switched on (data, D1).

Screens: a Limit sets list and edit dialog under the existing Checklists administration pattern; "On out of range" selector on the existing step editor. Lazy chunk, strings in a lazy string file (D27).

Protected attributes: none. AI cannot create or edit limit sets (no AI write path; D30 states the same for calculation and clock data).

RS: tenant isolation, audit (four events, same transaction), retention and export (new type). No role, signature or identity change.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Rosalie Thibodeaux [SME]: with gloves on she types a number; the screen must flag the out-of-range value at once and make the follow-up for her, not ask her to find a route [INF].
- Anil Raman [SME]: the limit that applied on the day must be kept with the order, so a later limit change never rewrites old readings; the snapshot rule gives that [SME].
- Walter Fontaine [SME]: a pack-sourced limit needs its citation shown, and the customer should be able to see which source set the limit used [INF].

## Acceptance

### PEN-44-AC1: limits from the asset class, out-of-range flags and creates a follow-up

- **Given** asset class Walk-in cooler has a limit set `cooler_temp_c` min 2.0 max 8.0 (effective 2026-01-01), the checklist step "Cooler temperature" has limit_key `cooler_temp_c` and `on_out_of_range` = follow_up_and_notify, and a work order on cooler C-04 was created on 2026-03-10
- **When** the technician records 9.4 (unit degrees C) on the step
- **Then** the step result is `done` with `out_of_tolerance` true and snapshot limits 2.0 and 8.0, one follow-up work order exists linked to the step, the designated people are notified once, and one `workorders.step.range_actioned` row records value 9.4, limit 8.0 and the follow-up order id

### PEN-44-AC2: in range, boundary and default setting do nothing extra

- **Given** the same order, and a second step with `on_out_of_range` none
- **When** the technician records 8.0 on the cooler step, and 99 on the step with none
- **Then** 8.0 is in range (inclusive bound): no flag, no follow-up, no notification; 99 on the none step is flagged `out_of_tolerance` as today, creates no follow-up and sends no notification, and the existing `on_fail` behaviour is unchanged

### PEN-44-AC3: limit change affects only new orders

- **Given** the order of AC1 already created and a limit set update on 2026-03-11 that makes the maximum 7.0 (a new row effective 2026-03-11)
- **When** the technician records 7.5 on the existing order, and on a new order created 2026-03-12
- **Then** the existing order still uses snapshot max 8.0 and 7.5 is in range, the new order uses 7.0 and flags 7.5, and the limit set screen says "A change applies to work orders created after the change."

### PEN-44-AC4: invalid limit sets are refused with the exact message

- **Given** an administrator creating limit sets
- **When** min 9.0 and max 2.0 are saved, then neither bound is given, then a unit of Kilograms is given for a step measured in degrees C
- **Then** the answers are 422 `limit_range_invalid` "Give a minimum, a maximum, or both; the minimum cannot be above the maximum." for the first two and 422 `limit_unit_mismatch` "The unit does not match the step's unit." for the third; nothing is stored

### PEN-44-AC5: idempotent follow-up under concurrency

- **Given** the order of AC1 and two devices submitting the same out-of-range result 9.4 at the same time (same client operation id)
- **When** both requests run
- **Then** exactly one follow-up work order exists (origin-step uniqueness), one notification is sent, and one `workorders.step.range_actioned` row is written

### PEN-44-AC6: tenant isolation with a negative control

- **Given** organization A with the limit set of AC1 and organization B with an asset class of the same name
- **When** an administrator of B lists limit sets, requests A's limit set id, and creates an order on B's cooler
- **Then** B sees none of A's sets, A's id answers 404 `limit_set_not_found` like an unknown id, B's order resolves no limit from A, and an out-of-site A user cannot read the site-scoped order of another site (same 404); control (NC1_, NC2_): the owner context reads and writes A's set and is not refused

### PEN-44-AC7: audit is written in the same transaction

- **Given** the limit set update of AC3
- **When** the audit writer is forced to fail
- **Then** the new row and the retirement of the old row both roll back; on success `checklists.limitset.updated` carries old and new limits and the actor

## Deferred

Calculated steps (PEN-07, Round R1) supply their own pass or fail against stored limits and are not built here; this entry only supplies stored limits and the action for ordinary number steps.

## Resolution (Run 9 R6)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 7aa9047d (QA, before the code; WIP d89cf392); code 6200dda0 and e30c2845 (M100 and the R6 backend), 45c70b07 and dd07ffb1 (screens), dccd6bbe (QA fixes of its own red tests).
- Suites: unit 2211/2211; structural Run9RoundR6 64/76 red -> 76/76, regression slices 138/138, 19/19, 101/101; integration R6 120/120 red -> every R6 class green (Checklist 15, PartCheck 10, Coupling 7, Validity, Instrument, TimedEntry 10, Sweep 2, Isolation 61), regression Checklist|Step 213/214 (the then test-side PEN44_AC3, fixed), Timeline|Meter 65, Calibration|Instrument|Inspection 73, Part|Stock|Inventory|Purchas 268/270 (the two then test-side PEN46 tests, fixed), Reminder|Notification 51, Isolation 1527, Run9.R5|R5Fix|R5K684 82; frontend R6 specs 18 red -> 19/19, full 2021/2021; ng build initial 599.00 kB of 600 kB; E2E run9-r6 first pass 3/3, then 3/3 twice; route sweep 2/2 (staff 104/112, operator 10/11, 0 errors); run9-r1..r5 + assets-r4 + locations-r4 21/21 (covers the E2E owed since R5-FIX and K684); 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Couplings, derived validity, limit sets, instruments, part checks and timed entries are RS for Owner (Gate 5: K704-K716). Deferred UI recorded in finding R9-F21. The orchestrator closes after merge.
- This entry: the template editor does not yet expose limitKey / onOutOfRange on steps (R9-F21; API built and tested).
