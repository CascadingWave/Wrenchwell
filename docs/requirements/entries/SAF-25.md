---
id: SAF-25
title: "Annual clock per procedure"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
phase: run12
slice: "F1"
round: "R3"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-25 (Must, Pack-1); core PMS-01, 02, 03, 14, 21, 22, PLN-08, PLN-09, PD1, PD23"
tag: PARTIAL
decisions: ["Addendum S1", "Addendum S11", "Addendum S23", "Addendum S26", "Addendum S27", "Addendum S30", "SFD1"]
owner-overlap: "PEN-01 clock rule types, PEN-10 review task, PEN-11 whichever-first, SAF-14 pack data (R1), SAF-26, SAF-33, SAF-68, PMS-22 reminders"
screens: []
components: []
---

# SAF-25 - Annual clock per procedure

## Requirement

Full source text of the row: "**Annual clock per procedure.** Each approved procedure gets a periodic-inspection due date, set as a **regulated PM** with the pack interval "at least annually" and a **hard maximum of 12 calendar months** after the last completed inspection (annual = 12 months, PLN-09, PD23). Fixed schedule only (PMS-02). The PM carries the source citation and effective date (PMS-01, SAF-14). Early warnings and overdue escalation run through PMS-22. Calendar exclusions and board moves never move the maximum (PMS-03, PLN-08). The PM is exempt from auto-suspend when an asset goes out of service (PD1, PMS-14). A new procedure's first inspection is due within 12 months of its first approval (to confirm). Extension point: PMS-01, PMS-02, PMS-03, PMS-14, PMS-22. **Acceptance:** Given an inspection completed on 2026-03-31, when the date is 2027-03-31 and none is recorded, then the procedure is overdue and escalates."

Priority cell: Must (Pack-1). Source cell: REG [V] 1910.147(c)(6)(i); OSHA directive paragraph 5.a; CORE PMS-03, PMS-21, PLN-09, PD1, PD23; SME:WF, MD. Open question cell: Does "annually" mean 12 calendar months or the calendar year? (counsel)

## Grounding

Tag: PARTIAL. REUSE: regulated hard-maximum engine (months, citation, effective date, fixed-only, no auto-suspend, escalation). NET-NEW: a per-procedure subject (a procedure is not an asset), creation of the first clock on first approval, a successor clock after each certified inspection, and a compliance-report join that can see a non-work-order clock.

Evidence (G4, read from main 7d977bc7):
- A PM targets only asset, asset_class or location (`MIG/M047_PmCore.sql:383-385`), so a procedure cannot be a PM subject; a review task may name `pack_record` (`MIG/M086_ReviewTasks.sql:71`) and its due clock is a `clock_template` (`M046_ClocksTimeZonesPermissions.sql`: `regulated`, months, citation, `warn_lead_days`, `escalation_role_id`, `extension_max_count`). Clock subject kinds today: `work_order, calc_run, review_task, asset, location` (`M085_ClockEngineHooks.sql:29`).
- 12 calendar months after the last completion: `PmCalendar.LatestAllowed` (`PmCalendar.cs:68-73`), month math `SiteDateMath.AddMonths` (`:240`); first period counts from activation.
- Fixed schedule is a rule default `regulated_floating_allowed=false` (`PmScheduleSupport.cs:122,144`; seed `system-seed.json:523`), not a hard constraint.
- No auto-suspend for regulated: `PmGenerator.cs:182`; breach record `PmGenerator.cs:286`; overdue regulated notice to `scheduling.approve` holders `ReminderService.cs:166-181`.
- RPT-15 "Clock breaches" INNER JOINs `app.work_order` (`ComplianceReports.cs:140`).
- Allow-list has 7 event codes (`PmR4Contracts.cs:95-110`); none for a document revision approval.

