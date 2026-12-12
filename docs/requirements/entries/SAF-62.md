---
id: SAF-62
title: "PPE training record"
module: "Pack A Safety (SAF, Module F1)"
priority: "Should (Pack-2)"
phase: run12
slice: "F1"
round: "R6"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-62; SAF-21 pattern; core gap G3 (partial, G4 report finding 0.5)"
tag: PARTIAL
decisions: ["Run 12 Addendum S1", "Run 12 Addendum S5", "Run 12 Addendum S9", "Run 12 Addendum S20", "Run 12 Addendum S22", "Run 12 Addendum S27"]
owner-overlap: "SAF-21 retraining pattern (R1), SAF-07 hazard assessment, SAF-34 and SAF-36 training (qualifications), PEN-10 review task, PEN-29 scoped qualification, SAF-71 person-only"
screens: []
components: []
---

# SAF-62 - PPE training record

## Requirement

Full source row text (verbatim):

| SAF-62 | **PPE training record.** A record holds: employee, date, what PPE is necessary and when, how to wear and care for it, limitations, and that the employee demonstrated understanding. Retraining tasks are created on the source triggers when a person records them: change in workplace or PPE types, or inadequacies shown (SAF-21 pattern). | Should (Pack-2) | REG [V] 1910.132(f)(1) to (f)(3) | none |

## Grounding

Tag: PARTIAL (G4). REUSE: the regulated pack record registry, record signature, the review task for retraining, retention as data. NET-NEW: field kind `user_ref` for the employee (S5a), required-at-certify and a "must be true" check on the understanding field (S5e), lock on signing (S5f), the retraining trigger entered by a person and bound to the record.

Evidence (G4, paths relative to C:\REPOS\Wrenchwell_run12):
- `app.qualification` M097 carries scope kinds `document`, `pack_record`, `asset_class`, `basis jsonb` (up to 20 scalar keys), `attestations jsonb`, assessor FK (`backend/src/Wrenchwell.Data/Migrations/Sql/M097_PeopleAccessPackFlags.sql:30-52`); there is no PPE scope kind, so S20 chooses a pack record, not a qualification.
- Retraining flag is a flag plus a notice, not a task (`QualificationRequirements.cs:395-430`, Addendum premise 3); S9 turns it into a review task for documents; for PPE the task is created by a person.
- Review task subject kinds are work order, calc run, asset, location, pack_record, batch (no person kind) (`M086_ReviewTasks.sql:38,71`), so the training record is the subject.
- Pack field kinds have no user reference (`SystemSeeder.Packs.cs:12`, `PackRecordSupport.cs:221-243`).
- Manual creation route for a review task exists: `POST /reviews/tasks` (G4 hook; `ReviewTaskService.cs`).

SAF findings (G4 SAF-62 section 4):
- SAF-62a: "retraining tasks on source triggers when a person records them": review tasks attach to a work order, asset, location, pack record or calc run, never to an employee. Resolved: the subject is the employee's training record; one task per affected employee.
- SAF-62b (writer): the Run 9 retraining path is by document revision; there is no trigger for "change in PPE types". Resolved: trigger codes are pack data on the template and entered by a permitted person; nothing infers a trigger.

## Design

- Record type `ppe_training` (family `safety_ppe`): regulated true; statuses `draft` (open), `recorded` (closing); single slot rule, meaning `recorded`, signer is the trainer holding `pack_records.sign`; locked on signing (S5f).
- Fields (layout version 1): `employee` user_ref (required at certify), `trained_on` date (required), `ppe_required` text max 500 (what PPE is necessary), `when_required` text max 500 (when), `wear_and_care` text max 500, `limitations` text max 500, `understanding_demonstrated` bool with layout attribute `must_be_true` (required at certify), `trainer_note` text max 300 (optional). The field names mirror the source row; no standards text or training content is shipped.
- Retraining: template `ppe_retraining` (subject_kind `pack_record`, trigger codes `workplace_change`, `ppe_type_change`, `inadequacy_shown` as pack data, regulated false, label "retraining"). A person with `reviews.create` and `pack_records.view` records a trigger with a reason (10 to 500 characters) and selects the affected employees; the UI sends one `POST /reviews/tasks` per employee for that employee's latest `recorded` training record, each with its own `X-Client-Operation-Id`. No rule, import or AI creates these tasks (Addendum S9, S27: they are person-entered). Closing a retraining task requires a link to a new `ppe_training` record (`pack_record_link`, target kind `pack_record`, owned by R1); otherwise 409 `retraining_record_required`.
- Retention: source "none stated in the sections read"; keep (SAF-68). Hold, export, packet come from the core.
- Audit events (existing): `records.packrecord.created`, `records.packrecord.updated`, `records.packsignature.signed`, `records.packrecord.closed`, `records.packaddendum.added`; review task events as built in PEN-10; link event from R1 (`records.packlink.added` or the constant R1 defines).
- Screens: none new (generic Pack record list and detail); "Record retraining trigger" is a dialog on the existing review task create path.
- RS: signatures (lock), AI refusal, isolation, retention (keep default), roles (the trainer needs `pack_records.sign` through the Safety Coordinator or Entry Supervisor template, S22).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Walter Fontaine [SME]: training evidence must show who trained whom and when; the understanding check cannot be left blank and signed.
- Rosalie Thibodeaux [SME]: a technician is trained on a shop floor with a tablet; the form must be completable by the trainer in one sitting and never needs the employee to log in.

