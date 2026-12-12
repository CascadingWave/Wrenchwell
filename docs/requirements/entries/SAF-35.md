---
id: SAF-35
title: "Authorized-employee warning at assignment and start (scope-aware, never a block)"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
pack_tag: "Pack-1"
phase: run12
slice: "F1"
round: "R1"
status: Resolved
source: "F1 file row SAF-35 (F1-D); CG-G3; grounding G2 (SAF-35); F1 section 6 item 1"
tag: PARTIAL
decisions: ["Run 12 Addendum S1", "Run 12 Addendum S9", "Run 12 Addendum S15", "Run 12 Addendum S26", "F1 D6", "F1 SFD2", "PEN-29", "PEN-30", "WOM-11"]
owner-overlap: "WOM-11 (assignment warning), PEN-30 (requirement gate), SAF-17 (flag and links), SAF-34 (records), SAF-37 (R5 lockout entry reuses the check)"
screens: ["Authorization warnings report", "Work order assignment and start dialogs (existing, extended)"]
components: []
---

# SAF-35 - Authorized-employee warning at assignment and start (scope-aware, never a block)

## Requirement

**Authorized-employee warning.** When a work order whose asset has a linked procedure (or the "lockout required" flag) is assigned to a person who is not recorded as authorized for it, the planner sees a **warning** at assignment. The technician sees the same notice at start. Starting is not blocked (D6). Each warning shown is logged and reportable; in Pack-2 a lockout record entered by an unauthorized user requires a reason and notifies the supervisor (SAF-37).

Priority (F1 file): Must (Pack-1)

Source (F1 file): REG [V] 1910.147(c)(8); DEC D6; CORE WOM-11; SME:WF, RT

Open question (F1 file): Walter prefers a block at lockout application; D6 says warn. See section 6 item 1

## Grounding

Tag: PARTIAL. REUSE: the assignment warning (WOM-11), the requirement gate, the override log. NET-NEW: scope and role evaluation, a subject "asset with a linked procedure or flag", a warning at start.

- Assignment: `RequiredQualificationsAsync` merges `qualificationGate.ForWorkOrderAsync(w.Id, QualificationScopes.AtAssignment, ct)` `Modules.Work/WorkOrderAssignments.cs:333`; warn rows answer 409 `qualification_warning` until a reason is given, block rows refuse `:340-350`, `QualificationRequirements.cs:324,346`; warning codes stored per assignment `AssignmentApproval.cs:41`; override audit `RecordOverrideAsync` `Qualifications.cs:302`.
- Requirement subject kinds `asset_class, work_order_template, checklist_template, permit_template, record_type` `SQL/M097:39`; `ForWorkOrderAsync` `QualificationRequirements.cs:260-276`; no subject "document" or "asset with flag or linked procedure".
- Scope and role are stored on the requirement (`M097:43-46`) but not evaluated: `MergeAsync` returns type ids `:298-307`; `CheckAssignmentAsync(userId, requiredTypeIds)` tests held and not expired, ignoring `scope_kind`, `scope_revision`, `role_code` `Qualifications.cs:277-300` (same for signing `LookupAsync :363`). A person authorized on revision 1 passes a requirement for revision 3.
- "Same notice at start": `check_at` CHECK is `assignment`, `signing` only (`M097:48`); the start gate evaluates the safety panel, not qualifications (`WorkOrderSafetyPanel.cs:216-228`).

SAF findings:
- SAF-35a: F1 says WOM-11 "warning (does not block)"; the code asks for an acknowledged reason (409 until given), a soft stop; kept as built.
- SAF-35b: F1 says each warning shown is logged; today it is logged only when overridden; a shown and abandoned warning leaves no row.
- SAF-35c (this writer): F1 section 6 item 1 records Walter preferring a block; the working default stands (SFD2, S15).

## Design

Scope-aware matching (ruling S9, additive, in `CheckAssignmentAsync` and the requirement checks; warn only):
- A requirement row that names a `scope_kind` and `scope_ref_id` is matched against the person's qualification of that type with the same scope kind and ref, role_code equal to the requirement's `role_code` (when set), not ended and not expired. `scope_revision`: when the requirement names a revision the person's `scope_revision` must be greater or equal; when it names none, any revision matches but a qualification whose `retraining_for_revision` is newer than its `scope_revision` yields the extra warning code `retraining_due`. Requirement rows without scope behave exactly as today (type held).
- New requirement subject kinds (CHECK widening of `qualification_requirement.subject_kind`): `document` (a procedure document) and `asset_flag` (a pack flag code). `ForWorkOrderAsync` adds: for each asset of the work order that carries a flag named by an `asset_flag` row, and for each live `document_link` to a procedure of that asset, a requirement "authorized on that procedure" (type `energy_control_training`, role authorized, scope document); if the flagged asset has no linked procedure, the warning code `lockout_no_procedure` is returned instead. Manifest `qualification_requirements` rows provision these at pack switch-on (`mode: warn`; the loader refuses `block` for rows of the Safety pack, D6), audited `identity.qualificationrequirement.provisioned`.
- `check_at` CHECK widened to add `start`: the start action returns `warnings[]` (same codes) in its response; start proceeds (never blocked); the technician's acknowledgment is recorded when given. Assignment keeps the built behaviour (409 until a reason is given).
- Logging: every warning shown at assignment or start writes `identity.qualificationwarning.shown` through the refusal writer in its own short transaction (user, work order, asset, procedure, revision, codes, check_at), so an abandoned warning leaves a row. Reportable: `GET /qualifications/warnings?siteId=&from=&to=` (`qualifications` view, site scoped; rows shown, acknowledged, override reason) and screen Authorization warnings (`safety/authorization-warnings`, existing list pattern, CSV through the existing report export).
- R5 (SAF-37) reuses this check for lockout entries by an unauthorized user with a reason and a supervisor notice; not built here.
- Audit: `identity.qualificationwarning.shown`, existing override events. Retention: the warning rows are audit records; the requirement rows are existing config. RS: audit, isolation.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: prefers a block at application; the working default (warn, log, report) stays and the disagreement is recorded for the Orchestrator (SFD2).
- Rosalie Thibodeaux [SME]: a block makes people enter another name; one clear warning line with the procedure name is enough.

