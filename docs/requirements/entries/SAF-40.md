---
id: SAF-40
title: "Removal by someone other than the applier"
module: "Pack A Safety (SAF, Module F1)"
priority: Should
phase: run12
slice: "F1"
round: "R5"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-F1-safety-pack.md row SAF-40 (Should, Pack-2; REG 1910.147(e)(3) Exception, (i) to (iii)); open question in the row: Does Walter want a second approver?; no CG id; grounding G5.md"
tag: PARTIAL
decisions: ["Addendum S16", "S5", "S6", "S22", "S26", "S27", "SFD5"]
owner-overlap: "SAF-39, SAF-37, SAF-16 to 19 (procedure header data), PEN-10 (review task), PEN-26 (override pattern), SAF-34"
screens: ["Lockout record detail (removal by another dialog)"]
components: []
---

# SAF-40 - Removal by someone other than the applier

## Requirement

Full source text (verbatim, F1 file row SAF-40):

> **Removal by someone other than the applier.** Only where the procedure defines the documented exception, the system offers a removal-by-another flow that records: employer verification that the applier is not at the facility; the reasonable efforts made to contact the applier; and that the applier was told before resuming work at the facility. The flow needs a permitted role, notifies the supervisor and safety coordinator, and creates a review item. If the procedure has no exception procedure, the option is not offered.

Priority: Should (Pack-2). Open question in F1: "Does Walter want a second approver?" (recorded, see Design).

## Grounding

Tag: PARTIAL. REUSE: override-with-reason pattern, supervisor notice, review task, notifier. NET-NEW: the conditional flow and its three facts.

- Override pattern: `signature_slot_rule.allow_override` and `override_notice_role_id`, `record_signature.override_reason` (at least 10 characters), event `records.separation.overridden`, notification type `signature.sod_override` (`M095:111`; `docs/audit/event-catalog.md:871`).
- Review item: `app.review_task_template` and `review_task` with assignee role; `subject_kinds` includes `pack_record` (`M086:35`, `ReviewTaskService.cs`); created from an event only from the 7 allow-listed codes (`ClockEventCodes.AuditEventOf`, `ClockRun9Contracts.cs:192-201`), so the item is created by an explicit service call here.
- Notify: `INotifier.NotifyAsync(NotifyRequest(...))` (`NotificationContracts.cs:29-33`); recipients by role at a site follow `RequestNotices.UsersWithAsync` (`RequestSafetyEscalation.cs:42`).
- Escalated copies never reveal a pack record: `EscalationService.RecordAreas` has no `pack_record` (`TemplateAndEscalationServices.cs:114-122`); this round adds it (SAF-44).
- Not found by `applier`, `not at the facility`, `exception procedure` in code or seed. The procedure revision text is a document, so "the procedure defines the exception" needs a data flag on the procedure header (S6).

SAF findings: a pack cannot add `lockout.removed_by_other` as a clock start event (allow-list is code), so the review item is created explicitly.

## Design

- Offered only where the pinned procedure revision's header pack record (S6) has `removal_exception_defined` = true. `GET /lockout-records/{id}` returns `removalByOtherAvailable` per device; when false the screen shows no option and the route answers 409 `removal_exception_not_defined` ("The pinned procedure does not define removal by another person. The option is not available.").
- Route `POST /lockout-records/{id}/devices/{entryId}/remove-by-other`: permission `pack_records.edit` AND the new verb `pack_records.approve` at the site (S22: granted by the Safety Coordinator template; baseline roles unchanged). Body: `applierNotAtFacility` {verifiedBy (text, 2 to 200), verifiedAt (datetime)}, `contactEfforts` (text, 10 to 1000), `applierInformed` (choice `informed` or `before_resuming`, plus `informedAt` when informed). Missing or short facts: 422 `fields_invalid` naming each.
- One transaction: a `removal_exception` entry holds the three facts and links to the device entry; the device moves to `removed_by_other`; notices to the site's supervisors and Safety Coordinator role holders (manifest type `lockout_removed_by_other`, S26; `DedupeKey` `lockout_removed_by_other:{entryId}`); one `review_task` from the manifest template `lockout_removed_by_other_review` (subject kind `pack_record`, assignee role Safety Coordinator). When `applierInformed` is `before_resuming`, the review task stays open until a person records `informedAt` through its completion outcome.
- Second approver (open question): not built; recorded as an open question for the practitioner in the rulings register (S30). Default stands: one permitted person, with a review item and notices that an independent person can act on.
- Audit: `records.lockoutentry.removed_by_other` (data: the three facts, remover, applier). Review task creation uses the existing review task event.
- Person-only (S27): an AI, rule or system actor is refused 403 and audited.
- RS: roles (new verb), audit, isolation. Protected attributes: `removal_exception_defined` on a procedure header is changed only by a person with approve right, never by import or rules.
- Thin screen: a dialog on the device row with three fields and a plain explanation.

