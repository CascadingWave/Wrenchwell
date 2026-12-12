---
id: PEN-07
title: "Calculation results as events and as checklist values"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: run9
slice: "K"
round: "R1"
status: Resolved
source: "Grounding K1 PEN-07; Module K PEN-07; CG-04; F5 CG4; F2 CG3; REF-30; FDA-27"
tag: PARTIAL
decisions: ["D2", "D3", "D4", "D28", "D29", "D30", "D31", "PK1"]
owner-overlap: "PMS-05 event trigger (PM sweep and allow-list), PMS-21 deadline clock, PEN-01 start_event_code, PEN-06 runs, PEN-09 idempotency and occurred-at, checklist steps (M037), Automation trigger events (no calculation path), AM-03"
screens: ["scr-clk-template-form (existing, start event field)", "checklist template step editor (existing, new step type calculated)", "checklist execution step (existing, read-only calculated value)"]
components: []
---

# PEN-07 - Calculation results as events and as checklist values

## Requirement

Full source text: "**Calculation results as events and as checklist values.** A calculation result can **emit a named event** to the event trigger (PMS-05), carrying the run it came from, so a clock can start from \"the rate exceeded the limit\". A checklist step can be a **calculated step** that shows a read-only result and a pass or fail against stored limits (tolerance, difference from a reference). **Acceptance:** a result above the limit starts the linked clock with the run linked from the clock; a calibration step shows \"fail\" when the reading is outside the stored tolerance"

## Grounding

- Tag: PARTIAL. REUSE: numeric checklist steps with min and max tolerance and the out-of-tolerance flag; the PM event allow-list and cursor sweep that read audit events; the stored `clock_template.start_event_code`; idempotent clock start. NET-NEW: calculation events, the event-to-clock listener (`ClockEventStarter`), the calculated step type.
- Number steps: `checklist_template_step.unit_id, min_value, max_value, meter_id` (M037:229-231), `ck_checklist_template_step_number_fields` (M037:254), instance step `out_of_tolerance` (M037:502), inspection reading `in_tolerance` (M037:757-761). Step types: `IN ('check','number','text','photo','signature','pick_list')` in three CHECKs (M037:221,446,753).
- PM event side: `PmEventCodes` five codes (`PmR4Contracts.cs:93-111`), sweep `PmGeneratorR4.EventsAsync` (:112-150), cursor `pm_source_cursor` (M049:247-250), cycle key `"e:" + row.Id` (:158); automation side `AutomationTriggerEvents.cs:17-33`.
- `StartEventCode` appears only in `Data/HandWritten/Run4Clocks.cs:26` and the template create path; nothing starts a clock from it.
- Idempotent replay of a clock start: `DeadlineClocks.cs:59-61` (E15) and `ux_work_order_clock_deadline_start` (M046:368).
- SAF-K1-17: PMS-05 core text says an event starts a PM or a deadline clock; as built it starts only PMs. Resolution: built here (`ClockEventStarter`).
- SAF-K1-18: a deadline clock must belong to a work order (`work_order_id NOT NULL`). Resolution: D4 subject generalization (below).
- SAF-K1-19: tolerances are `numeric` without scale; NUMBER steps already fail outside tolerance; only the calculated value is new. Resolution: calculated results are strings with a declared scale and compared as decimals.
- SAF-K1-20: the PM sweep orders by audit `occurred_at`, which is server time; a calculation event must be written in the same transaction as its run. Resolution: both rows are written in one transaction; the event payload carries the run's business `occurred_at`.

## Design

D4 clock subject generalization (relaxing only, disclosed; clock-engine migration):
- `app.work_order_clock.work_order_id` becomes nullable; add `subject_kind text NOT NULL DEFAULT 'work_order'` and `subject_id uuid NULL`. CHECK: `num_nonnulls(work_order_id, subject_id) = 1` and `(subject_kind = 'work_order') = (work_order_id IS NOT NULL)`. `subject_kind IN ('work_order','calc_run','review_task','asset','location')` (later rounds widen by drop and re-add). Add `source_run_id uuid NULL` (composite FK to `app.calc_run`), `late_entry boolean NOT NULL DEFAULT false` (set when `started_at` precedes `created_at` by more than rule `clocks.engine.late_entry_minutes`, default 5; SAF-K1-24). A second unique index `ux_work_order_clock_subject_start (org_id, subject_kind, subject_id, clock_template_id, start_event_ref, link_index)` where `subject_id IS NOT NULL` keeps idempotency for subject clocks. Child tables that key by work order (extension, correction, pause) are relaxed alike where they carry `work_order_id` (recorded as a build fork).
- Existing rows keep `subject_kind = 'work_order'` and their work order; nothing is rewritten.

