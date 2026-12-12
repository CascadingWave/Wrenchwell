---
id: SAF-05
title: "Process-critical equipment and inspection basis"
module: "Pack A Safety (SAF, Module F1)"
priority: Should
phase: run12
slice: "F1"
round: "R4"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-05 (Should, Pack-2); CORE AST-12, WOM-47, WOM-48, DD6; CORE GAP G2b"
tag: PARTIAL
decisions: ["Run 12 Addendum S19", "Run 12 Addendum S7", "Run 12 Addendum S1", "Run 12 Addendum S27", "PEN-39", "PEN-44", "SAF-06 stays deferred (S29)"]
owner-overlap: "SAF-57 (on_fail out_of_service), SAF-09 (same flag mechanism), PEN-44 (limits), PEN-43 (attachment by flag), WOM-48 inspection record, DD6 part suitability, SAF-06 deferred"
screens: []
components: []
---

# SAF-05 - Process-critical equipment and inspection basis

## Requirement

Full source text of the row (verbatim, all cells):

| SAF-05 | **Process-critical equipment and inspection basis.** The asset flag "process-critical equipment" (AST-12) is set only by a permitted role, never by import or AI. For flagged equipment, each inspection or test PM must state its **basis**: manufacturer recommendation, recognized good engineering practice, or operating experience (with a note when experience raised the frequency). Failed inspections outside acceptable limits set the equipment out of service until corrected (WOM-47). Parts used on flagged equipment show the suitability flag (DD6). Inspection records (WOM-48) for flagged equipment require date, person, equipment identifier, description and result. Acceptable limits are stored with the checklist step so a reading outside them fails the step. | Should (Pack-2) | REG [V] 1910.119(j)(1), (j)(4)(i) to (iv), (j)(5), (j)(6)(iii); CORE AST-12, WOM-47, WOM-48; analysis SAF-05 | Where does "acceptable limits" live (process safety information, not collected)? CORE GAP G2b |

## Grounding

Tag: PARTIAL (G4). REUSE: the protected flag, limits with an action, the inspection record, out of service, part suitability. NET-NEW: the PM basis field, out-of-limit sets out of service, the required-fields check on inspection records for flagged equipment.

Evidence:
- Flag guard: `AssetService.cs:331` (person only); "process-critical" is pack content, no definition in the seed (PEN-39 entry).
- Limits: `app.checklist_limit_set` (`M100:~183-229`, `source_kind IN ('asset_class','pack')`, `citation`), step `limit_key`, `on_out_of_range IN ('none','notify','follow_up','follow_up_and_notify')` `M100:175`, actioned at `WorkOrderStepService.cs:~224-260` (`workorders.step.range_actioned`).
- Reading flag: `in_tolerance` (`M037:747-770`).
- Part suitability: `PartChecks.cs`, `part_flag_check`, `part_check_warning` (M100).
- No basis on a PM: `pm_schedule` carries `authority`, `requirement_text`, `source_citation`, `procedure_revision` only (`M047:78-127`).
- WOM-48 record: `inspection_record` (`M037:666-694`: `occurred_at`, `inspector_user_id`, `equipment_identifier`, `result`) written at `WorkOrderInspections.cs:86`.

SAF findings (G4): F1 `on_out_of_range` has no out-of-service value. F2 "basis" is not a PM field; `requirement_text` is free text. G2b (limits live with the step, citation) is closed by PEN-44.

## Design

Flag (S7): pack flag definition `process_critical` (protected, person-only; never by import, rules or AI; refusal `assets.packflag.refused`). Provisioned by the S1 flag-definition manifest key.

Basis (additive columns on the PM version, new migration, number assigned at build): `pm_schedule.basis_kind text null` with CHECK in (`manufacturer_recommendation`, `recognized_good_practice`, `operating_experience`) and `pm_schedule.basis_note text null`. Validation in `PmScheduleSupport` (data-driven by the flag, no pack branch): when the PM kind is in the pack list `basis_required_kinds` (all `inspection_*` and test kinds) and a target asset holds the `process_critical` flag, `basis_kind` is required, else 422 `basis_required`; `basis_kind = operating_experience` requires `basis_note` (3 to 1000 characters), else 422 `basis_note_required` ("a note when experience raised the frequency"). For a class target, the check runs for every flagged asset of the class. When the flag is set on an asset whose PMs lack a basis, the PMs keep running and a notice and audit `scheduling.pmschedule.basis_missing_flagged` list them (never blocks existing work). Regulated PMs change basis through the existing proposal path (named approver and history).