## SME lens notes

- Walter Fontaine [SME]: this is the one place the rule allows someone else to remove another's lock; the three facts must be required and the supervisor must hear about it at once.
- Rosalie Thibodeaux [SME]: keep it to one dialog; a long flow will push people to cut the lock off and say nothing.

## Acceptance

### SAF-40-AC1: removal by another with the three facts

- **Given** LOTO-PRESS-04 revision 3 has `removal_exception_defined` true, device L-118 applied by Ana Ruiz on 2027-03-08 07:12 local, and Dev Patel holds the Safety Coordinator template (`pack_records.approve`) at Plant 1
- **When** Dev removes L-118 at 16:40 local with verifiedBy "Plant manager L. Gray", verifiedAt 16:20, contactEfforts "Called mobile twice and left voicemail; spouse reached at 16:30, Ana is off site", applierInformed `before_resuming`
- **Then** L-118 shows `removed_by_other`, the three facts are stored, Carla Mendes and Dev are notified (`lockout_removed_by_other`), and one review task assigned to the Safety Coordinator role is open on the record

### SAF-40-AC2: option not offered without the exception (negative)

- **Given** revision 3 with `removal_exception_defined` false
- **When** Dev calls the remove-by-other route
- **Then** 409 `removal_exception_not_defined` with the message above, `removalByOtherAvailable` is false on the detail, and no row or audit is written

### SAF-40-AC3: permitted role and missing facts (negative)

- **Given** the exception is defined and Carla Mendes (Supervisor, no approve verb)
- **When** Carla calls the route, then Dev calls it with contactEfforts "tried" (5 characters)
- **Then** the first is 403 `forbidden`; the second 422 `fields_invalid` ("contactEfforts needs 10 to 1000 characters"); the device stays `applied`

### SAF-40-AC4: tenant and site isolation with negative control

- **Given** the record at Plant 1, a Bravo administrator and an Alpha user at Plant 2 who holds `pack_records.approve` there
- **When** each calls the route for L-118
- **Then** both get 404 (same body as an unknown id); negative control NC1: Dev at Plant 1 reads the record (200); NC2: Dev completes the flow of AC1 (200)

### SAF-40-AC5: audit and review item in the same transaction

- **Given** the flow of AC1 and a forced failure when the review task is created
- **When** the request runs
- **Then** nothing is stored (device stays `applied`, no notice, no event); in the passing case `records.lockoutentry.removed_by_other` and the review task exist together

### SAF-40-AC6: two people at once (concurrency)

- **Given** Ana is back and removes L-118 herself at the same moment Dev submits the flow
- **When** both requests arrive
- **Then** one wins and the other gets 409 `entry_already_removed`; exactly one removal event exists, and if Ana won no review task is created

## Deferred

- A second approver for the exception (the row's open question) is not built; an owed practitioner answer (S30).

## Resolution (Run 12 R5)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters E 7e2b048e and F 3cd4396a before R5; red tests by the QA Engineer subagent before the code 252bd748; code 55d90d44 (lockout record and procedure exchange services, data-driven close requirements, sweeps, escalation of pack records, R3 alignment, F836), 3b7194e0 (structural fixes), b4202a91 (screens); E2E de46b799; R5b defect fixes red-first 8c677edd then 8b05e6b8 (record-scoped people read F868, phone-width layout, close items by step name, review queue record label). No migration.
- Suites: unit 2603 (LockoutRulesTests 55/55); integration whole INT/Run12 786/787 at the R5 build then SAF43_AC2 expected text amended (F852) 10/10, R5bFixTests 10/10, Run12.R5* 122/122, siblings 370/370 and Run9 review 68/68; structural sweep green (Run12RoundR5Tests 30/30, LockoutRoutesCarryNotice 5/5, Run9 R6/R7 149/149 after F853); frontend 2274/2274; E2E run12-r5 3/3 + slowmo with 0 unexpected failed requests, rerun after R5b with no workarounds green (plain clicks at 320 px, handover through the screen), regressions run12-r1..r4, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
- The second approver for the exception is not built (Deferred; S30 practitioner answer owed).
