---
id: FLT-45
title: "Brake inspector qualification record"
module: "Pack B Fleet (FLT)"
priority: Should
phase: run13
slice: "F4"
round: "R4"
status: Resolved
source: "F4 file row FLT-45 (F4-F); FG6; grounding G4 (FLT-45)"
tag: PARTIAL
decisions: ["FL1", "FL7", "FL14", "FL20", "FL26"]
owner-overlap: "PLT-18, WOM-11 (assignment qualification check, D6), PEN-29, PEN-30 (requirement rows), FLT-44 (same handler and shape), FLT-19 (work order nature), FLT-46"
screens: ["Pack records (existing generic list and detail)", "Work order detail (existing; adds one field)"]
components: []
---

# FLT-45 - Brake inspector qualification record

## Requirement

**Brake inspector qualification record.** A qualification type "Brake inspector" with the bases of 396.25(d): understands the task and can perform it; has mastered the methods, procedures, tools and equipment; and either an apprenticeship, approved training program or State or Province certificate (including passage of the Commercial Driver's License air brake tests for a brake inspection), or at least one year of brake-related training or experience (manufacturer or similar program; carrier or provider maintenance program; commercial garage or fleet leasing company). A basis value "passed the CDL air brake knowledge and skills tests" is offered because the source relaxes the evidence duty for air brake inspections by such persons. Work orders on the brake system show the responsible brake inspector. Extension point: PLT-18, WOM-11. **CORE GAP FG6.**

Priority (F4 file): Should (Pack-1)

Source (F4 file): REG [V] 396.25(b), (d)(1) to (3)(ii)(C), (e); CORE PLT-18, WOM-11

Open question (F4 file): In 396.25(b) the "brake inspector" is the employee responsible for ensuring brake work meets standards; is that every brake technician or the person in charge? (counsel)

## Grounding

Tag: PARTIAL. REUSE: everything of FLT-44 (same storage, same handler extension, same pack record shape). NET-NEW (additive): the pack provisioner switch accepts a `checklist_template` subject so a requirement can sit on brake work and not on every work order of the vehicle class, and a "responsible brake inspector" field on brake work orders.

- Same storage as FLT-44 (`app.qualification` M097 columns, QualificationsR4.cs:30, :122, :146).
- Requirement subject kinds are asset_class, work_order_template, checklist_template, permit_template, record_type (Contracts/IdentityR4Contracts.cs:75-80); the pack provisioner switch accepts ONLY asset_flag, record_type, asset_class (Identity/PackQualificationRequirements.cs:48-67, `default: continue`).
- A requirement on the vehicle's asset class fires on every work order touching that class (Identity/QualificationRequirements.cs:285-292), not on brake work only.
- `CheckAssignmentAsync` (Work/WorkOrderAssignments.cs:306) checks the required types of the order and stores no "responsible inspector"; it only warns (D6, comment at :19).
- No manifest key ships work order templates (Packs.Contracts/PackLoaderContracts.cs:36-50); pack `checklist_templates` already provision (Work/PackChecklistTemplateProvisioner).
- Not found by `brake`, `responsible_inspector`, `responsible_person` in Work or Assets.

Findings:
- F4-FLT-45a: "Extension point WOM-11" stores nothing as "responsible brake inspector"; WOM-11 warns at assignment only. A work-order field is added (FL20).
- F4-FLT-45b: the "passed the CDL air brake tests" basis works as a data value, but is not an enumerated value without the FLT-44 handler extension.
- F4-FLT-45c: whether the evidence duty is relaxed for that basis is a regulatory reading; the pack does NOT relax it (evidence stays required for every basis) and the question stays with counsel (F4 open question).

## Design

- Qualification type `brake_inspector` and pack record type `brake_inspector_evidence` (regulated, one slot, lock on signing), built exactly as in FLT-44 (same handler keys `basis_schema`, `requires_evidence`, `ends_on_deactivation`; same layout shape; employee or outside person_kind; link kind `qualification`).
- Content (structure only): basis values `program_or_certificate` (apprenticeship, approved program or State or Province certificate), `cdl_air_brake_tests_passed` (the offered value), `one_year_brake_experience`; experience kinds `manufacturer_or_program`, `carrier_or_provider_maintenance`, `commercial_garage_or_leasing`; attestation codes `understands_task` and `mastered_methods`. All carry the `unverified` marker until the 396.25 read gate closes (FL26).
- Handler switch extension (additive, generic): `PackQualificationRequirements` accepts `subject_kind: checklist_template` (resolved by the pack's checklist template code). Requirement `brake_inspector` on the pack's brake checklist template, check_at assignment, mode warn; the warning never blocks at assignment (D6, FL20).
- Responsible brake inspector (FL20): the manifest provisions a work-order custom field `responsible_brake_inspector` (kind user, stored as the user id) on the pack's brake work order type (FL7 mapping by type). Default is the assignee when the assignee holds a current `brake_inspector` qualification; a person with `work_orders.edit` can name another user. It is shown on the work order and on the vehicle timeline. Naming a user without a current `brake_inspector` qualification shows the D6 warning with the existing acknowledgment and reason (`QualificationActions.WarningOverridden`); it does not block.
- Endpoints (existing): `GET /work-orders/{id}/qualification-requirements` (`work_orders.view`) now returns the brake requirement and who holds it; work order edit route (`work_orders.edit`) for the field; record and qualification routes as FLT-44.
- Audit: existing names as FLT-44; new `work.workorder.brake_inspector_set` (old and new user, reason when overridden), same transaction.
- Retention: `brake_inspector_evidence` anchored on `qualification.ended` +12 months (FLT-47). Person-only guard as FLT-44 (RS: roles).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: in a real shop the person in charge of brake work is not always the one with the wrench; the field names a person, and which person the rule means is the counsel question.
- Rosalie Thibodeaux [SME]: the technician must see the warning at assignment, once, with a one-line reason, not a lecture.

## Acceptance

### FLT-45-AC1: a brake inspector record with the bases is saved (source acceptance)
- **Given** Alpha with the Fleet pack on at Depot North and Dana Whitfield with `qualifications.create`
- **When** on 2027-02-09 Dana saves for employee Marcel Landry a "Brake inspector" qualification with basis `cdl_air_brake_tests_passed`, both ticks (understands the task; mastered the methods), assessor "Rene Gautreaux", assessed 2027-02-05 and the evidence document
- **Then** the qualification is saved with the basis value stored as entered, and a save without the evidence document answers 422 `qualification_basis_incomplete` ("Attach the evidence document"), because the pack does not relax the evidence for any basis

### FLT-45-AC2: a brake work order shows the responsible brake inspector
- **Given** work order WO-2027-0412 on vehicle 114 of the brake work order type, assigned to Marcel Landry who holds a current `brake_inspector` qualification
- **When** a planner opens the work order on 2027-03-02
- **Then** `responsible_brake_inspector` shows Marcel Landry, the requirement list shows `brake_inspector` as held, and `work.workorder.brake_inspector_set` was written when the default was applied

### FLT-45-AC3: assignment to an unqualified person warns and never blocks (negative path, D6)
- **Given** WO-2027-0413 of the brake type and technician Paul Arceneaux with no `brake_inspector` qualification
- **When** a planner assigns Paul without an acknowledgment, then again with reason "Only tech on shift; Marcel reviews the brake work"
- **Then** the first call answers 409 `qualification_warning` naming "Brake inspector: not held", the second succeeds and records the reason with `QualificationActions.WarningOverridden`, and no call answers `qualification_required` (the assignment never blocks)

### FLT-45-AC4: the requirement sits on brake work only
- **Given** the `brake_inspector` requirement on the brake checklist template and an oil change work order OC-2027-0090 on vehicle 114 assigned to Paul
- **When** the planner assigns Paul to OC-2027-0090
- **Then** no qualification warning is returned, because the requirement is bound to the brake checklist template and not to the vehicle asset class

### FLT-45-AC5: tenant isolation with a negative control
- **Given** Alpha's brake work order and requirement, an administrator of Bravo, and an Alpha user without access to Depot North
- **When** each calls `GET /work-orders/{id}/qualification-requirements` for the id
- **Then** both get 404 with the unknown-record body and see no requirement rows; negative control NC1 (an Alpha planner at Depot North reads 200) and NC2 (the same planner edits the field, 200)

### FLT-45-AC6: audit and idempotent retry
- **Given** a change of `responsible_brake_inspector` from Marcel Landry to Paul Arceneaux with the override reason, sent with client operation id 5b0c-77
- **When** it is saved, and the same request is retried with the same operation id after a dropped connection
- **Then** one `work.workorder.brake_inspector_set` row with old value, new value, reason and actor kind is written in the same transaction as the field change; the retry replays the first answer and writes no second row

## Deferred

None. Whether every brake technician or the person in charge is the "brake inspector" is the counsel question in the F4 file (FL30); the field names one person and does not decide.
