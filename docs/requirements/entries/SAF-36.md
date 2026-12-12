---
id: SAF-36
title: "Powered industrial truck operator certification"
module: "Pack A Safety (SAF, Module F1)"
priority: Should
phase: run12
slice: "F1"
round: "R4"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-36 (Should, Pack-2); CORE PLT-18, PMS-22; G3 (scoped qualifications)"
tag: PARTIAL
decisions: ["Run 12 Addendum S14", "Run 12 Addendum S9", "Run 12 Addendum S1", "Run 12 Addendum S22", "Run 12 Addendum S27", "D6", "PEN-29", "PEN-30", "PEN-10"]
owner-overlap: "SAF-21 (retraining pattern, R1), SAF-34 (training records, R1), SAF-57 (trucks), SAF-11 (accident or near-miss trigger, R6), AST-30 (custody check-out), PMS-22"
screens: []
components: []
---

# SAF-36 - Powered industrial truck operator certification

## Requirement

Full source text of the row (verbatim, all cells):

| SAF-36 | **Powered industrial truck operator certification.** A truck operator record holds: operator name, date of training, date of evaluation, identity of trainer or evaluator. An operator evaluation comes due **at least once every three years** (per source 1910.178(l)(4)(iii)) through PMS-22. Refresher training tasks are created when the source triggers occur and the user records them: unsafe operation observed; accident or near-miss (SAF-11); an evaluation that reveals unsafe operation; assignment to a different type of truck; a workplace change that could affect safe operation. Operator qualification shows at truck assignment as a warning (D6). | Should (Pack-2) | REG [V] 1910.178(l)(4)(ii)(A) to (E), (l)(4)(iii), (l)(6); CORE PLT-18, PMS-22; SME:WF | (l)(1) to (l)(3) and (l)(7) not read; the three-year number is the source's |

## Grounding

Tag: PARTIAL (G4). REUSE: the qualification record (issue, expiry, assessor, scope by asset class, basis, attestations), retraining review tasks, expiry reminders, the assignment warning with reason. NET-NEW: warning at truck check-out, "evaluation date" as a typed field, the three-year cap as data, the five refresher triggers.

Evidence:
- `app.qualification` plus M097 columns (`scope_kind` includes `asset_class`, `assessor_user_id`, `basis`, `attestations`, `ended_on`): `M097_PeopleAccessPackFlags.sql:30-52`.
- Expiring reminders: `QualificationExpiringJobs` (`backend/src/Wrenchwell.Hosting/PeopleAccessR4Registration.cs:37-44`), reminder item type `qualification` (M097, restated `M100:473`).
- Assignment warning with reason: `WorkOrderAssignments.cs:114,322-333`.
- Truck custody check-out has no qualification call: `backend/src/Wrenchwell.Modules.Assets/Custody.cs` (not found by `qualif`); check sites are `WorkOrderAssignments`, `SignatureService.cs:105`, `RecordSigning.cs:247`.
- Review task subject kinds have no person kind: `M086_ReviewTasks.sql:71` (asset, location, work_order, calc_run, pack_record, batch).
- Scoped matching stored, not matched: `Qualifications.cs:277-299` (S9 adds it).

SAF findings (G4): F1 there is no recurring due on a qualification; `expires_on` is the only date. F2 "truck assignment" is AST-30 custody check-out, which does not check qualifications. Both closed by the design below.

## Design

Data (pack, S1, S14): qualification type "Truck operator" (requires expiry, scoped by `scope_kind = asset_class`); the pack record is the qualification itself, so the operator record holds operator (user), date of training and date of evaluation (existing `issued_on` and a typed `evaluated_on`, see below), the trainer or evaluator (`assessor_user_id`) and the asset class scope. Role template "Truck Operator evaluator" (S22) grants qualification record rights to a named person; Technician gets no new verbs by default.

