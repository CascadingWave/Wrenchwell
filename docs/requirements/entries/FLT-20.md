---
id: FLT-20
title: "Bus emergency exit and window test every 90 days, a regulated PM targeted by the bus flag"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R3"
status: Resolved
source: "F4 file row FLT-20 (F4-C); F4 open question 13; grounding G3 (FLT-20)"
tag: PARTIAL
decisions: ["Run 13 Addendum FL7", "Run 13 Addendum FL3", "Run 13 Addendum FL15", "Run 13 Addendum FL1", "Run 13 Addendum FL14", "FLD7", "PD23"]
owner-overlap: "PMS-01, PMS-03, PMS-22 (PM engine and reminders), WOM-48 (inspection record, not forked), FLT-56 (protected bus flag, R1), FLT-35 (PM completion by signed record, same mechanism), FLT-52 (R4 board)"
screens: ["Pack record detail (existing, type bus_exit_test)"]
components: []
---

# FLT-20 - Bus emergency exit and window test, every 90 days

## Requirement

**Bus emergency exit and window test, every 90 days.** A "bus" flag on the vehicle (protected attribute, FLT-56) adds a regulated PM with a hard maximum of 90 days "per source 396.3(a)(2)" (pushout windows, emergency doors, emergency door marking lights). The test record lists each of the three item groups with a result, the tester, and the date and time. The 90-day clock is counted in days, not months. Early warning and escalation follow PMS-03; calendar exclusions never move the maximum (PLN-08). Extension point: PMS-01, PMS-03, WOM-48. **Acceptance:** Given a bus whose last test was 85 days ago, when the early-warning lead time has passed, then the bus appears on the compliance board (FLT-52) as due; and a record missing any of the three item groups is refused.

Priority (F4 file): Must (Pack-1) for vehicles flagged bus

Source (F4 file): REG [V] 396.3(a)(2), (b)(4); CORE PMS-03, WOM-48; SME:TB, MD

Open question (F4 file): Does "every 90 days" restart at an early test? (practitioner; PMS-12 open question)

## Grounding

Tag: PARTIAL. REUSE: the regulated PM with a day-unit hard maximum, reminders, the pack record and required-at-certify mechanism. NET-NEW: a PM target by flag, PM completion by a signed pack record, the `bus_exit_test` record type.

- Day-unit hard maximum: `hard_max_unit IN ('days','weeks','months','years')` (`M047_PmCore.sql:92`); `ck_pm_schedule_regulated` requires value, unit, citation, interval effective date (`:138-139`); fixed schedule, no auto-suspend for regulated PMs (`Scheduling/PmGenerator.cs:182-189`); hard maximum is last completion plus value in the unit, days via AddDays: `PmCalendar.LatestAllowed` (`Scheduling.Contracts/PmCalendar.cs:68-73`, `Add` `:236-243`).
- Reminders: early warning and overdue notice `Scheduling/ReminderService.cs:32,166-181` (PMS-22).
- Pack provisioning of a PM at switch-on: `PackPmDefinitions.cs:21,87-135`; the start anchor is the switch-on date (`new CalendarTrigger(every, unit, "fixed", today)` `:~104`).
- A PM targets only asset, asset_class or location: `PmTargetTypes.All` (`PmContracts.cs:34-39`); the flag handler `flag_definitions` (`Assets/PackContentHandlers.cs:16`). Precedent for a widened target list: `checklist_template_attachment.target_kind` gained `pack_flag` (`M100_...sql:161-166`).
- Pack record: record types, layouts with `required` and required-at-certify (`PackManifestValidation.cs:383`; `certify_incomplete` `InspectionR12Contracts.cs:25`).

F4- findings:
- F4-FLT-20a: F4 says "early warning follows PMS-03"; early warning and escalation is PMS-22 (`ReminderService`).
- F4-FLT-20b: F4 lists WOM-48 as the test record; the core `inspection_record` has one result per record, so the three item groups cannot be three results there. The test is a pack record with three result fields (WOM-48 not forked, Safety S13 pattern).
- F4-FLT-20c (G3 reading corrected): G3 states that after an early test the fixed due stays "earlier than the maximum". With the default early rule `from_previous_due` the next fixed due moves to previous due plus 90 days, which is later than the new maximum (completion plus 90 days); the effective due shown is the earlier of the two (`Snapshot(NextDue, LatestAllowed, EffectiveDue)` `PmProgress.cs:18`). The Developer confirms the effective-due arithmetic against `PmProgress.cs:44`; the acceptance below asserts the hard maximum only.

## Design