SAF findings carried for this row (G4 SPEC-ACCURACY):
- F1 "PMS-02 fixed schedule only" is a rule default, not a constraint. The pack clock template ships fixed and the rule value is read-only for this template.
- `hard_max_action` can be set to warn; the pack ships it as block (default) so the maximum is not soft.
- RPT-15 will never show a procedure clock until the query is widened (done by SAF-33, same round).
- The "first approval" trigger has no event code; addendum S11 adds `document.revision.approved`.
- Added by this writer: `review_task.subject_kind` already allows `pack_record` (M086:71), so the CHECK widening named in S11 and section 5 of the addendum is needed only on `work_order_clock.subject_kind` (add `pack_record`, and `permit` for R2). The clock itself hangs from the review task.

## Design

Subject and clock (S11). The procedure header pack record (S6, built in R1) is the subject of a review task; the review task owns the due clock.
- Manifest keys used (added once by R1 under S1): `clock_templates`, `review_task_templates`, `notification_types`. This row ships content only.
- Clock template `safety.proc_inspection`: regulated true; unit months; value 12; hard maximum 12 calendar months from the last completed inspection date; `hard_max_action` block; fixed schedule; auto-suspend off (not applicable to a pack record subject); `extension_max_count` 0; `warn_lead_days` [60, 30, 7]; `escalation_role_id` = the Safety Coordinator role template (S22), falling back to `scheduling.approve` holders (as ReminderService does); source citation 29 CFR 1910.147(c)(6)(i) and effective date from pack data, marked "customer to confirm" (S30 open question 1: "annually" means 12 calendar months as the working default, PD23). The manifest branch refuses a regulated clock template with no hard maximum, no citation or no effective date.
- Review task template `safety.proc_inspection_first`: subject_kinds ['pack_record']; `create_on_event_code` = `document.revision.approved`; create only when the procedure has no review task of this template yet (first approval only); clock_template_code `safety.proc_inspection`; clock start = approval timestamp (site-local date); first due = approval date + 12 calendar months.
- Successor clock: when the certified inspection (SAF-32) completes the open review task, the service creates the next review task of the same template with due = inspection date (the record's `occurred_at`, site-local date) + 12 calendar months. Additive column `review_task_template.renews_on_complete boolean default false` in a new migration (number assigned at build); dropped from the migration if PEN-10 already creates successors. Early completion pulls the due date earlier (the hard maximum counts from the last completed inspection, PmCalendar); it never pushes it later.
- Allow-list: add event code `document.revision.approved` to `ClockEventCodes` and `PmEventCodes` (`AuditEventOf` maps it to the audit event the revision approval signature writes, S6). Codes `lockout.record.opened` and `work_order.pinned` are added in SAF-26. Structural test PEN07 (one dictionary line each) is extended.
- Board moves and calendar exclusions: the review task is not a board item; PLN-08 holds because the clock is not editable by a planner. A user with `scheduling.approve` can change the due date only through a regulated proposal (PEN-11); the maximum cannot be extended (`extension_max_count` 0).
- Escalation: warn leads and the overdue notice use the existing reminder log (PMS-22); notification type `safety.inspection_due` and `safety.inspection_overdue` come from the manifest (S26). No egress.
- Endpoints: no new route. Review tasks are read by `GET /reviews/tasks` (permission `reviews.view`, existing); the register is SAF-33.
- Audit (same transaction): `records.inspectionclock.started` (first approval), `records.inspectionclock.renewed` (successor created); breach and overdue rows reuse existing events. Retention: review tasks and clocks follow their existing record types; no new type.
- Protected attributes: none added. Refusals (S27): a rule, import or AI actor cannot create, change or complete the clock or the review task of a regulated subject; refusal named and audited with actor_kind (SAF-71).
- RS: retention (the loader path), audit; the clock values are regulated pack data, changed only by a pack content version.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Marcus Delacroix [SME]: twelve-month maximums will cluster when every procedure was first approved in one month; the clock must never be moved by a board move, and early completion must pull the next date earlier, not later.
- Walter Fontaine [SME]: the product reminds and records; the wording on the screen and in the notice is "inspection due", never "compliant". The citation travels with the clock so an auditor sees the basis.

## Acceptance

### SAF-25-AC1: first approval starts the first clock
- **Given** organization Alpha with the Safety pack on from 2026-01-05, site Plant 1 (America/Chicago), and procedure "ECP-014 Press 4 energy control" whose revision 1 is approved by Dana Okafor on 2026-03-02 at 10:15 local
- **When** the approval signature is written
- **Then** exactly one review task exists on the ECP-014 header record with a regulated clock, template `safety.proc_inspection`, hard maximum 12 months, due 2027-03-02, citation shown, and `records.inspectionclock.started` was written in the same transaction; approving revision 2 on 2026-08-20 creates no second task

### SAF-25-AC2: the source acceptance, overdue and escalates
- **Given** the certified inspection of ECP-014 dated 2026-03-31 (SAF-32), whose certification created the successor task due 2027-03-31
- **When** the site-local date reaches the end of 2027-03-31 with no certified inspection recorded (status turns overdue at 2027-04-01 00:00 America/Chicago)
- **Then** the clock reads overdue, the overdue notice goes to the Safety Coordinator role and to `scheduling.approve` holders, the breach is recorded once, and the procedure shows "overdue" in the register (SAF-33). Note for the Developer: the source text says "when the date is 2027-03-31"; the engine treats the anniversary date as the last allowed day (`PmCalendar.LatestAllowed`), so the test pins overdue at the first instant after it and the discrepancy is recorded as an open point

### SAF-25-AC3: maximum cannot move (negative)
- **Given** the open task due 2027-03-31 and a planner with `planning.edit` at Plant 1
- **When** the planner drags the procedure to a board date of 2027-05-10, a user with `scheduling.approve` asks for an extension of 30 days, and a rule with action `set_field` targets the due date
- **Then** the board move is refused because the item is not a board item, the extension is refused by the clock engine (`extension_max_count` 0), the rule is refused with `actor_kind` rule and the refusal is audited; the due date stays 2027-03-31
- And a pack content load that ships a regulated clock template with no hard maximum is refused with 422 `clock_template_invalid`, "A regulated clock needs a hard maximum, a citation and an effective date.", and nothing is registered

### SAF-25-AC4: isolation with a negative control
- **Given** the open task of ECP-014 in Alpha, an administrator of organization Bravo, and an Alpha user whose sites do not include Plant 1
- **When** each calls `GET /reviews/tasks/{id}` for the task
- **Then** both get 404 with the same body as an unknown id and see no row or count; negative control NC1 reads it as an Alpha Plant 1 user with `reviews.view` (200), proving the 404 comes from the guard

### SAF-25-AC5: audit and idempotency (concurrency)
- **Given** the approval event for ECP-014 revision 1 delivered twice by the event dispatcher within one second, and a second case where the audit writer is forced to fail
- **When** the review task creator handles both deliveries
- **Then** one review task and one `records.inspectionclock.started` row exist (the second delivery is a no-op), and in the failing case no review task exists (the audit failure rolled the change back)

## Resolution (Run 12 R3)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters 6af8abc2 and 6ddf89b7 before R3; schema f5bfa931 (M122) and M123 in e43952f7; red tests by the QA Engineer subagent before the code 07bd87d3 and 6e4ad124; code e43952f7 (inspection engine), 082b0023 (marker guard, KPI version as a person-approved draft F743, release notes), daeea342 (screens); E2E run12-r3.
- Suites: unit 2481; integration Run12.R3* 69/69, whole INT/Run12 464/465 at the R3 checkpoint then SAF33_AC2 green after F740, Run9/Run6 regression 557/557, KPI/reporting 744/744 and 83/83 on the final calculator; structural sweep of every class scanning the touched files green; frontend 2192/2192; E2E run12-r3 3/3 + slowmo, run12-r1, run12-r2, run3-r4b, route-sweep-r6 green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Overdue at the first instant after the anniversary date (S40). The orchestrator closes after merge.
