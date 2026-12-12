---
id: REF-30
title: "Start event and exceedance date: the clock starts from the calculation event, not the paperwork"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R3"
status: Resolved
source: "F5 file row REF-30 (S84 84.106(d), (e)(1), (f)(4); PMS-05; PMS-21); grounding G3 (REF-30); Addendum RR11, RR12"
tag: PARTIAL
decisions: ["RR7", "RR11", "RR12", "RR13"]
owner-overlap: "REF-23 (result that emits the event), REF-36 (R4: audited change of the date), REF-38 (R4: created once), REF-41 (R4: exceedance record and work order), REF-24 (candidate path)"
screens: ["Appliance clocks panel", "Exceedance record (R4) shows the date with its transaction"]
components: ["calc event payload (parameter_set_code, rule_set)", "ClockEventStarter.CalculationEventAsync", "RefrigerantReviewSubjects", "IExceedanceRecordLocator", "clocks.clock.start_refused"]
---

# REF-30 - Start event and exceedance date

## Requirement

The start of the repair chain is the **exceedance date**: by default the occurred-at date of the leak-service addition whose calculation exceeded the threshold. It is **not** the work order date, the date the paperwork arrived or the date someone noticed. The date is shown with its transaction and changes only by audited addendum (REF-36). The pack emits the start event itself because the calculation is a computed event, not a user-entered one.

Priority (F5 file): Must (Pack-1)

Source (F5 file): S84 84.106(d), (e)(1), (f)(4); PMS-05; PMS-21; SME:CL

Open question (F5 file): Some paragraphs say "the date the appliance exceeded the applicable leak rate" (f)(4); confirm it is the addition date (Q1)

## Grounding

Tag: PARTIAL. CG4 is built (computed start events); the rule-set discrimination, the review-task subject and the refusal path are new.

- `calculations.event.emitted` payload (event_name, run_id, root_run_id, occurred_at, chain_depth, subject_kind, subject_id, result, limit) feeds `ClockEventStarter.CalculationEventAsync` (`Work/ClockEventStarter.cs:200-232`); the start instant is the event's business time (`Instant(payload["occurred_at"]) ?? row.OccurredAt`, `:~165`), so a work order date can never become the start (F5-REF-30-1).
- Start key `calc:<root run>:<event>` (`CalcEventCodes.StartRef`, `CalculationContracts.cs:~310`); unique index `ux_work_order_clock_subject_start` (`M085_ClockEngineHooks.sql:62`); a recompute never makes a second clock; a restated run that no longer crosses only adds an explanation line.
- F5-REF-30-2: the two rule sets share event name `limit_exceeded`; `start_event_filter` matches payload keys, so the payload must name the rule set (RR12).
- F5-REF-30-3: the starter job (cursor) starts the clock, not the posting transaction; show "clock pending" or start inline (spec section 9, H4).
- F5-REF-30-4: a start older than the first effective template version is consumed with a log warning only (`ClockEventStarter.StartAsync` catch, `:~262-266`); a late discovery would produce no clock and no audit.
- F5-REF-30-5: no link from clock to the start transaction exists; the run stores `transaction_id` as an input (R2) and the clock keeps `SourceRunId`.

## Design

- Payload additive keys `parameter_set_code` and `rule_set` (read from the parameter set's `rule_set` parameter). Template `ref84.repair` listens to `calc.limit_exceeded` with filter `{rule_set: "84_106"}`; the same event for `82_157` starts no 84 clock.
- `RefrigerantReviewSubjects` resolves the review-task subject through `IExceedanceRecordLocator.FindAsync(org, appliance, rootRunId)`; none found raises `clocks.clock.start_refused` reason `no_record` (no exception, the event stays consumed) and, for a recompute- or catch-up-produced run, the candidate of REF-24; not-effective raises reason `not_effective` and a notification `ref_clock_start_refused`.
- The clock stores `SourceRunId`, `StartEventRef`, start local date and zone (REF-32); the exceedance date shown is the run's occurred-at converted to the stamped zone.
- Hand-off contract to R4: spec section 9 (H1 to H5).
- Permissions: the exceedance record is created by a person in the posting request (R4); the starter job only starts the clock; rules, AI, imports cannot create or alter it.
- Audit: `calculations.event.emitted`, `workorders.clock.started` as built; new `clocks.clock.start_refused`.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette (counsel lens) [SME]: a second date near the legal date invites someone to start from it; the only start is the addition date [INF].
- Walter (inspector lens) [SME]: show me the transaction behind the date in one tap [INF].
- Priya (admin lens) [SME]: if a clock could not start, I need a notice that says why; silence is the worst outcome [INF].

## Acceptance

### REF-30-AC1: the start is the addition date, not the work order date (source acceptance)
- **Given** appliance CH-2 in Alpha, rule set 84.106 set, approved limit 10, a posted addition with occurred-at 1 Mar 2027 that "exceeds"
- **When** Hannah Pruitt opens a leak work order on 9 Mar 2027 and the starter runs
- **Then** the `ref84.repair` clock has start date 1 Mar 2027 and due date 31 Mar 2027, its source run is the calculation, and the 9 Mar work order changes nothing

### REF-30-AC2: the payload names the rule set
- **Given** one appliance on the 84.106 set and one on the 82.157 set, both with exceeding additions on 1 Mar 2027 and only the 84 content loaded
- **When** the starter processes both events
- **Then** only the 84.106 appliance gets a `ref84.repair` clock; the 82.157 event starts nothing and writes no error (the template for it is not loaded); the audit payload of each event shows `rule_set` and `parameter_set_code`

### REF-30-AC3: a start that cannot be made leaves a trace
- **Given** an exceeding run for an addition dated 15 Dec 2025 (before the template effective date 2026-01-01), and another exceeding run whose exceedance record does not exist
- **When** the starter processes them
- **Then** no clock is created for either; `clocks.clock.start_refused` is written with reasons `not_effective` and `no_record`; one notification `ref_clock_start_refused` goes to the administrators; neither raises an exception that stops the job

### REF-30-AC4: a recompute never makes a second clock
- **Given** the AC1 clock and a late entry that supersedes the exceeding run with another exceeding run of the same root
- **When** the recompute completes and the starter runs again
- **Then** the start key `calc:<root>:limit_exceeded` already exists, no second clock and no second review task exist, and the clock's explanation line records the restated run

### REF-30-AC5: permission and actor (negative)
- **Given** a rule, an AI session, an import job and a technician without `refrigerant.create`
- **When** each tries to post a transaction that would emit the event, or to start a `ref84.repair` clock by hand
- **Then** the transaction attempts are refused (403 `calculation_actor_not_allowed` or 403) and no event row exists; the manual start is refused for the technician (`clocks.administer` missing) and for rule and AI; Luis Ortega with `refrigerant.create` gets 201 (NC1, NC2)

### REF-30-AC6: cross-organization isolation
- **Given** Alpha's exceeding run and a Bravo administrator
- **When** Bravo calls `GET /refrigerant/appliances/{CH-2}/clocks` and `GET /clocks/instances/{Alpha clock id}`
- **Then** both return 404 with the same body as a missing id; Bravo's own clocks list is unaffected

### REF-30-AC7: replay and concurrency
- **Given** the posting request replayed five times and the starter job running on two workers at the same moment
- **When** both finish
- **Then** one run, one event row and one clock exist; the second worker's unique-index conflict counts as done with no error and no second audit row

## Deferred

Creating the exceedance record, its work order and idempotency (REF-38, REF-41), the audited change of the date (REF-36) and the clock display with the transaction link (REF-39) are R4.