Limits and out of service (S19): `on_out_of_range` and `on_fail` accept `out_of_service` (CHECK widening, shared with SAF-57); a reading outside the limit set fails the step, creates the follow-up work order and calls the out-of-service service in the same transaction (source `step_limit`, audit `assets.outofservice.set_by_check`; existing `workorders.step.range_actioned` also written). Acceptable limits stay licensee data on the step (`checklist_limit_set` with citation); nothing is shipped.

Inspection record: for an asset with the flag, WOM-48 record save refuses a blank equipment identifier or description: 422 `required_field_missing` naming the field (date, person, result already required). Build verifies a description column; if absent, an additive nullable `inspection_record.description text` is added. Parts on flagged equipment already show the DD6 suitability flag (REUSE; asserted by a regression test only).

Endpoints reused: PM routes (`scheduling.create`/`edit`), flag routes (assets verbs, person only), step routes (`checklists.execute`), inspection routes. Retention: existing record types. Screens: none new.

RS: roles (person-only flag), audit.

## SME lens notes

AI lenses, not experts; no legal or compliance sign-off.
- Anil Raman [SME]: "operating experience" needs the note, otherwise it becomes the default answer; do not let a blank basis save on a flagged asset.
- Walter Fontaine [SME]: SAF-06 (management of change) stays out; do not smuggle a change record into the basis note.

## Acceptance

### SAF-05-AC1: basis required on a flagged asset
- **Given** reactor feed pump PMP-301 holding `process_critical`, set by a person on 2027-02-01, and a planner creating an inspection PM on 2027-03-10
- **When** the planner saves it without a basis
- **Then** 422 `basis_required`; with `manufacturer_recommendation` it saves, and the version row stores the basis

### SAF-05-AC2: operating experience needs a note (negative)
- **Given** the same PM changed to `operating_experience` with an empty note, frequency raised from 12 to 6 months
- **When** saved
- **Then** 422 `basis_note_required`; with note "Seal wear found at 8 months in 2026 audit" it saves

### SAF-05-AC3: out-of-limit reading sets out of service
- **Given** a step with limit set 0 to 4.5 mm (citation as pack or licensee data) and `on_out_of_range = out_of_service` on PMP-301
- **When** the technician records 5.1 mm on 2027-03-22 at 14:05 America/Chicago
- **Then** the step fails, one follow-up work order exists, PMP-301 is out of service with reason "Reading 5.1 mm outside 0 to 4.5 mm", and `workorders.step.range_actioned` and `assets.outofservice.set_by_check` (source `step_limit`) are written in the same transaction

### SAF-05-AC4: flag cannot be set by import or AI (negative)
- **Given** an import row and an AI service account setting `process_critical` on PMP-302
- **When** each runs
- **Then** both are refused, nothing is set, `assets.packflag.refused` records the actor kind; a permitted person succeeds

### SAF-05-AC5: tenant isolation with negative control
- **Given** PMP-301 of Alpha, a Bravo planner and an Alpha planner whose sites exclude the site
- **When** each creates an inspection PM on PMP-301
- **Then** both get 404 identical to an unknown asset and no row; negative control NC1 is the in-site planner receiving 422 `basis_required`, NC2 saving with a basis (201)

### SAF-05-AC6: existing PMs on a newly flagged asset
- **Given** three existing inspection PMs without basis on PMP-303
- **When** a person sets the flag on 2027-04-01
- **Then** the PMs continue to generate, one notice lists the three, and `scheduling.pmschedule.basis_missing_flagged` is written once (a repeated flag set with the same client operation id adds none)

## Deferred

SAF-06 management of change stays deferred (S29). The statement that no standards text ships stands; acceptable-limit values are the licensee's (G2b).

## Resolution (Run 12 R4)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters C 25ef506e and D c41db3a0 before R4; schema d566a97b (M124), M125 in 94279116, M126 in 6ee1b691; red tests by the QA Engineer subagent before the code 6eefa6ff, dd927c89, 236dc70d; code 94279116 (equipment engine), 9258ed37 (UI and mobile banner), 51e3ac33 (R4b basis and evaluation kept), 6ee1b691 (pre-use race at root cause), R4c defect fixes; E2E f1dbe714.
- Suites: unit 2548; integration whole INT/Run12 603/603 at the R4 build plus R4b 10/10, R4c 18/18, siblings 399 + 95 + 241 + 329; R4PreUseTests looped 10x green after the race fix; structural sweep green; frontend 2232/2232; mobile 936 passed; E2E run12-r4 3/3 + slowmo and run12-r1/r2/r3, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
