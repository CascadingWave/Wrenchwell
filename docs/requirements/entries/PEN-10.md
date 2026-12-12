---
id: PEN-10
title: "Review task with a clock"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R1"
status: Resolved
source: "Grounding K1 PEN-10; Module K PEN-10; CG-06; F2 CG8; FDA-36"
tag: NET-NEW
decisions: ["D4", "D6", "D9", "D28", "D29", "D31", "PK2"]
owner-overlap: "PEN-07 clock subject generalization and event starter, PMS-21 extension with justification, PEN-13 pack records (R2), PEN-19 to 28 signatures (R3), request site queue (pattern only)"
screens: ["scr-rvw-task-list (new, existing list pattern)", "scr-rvw-task-detail (new, existing detail pattern)", "scr-rvw-template-list (new, existing list pattern)"]
components: []
---

# PEN-10 - Review task with a clock

## Requirement

Full source text: "**Review task with a clock.** A pack can create a **review task** per record or batch, in a role queue, with a due clock, a signature and a required justification to extend. Open and late review tasks are listable"

## Grounding

- Tag: NET-NEW. Not found by: `review task`, `review_task`, `ReviewTask`, `review queue`, `role queue`, `approval queue` in `backend/src` and `docs/requirements/entries`. Closest pieces: `request_site_queue` (M034:19), work order `assignee_team_id`, the signature table, the clock extension.
- Reusable: extension with justification and "never the requester decides" (`work_order_clock_extension` M046:84-92, `ck_work_order_clock_extension_not_requester`; `DeadlineClocks.RequestExtensionAsync` :96 with `reason` required :105); notification type `clock_warning` (`system-seed.json:93`); the PEN-07 clock subject generalization (a clock on a review task).
- `app.signature.subject_type IN ('work_order','work_order_step','inspection_record','work_order_closeout','work_order_approval')` (M038:47).
- SAF-K1-27: the clock engine is bound to work orders. Resolution: D4 (PEN-07): a review task is a clock subject (`subject_kind review_task`).
- SAF-K1-28: the signature check lists five subject types; Grounding K1 suggests a sixth. Addendum premise 3 and D6 say `app.signature` is bound to `work_order_id` and generic pack records sign through the new `app.record_signature`. Resolution (conflict noted for the orchestrator): this entry follows the addendum: the review sign-off is stored through `app.record_signature`, built in round R2 (PEN-13 row); the signing step of this entry is built when that table exists (see Deferred). Widening `app.signature` is not done.

## Design

Data (new migration for the review tables; number assigned at build):
- `app.review_task_template` (org_id, id, code, name, version, assignee_role_id, clock_template_code, subject_kinds text[], batch_allowed boolean, signature_required boolean, justification_min_length integer, create_on_event_code NULL, status `active|retired`). Seeded by a pack's content when the pack is on (D1); tests use `test_pack`.
- `app.review_task` (org_id, id, site_id, template_id, subject_kind, subject_id NULL, batch_ref NULL, batch_items jsonb NULL, assignee_role_id, claimed_by NULL, state `open|done|cancelled`, clock_id (FK to `work_order_clock`, `subject_kind review_task`), outcome NULL, completed_by, completed_at, record_signature_id NULL). CHECK: exactly one of `subject_id` or `batch_ref`. A partial unique index `(org_id, template_id, subject_kind, subject_id) WHERE state = 'open'` keeps event-created tasks idempotent. FORCE RLS, composite PK, UUIDv7, no DELETE grant, state-guard trigger (WW001).
- The due clock is an ordinary deadline clock from the template's clock template, with `subject_kind = 'review_task'`; extension reuses `work_order_clock_extension` (reason required, never approved by the requester, cap and count from the clock template). "Late" means the clock is past due (`breached` or `due` passed).

Service: `ReviewTaskService` (Create, Claim, Complete, Cancel); `ReviewTaskEventCreator` runs inside the ClockEventStarter job (PEN-07): a template with `create_on_event_code` creates one task per matching event subject (`ev:<audit id>` idempotency). Notification to the role's holders at the site on creation and on breach (`clock_warning` family, existing templates).

API (new area `reviews`, existing verbs; five places of the conventions digest section 5; grants: Supervisor view, create, approve; Auditor view; Administrator all; Technician none):
- `POST /reviews/tasks` (`reviews.create`); `GET /reviews/tasks?state=open|late|done&role=` (`reviews.view`); `GET /reviews/tasks/{id}`; `POST /reviews/tasks/{id}/claim` and `/complete` (`reviews.approve`, completion by a role holder; the creator may not complete a task on their own record when the template says so: PK2-style setting, default off, counted at R3 with separation of duties D11); `POST /reviews/tasks/{id}/cancel` (`reviews.administer`, reason); extension: `POST /reviews/tasks/{id}/extensions` (`reviews.approve`, reason required) decided by another person with `reviews.administer`; `GET|POST /reviews/templates` (`reviews.view`, `reviews.administer`).
- Visibility: a task is listed only for users who hold the assignee role at the task's site (queue), plus administrators and auditors; others get 404.

Audit and retention: `reviews.task.created`, `reviews.task.completed`, `reviews.task.cancelled`, `reviews.template.created`, `reviews.template.retired`; clock events as in PEN-02 to PEN-04. Record types in system-seed: `review_task` (event closed, regulated true, purge false) and `review_task_template` (event retired). RS: roles (queue visibility), audit, retention, identity (only people complete; D9).