## Acceptance

### SAF-35-AC1: planner sees the warning at assignment, never blocked (source acceptance)
- **Given** Press 3 flagged `lockout_required` with procedure "LOTO-PRESS-3" revision 3 linked, work order WO-1042, Luis Ortega authorized on revision 3 and Tom Beck not recorded
- **When** planner Nina Cole assigns WO-1042 to Luis, and then to Tom
- **Then** Luis's assignment is 200 with no warning; Tom's is 409 `qualification_warning` "Tom Beck is not recorded as authorized for LOTO-PRESS-3. Give a reason to assign anyway." and after Nina gives the reason "Authorization record in paper binder, entering Friday" the assignment is saved; the override and reason are audited

### SAF-35-AC2: the technician sees the same notice at start, start is not blocked
- **Given** WO-1042 assigned to Tom with the override of AC1
- **When** Tom starts the work order on 2027-04-14 08:10 (America/Chicago)
- **Then** the start response is 200 with `warnings` [not_authorized for LOTO-PRESS-3] and the work order is in progress; one `identity.qualificationwarning.shown` row has `check_at` start

### SAF-35-AC3: scope and revision are honoured (matching)
- **Given** Luis authorized on revision 1 only (`scope_revision` 1, `retraining_for_revision` 3) and a requirement for LOTO-PRESS-3; Ana authorized on another procedure "LOTO-PRESS-5"
- **When** each is checked at assignment
- **Then** Luis matches but gets the extra warning `retraining_due` ("Retraining on revision 3 is due"); Ana does not match (warning `not_authorized`) although she holds a qualification of the same type

### SAF-35-AC4: flagged asset without a procedure
- **Given** Press 9 flagged and no linked procedure
- **When** a work order on Press 9 is assigned
- **Then** the warning code `lockout_no_procedure` is returned with "No procedure is linked to this lockout-required asset."; assignment is never blocked

### SAF-35-AC5: every shown warning is logged and reportable
- **Given** a planner who sees the warning for Tom and cancels the dialog without a reason
- **When** the report `GET /qualifications/warnings?siteId=<Plant 1>&from=2027-04-01&to=2027-04-30` runs
- **Then** the abandoned warning appears with acknowledged false; the Tom override appears with its reason

### SAF-35-AC6: tenant and site isolation with negative control
- **Given** Alpha's warnings, an Alpha user with Plant 2 access only, and a Bravo administrator
- **When** each requests the Plant 1 report
- **Then** both get 404 with the unknown-site body and no rows; NC1 (Alpha Plant 1 supervisor, 200 with rows) and NC2 (same user assigns a work order, 200)

### SAF-35-AC7: audit written even when the request is abandoned; start is idempotent
- **Given** the shown-warning row written through the refusal writer and a start request repeated with one operation id
- **When** the first request returns 409 and the repeat start returns 200
- **Then** the shown row exists although the 409 rolled back the assignment; the repeat start writes no second work order start and at most one `shown` row per distinct request

## Deferred

- Lockout entries by an unauthorized user with a reason and supervisor notice (SAF-37): R5, reusing this check.
- Walter's preference for a block at lockout application: recorded as a disagreement for the Orchestrator (F1 section 6 item 1); the working default stands.

## Resolution (Run 12 R1)

- Evidence (commits on feature/20261116-wrenchwell-run12): schema 4ec39949 (M113-M117), red tests by the QA Engineer subagent before the code 7eff7288 (R1b), 0fc6d563 (R1c), 51a0d8e8 (R1d), 035c8ec8 (R1f), 3b52f37b and d2afaa4d (R1g, R1h); code 6a675bf9 (R1b loader and notices), 9df0a2a2 (R1c guard, links, entries, lock, role templates), fcb3c16a (R1d procedures, M118), d850c5ec (R1e screens), 4b5a61ee (R1f layout views), 86a5a7b2 and the R1h fix (R1g, R1h); E2E 8ef8c6b7.
- Suites: backend unit 2381/2381; integration INT/Run12 191/191 plus siblings (records, signing, documents, qualifications, review tasks, permissions, packs, visibility) green; structural Run12 R1b-R1f and the guarded shards green; frontend 2135/2135; mobile 901 passed; E2E run12-r1 green on the Developer stack (counts in dev_status.md R1).
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