## Acceptance

### SAF-62-AC1: A training record holds employee, date, PPE, care, limits and understanding

- **Given** Alpha with `safety_ppe` on, trainer Lee Park (`pack_records.create`, `edit`, `sign` at Plant 1, America/Chicago) and employee Sam Reyes
- **When** Lee creates a `ppe_training` record on 2027-03-02 with employee Sam Reyes, trained_on 2027-03-02, ppe_required "Safety glasses, cut-resistant gloves", when_required "Grinding and bandsaw work", wear_and_care "Inspect lenses before each shift; wash gloves", limitations "Gloves do not protect against heat", understanding_demonstrated true, and signs slot 1
- **Then** the record is `recorded`, locked, shows Sam Reyes and Lee Park, and the audit has created, signed and closed rows; Sam can open his own training record (`pack_records.view`) and sees the same fields

### SAF-62-AC2: Cannot be recorded without demonstrated understanding (negative)

- **Given** a draft training record for Sam Reyes with understanding_demonstrated false
- **When** Lee signs slot 1
- **Then** the answer is 422 `fields_invalid` "understanding_demonstrated must be confirmed before this record can be recorded"; no signature row exists and the record stays `draft`; after recording, `PATCH` answers 409 `record_sealed` and an addendum with a reason is the only change path

### SAF-62-AC3: Retraining task on a recorded trigger

- **Given** Sam's recorded training record and Dana Ortiz (Safety Coordinator, `reviews.create`)
- **When** on 2027-04-12 Dana records trigger `ppe_type_change` with reason "Face shields replaced by model FS-2 on press line" for Sam Reyes and Kim Lee
- **Then** two review tasks "PPE retraining" exist, one on each employee's latest training record, each labelled `ppe_type_change` with the reason, an open status and the due clock from the template; no task is created when no person records a trigger; closing Sam's task without a new training record answers 409 `retraining_record_required` "Record the new PPE training before closing this task."

### SAF-62-AC4: Tenant isolation with negative control

- **Given** Sam's training record in Alpha, an Administrator of Bravo, and an Alpha user whose sites exclude Plant 1
- **When** each calls `GET /pack-records/{id}` and `POST /reviews/tasks` naming that record
- **Then** both get 404 with the same body as an unknown id and see no row; NC1 Lee reads the record (200) and NC2 Lee creates a task for it (201)

### SAF-62-AC5: Audit in the same transaction and idempotent task create

- **Given** a task create with `X-Client-Operation-Id` 0192f0aa-7062-7000-8000-000000000062 and a forced audit failure case
- **When** the request is sent twice, and the failing case is run
- **Then** one task and one audit row exist (second call returns the same task); in the failing case no task row exists

### SAF-62-AC6: Concurrent edit of an open record

- **Given** an open training record at row_version 3 opened by Lee and by a second trainer Priti Shah
- **When** both save different fields within one second
- **Then** the first save succeeds, the second gets 409 with the current version and exactly one `records.packrecord.updated` row exists for version 4

## Out of scope here

The PPE item register (SAF-63, deferred, Addendum S29). Training content, quizzes and certificates of course completion.

## Resolution (Run 12 R6)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters G ff1d466d and H 2f960be2 before R6 (red tests f7bfa927, 53b96ac7); red tests by the QA Engineer subagent before the code 3573b52b; code e7ace2fc (part A: PPE, SDS, retention, no automation; M129), a81330a4 (part B: incidents, privacy, investigation, field report, audit packet, dashboard; M130), 5499232c (screens); E2E 00c56d10; R6b defect fixes red-first 7fe9dc47 then 95feecb3.
- Suites: whole INT/Run12 954/954 at the part B head, then R6ScreenReads 4/4, R6bFix 15/15, Run12.R6* 130/130, siblings 182 + 122 + 240 + 96; unit 2701/2701; structural sweep green (1904 in 16 shards at the R6b head, Run12RoundR6Tests 57/57); frontend 2321 + amended fixtures green; E2E run12-r6 3/3 + slowmo with 0 unexpected failed requests, rerun after R6b with no workarounds green, regressions run12-r1..r5, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
- The named employee reads their own training record only with pack_records.view (F915, RS privacy); retraining tasks carry a trigger code (F914, F928, F936).
