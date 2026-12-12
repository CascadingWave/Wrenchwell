---
id: SAF-31
title: "Deviations and inadequacies"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
phase: run12
slice: "F1"
round: "R3"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-31 (Must, Pack-1); core WOM-14, WOM-01; disagreement item 2 (Walter and Marcus)"
tag: PARTIAL
decisions: ["Addendum S5", "Addendum S9", "Addendum S13", "Addendum S25", "Addendum S27", "Addendum S30"]
owner-overlap: "SAF-21 retraining (R1), PEN-10 review task, WOM-14 follow-up, WOM-01 corrective work order, SAF-28, SAF-32, SAF-33"
screens: []
components: []
---

# SAF-31 - Deviations and inadequacies

## Requirement

Full source text of the row: "**Deviations and inadequacies.** Each deviation or inadequacy found creates a linked corrective work order (WOM-14 or WOM-01), or a retraining task (SAF-21) when it concerns an employee's knowledge or use of the procedure. A procedure whose inspection has open deviations is flagged on the dashboard until each is closed or accepted with a reason. The inspection can be certified while corrective actions remain open (the certification states that the inspection was performed; the actions are tracked separately)."

Priority cell: Must (Pack-1). Source cell: REG [V] 1910.147(c)(6)(i)(B), (c)(7)(iii)(B); OSHA directive paragraph 5.b ("must provide for and ensure effective correction"); CORE WOM-14. Open question cell: Whether an inspection with open deviations should be certifiable (Walter and Marcus differ, section 6 item 2).

## Grounding

Tag: PARTIAL. REUSE: review task for the retraining case, the corrective work order routine, certify-while-open (no rule blocks it). NET-NEW: pack record to work order link, deviation list, dashboard flag.

Evidence (G4):
- Corrective WO routine `orders.CreateCorrectiveAsync` is used by `InspectionService.cs:460,900` and `CalibrationService.cs:265`; no pack record code calls it (M089 has no work order column).
- Review task subject kinds include `pack_record` (`MIG/M086:71`); event creation by `ReviewTaskEventCreator` (PEN-10); manual creation `POST /reviews/tasks`.
- Closing has no precondition: `ChangeStatusAsync` (`PackRecordService.cs:143-175`), consistent with F1 ("can be certified while corrective actions remain open").
- Dashboard tiles are code today (`DashboardService.cs:40-50`).

SAF findings carried for this row (G4):
- F1 "linked corrective work order (WOM-14 or WOM-01)": WOM-14 follow-ups hang off checklist steps (`on_fail`, `ck_..._on_out_of_range`), not records; this row uses WOM-01 creation through the existing routine and links it with `pack_record_link` (S5b).
- Disagreement 2 is recorded, not merged: working default is certify on completion, deviations tracked (Marcus); Walter prefers certifying only when deviations are closed or accepted. Ruling S13 confirms the default.

## Design

- Deviations are `pack_record_entry` rows (S5c) of kind `deviation` on the `lockout_inspection` record, append-only with a status column, so they can be closed after the record is locked and certified (entries are not subject to the lock). Entry fields: `description` (3 to 2000 characters), `category` (choice: `procedure_inadequacy`, `employee_knowledge_or_use`, `other`), `employee` (user_ref, required when category is `employee_knowledge_or_use`), `status` (`open`, `closed`, `accepted`), `resolution_reason` (required to close or accept, 3 to 1000 characters), `resolved_by`, `resolved_at`, actor and time per entry.
- Follow-up: `POST /pack-records/{id}/deviations/{entryId}/follow-up` with `kind` `work_order` or `retraining`. `work_order` calls `orders.CreateCorrectiveAsync` (existing routine, WOM-01 corrective order against the first linked asset, description from the deviation) and stores a `pack_record_link` of kind `work_order`, role `corrective`. `retraining` creates a review task (template `safety.deviation_retraining`, subject_kinds ['pack_record'], subject the inspection record, assignee chosen by the creator and required) and links kind `review_task`; closing that task writes a training record through the S9 mechanism (R1). A category `employee_knowledge_or_use` deviation offers retraining first.
- Closing: `POST /pack-records/{id}/deviations/{entryId}/resolve` with outcome `closed` (edit permission) or `accepted` (requires `pack_records.approve`, S22) and a reason. A deviation with a linked work order may be closed with a reason; the product does not auto-close it from the work order (a person decides).
- Certify with open deviations is allowed (default, SFD-style working default, disagreement 2). The certificate and the audit payload state the number of deviations open at certification; the register and the tile `safety.open_deviations` (manifest key `dashboard_tiles`, S25) flag the procedure until every deviation is `closed` or `accepted`.
- Guard: when `deviations_found` is yes there is at least one deviation entry at certify (`certify_incomplete`); when no, deviation entries cannot be added before certify without first changing it (422).
- Endpoints (area `pack_records`): `POST /pack-records/{id}/deviations` (edit), follow-up (edit), resolve (edit or approve), `GET /pack-records/{id}` (view) returns entries. Errors: 422 `fields_invalid`, 409 `deviation_already_resolved`, 403 for `accepted` without approve.
- Audit (same transaction): `records.inspection.deviation_recorded`, `records.inspection.deviation_followup_created`, `records.inspection.deviation_resolved`; existing `workorders.workorder.created` for the corrective order (as the routine writes).
- Retention: entries follow the parent record type. Refusals (S27): rules, imports and AI cannot record or resolve deviations on this regulated record (rules may create notifications only). RS: audit, signatures (certify with open items), AI refusal.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Marcus Delacroix [SME]: a 12-month maximum must not be missed because a gasket is on back order; certifying the inspection and tracking the fix separately keeps the clock honest.
- Walter Fontaine [SME]: the certificate must not read as "all is well"; it states the performed inspection and the open count, and the dashboard keeps the procedure flagged until each item has a reason on file.