Additive columns (new migration, number assigned at build): `qualification_type.max_validity_months int null` and `qualification_type.max_validity_citation text null`, and `qualification.evaluated_on date null` (required when the type has a max). Truck operator type ships `max_validity_months = 36` with citation text from pack data (the source's number, S14). A qualification of that type is refused when `expires_on` is later than `evaluated_on` + 36 months (site-local calendar arithmetic, `SiteDateMath.AddMonths`); when `expires_on` is not given it defaults to that date. The reminder is the existing expiry job with a warn lead from pack data; the escalation path of PMS-22 is not used because a review task has no person subject (recorded; the qualification expiry reminder is the reminder channel). The word is "records and reminds", never "certifies".

Warning at truck check-out: `Custody.CheckOutAsync` calls the existing requirement service for the asset class (`check_at` value `checkout`, CHECK widening of `qualification_requirement.check_at`); warn only (D6), 409 `qualification_warning` with an acknowledgment reason, logged as `assets.custody.operator_warned`. Never a block.

Refresher triggers (S14, S9): pack record type `truck_operator_refresher_trigger` (fields: operator user_ref, trigger choice of the five source triggers, truck asset_ref optional, occurred_on date, note). A permitted user records it (`pack_records.create`); a review task template creates one retraining task on the record (event allow-list gains `records.packrecord.created`-based creation, one dictionary line, additive with S11's codes); closing the task writes a training record (S9). The accident or near-miss trigger is wired to the incident log in R6; here it is a manual choice.

Endpoints reused: `/qualifications` routes (existing area `identity`), `POST /pack-records` (`pack_records.create`), `/reviews/tasks` (existing). Audit: `assets.custody.operator_warned` (new), qualification and review events existing, `records.packrecord.created` existing. Retention: qualification record type existing (default keep per S23); trigger record type: keep, source "none stated". Screens: none new (qualification and pack record lists exist).

RS: roles, audit, retention default.

## SME lens notes

AI lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: the product holds that an evaluation was recorded and when it lapses; it must not say a person is certified to drive.
- Terrence Boudreaux [SME]: the warning belongs at check-out, where the key changes hands, not on a work order nobody opens.

## Acceptance

### SAF-36-AC1: evaluation recorded with a three-year cap
- **Given** the "Truck operator" type with `max_validity_months` 36, operator Luc Arceneaux, evaluator Nadia Fontenot holding the Truck Operator evaluator template
- **When** Nadia records training on 2027-01-20 and an evaluation on 2027-02-10, without an expiry date
- **Then** the qualification stores trainer and evaluator Nadia, `evaluated_on` 2027-02-10, `expires_on` defaults to 2030-02-10, and the expiry reminder fires at the pack warn lead (60 days, 2029-12-12)

### SAF-36-AC2: expiry beyond the cap refused (negative)
- **Given** the same type
- **When** Nadia saves the evaluation with `expires_on` 2030-03-01
- **Then** the save is refused 422 `qualification_validity_exceeds_maximum` ("Expiry cannot be later than 2030-02-10, 36 months after the evaluation") and nothing is written

### SAF-36-AC3: warning at check-out, never a block
- **Given** truck T-014 of class powered industrial truck and Luc whose qualification expired 2027-02-28
- **When** Luc checks out T-014 on 2027-03-15, first without a reason, then with "Supervisor approved, evaluation booked 2027-03-18"
- **Then** the first answers 409 `qualification_warning`, the second succeeds, and one `assets.custody.operator_warned` row carries user, reason and the requirement

### SAF-36-AC4: refresher trigger creates a task and a training record on close
- **Given** a permitted user records trigger "assignment to a different type of truck" for Luc on 2027-04-05 on narrow-aisle truck N-002
- **When** the retraining task is completed on 2027-04-12 by evaluator Nadia
- **Then** exactly one review task existed for the trigger record, and a training qualification record is written with scope asset class narrow-aisle truck and date 2027-04-12

### SAF-36-AC5: tenant isolation with negative control
- **Given** Luc's qualification in organization Alpha, a Bravo administrator and an Alpha user whose sites exclude Plant 1
- **When** each opens Luc's qualification and the trigger record
- **Then** both get 404 with the same body as an unknown id; negative control NC1 is the evaluator at Plant 1 reading it (200), NC2 is Alpha's administrator

### SAF-36-AC6: AI and rules cannot record an evaluation (negative, S27)
- **Given** an AI service account and a rule set that tries to create a Truck operator qualification
- **When** they run
- **Then** both are refused with a named, audited reason and no row exists

## Deferred

PMS-22 escalation for a person-subject deadline is not built (a review task has no person subject, `M086:71`); the qualification expiry reminder is the reminder channel in this run. Owner: a later core run that adds a person subject kind. Accident or near-miss auto-trigger arrives with the incident log (R6).

## Resolution (Run 12 R4)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters C 25ef506e and D c41db3a0 before R4; schema d566a97b (M124), M125 in 94279116, M126 in 6ee1b691; red tests by the QA Engineer subagent before the code 6eefa6ff, dd927c89, 236dc70d; code 94279116 (equipment engine), 9258ed37 (UI and mobile banner), 51e3ac33 (R4b basis and evaluation kept), 6ee1b691 (pre-use race at root cause), R4c defect fixes; E2E f1dbe714.
- Suites: unit 2548; integration whole INT/Run12 603/603 at the R4 build plus R4b 10/10, R4c 18/18, siblings 399 + 95 + 241 + 329; R4PreUseTests looped 10x green after the race fix; structural sweep green; frontend 2232/2232; mobile 936 passed; E2E run12-r4 3/3 + slowmo and run12-r1/r2/r3, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The 36-month evaluation is pack data with a citation, never a code literal (S38). The orchestrator closes after merge.
