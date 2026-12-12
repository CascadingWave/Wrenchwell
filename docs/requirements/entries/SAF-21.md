---
id: SAF-21
title: "Retraining triggers: a task per person, waiver with reason, other triggers"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
pack_tag: "Pack-1"
phase: run12
slice: "F1"
round: "R1"
status: Resolved
source: "F1 file row SAF-21 (F1-B); CG-G3; grounding G2 (SAF-21)"
tag: PARTIAL
decisions: ["Run 12 Addendum S1", "Run 12 Addendum S9", "Run 12 Addendum S14", "Run 12 Addendum S26", "PEN-10", "PEN-29", "PMS-22"]
owner-overlap: "PEN-29 (scoped qualifications, Closed with AM-04), PEN-10 (review tasks), PMS-22 (reminders), SAF-19 (waiver column), SAF-31 (R3 deviation trigger), SAF-34 (training record), SAF-36 (R4 truck refresher)"
screens: ["Retraining tasks (list and complete)"]
components: []
---

# SAF-21 - Retraining triggers: a task per person, waiver with reason, other triggers

## Requirement

**Retraining triggers.** When a revision is approved, the pack lists every authorized and affected employee linked to the procedure (SAF-34) and creates a retraining task for each, unless the approver marks the revision "no retraining needed" with a written reason. Other triggers create the same task: a recorded change in a person's job assignment, a recorded change in machine or process that adds a hazard (entered by a permitted user), and a deviation or inadequacy found at a periodic inspection (SAF-31). Closing a task writes a training record (SAF-34). Extension point: PLT-18 qualification records, PMS-22 reminders.

Priority (F1 file): Must (Pack-1)

Source (F1 file): REG [V] 1910.147(c)(7)(iii)(A) to (C); OSHA directive paragraph on retraining ("Whenever there is a change in the energy control procedures", "inspection reveals inadequacies"); SME:WF

Open question (F1 file): Who may decide "no retraining needed"

## Grounding

Tag: PARTIAL. REUSE: `identity.qualification.retraining_flagged` flag and notice, the reminder service, review tasks. NET-NEW: a retraining task per person, the "no retraining needed" waiver, the other triggers.

- On approval: `Documents.cs:319` calls `scopeRevisions.RevisionRaisedAsync(QualificationScopes.Document, documentId, revisionNo, ...)` (also `:159` add revision, `PackRecordService.cs:139` every pack record edit); implementation `Modules.Identity/QualificationRequirements.cs:399-425` flags qualifications with a lower `scope_revision`, audits `identity.qualification.retraining_flagged` (`IdentityR4Contracts.cs:12`), notifies person and supervisors (`qualification_retraining_needed`). It acts only on people who already hold a scoped qualification on a lower revision.
- No link table of "authorized and affected employees": `procedure_authorization` (M095:420) is for separation of duties (`basis IN ('assigned','authorized')`, text `procedure_ref`).
- Review tasks: `app.review_task` (`SQL/M086`) has `assignee_role_id` (role), `subject_kind IN ('work_order','calc_run','asset','location','pack_record','batch')`, one open task per template and subject; events by an allow-list `ClockEventStarter.cs:77`.
- No waiver: `ApproveAsync` takes no body (`PermitsDocumentsHoldsR5Endpoints.cs:70`); not found by `no retraining`, `retraining_waived`.
- Closing writes a training record: `QualificationService` clears `retraining_for_revision` when a qualification for the newer revision is saved (`identity.qualification.retraining_cleared`, `docs/audit/event-catalog.md:909`).
- Reminder item type CHECK lists `qualification` already (`M097:228`, `M099:209`); claim-then-send sweep `QualificationsR4.cs:239-282` (`app.reminder_log`, `uq_reminder_log_dedupe`).