## Acceptance

### SAF-31-AC1: a deviation creates a linked corrective work order
- **Given** the open record for ECP-014 (inspection dated 2027-02-10) and deviation D1 "Step 6 lockout point missing from procedure" with category `procedure_inadequacy`
- **When** Bao records D1 and creates a work-order follow-up
- **Then** corrective work order WO-5712 exists for Press 4, a `pack_record_link` of kind `work_order` role `corrective` points at it, `deviations_found` is yes, and `records.inspection.deviation_recorded` and `records.inspection.deviation_followup_created` were written

### SAF-31-AC2: employee knowledge creates a retraining task
- **Given** deviation D2 "Greg used step order from revision 0" with category `employee_knowledge_or_use` and employee Greg Ota
- **When** Bao creates a retraining follow-up assigned to site trainer Lena Roy
- **Then** a review task exists with subject the inspection record, assignee Lena, linked kind `review_task`; closing the task on 2027-02-20 writes a training record for Greg scoped to ECP-014 revision 1

### SAF-31-AC3: certify with open items, then flagged until resolved (source acceptance)
- **Given** the record with D1 open, all SAF-28 fields set, one attendee acknowledgment
- **When** the inspector signs slot 2 on 2027-02-10, and on 2027-03-05 Priti Shah (holds `pack_records.approve`) accepts D1 with reason "Interim signage fitted, revision 2 due by 2027-04-30"
- **Then** the sign succeeds and the certificate states "1 corrective action open at certification"; tile `safety.open_deviations` counts the procedure from 2027-02-10 until D1 is accepted on 2027-03-05; the locked record's `fields` never changed

### SAF-31-AC4: negative cases
- **Given** the locked record and a user with `pack_records.edit` but not `pack_records.approve`
- **When** the user resolves D1 as `accepted`, resolves D1 as `closed` with the reason "ok" (2 characters), and a rule tries to record a deviation
- **Then** the first is refused 403, "Accepting a deviation needs the approve right."; the second is refused 422 `reason_required`, "Give a reason of at least 3 characters."; the rule is refused with `actor_kind` rule and audited; a second resolve of an already closed deviation gets 409 `deviation_already_resolved`

### SAF-31-AC5: isolation with a negative control
- **Given** the record in Alpha, an administrator of organization Bravo, and an Alpha user without Plant 1 access
- **When** each calls `POST /pack-records/{id}/deviations` and `GET /pack-records/{id}`
- **Then** both get 404 with the same body as an unknown id, and no corrective work order exists for Bravo; control NC1 an Alpha Plant 1 editor records a deviation (201)

### SAF-31-AC6: audit atomic and idempotent follow-up
- **Given** the follow-up request for D1 sent twice with `X-Client-Operation-Id` 0192f0aa-3100-7000-8000-000000000001, and a forced audit failure
- **When** the requests run
- **Then** one work order and one link exist (the second call returns the same result); in the failing case no work order, link or entry change exists

## Resolution (Run 12 R3)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters 6af8abc2 and 6ddf89b7 before R3; schema f5bfa931 (M122) and M123 in e43952f7; red tests by the QA Engineer subagent before the code 07bd87d3 and 6e4ad124; code e43952f7 (inspection engine), 082b0023 (marker guard, KPI version as a person-approved draft F743, release notes), daeea342 (screens); E2E run12-r3.
- Suites: unit 2481; integration Run12.R3* 69/69, whole INT/Run12 464/465 at the R3 checkpoint then SAF33_AC2 green after F740, Run9/Run6 regression 557/557, KPI/reporting 744/744 and 83/83 on the final calculator; structural sweep of every class scanning the touched files green; frontend 2192/2192; E2E run12-r3 3/3 + slowmo, run12-r1, run12-r2, run3-r4b, route-sweep-r6 green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