- Pack data: flag definition `bus` (protected, changed only through the FLT-56 approval path built in R1: person-only guard on UpdateAsset, import, bulk and rule paths, actor kind audited); a `pm_definitions` item for class `vehicle` targeting flag `bus`: kind `inspection_periodic`, regulated, fixed schedule, interval 90 days, hard maximum 90 `days`, `hard_max_action` `block`, citation as data (`396.3(a)(2)`, marked `unverified` until the FLT-09 gate closes), `early_completion_rule` `from_previous_due` (working default; practitioner question stays open), `completion_sources: [{record_type: bus_exit_test, performed_field: occurred_at}]`. Checklist template: none (the record is the evidence).
- Additive core (new migrations, numbers assigned at build): `app.pm_target.target_type` CHECK gains `pack_flag` plus column `pack_flag_code text null` (required exactly when target type is `pack_flag`); the PM generator treats a flag target as "every non-retired asset carrying that flag" and, when a flag is set later, creates the instance at the next generation pass. Clearing the flag stops new cycles only; an open cycle stays until completed or cancelled by a person with a reason (regulated PMs are never auto-suspended). A new column `completion_sources jsonb null` on the PM schedule row (`app.pm_schedule`, M047 family) holds the record-type completion rule defined in FLT-35 (shared mechanism; the PM completes on the signed record with performed date taken from the named field, site-local).
- Record type `bus_exit_test` (pack record, regulated, simple signature): layout v1 fields `occurred_at` (datetime, required), `tester` (user_ref, required, the slot signer), `result_pushout_windows`, `result_emergency_doors`, `result_door_marking_lights` (choice pass | fail | not_fitted, each required at certify), `note` (text), identification snapshot fields (FLT-16, R1). `lock_on_signing: true`, `slot_signers {1: tester}`, slot rule 1 meaning `performed`. A `fail` result is recorded and signed; the corrective work order is created before signing through `POST /pack-records/{id}/corrective-work-orders` (existing; refused on a locked record, 409 `record_sealed`). Whether a test with a failed group still restarts the 90-day clock is a practitioner question; the working default completes the PM on the signed test and relies on the corrective order.
- Endpoints (all existing): `POST /pack-records` (`pack_records.create`), `PATCH` (`pack_records.edit`), `POST /pack-records/{id}/sign` (`pack_records.sign`), `GET /assets/{id}` PM state (`scheduling.view`). Worker: the existing PM generation and reminder jobs (no new job).
- Audit (same transaction): new `scheduling.pm.flag_target_applied` (instance created for a flag-matched asset), `scheduling.pm.completed_by_record` (shared with FLT-35); reused `records.packrecord.created`, `records.packsignature.signed`, `records.packrecord.locked`, `records.packrecord.closed`. Retention: record type `bus_exit_test`, 12 months from `occurred_at` (slot 1) and 6 months after disposal (slot 2) per FLT-21, citation `396.3(b)(4)`.
- RS (roles, audit, retention): the bus flag is a protected attribute; the PM maximum and its citation are protected data changed only through the approval path.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Marcus Delacroix [SME]: a day count is not a month count; the 90 days must not drift when a shutdown week moves the schedule, and the early-test question needs the practitioner, not a guess [INF].
- Terrence Boudreaux [SME]: three item groups, one result each, the tester and the time; a bus test that can be signed with a group blank is the gap an auditor reads first.

## Acceptance

### FLT-20-AC1: a bus tested 85 days ago shows as due after the lead time (source acceptance)
- **Given** bus BUS-12 (flag `bus`, Depot North, America/Chicago), last signed test with `occurred_at` 2027-01-05, hard maximum 2027-04-05 (90 days), reminder lead time 14 days
- **When** the PMS-22 job runs on 2027-03-31 (85 days after the test)
- **Then** the PM instance reads due soon with hard maximum 2027-04-05, the early-warning notice was sent from 2027-03-22, and the FLT-52 board (R4) reads this instance as due

### FLT-20-AC2: a test missing an item group is refused
- **Given** a `bus_exit_test` record for BUS-12 with `result_door_marking_lights` empty
- **When** the tester signs it
- **Then** the answer is 422 `certify_incomplete` naming `result_door_marking_lights`, the record stays open, and the PM instance is unchanged

### FLT-20-AC3: the 90 days are counted in days and calendar exclusions never move the maximum
- **Given** a test signed with `occurred_at` 2027-04-02 and a shutdown week 2027-06-28 to 2027-07-02 in the site calendar
- **When** the PM completes and a planner drags the next test to 2027-07-02 on the schedule board
- **Then** the hard maximum is 2027-07-01 (2027-04-02 plus 90 days, not three months), the shutdown week did not move it, and the drag is refused by the existing hard-maximum refusal because `hard_max_action` is `block`

### FLT-20-AC4: the flag adds the PM, the protected flag cannot be set by import
- **Given** vehicle SCH-7 without the flag and a CSV import row that sets `bus` on SCH-7
- **When** the import runs, then an administrator sets the flag through the approval path on 2027-05-10 and the generation pass runs
- **Then** the import row is refused with actor kind import and one `records.regulatedaction.refused`-style row; after approval an instance exists with hard maximum 2027-08-08 (activation plus 90 days) and one `scheduling.pm.flag_target_applied` row; a vehicle without the flag gets no instance

### FLT-20-AC5: isolation with negative control
- **Given** Alpha's BUS-12 test records, a user of organization Bravo and an Alpha user outside Depot North
- **When** each opens the record and the PM instance
- **Then** both get 404 with the same body as an unknown id; negative control NC1 (in-scope Alpha user reads the record) and NC2 (Alpha tester signs, 200)

### FLT-20-AC6: audit and idempotent completion
- **Given** a signed test whose completion event is replayed by a retried job
- **When** the PM completion runs twice for the same record id
- **Then** the cycle completes once, one `scheduling.pm.completed_by_record` row exists from the signing transaction, and a forced audit-writer failure rolls back the signature and the completion together

## Deferred

None. The compliance board row is FLT-52 (R4); this entry ships the PM and the record the board reads.
