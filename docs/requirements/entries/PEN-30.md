---
id: PEN-30
title: "Qualification requirement mapping (warn by default, block per record type, check at signing)"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R4"
status: Resolved
source: "Module K PEN-30 (Should, Run 2); CG-24; F5 CG16, F2 CG9; REF-61, 62; REC-27; FDA-36; grounding K4 PEN-30 and AM-04"
tag: PARTIAL
decisions: ["Addendum D13", "Addendum D28", "PK2", "WOM-11 (D6)"]
owner-overlap: "WOM-11 assignment warning (Closed), WOM-41 and WOM-29 signing checks, PEN-29 (scope in the requirement), PEN-13 (record type as a subject), PEN-20 (signature slots are where the check runs), PEN-34 (permit templates)"
screens: ["scr-idn-qual-requirements (new thin list and detail)"]
components: ["app.qualification_requirement (new)", "QualificationService (check merge)", "WorkOrderAssignments.RequiredQualificationsAsync (fixed)", "SignatureService qualification gate (new)"]
---

# PEN-30 - Qualification requirement mapping

## Requirement

Full source text: "**Qualification requirement mapping.** An asset class, work order template, checklist or permit template can name the qualification types it needs, so the warning at assignment (D6, WOM-11) and at signing has something to check. A pack record type may set the check to **block** instead of warn; default is warn". Priority: Should (Run 2). Open question: PK2 (accepted: warn by default, a record type may switch to block, off until set).

## Grounding

Tag: PARTIAL.

- REUSE: the required-qualification uuid arrays on two tables, the assignment-time warning hook, the override audit. NET-NEW: the mapping from asset class, checklist and permit template, the check at signing, the per-record-type block switch, one generic requirement table.
- `app.work_order_type_setting.required_qualification_type_ids uuid[]` (M036_AssignmentApproval.sql:118, CHECK :119, at most 50, no nulls) and `app.work_order_template.required_qualification_type_ids` (M037_Checklists.sql:389, CHECK :401).
- Assignment hook: Modules.Work/WorkOrderAssignments.cs:297 `CheckAssignmentAsync`, :303 `qualifications.CheckAssignmentAsync(userId, required, ct)`, :325 `RequiredQualificationsAsync`; warning refusal 409 `WorkOrderCodes.QualificationWarning` until acknowledged with a reason (~:335-360). Same call from WorkOrderSchedulePort.cs:114, WorkOrderReadinessPort.cs:26, Scheduling/PlanningReadiness.cs:100, PlanningService.cs:281.
- Core hook: `IQualificationCheck` (Identity.Contracts/AccessManagementContracts.cs:86); `CheckAssignmentAsync` returns a QualificationWarning with status expired, expiring or missing (Qualifications.cs:271-292); `RecordOverrideAsync` writes `qualification.warning_overridden` (:300).
- WOM-11 says "The warning does not block assignment in version one"; PK2 accepted (decision register line 153).

SAF findings for this row:

- SAF-K4-05 (a spec-accuracy defect, fixed by this row): the template array `work_order_template.required_qualification_type_ids` is stored and returned (WorkOrderTemplateService.cs:94,126,146) but the assignment check reads only `work_order_type_setting` (WorkOrderAssignments.cs:325-326; comment "the order's type requires (checklist qualifications join in R4)"). Today a template's requirement never warns. D13 orders the gap fixed.
- SAF-K4-06: no qualification check exists at signing. `workorders.workorder.verification_refused` (event catalog line 133) is the verifier-separation path, not a qualification check. Signing is net-new.
- SAF-K4-07: no `block` flag exists anywhere; WOM-11 lists blocking as later. The block mode is net-new and ships off.

## Design

