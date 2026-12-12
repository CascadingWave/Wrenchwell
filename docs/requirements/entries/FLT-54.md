---
id: FLT-54
title: "AI limits"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R5"
status: Resolved
source: "F4 file row FLT-54 (no FG id); grounding G4 (FLT-54)"
tag: REUSE
decisions: ["FL1", "FL23", "FL26", "FLD7", "Run 12 Addendum S27"]
owner-overlap: "SAF-71 (verification matrix), PEN-24 (person-only guard), PEN-39, FLT-55 (rules), FLT-56 (protected attributes), FLT-28 and FLT-37 (certification and report signing)"
screens: []
components: []
---

# FLT-54 - AI limits

## Requirement

**AI limits.** AI never certifies a repair or "repair unnecessary", never signs or drafts the text of an inspection certification, never sets, moves or extends a due date, hard maximum, clock or retention date, never edits a disposal date, owner, bus flag or qualification basis, and never decides a defect's safety class (a person confirms any defect class). Document question and answer (AIF-14) answers only from the current revision with a link. **Acceptance:** Given an AI service account, when it calls certify on a DVIR, then the call is refused and logged with actor type AI.

Priority (F4 file): Must (Pack-1)

Source (F4 file): DEC DI2, DI4, DI6; CORE AIF-08, AIF-14, PLT-22; PR03 7.9; SME:TB, WF

Open question (F4 file): none

## Grounding

Tag: REUSE. REUSE: the Run 12 person-only guard, its refusal code and audit row, the human-signer database check, the PM AI refusal, the protected attribute guard, the qualification evaluation refusal. NET-NEW: data only (every Fleet pack record type is declared `regulated: true` with a layout) and a Fleet rows extension of the data-driven verification matrix. No new code path.

- Pack-record writes on regulated types with a layout refuse every non-person with `403 regulated_action_person_only` and one `records.regulatedaction.refused` row carrying `actor_kind`: `Ret/PackRecordR12Support.cs:223-290` (RegulatedActorGate); guard `SharedKernel/RegulatedActorGuard.cs:17` (`AllowedKinds = [User]`), `:19` refused sources, `:22` IsAllowed.
- `ActorKind.Ai` exists: `SharedKernel/Core.cs:60`. Signatures: `HumanSigner.Ensure`; DB CHECK `signer_actor_kind person` (M095). Qualification evaluation by a non-person is refused: `Identity/Qualifications.cs:192-205`.
- PM, clock, due date and maximum changes by AI refused: `Scheduling/PmScheduleSupport.cs:831` (`RefuseAi`, `403 AI cannot create or change PM schedules`); clock/template and retention writes are administrator routes needing `approve`.
- Protected attributes: `SharedKernel/ProtectedAttributeGuard.cs`, `403 protected_attribute_person_only` (FLT-56 extends the list to the vehicle attributes in R1).
- The guard keys off `regulated` AND a layout (`PackRecordR12Support.cs:263`); a regulated type without a layout keeps the older codes (F588).
- Test patterns to extend: `backend/tests/Wrenchwell.Tests.Integration/Run9/R3HumanOnlyTests.cs`, `Run12/R1GuardTests.cs`, `CSETrainingPersonOnlyTests.cs`; SAF-71 matrix is data-driven over registered types.

Spec-accuracy findings:
- F4-FLT-54: the acceptance says "AI service account". The actor kind of an API key is `ServiceAccount`; of an AI hook it is `Ai`. Both are refused (`AllowedKinds = [User]`); the refusal row names the real kind.
- F4-FLT-54: "a person confirms any defect class": no defect class concept exists in code. It is a layout `choice` field (for example `defect_class`) with no default, filled by a person; the guard covers it like any record field.
- F4-FLT-54: AIF-14 (document question and answer) is not built (`SAF-23.md:14`; no AIF entries exist). The limit is recorded and there is nothing to enforce yet (see Deferred).

## Design

