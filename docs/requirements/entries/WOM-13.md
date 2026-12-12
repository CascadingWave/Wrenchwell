---
id: WOM-13
title: "Reusable templates and checklists with step types"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R4 (tests a2464f0, c1d3fb6; code 424a445, b4f370e, 8ed3041, R4 close commit); integration Run3 943/943, E2E run3-r4a, run3-r4b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 65; Run 3 Architecture Addendum D7"
parent: "WOM-13 (Module A). Depends on WOM-01 (template source), WOM-14, WOM-25, WOM-26, WOM-27, WOM-48, WOM-51, MOB-24."
decisions: ["D7", "D12", "R-12"]
owner-overlap: "WOM-13 owns template, version and step copy; WOM-14 owns failed-step follow-up; WOM-25 owns signature steps; WOM-48 owns the inspection record"
screens: ["scr-chk-template-list", "scr-chk-template-editor", "scr-wom-execute"]
components: []
---

# WOM-13 - Reusable templates and checklists with step types

## Requirement

Full source row text (Module A line 65): "Reusable templates and checklists with step types (pass/fail, number, text, photo, signature, pick-list), attachable to a work order, an asset, or an asset class."

Screens: scr-chk-template-list, scr-chk-template-editor (steps, types, units and range, publish a version) and scr-wom-execute (technician steps, phone first). Permission area: `checklists` (view, create, edit, administer) and `work_orders` for execution.

REUSE: the data-kind vocabulary of custom fields (text, number, date, choice, bool) in Modules.Config/CustomFieldService.cs; the draft to approved to superseded pattern of `rules.rule_set` as the template-version lifecycle; photo steps through the file service; number steps may reuse the meter reading validation idea (plausible min and max) [V grounding A sections 5, 6, 11]. NET-NEW (nothing checklist-like exists): `checklist_template`, `checklist_template_version`, `work_order_step` (copied at work order creation), attach by work order, asset or asset class.

Decision: a work order copies the template version at creation into `work_order_step` rows; later template edits never change an open or completed order (D7).
Decision: step types are check (pass/fail), number reading with unit and optional range (MOB-17 treated as in scope, R-12), text, photo, signature step, pick-list. A number is stored as typed, unrounded, with its unit.
Decision: UI word is "step" for a checklist line; "task" is only the per-asset unit of WOM-12.
Decision: the pass/fail step has no pre-selected value (PD15); "nothing found" is an explicit tap, stored, not null.

Amendment AM-24 (Run 9): the requirement now reads "... attachable to a work order, an asset, or an asset class, or attached automatically to any work order on an asset with a given pack flag (PEN-43). A required step must be completed or skipped with a reason before Completed; closing is not blocked by it. A step can be a calculated step with a read-only result and a pass or fail against stored limits (PEN-07). A reading step can name the instrument used (PEN-45)." The behaviour is built by PEN-43, PEN-44 (limits), PEN-45 and PEN-07; the source line above is kept; status unchanged (Closed).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: a checklist revised mid-flight must not rewrite a completed record; each work order holds the revision used [V grounding B1].
- Anil Raman [SME]: number steps carry units and keep the typed value unrounded [V].
- Rosalie Thibodeaux [SME]: steps save one at a time, so a page reload on a wake-up does not lose checklist progress (MOB-25) [V grounding B2].
- Priya Nair [SME]: templates are tenant data; a template id from another organization answers 404 [INF].

## Acceptance

### WOM-13-AC1: Steps in order, required steps enforced

- **Given** a template with a number step and a photo step, both required, attached to a work order
- **When** the technician opens the order and tries to complete with a step missing
- **Then** steps show in order, the missing required step is named, and completion is refused until it is done

### WOM-13-AC2: Class attach and version pinning

- **Given** a template attached to an asset class and an order made on an asset of that class, and a later edit publishing version 2
- **When** the order is created and then the template is edited
- **Then** the order offers or attaches version 1 as copied, keeps version 1 after the edit, and the publish writes `workorders.checklist.version_published`

### WOM-13-AC3: Permission and tenant (negative)

- **Given** a technician without `checklists.edit`, and a user of organization B
- **When** each tries to edit or open a template by id
- **Then** the technician receives 403 on edit, organization B receives 404, and no step is changed

### WOM-13-AC4: Number step keeps the typed value

- **Given** a number step with unit bar and range 0 to 10
- **When** the technician enters 7.125 and then 12
- **Then** 7.125 is stored unrounded with its unit, and 12 is flagged out of range with a clear message and recorded as typed

### WOM-13-AC5: Phone and slow link

- **Given** a technician on a 320 px phone on a slow link
- **When** they complete step 3 and the connection drops, then the page reloads
- **Then** steps 1 to 3 are kept, a failed save shows Not saved with Retry (one result per step), and the screen returns to the same order

## Out of scope here

Tolerance actions and instrument fields (CG-35, pack gap). Offline attach (Run 8). Rules-engine triggers.

## Test notes

backend: version copy, required-step rule, unrounded number. api: 403/404, idempotent step save. e2e (@phone): checklist progress after reload. Isolation test for template tables.
