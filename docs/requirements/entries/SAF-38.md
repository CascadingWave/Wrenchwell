---
id: SAF-38
title: "Verification step and ordered steps"
module: "Pack A Safety (SAF, Module F1)"
priority: Should
phase: run12
slice: "F1"
round: "R5"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-F1-safety-pack.md row SAF-38 (Should, Pack-2; REG 1910.147(d)(1) to (d)(6), (d)(5)(ii); CORE WOM-27); no CG id; grounding G5.md"
tag: PARTIAL
decisions: ["Addendum S16", "S5", "S27", "SFD5", "D4", "D6"]
owner-overlap: "SAF-37, SAF-39, WOM-27 (skipped steps), PEN-47 (timed entries), SAF-35"
screens: ["Lockout record detail (steps panel)", "Skipped steps (supervisor view, records/lockout/skipped)"]
components: []
---

# SAF-38 - Verification step and ordered steps

## Requirement

Full source text (verbatim, F1 file row SAF-38):

> **Verification step.** The lockout record has the steps in the order the rule lists them: knowledge of energy type and hazard; shutdown; isolation; device application; stored energy relieved; **verification of isolation by the authorized employee, recorded with method and time before work starts**. Where stored energy can build up again, the record shows "verification continues" until work ends or the possibility ends. Steps are checked in order but the record never blocks the technician from working; a skipped step is recorded as skipped with a reason and shows on the supervisor view.

Priority: Should (Pack-2). Open question in F1: none.

## Grounding

Tag: PARTIAL. REUSE: the skipped-with-reason model of the checklist step, the notifier, the entry table (S5). NET-NEW: ordered step entries on the lockout record, a datetime for "verified at", the "verification continues" state, the supervisor skipped-steps read.

- Work order steps carry a result `skipped` and its reason (`M037` header lines 28-37; `WorkOrderStepService.cs:122` `step.SkipReason`); this is the WOM-27 behavior the row cites. It belongs to `work_order_step`, not to a pack record.
- Slot order is a BLOCK: `foreach (var earlier in rules.Where(r => r.SlotNo < slotNo && r.Required))` (`RecordSigning.cs:235`); a skip carries no reason. So the steps cannot be signature slots; they are entries (S16: "steps in order but never blocking").
- Pack field kinds have only `date` (`PackRecordSupport.cs:234`); S5a adds `datetime`, and the entry data uses it for "verified at".
- "Verification continues": `app.timed_entry_plan` and `record_timed_entry` on a work order or pack record (`M100:351-460`, `timed_entry_missed` seed `system-seed.json:137`) exist for a repeated check; this row only needs the state, not the reminder.
- Not found by `skipped` in any supervisor list; only the per-order step list exists.

SAF findings: (1) F1 "CORE WOM-27 (skipped steps recorded)" is true for checklist steps and false for pack record slots (finding 7); (2) a "method and time" verification needs a datetime (S5a).

## Design

- Entries of kind `step` on the `lockout_record` (spec section 2.2). Step codes in the type's data, in rule order: `energy_hazard_knowledge`, `shutdown`, `isolation`, `device_application`, `stored_energy_relieved`, `verification_of_isolation`, and the conditional `verification_continues`. Each step entry holds `code`, `status` (`done` or `skipped`; `open` only for `verification_continues`), `reason` (required for `skipped`, 3 to 500 characters), `out_of_order` (computed: an earlier code has no row), actor, `occurred_at`.
- `verification_of_isolation` requires data `method` (choice `try_start`, `test_instrument`, `other` with `method_note`) and `verified_at` (datetime, not in the future, not before the record opened).
- `verification_continues`: recorded as `open` when the authorized employee marks that stored energy can build up again; moved once to `done` (reason `work_ended` or `hazard_ended`). The record cannot close while it is `open` (close guard, spec section 3); the work is never stopped.
- Never blocking: recording a step out of order is accepted and flagged `out_of_order`; the work order, its start and its close are untouched (D4). Only closing the lockout record checks that every step row is `done` or `skipped` with a reason.
- Several rows for one code are allowed (append-only): the latest by sequence is current, so a skipped step can later be recorded done without erasing the skip.
- Endpoint: `POST /lockout-records/{id}/steps` (area `pack_records`, verb edit); `GET /lockout-records/skipped-steps?siteId=&from=&to=` (view, site scoped, hidden-type rule applied) returns skipped steps with reason, record, work order, actor.
- Audit: `records.lockoutentry.step_done`, `records.lockoutentry.step_skipped` (same transaction, carry `out_of_order`).
- Thin screens: steps panel on the lockout detail (one tap per step, a reason box for skip); a supervisor list `records/lockout/skipped` on the existing list pattern.
- Retention record type: entries follow `lockout_record`. Protected attributes: none; person-only (S27).
- RS: audit, isolation (RLS, 404 across org and site).