Data (D13): one new table `app.qualification_requirement` in the R4 migration (number assigned at build). Columns: `org_id`, `id` (UUIDv7 CHECK), audit columns and `row_version`; `subject_kind text` CHECK in ('asset_class','work_order_template','checklist_template','permit_template','record_type'); `subject_id uuid` (null for record_type) and `subject_code text` (record type code, null otherwise) with a CHECK that exactly one is set; `qualification_type_id uuid` FK `(org_id, qualification_type_id)`; optional `scope_kind`, `scope_ref_id`, `scope_revision`, `role_code` (the same vocabulary as PEN-29, null means a type-level qualification suffices); `slot_code text` null (restrict to one signature slot of a record type, PEN-20); `check_at text[]` default {assignment, signing}; `enforcement text` CHECK in ('warn','block') DEFAULT 'warn'; `retired_at`, `retired_by` (never deleted, no DELETE grant). Composite PK `(org_id, id)`, FK on `(org_id, ...)`, an index per FK, FORCE RLS with `ww_tenant_isolation`, triggers `tg_bump_row_version`, `tg_reject_delete`, `tg_reject_truncate`, `tg_immutable_keys` on subject columns. Entity partial and `SchemaCatalogExtras` row. Retention record type `qualification_requirement` (event created, purge false). The two existing arrays stay (no S1 to S6 rewrite).

Merge rule: the required set for a work order is the union of the type setting array, the template array, rows for the order's asset class, rows for its template and attached checklist templates and rows for its permit templates. A type is "block" when any live row naming it for that check point has enforcement block; array sources are always warn. For a pack record signature the set is the rows for the record type (and slot).

Service and gap fix:

- `WorkOrderAssignments.RequiredQualificationsAsync` also reads the template array and the new rows (the five callers listed above inherit it). This changes behaviour (a template requirement now warns at assignment, with the same acknowledge-with-reason path); it is disclosed in the build register and the existing tests that pin the type-setting path stay unamended.
- New `QualificationGate` used by `SignatureService` (work order signatures) and the record signature service (R3, `app.record_signature`): evaluated as of the signing instant using the site-local date of the record, inside the signing transaction and before the signature row is written. Warn: the first attempt answers 409 `qualification_warning` listing each type and its status; a retry with `qualificationAckReason` signs and writes `identity.qualification.signing_warning_overridden`. Block: 409 `qualification_required`, no override accepted, no signature row, `identity.qualification.signing_blocked` written by the refusal-audit path used by `verification_refused`. Fail closed: if the check cannot be evaluated, block mode answers 409 `qualification_unconfirmed` "Cannot confirm the qualification, try again."; warn mode treats it as a warning that needs the reason.
- A requirement row naming an AI, rule or service actor is meaningless: signing is people-only (PEN-24, R3), so the gate never evaluates a non-person.

Endpoints: `GET /qualification-requirements?subjectKind&subjectId` `qualifications.view`; `POST /qualification-requirements`, `PUT /qualification-requirements/{id}`, `POST /qualification-requirements/{id}/retire` `qualifications.administer`; `GET /work-orders/{id}/qualification-requirements` `work_orders.view` (site rule, 404 outside site). Changing enforcement to block requires a reason and `qualifications.administer` (RS: roles; off until set, PK2).

Audit events (same transaction): `identity.qualificationrequirement.created`, `identity.qualificationrequirement.updated`, `identity.qualificationrequirement.retired`, `identity.qualificationrequirement.enforcement_changed`, `identity.qualification.signing_warning_overridden`, `identity.qualification.signing_blocked`; assignment overrides keep `qualification.warning_overridden`. The audit-coverage test needs an `EntityMap` token for `qualificationrequirement`.

Screens: `scr-idn-qual-requirements` list and detail (subject, type, scope, check points, enforcement, retired), route under the lazy identity admin children, key `qualifications.view`, menu item added with its menu spec.

RS: signing and roles. The block switch is the only place a missing qualification stops a signature; it is off everywhere until an administrator sets it.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Walter Fontaine [SME]: wants block for lockout procedures; the switch must be per record type so one pack can be strict without stopping the whole plant.
- Rosalie Thibodeaux [SME]: a block that strands a shift pushes people to borrow logins; the warning with a recorded reason is the default for that reason (PK2).

## Acceptance

### PEN-30-AC1: A template requirement now warns at assignment (gap fix)

- **Given** work order template "Replace pump seal" naming qualification type "Confined space entry" in its array, and Carla Dupre whose "Confined space entry" expired on 2026-10-01
- **When** a planner assigns Carla to an order from that template on 2026-12-02
- **Then** the answer is 409 `qualification_warning` naming "Confined space entry, expired 2026-10-01"; with a reason "No other certified tech on shift" the assignment is made and `qualification.warning_overridden` and `workorders.assignment.assigned` are written (red-first: before the fix this assignment succeeds silently)

