---
id: PEN-09
title: "Recompute in occurred-at order"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R1"
status: Resolved
source: "Grounding K1 PEN-09; Module K PEN-09; CG-44; F5 CG14; REF-72, 38"
tag: PARTIAL
decisions: ["D2", "D4", "D26", "D28", "D29", "D31", "PK1"]
owner-overlap: "PEN-06 runs (append-only, supersession), PEN-07 event starter and idempotent clock generation, PMS-21 correction path, WOM-42 occurred-at and recorded-at, MOB-09 and MOB-10 sync (Run 8 client half, not built)"
screens: ["scr-calc-run-detail (existing from PEN-06, shows recompute chain)"]
components: []
---

# PEN-09 - Recompute in occurred-at order

## Requirement

Full source text: "**Recompute in occurred-at order.** When offline entries sync late (MOB-09, MOB-10), calculations and clocks that depend on them are recomputed in **occurred-at** order. Generating clocks twice from the same event creates one clock (idempotent, PLT-06)"

## Grounding

- Tag: PARTIAL. REUSE: idempotency keys (client operation id, clock start key, PM event cycle key); occurred-at and recorded-at on lifecycle rows. NET-NEW: a dependent-recompute engine; upstream, the offline sync itself is not built (Run 8 client; core MOB-10 is 1b).
- Idempotent clock start: `ux_work_order_clock_deadline_start` (M046:368), replay returns the existing clock (`DeadlineClocks.cs:59-61`, E15).
- Idempotent writes: `app.idempotency_key` (M007:137-151), header `X-Client-Operation-Id` (`ClientOperations.cs:25`), `client_operation_key` on audit rows (M005:27); PM cycles `uq_pm_cycle_instance_key` (M047:502).
- Occurred-at and recorded-at exist on `work_order_status_event` (M030:167-170,188), `work_order_step` (M037:477-480,504), time entries (`ExecutionData.cs:29-30`), `meter_reading.observed_at` and `received_at` (M009:118-119); entry `WOM-42.md`. No MOB-10 entry file exists (cited as source in `WOM-42.md:10`).
- No sync endpoint exists; MOB-09 documents quarantine and device registry only.
- SAF-K1-24: the deadline clock row has no recorded-at or late-entry flag (M046 header: online-only). Resolution: `started_at` stays the occurred time, `created_at` is the recorded time, and PEN-07 adds `late_entry`; late-entry reasons are not required for system-started clocks.
- SAF-K1-25: `audit_event.occurred_at` defaults to `now()` (M005:14) and the PM sweep orders by it, so audit order is server order. Resolution: calculation events carry the business `occurred_at` in the payload and consumers use it; the starter and the recompute job order by that value.
- SAF-K1-26: PLT-06 is the job monitor; the idempotent catch-up wording is PM generation. Resolution: the real mechanisms are the three keys above; the entry cites them, not PLT-06.

## Design

Occurred versus recorded: `calc_run.occurred_at` is the business time of the inputs (supplied by the caller, bounded by the same skew rule as clock start: not later than now plus skew), `created_at` is the recorded time. A run whose `occurred_at` is earlier than an existing run of the same `series_key` is a late entry.

Recompute (R1 migration for `app.calc_recompute_request`; Worker job `CalculationRecomputeJob`):
- A calculation with `SeriesScope = series` (shipped: `running_total` v1) computes from the runs of its series within a parameter window; the run stores the exact prior run ids it used in `inputs` (so replay needs no query). When a run is stored with an `occurred_at` earlier than the latest run of its series, the runner writes `app.calc_recompute_request` (org_id, id, trigger_run_id, series_key, state `pending|done|failed`, attempts) in the same transaction (`UNIQUE (org_id, trigger_run_id)`).
- The job loads the later runs of the series, orders them by `occurred_at` (ties by recorded time then id), and for each stores a new run that supersedes its predecessor (`UNIQUE (org_id, supersedes_run_id)` makes a retry find the existing supersession), actor kind system job, `correction_reason` "Recomputed after late entry <run>". Runs are never edited.
- Events from a superseding run use `'calc:' + rootRunId + ':' + eventName` as the clock start reference, so a recomputed run that still crosses the limit does not create a second clock; a run that newly crosses starts a clock with `StartAt` = that run's `occurred_at` (not the recompute time); a run that no longer crosses leaves its clock, whose explanation gets a line "Source run superseded by <run>; the result no longer exceeds the limit; review and close with a reason if not needed" (the clock is never deleted or silently closed).
- Clocks: a late event that is earlier than an open clock's start for the same subject and template (policy `earliest_wins`, PEN-07) corrects the start through `DeadlineClocks.CorrectAsync` (append-only `work_order_clock_correction`), recomputing the due in `StartAt` order; the old due is kept in the correction row.

API (permission area.verb): no new write route (late entries arrive through `POST /calculations/runs` with `occurred_at`, `calculations.create`); `GET /calculations/runs?series_key=` returns the chain with supersedes links (`calculations.view`); `GET /calculations/recompute-requests?state=` (`calculations.administer`).

Audit and retention: `calculations.recompute.requested`, `calculations.recompute.completed`, `calculations.run.superseded`, `workorders.clock.retargeted` (correction). `app.calc_recompute_request` is an operational queue (exemption in `table-registration.md`, operational scratch). RS: audit, retention (runs stay).