Calculation events: a calculation descriptor declares emitted events (event name, result, comparison, limit parameter). When a stored run satisfies one, the runner writes `calculations.event.emitted` in the same transaction as `calculations.run.completed`, payload `{event_name, run_id, root_run_id, calculation, version, result, limit, occurred_at, chain_depth}`.

Event consumer `ClockEventStarter` (Worker job, registered in `OrganizationJobs.cs`; pattern of `PmGeneratorR4.EventsAsync`):
- Table `app.clock_event_cursor` (org_id, id, source, last_occurred_at, last_audit_id; operational scratch, listed in `table-registration.md` exemptions).
- Allow-list `ClockEventCodes` in `Wrenchwell.Modules.Work.Contracts`: code to audit action, subject resolution (entity type and id of the audit row) and the payload key for business time. Initial entries are the five PM codes plus `asset_checked_out` plus `calc.<event_name>` (maps to `calculations.event.emitted` and a payload `event_name` match); a structural test asserts the shared codes agree with `PmEventCodes` (one owner per fact).
- Templates: `clock_template.start_event_code` is now read; `start_event_filter jsonb NULL` (payload equality) is added. For each audit row after the cursor whose action matches, the job calls `DeadlineClocks.StartAsync` with `StartAt` = business `occurred_at` (payload, else the audit time), `StartEventRef` = `'ev:' + auditId`, or for calculation events `'calc:' + rootRunId + ':' + eventName`, subject = the audit row's entity (a work order stays a work order clock; a calculation event makes a `calc_run` subject clock whose subject is the root run) and `source_run_id` = the run. A replay of the same event returns the existing clock (E15 and the unique indexes). Template column `repeat_event_policy IN ('earliest_wins','each_event')` (default `earliest_wins`): with `earliest_wins`, a later event for the same subject and template while a clock is open starts nothing; an earlier-occurring event corrects the open clock's start through the existing `CorrectAsync` path (PEN-09).
- Loop guard (SAF-K1-36): consumers refuse an event whose `chain_depth` exceeds rule `calculations.engine.event_chain_max_depth` (default 3) and write `clocks.event.refused`; a clock started by an event gives work orders and runs created from it `chain_depth + 1`; rows written by the clock starter or the PM worker are skipped as the PM sweep skips its own (name-suffix guard).

Calculated checklist step (checklist module; additive migration for the step columns):
- `step_type` CHECKs (the three, drop and re-add under the same names) gain `'calculated'`; template step columns `calculation_name`, `calculation_version`, `parameter_set_code`, `input_map jsonb` (calculation input name to `step:<code>` of the same checklist, or a constant), `result_name`, `pass_result_name`; instance step `calculation_run_id uuid NULL`.
- When all mapped source steps have values, the server runs the calculation through `ICalculationRunner` (Calculations.Contracts) as the person who entered the last value, stores the run, copies the result to the step (read-only), sets `out_of_tolerance` from the pass result, and raises the existing `checklists.step.recorded` and, on fail, `checklists.step.failed`. A technician cannot type a value into a calculated step (422 `step_value_read_only`). Limits come from the parameter set, not the template (no literal limit in code).

API: no new route for the event path; checklist step endpoints unchanged in shape (the calculated step appears with `value`, `pass`, `calculation_run_id`); `GET /clocks/instances?source_run_id=` (`clocks.view`) lists the clock linked from a run.

Audit and retention: `calculations.event.emitted`, `clocks.event.refused`, existing `workorders.clock.started`, `checklists.step.recorded`, `checklists.step.failed`. Record type for the cursor: exemption (operational scratch). RS: audit.

Protected attributes: `start_event_code`, `start_event_filter`, `repeat_event_policy`, limits in parameter sets. AI and rules cannot emit a calculation event (no path, PEN-06 AC5).

## SME lens notes

AI lenses, not experts; no legal or compliance sign-off.

- Colette Landry [SME]: a rate over the limit is the start of a repair window; the clock must show which run started it so the manager can open the numbers behind the clock.
- Rosalie Thibodeaux [SME]: a calibration step that computes pass or fail from two entered readings saves a trip to the calculator; the technician must see the result and the limit, and must not be able to type over it.

## Acceptance

### PEN-07-AC1: A result above the limit starts the linked clock (source acceptance)