SAF findings:
- SAF-21a: F1 says "creates a retraining task for each"; built today is a flag and a notice, so the task is new.
- SAF-21b: triggers 2 to 4 of 1910.147(c)(7)(iii) have no event source; they are entered by a permitted user (F1 text), except the periodic inspection finding (SAF-31, R3, calls this entry's service).

## Design

- The people: holders of an active qualification with `scope_kind = document`, `scope_ref_id` = the document, `role_code` in authorized or affected (SAF-34 data), any revision. The list shown to the approver at approval: "N people will get a retraining task."
- At revision approval (`RevisionRaisedAsync`, extended, same transaction as the approval): unless `retraining_waived_reason` is set on the revision (SAF-19), create one review task per person: subject = the header pack record of the revision (`subject_kind pack_record`, already allowed, so no CHECK widening), additive nullable `review_task.assignee_user_id`, the unique "one open task per template and subject" extended to include `assignee_user_id`; due date = approval date plus the manifest value `retraining_due_days` (pack data, no shipped number in code; shipped value left for the licensee, default 30 days in the starter structure marked starter); template from manifest `review_task_templates` is R3's key, so this round carries its template inside `document_kinds[].retraining` (`task_title`, `due_days`) and R3 may move it.
- Other triggers: `POST /retraining-tasks` (`pack_records.create`; body person ids, document id, trigger kind in job_assignment_change, hazard_change, other, reason 10 to 500 characters) creates the same tasks, audited. The periodic inspection finding (R3) and truck refreshers (R4) call the same service.
- Completing a task: `POST /retraining-tasks/{id}/complete` (the verb the qualification create route requires; body trainer user id or `trainerName`, trained on date, optional document id): in one transaction creates the qualification with scope document and revision (the training record, SAF-34), clears `retraining_for_revision`, closes the task. Completing for another revision than the one in the task is 422 `training_revision_mismatch`.
- Cancel with reason by a permitted person: `POST /retraining-tasks/{id}/cancel`.
- Reminders: due and overdue through the existing reminder service (PMS-22) with item type `qualification`; notification type `retraining_due` from the manifest.
- Screen: Retraining tasks (`safety/retraining`, existing list pattern; filters person, procedure, state; action Complete opens the training form).
- State table in the spec, section 3 (open, completed, cancelled).
- Audit (same transaction): `identity.retrainingtask.created`, `.completed`, `.cancelled`, `assets.documentrevision.retraining_waived`, existing `identity.qualification.retraining_flagged` and `_cleared`. Retention: tasks are `app.review_task` rows (existing type); training records are qualifications (existing). RS: audit, isolation.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: the waiver is a decision someone owns; the reason is written and the name is on it.
- Rosalie Thibodeaux [SME]: a technician should see "retraining due on LOTO-PRESS-3" once, with one button to see the revision, not a stack of notices.

## Acceptance

### SAF-21-AC1: approval creates a task for each authorized and affected person (source acceptance)
- **Given** procedure "LOTO-PRESS-3" with scoped qualifications: Luis Ortega authorized, Ana Ruiz authorized, Tom Beck affected, and revision 3 approved by Dana Whitfield on 2027-04-12 with no waiver
- **When** the approval transaction completes
- **Then** three open retraining tasks exist (one per person) due 2027-05-12 (30 days, pack data), three `identity.retrainingtask.created` rows exist, and each person's qualification shows `retraining_for_revision` 3

### SAF-21-AC2: waiver needs a written reason from a person with approve right
- **Given** revision 3 with `noRetraining` reason "Typo fix in IP-2 location only"
- **When** Dana approves, and in a second case Luis (no `documents.approve`) tries to approve with a waiver
- **Then** the first creates no tasks and writes `assets.documentrevision.retraining_waived` with Dana's name; the second is 403; a waiver with a 4-character reason is 422 `retraining_reason_required`

### SAF-21-AC3: other triggers entered by a permitted user
- **Given** a hazard change on Press 3 recorded by supervisor Eva Park (`pack_records.create`) on 2027-05-02
- **When** she posts a retraining task for Luis and Ana with trigger hazard_change and reason "New guard bypass hazard on press 3"
- **Then** two open tasks exist with the trigger and reason; a user without `pack_records.create` gets 403

### SAF-21-AC4: closing a task writes a training record
- **Given** Luis's open task for revision 3
- **When** trainer Eva Park completes it on 2027-04-20 with trained-on date 2027-04-20 and a signed attendance sheet attached
- **Then** a qualification with scope document, scope_revision 3, role authorized, trainer Eva and date 2027-04-20 exists, `retraining_for_revision` is cleared, the task is completed, and completing it for revision 2 is 422 `training_revision_mismatch`

### SAF-21-AC5: tenant isolation with negative control
- **Given** Alpha's tasks and a Bravo administrator
- **When** Bravo lists retraining tasks and completes Alpha's task id
- **Then** the list is empty of Alpha rows and the completion is 404 with the unknown-id body; NC1 (Alpha lists, sees three) and NC2 (Alpha completes one, 200)

### SAF-21-AC6: audit in the same transaction; idempotent approval
- **Given** an approval with a forced audit failure, and the same approval repeated with one operation id
- **When** each runs
- **Then** in the failing case no revision state change and no tasks persist; the repeat creates no second set of tasks

## Deferred

- Who may decide "no retraining needed" beyond the approver holding `documents.approve`: open question for counsel or the safety person (F1); the working default stands.
- The periodic-inspection and truck triggers are wired by R3 (SAF-31) and R4 (SAF-36) to this service.

## Resolution (Run 12 R1)

- Evidence (commits on feature/20261116-wrenchwell-run12): schema 4ec39949 (M113-M117), red tests by the QA Engineer subagent before the code 7eff7288 (R1b), 0fc6d563 (R1c), 51a0d8e8 (R1d), 035c8ec8 (R1f), 3b52f37b and d2afaa4d (R1g, R1h); code 6a675bf9 (R1b loader and notices), 9df0a2a2 (R1c guard, links, entries, lock, role templates), fcb3c16a (R1d procedures, M118), d850c5ec (R1e screens), 4b5a61ee (R1f layout views), 86a5a7b2 and the R1h fix (R1g, R1h); E2E 8ef8c6b7.
- Suites: backend unit 2381/2381; integration INT/Run12 191/191 plus siblings (records, signing, documents, qualifications, review tasks, permissions, packs, visibility) green; structural Run12 R1b-R1f and the guarded shards green; frontend 2135/2135; mobile 901 passed; E2E run12-r1 green on the Developer stack (counts in dev_status.md R1).
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