Protected attributes: stored runs (never edited), clock due dates (changed only through the correction path); AI never recomputes (D30).

## SME lens notes

AI lenses, not experts; no legal or compliance sign-off.

- Colette Landry [SME]: a technician in a basement walk-in adds refrigerant with no signal and it syncs two days later; the totals and the repair clock must follow the date it happened, not the date it arrived.
- Marcus Delacroix [SME]: a recompute that quietly closes or moves a clock destroys trust; leave a visible trail and let a person decide.

## Acceptance

### PEN-09-AC1: Late entry is recomputed in occurred-at order

- **Given** series "unit-12" of `running_total` v1 (window 365 days, limit "10.000") with run R1 `quantity` "5.000" occurred 2027-02-01 (total "5.000") and run R3 `quantity` "4.000" occurred 2027-04-01 recorded 2027-04-01 (total "9.000")
- **When** run R2 `quantity` "3.000" occurred 2027-03-01 is stored on 2027-04-10 and the recompute job runs
- **Then** R2 has total "8.000" (prior run R1), R3 is superseded by R3b with total "12.000" (priors R1 and R2), R1 and R3 are unchanged, `calculations.run.superseded` is audited, and the supersession order is R2 then R3

### PEN-09-AC2: A newly crossing result starts the clock at its occurred time

- **Given** template `test_pack.repair_30` with `start_event_code` `calc.limit_exceeded` and the AC1 chain
- **When** R3b (12.000 above the limit "10.000") is stored by the recompute job and the ClockEventStarter job runs
- **Then** one clock starts with `StartAt` 2027-04-01, due 2027-05-01, `start_event_ref` `calc:<root R3>:limit_exceeded` and `source_run_id` R3b, not started at the recompute time

### PEN-09-AC3: Generating the clock twice from the same event gives one clock (idempotent)

- **Given** the event of AC2 and a re-run of the recompute job and the starter (cursor reset, retry after a crash)
- **When** both run again
- **Then** exactly one clock and one R3b exist (the unique index on the supersession and the clock start reference), and a second recompute request for the same trigger run is refused by the unique key

### PEN-09-AC4: A result that no longer crosses leaves the clock for a person (negative)

- **Given** an open clock started from run R3 (total "11.000" above "10.000") and a late run R2 of quantity "-2.000" (a correction entry, allowed by the calculation) that makes R3b "9.000"
- **When** the recompute job stores R3b
- **Then** the clock stays open and unchanged except an explanation line "Source run superseded by R3b; the result no longer exceeds the limit; review and close with a reason if not needed", no event row is written for R3b, and nothing closes the clock automatically

### PEN-09-AC5: Earlier event corrects the open clock start

- **Given** an open clock on WO-9 started from a `work_order_completed` event occurred 2027-03-10 under policy `earliest_wins`, and a late-synced event for WO-9 occurred 2027-03-05
- **When** the ClockEventStarter job reads the late event
- **Then** no second clock starts, the clock start is corrected to 2027-03-05 through the correction path (old due kept in the correction row), and `workorders.clock.retargeted` is audited

### PEN-09-AC6: Occurred time too far in the future is refused (negative)

- **Given** the calculation endpoint on 2027-04-10
- **When** a run is posted with `occurred_at` 2027-04-12 (beyond the clock-skew allowance)
- **Then** it is refused 422 "The event time is in the future" and nothing is stored

### PEN-09-AC7: Tenant and site isolation with a negative control

- **Given** a recompute request and a run chain of organization A at site "South"
- **When** a user of organization B and an out-of-site user of A list recompute requests or read the chain, and A's administrator does (negative control)
- **Then** both strangers get an empty list for requests and 404 `not_found` for any run id; the administrator sees the chain

### PEN-09-AC8: Audit in the same transaction and one worker wins (concurrency)

- **Given** two Worker instances claim the same pending recompute request
- **When** both process it
- **Then** exactly one supersession per later run exists, `calculations.recompute.completed` is written once in the transaction that marks the request done, and a forced audit failure leaves the request pending

## Deferred

The offline sync that delivers late entries from the device (MOB-09, MOB-10) is the Run 8 client half and core MOB-10 (1b, not built). R1 delivers the server rule: occurred-at order on every entry path that exists today (online entry with an explicit `occurred_at`); D26 applies.

## Resolution (Run 9 R1)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 001e535 (R1a) and bb5d058 (R1b) by the QA Engineer subagent before the code; code 03f7f06 (calculation registry), bfe6c56 and c726925 (clock engine, review tasks, calculated step, PM hooks, M084-M087), 8eceb1d (screens and E2E).
- Suites: backend unit 2209/2209; structural Run 9 R1 green (AM01_AC3 included once these entries are Resolved); integration Run9 214/214, Clock|Deadline|Pm|Reminder|SiteSchedule 557/557, Checklist|Step|Grants|Provisioning|Isolation 1372/1374 then 46/46 after K569 (the remaining red is the pre-existing order-dependent R9-F1); frontend unit 1799/1799; E2E run9-r1 3/3 three times; route sweep green; clock and PM chains 22/22.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack (not live-auth-owed: no security finding resolved by static proof here). The orchestrator closes after merge.
- This entry: The offline device half is Deferred (Run 8, D26); the server rule is built (occurred-at order, recompute, earliest wins).