- **Given** parameter set `test_pack.leak.default` (limit "20.00") approved, template `test_pack.repair_30` (30 days, `start_event_code` `calc.limit_exceeded`) and a Chicago site
- **When** a technician stores a `ratio_annualized` v1 run (`quantity_added` "6.000", `charge` "120.000", 2027-01-01 to 2027-03-15, occurred 2027-03-15 10:00 CDT) giving "25.00", and the ClockEventStarter job runs
- **Then** `calculations.event.emitted` exists in the same transaction as the run, a clock starts with subject kind `calc_run`, `source_run_id` equal to the run, `start_event_ref` `calc:<run>:limit_exceeded`, start date 2027-03-15 and due 2027-04-14, and the clock detail links to the run

### PEN-07-AC2: A result at or below the limit starts nothing

- **Given** the same setup and a run with `quantity_added` "4.000" (rate "16.67")
- **When** the job runs
- **Then** no event row and no clock exist for that run

### PEN-07-AC3: Same event twice gives one clock (idempotent, concurrency)

- **Given** the event of AC1 and a reset cursor, and two Worker instances reading the same row at once
- **When** both start the clock
- **Then** exactly one clock exists (unique index; the loser reads the existing clock), and `workorders.clock.started` is written once

### PEN-07-AC4: Calibration step shows fail outside the stored tolerance (source acceptance)

- **Given** a checklist with number steps `ref` and `reading` and a calculated step using `difference_from_reference` v1 with parameter set tolerance "0.10" (citation "fixture")
- **When** a technician enters reference "10.00" and reading "10.12"
- **Then** the calculated step shows difference "0.12" and "Fail", `out_of_tolerance` is true, `checklists.step.failed` is written, a run is stored and linked from the step; with reading "10.08" it shows "0.08" and "Pass"; and typing into the calculated step is refused 422 `step_value_read_only`

### PEN-07-AC5: Event loop is stopped (negative)

- **Given** a template whose clock-start event creates a work order whose checklist stores a run that emits the same event, with `event_chain_max_depth` 3
- **When** the chain reaches depth 4
- **Then** the fourth event is refused, `clocks.event.refused` is written with the depth and the run, no fifth clock exists, and the earlier clocks are unchanged

### PEN-07-AC6: Unknown or disallowed event code (negative)

- **Given** the template form
- **When** an administrator saves `start_event_code` `asset_borrowed` (not on the allow-list) or `calc.no_such_event` for a calculation that does not declare it
- **Then** it is refused 422 naming the field ("Choose a registered event") and nothing is stored

### PEN-07-AC7: Tenant and site isolation with a negative control

- **Given** a calculation event of organization A and an event of organization B
- **When** the job runs for each organization (negative control: each starts its own clock), and an out-of-site user of A and a user of B open the clock or its run
- **Then** no clock of A starts from B's event, no clock of B from A's, and both strangers get 404 `not_found` for the clock and the run

### PEN-07-AC8: Audit rows are written with the state change

- **Given** a run that emits an event and a clock start from it
- **When** each transaction commits
- **Then** `calculations.event.emitted` is in the run transaction and `workorders.clock.started` is in the starter's transaction with the event ref and run id; with a failing audit insert neither the run nor the clock is stored

### PEN-07-AC9: Work-order clocks still start from events and keep their order

- **Given** a template with `start_event_code` `work_order_completed` and a completed work order WO-5
- **When** the job runs
- **Then** the clock belongs to WO-5 (`work_order_id` set, `subject_kind` work_order), `StartAt` is the order's completion `occurred_at`, and a second completion event of WO-5 with policy `earliest_wins` starts no second clock

## Deferred

None for the server. The calculated step in the native app uses the same server contract and waits for the Run 8 client (D26).

## Resolution (Run 9 R1)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 001e535 (R1a) and bb5d058 (R1b) by the QA Engineer subagent before the code; code 03f7f06 (calculation registry), bfe6c56 and c726925 (clock engine, review tasks, calculated step, PM hooks, M084-M087), 8eceb1d (screens and E2E).
- Suites: backend unit 2209/2209; structural Run 9 R1 green (AM01_AC3 included once these entries are Resolved); integration Run9 214/214, Clock|Deadline|Pm|Reminder|SiteSchedule 557/557, Checklist|Step|Grants|Provisioning|Isolation 1372/1374 then 46/46 after K569 (the remaining red is the pre-existing order-dependent R9-F1); frontend unit 1799/1799; E2E run9-r1 3/3 three times; route sweep green; clock and PM chains 22/22.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack (not live-auth-owed: no security finding resolved by static proof here). The orchestrator closes after merge.
- This entry: The calculated checklist step frontend UI coverage is owed (QA note); server behaviour is tested (ChecklistCalculatedStepTests).