- Data: every Fleet regulated pack record type (`dvir`, `dvir_certification`, `periodic_inspection_report`, brake and periodic inspector qualification evidence, `bus_exit_test`, `roadside_inspection`, `out_of_service_order`, `vehicle_file_record`) carries `"regulated": true` and a layout. A structural test (data driven over the Fleet pack file and the registered record types) fails if a Fleet type is missing either, naming the type.
- Verification matrix (extends SAF-71): for each Fleet regulated type and each non-person source or actor kind (`Ai`, `ServiceAccount`, sources `import_batch`, `rule`, `sync`, `ai`, `system`), the actions create, edit field, status change, sign, certify (outcome on the `dvir_certification` type), add addendum, lift hold (PEN-37 `HoldService`), move a PM due date or hard maximum, edit retention period, set a disposal date, edit owner, bus flag, qualification basis. Each answers a refusal (`403 regulated_action_person_only`, `403 protected_attribute_person_only`, or `403 AI cannot create or change PM schedules`) and writes one `records.regulatedaction.refused` row (existing event) with `actor_kind` and `source`.
- No new endpoints, permissions or tables. Defect class: layout `choice` field, required at signing, no default value in pack data (structural test).
- Audit: existing `records.regulatedaction.refused` written in the same transaction as the refusal; no new event. Retention: no new record type. Protected attributes: unchanged (FLT-56). RS: roles, audit, signatures (the AI limit is the guard on signatures and certifications; all existing, reused; no ruling touched).
- Release note, not code: the F4 sentence on AIF-14 is shipped as pack content text "AI answers from the current revision only; not built in this release" until AIF-14 exists.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: a certification by anything but a named person is worthless to an auditor; the refusal must name who tried.
- Walter Fontaine [SME]: show that the refusal is logged with the actor kind; the log is the proof the limit held.

## Acceptance

### FLT-54-AC1: AI account cannot certify a DVIR (source acceptance)
- **Given** a `dvir_certification` draft for DVIR "DVIR-2027-03-02-T14" on vehicle "TRK-14" with one open defect, and an AI hook actor (kind `Ai`) and an API-key service account (kind `ServiceAccount`) in organization Alpha
- **When** each calls the certify action with outcome `repaired` on 2027-03-02 at 18:10 America/Chicago
- **Then** both get `403 regulated_action_person_only`, no certification row exists, the vehicle hold stays, and two `records.regulatedaction.refused` rows carry `actor_kind` `Ai` and `ServiceAccount`

### FLT-54-AC2: AI cannot sign, set dates or edit protected attributes (negative paths)
- **Given** a drafted `periodic_inspection_report` for "TRK-14", the periodic PM on TRK-14 with hard maximum 12 months, and TRK-14 with bus flag off and owner "Bayou Leasing"
- **When** an `Ai` actor signs the report, moves the PM due date from 2027-09-30 to 2028-01-31, sets the bus flag, edits the owner, and sets disposal date 2027-06-30
- **Then** the sign answers `403 regulated_action_person_only`; the PM change answers `403 AI cannot create or change PM schedules`; the three asset edits answer `403 protected_attribute_person_only`; no row changed and each refusal is audited with actor kind `Ai`

### FLT-54-AC3: person confirms the defect class (no AI default)
- **Given** the DVIR layout field `defect_class` (choice: review_first, other) required at signing with no default
- **When** an AI actor submits a DVIR defect row with `defect_class` set, and a driver (person) submits one with `defect_class` left empty and then confirms `review_first`
- **Then** the AI write is refused with `regulated_action_person_only`; the person's save with an empty class is refused naming the field `defect_class`, and the confirmed value saves with the entering user recorded

### FLT-54-AC4: matrix covers every Fleet regulated type (structural)
- **Given** the Fleet pack file version 1.0.x with its record types
- **When** the data-driven matrix test and the registration test run
- **Then** every Fleet regulated type has `regulated: true` and a layout, the matrix runs one case per type per refused source (0 types skipped), and a test pack type added with `regulated: false` makes the structural test fail naming it (negative control)

### FLT-54-AC5: isolation with negative control
- **Given** Alpha's DVIR "DVIR-2027-03-02-T14" and a Bravo user with `pack_records.sign`
- **When** Bravo's user posts a certify or sign on Alpha's record id, and an Alpha person in an out-of-site role does the same
- **Then** both get `404` with the same body as an unknown id and no `records.regulatedaction.refused` row exists in Alpha for that call; control NC1 (Alpha certifier at the vehicle's site certifies, 200) and NC2 (Alpha `Ai` actor still gets 403 on the visible record)

### FLT-54-AC6: audit written in the same transaction
- **Given** an `Ai` actor attempting to certify
- **When** the refusal is returned
- **Then** the `records.regulatedaction.refused` row (user or account id, actor kind, source, record type, action, reason) is committed with the refusal; a forced failure of the audit insert makes the whole refusal call fail rather than skip the row

## Deferred

AIF-14 (document question and answer limited to the current revision with a link) is not built in the product; no AIF entries exist. The limit is recorded as pack content text and the first row that builds AIF-14 owns the enforcement test. Who builds it: the run that builds AIF-14.