Protected attributes: due clock, completion outcome, signature link; AI never creates, completes or extends a review task (D30).

Thin screens (lazy route `reviews`, `needs('reviews.view')`): `scr-rvw-task-list` (tabs Open, Late, Done; columns record, role, due, state), `scr-rvw-task-detail` (clock card, extension, complete), `scr-rvw-template-list`.

## SME lens notes

AI lenses, not experts; no legal or compliance sign-off.

- Priya Nair [SME]: a role queue must not leak records to people outside the role and site; the list is filtered in the query, not on the screen.
- Walter Fontaine [SME]: an extension of a review due date is an audit question; the reason is required and the requester never decides it.

## Acceptance

### PEN-10-AC1: A pack creates a review task per record with a due clock (source acceptance)

- **Given** review template `test_pack.batch_review` (role "Quality reviewer", clock template `test_pack.review_3d`, 3 days) and a site in America/Chicago
- **When** a supervisor with `reviews.create` creates a task for record `batch-2027-0042` on 2027-03-01
- **Then** an open task exists in the role queue with a clock due 2027-03-04, `reviews.task.created` is audited, and holders of the role at the site are notified

### PEN-10-AC2: Open and late tasks are listable

- **Given** three tasks: A (due 2027-03-04, open), B (due 2027-02-25, open), C (done 2027-02-20)
- **When** a reviewer lists `state=open` and `state=late` on 2027-03-02
- **Then** open shows A and B, late shows B only, done shows C, and the list is filtered by role and site

### PEN-10-AC3: Extension needs a justification and another person (negative)

- **Given** task A with an extension cap of 2 days
- **When** the assignee asks for an extension with no reason, then with reason "Awaiting lab result" to 2027-03-06 and then 2027-03-09, and finally the same user approves their own request
- **Then** the first is refused 422 "A reason is required", the second is accepted when another administrator approves it, the third is refused 422 "The new due date is more than 2 days past the original", and self-approval is refused 403

### PEN-10-AC4: Per record or per batch

- **Given** a template with `batch_allowed`
- **When** a task is created with `batch_ref` "lot-77" and an item list of 12 records, and another with both a record id and a batch_ref
- **Then** the first is stored with 12 items and one clock, and the second is refused 422 "Give a record or a batch, not both"

### PEN-10-AC5: Event-created tasks are idempotent (concurrency)

- **Given** a template with `create_on_event_code` `work_order_completed` and WO-5 completed
- **When** two Worker instances process the same event
- **Then** exactly one open task exists for WO-5 (unique index) and one `reviews.task.created` row

### PEN-10-AC6: Tenant, site and role isolation with a negative control

- **Given** a task of organization A at site "South" for role "Quality reviewer", and users: B-admin of organization B, an A user with the role but only site "North", an A user at "South" without the role, and an A reviewer at "South" (negative control)
- **When** each opens the task id and the list
- **Then** the first three get 404 `not_found` and see no row or count; the reviewer sees and claims it

### PEN-10-AC7: Audit in the same transaction

- **Given** a task is completed
- **When** the transaction commits
- **Then** `reviews.task.completed` is written with outcome and the clock is satisfied in the same transaction; with a forced audit failure the task stays open

### PEN-10-AC8: Cancel needs a reason; completed tasks cannot be cancelled (negative)

- **Given** an open task and a done task
- **When** an administrator cancels the open one with no reason, then with a reason, and tries to cancel the done one
- **Then** the first is refused 422 "A reason is required", the second succeeds and closes the clock with `reviews.task.cancelled` audited, the third is refused 409 `rvw_invalid_transition`

## Deferred

The signature on completion (`signature_required`): the signed content and verify are stored in `app.record_signature` (D6, D7), created in round R2 (PEN-13 and the K3 signature rows). The R1 build stores `signature_required` and `record_signature_id` and completes unsigned tasks only for templates with `signature_required` false; a template with `signature_required` true is refused at save (422 "Signed review tasks need the record signature service") until R2 delivers it; the R2 developer enables it and adds the scenario "a task with signature_required completes only with a signature by a person (service account, rule and AI refused)". Reason: `app.signature` is bound to work orders (Addendum premise 3).

## Resolution (Run 9 R1)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 001e535 (R1a) and bb5d058 (R1b) by the QA Engineer subagent before the code; code 03f7f06 (calculation registry), bfe6c56 and c726925 (clock engine, review tasks, calculated step, PM hooks, M084-M087), 8eceb1d (screens and E2E).
- Suites: backend unit 2209/2209; structural Run 9 R1 green (AM01_AC3 included once these entries are Resolved); integration Run9 214/214, Clock|Deadline|Pm|Reminder|SiteSchedule 557/557, Checklist|Step|Grants|Provisioning|Isolation 1372/1374 then 46/46 after K569 (the remaining red is the pre-existing order-dependent R9-F1); frontend unit 1799/1799; E2E run9-r1 3/3 three times; route sweep green; clock and PM chains 22/22.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack (not live-auth-owed: no security finding resolved by static proof here). The orchestrator closes after merge.
- This entry: The signature-on-completion half is Deferred to R2 (record_signature, D6/D7; fork K563: signature_required templates are refused 422 until then).