### PEN-30-AC2: Asset class mapping, retired rows ignored

- **Given** a requirement row on asset class "Walk-in cooler" for type "Refrigerant handling, Type II", and an order on an asset of that class
- **When** a person with no such qualification is assigned, then the row is retired and the same assignment is tried again
- **Then** the first answers 409 `qualification_warning` with status missing; after `POST /qualification-requirements/{id}/retire` the second succeeds without a warning

### PEN-30-AC3: Warning at signing, default warn

- **Given** a closeout signature for an order whose template requires "Electrical safety" and a signer who lacks it
- **When** the signer signs without a reason, then again with `qualificationAckReason` "Supervisor Ray Guidry confirmed on the floor"
- **Then** the first answers 409 `qualification_warning` and writes no signature; the second stores the signature and `identity.qualification.signing_warning_overridden` in the same transaction

### PEN-30-AC4: Block per record type, refusal exact (negative)

- **Given** test_pack record type "corrective_action" with a requirement row enforcement block (set by an administrator with reason "Pack rule 4.2", audited as `identity.qualificationrequirement.enforcement_changed`) and a signer without the qualification
- **When** the signer signs slot 1, with or without a reason
- **Then** the answer is 409 `qualification_required` "You do not hold the required qualification: Lockout authorized (missing). This record type blocks signing until it is current." and no signature row exists; `identity.qualification.signing_blocked` is written; a fresh row created without touching enforcement stays warn

### PEN-30-AC5: Tenant isolation with a negative control

- **Given** organization A's requirement id and organization B's administrator
- **When** B reads, updates or retires it, and separately creates a row naming A's qualification type id
- **Then** all answer 404 with the same body as an unknown id (negative control: A's administrator reads it; an out-of-site planner asking `GET /work-orders/{id}/qualification-requirements` for an order at another site gets the same 404)

### PEN-30-AC6: Re-evaluated at signing time, concurrent change

- **Given** a signer who received 409 `qualification_warning` at 10:00 and a requirement flipped to block by an administrator at 10:01
- **When** the signer retries with a reason at 10:02, and two administrators change enforcement of the same row at once
- **Then** the retry is refused 409 `qualification_required` (the check re-runs in the signing transaction), and exactly one enforcement change wins while the other gets 409 `concurrent_update`

### PEN-30-AC7: Fail closed in block mode

- **Given** a block-mode requirement and a qualification lookup that raises an error (test double)
- **When** a person signs
- **Then** the answer is 409 `qualification_unconfirmed` "Cannot confirm the qualification, try again." and no signature is stored

## Open questions

- PK2 stands. Whether a block may later be raised from a requirement row to a whole pack switch is a later ruling; this row keeps it per row.

## Resolution (Run 9 R4)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 971dbe3 (QA, before the code; K624 amendment); code 6fe4849 (M097 and the R4 services, screens, QA repairs K624 ext, K639, K640), 2ac452f (X-Client-Operation-Id from the R4 screens, scope names, K641), 68d7aef (GET /visibility-rules/{id}).
- Suites: unit 2211/2211; structural full 1382/1386 then the 4 fixed (slice 653/653, R4 slice 85/85); integration Run9 760/760, R4 set 149/149 and 138/138 after the E2E fixes, Identity|Qualification 211/211, Assets 131/131, Imports 171/171, WorkOrders 419/419, Grants 171/171, Provisioning 30/30, Scheduling|Readiness 33/33, Isolation 1405/1406 then R9-F1 fixed at cause (K639, 11/11 with the document picker); frontend unit 1950/1950; ng build initial 598.32 kB of 600 kB; E2E run9-r4 first pass 1/3 (two product gaps: missing operation ids, scope names; then a missing GET route) then 3/3 three times, route sweep 2/2 (staff 101/109, operator 10/11, 0 errors), run9-r1..r3 + locations-r4 + assets-r4 15/15; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. People, access, external accounts and visibility are RS for Owner (Gate 5: K526-K531, K625-K641). The orchestrator closes after merge.
- This entry: requirement scope, role and slot are stored but the gate checks at record-type level (K631); a scope-matching gate is a later item.