## SME lens notes

- Walter Fontaine [SME]: verification of isolation is the step an inspector reads first; method and time must be on the record, and a skip must carry the reason.
- Rosalie Thibodeaux [SME]: the record must never be a gate; flag it and move on.

## Acceptance

### SAF-38-AC1: verification recorded with method and time

- **Given** lockout record LR-0007 on WO-1042 (Plant 1, America/Chicago), steps `shutdown`, `isolation`, `device_application` done by Ana Ruiz
- **When** Ana records `verification_of_isolation` with method `try_start` at 2027-03-08 07:25 local
- **Then** the step entry is stored with `verified_at` 2027-03-08T13:25:00Z, method `try_start`, actor Ana, status `done`, `out_of_order` false

### SAF-38-AC2: skipped step needs a reason, never blocks (negative)

- **Given** the same record
- **When** Ana skips `stored_energy_relieved` first with no reason, then with reason "Pneumatic line vented at source by Ben Okafor"
- **Then** the first is 422 `skip_reason_required` ("Enter a reason for skipping this step (3 to 500 characters).") and nothing is written; the second is saved as `skipped`, appears on the supervisor skipped-steps view, and the work order status is unchanged

### SAF-38-AC3: out of order is flagged, not refused

- **Given** a record with no `shutdown` row
- **When** Ana records `verification_of_isolation` before `shutdown`
- **Then** the entry is saved with `out_of_order` true, `records.lockoutentry.step_done` carries it, and the supervisor view lists it

### SAF-38-AC4: verification continues until work ends

- **Given** an open `verification_continues` entry started 2027-03-08 07:30 local
- **When** a user tries to close the record, then Ana ends it with reason `work_ended` at 11:45 local and the record is closed
- **Then** the first close is 409 `close_requirements_open` listing "verification_continues", the second succeeds, and the work order was never blocked

### SAF-38-AC5: tenant and site isolation with negative control

- **Given** LR-0007 at Plant 1, an administrator of Bravo, and an Alpha user at Plant 2 only
- **When** each calls the steps route and the skipped-steps list
- **Then** both get 404 on the record and see no skipped step from Plant 1 in the list; negative control NC1: Carla Mendes (Plant 1) sees the skipped step (200), NC2: Ana records a step (201)

### SAF-38-AC6: audit in the same transaction

- **Given** a step request and a forced audit writer failure
- **When** the request runs
- **Then** no entry row exists; in the passing case exactly one `records.lockoutentry.step_skipped` row exists with the reason

## Deferred

- None for this row. The supervisor view is a read over entries; no extra reminder timer is built for "verification continues" (the timed entry plan of PEN-47 can be attached by an administrator later).

## Resolution (Run 12 R5)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters E 7e2b048e and F 3cd4396a before R5; red tests by the QA Engineer subagent before the code 252bd748; code 55d90d44 (lockout record and procedure exchange services, data-driven close requirements, sweeps, escalation of pack records, R3 alignment, F836), 3b7194e0 (structural fixes), b4202a91 (screens); E2E de46b799; R5b defect fixes red-first 8c677edd then 8b05e6b8 (record-scoped people read F868, phone-width layout, close items by step name, review queue record label). No migration.
- Suites: unit 2603 (LockoutRulesTests 55/55); integration whole INT/Run12 786/787 at the R5 build then SAF43_AC2 expected text amended (F852) 10/10, R5bFixTests 10/10, Run12.R5* 122/122, siblings 370/370 and Run9 review 68/68; structural sweep green (Run12RoundR5Tests 30/30, LockoutRoutesCarryNotice 5/5, Run9 R6/R7 149/149 after F853); frontend 2274/2274; E2E run12-r5 3/3 + slowmo with 0 unexpected failed requests, rerun after R5b with no workarounds green (plain clicks at 320 px, handover through the screen), regressions run12-r1..r4, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
- Spec-accuracy annotation (F838, SAF-R12-57): AC1 lists the done steps; the out-of-order flag is evaluated against the shipped step sequence shutdown, isolation, device_application, verification_of_isolation, taken as layout data. The AC as written is met.
