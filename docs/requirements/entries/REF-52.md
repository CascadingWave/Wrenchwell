---
id: REF-52
title: "ALD alert starts a 30-day clock to calculate the leak rate"
module: "Pack C Refrigerant (REF)"
priority: Should
phase: run14
slice: "F5"
round: "R5"
status: Resolved
source: "F5 file row REF-52 (S84 84.108(h), (i); DB5); grounding G4 (REF-52)"
tag: PARTIAL
decisions: ["RR19", "RR12", "RR13", "RR14", "RR7", "RR11"]
owner-overlap: "REF-50 (ALD asset), REF-29 to 35 (clock templates, R3), REF-41 (exceedance chain starts if the rate exceeds, R4), REF-37 overdue behaviour (R4), REF-69 imports (R7), REF-70 AI limits (R7)"
screens: ["ALD alert form (refrigerant/ald/:id/alerts/new)", "Alert resolve dialog"]
components: ["ald_alert record type (NOT regulated)", "on_create start_clock effect (R3 clock template ref84.ald_calculation)", "POST /ald-alerts/{recordId}/resolve", "config_lists ref_alert_close_reasons"]
---

# REF-52 - ALD alert starts a 30-day clock to calculate the leak rate

## Requirement

**ALD alert.** An alert event (date, location; manual entry, or an import through the API with actor type API) starts the 30-day clock to calculate the leak rate, with the two paths the source gives: calculate the rate; or repair first, before adding refrigerant, then calculate. If the rate exceeds, the full repair chain starts (REF-41). Dates and leak locations are kept. No live sensor trigger in Pack-1 (DB5).

Priority (F5 file): Should (Pack-2)

Source (F5 file): S84 84.108(h), (i) [V]; DB5

Open question (F5 file): none (the "(120)" next to the 30 days is read as the industrial process shutdown variant length that R3 ships on `ref84.ald_calculation`; Q-R5-1 in the round spec)

## Grounding

Tag: PARTIAL. RR19: the `ald_alert` record type is NON-regulated (an observation), so an API import can create it with actor type API; the 30-day clock it starts is regulated; the conservative alternative (a person-only alert) is recorded for Scott.

- Clock engine: `duration` in days, months, hours, `fixed_date`, `capped`, counting keys, warn leads, escalation, pause and resume (`M046`, `M085`, `DeadlineClocksRun9.cs:181,196`); start by an event with a payload filter and `repeat_event_policy`; `pack_record_created` is an allowed start code (`ClockRun9Contracts.cs:204`). Pack hook `review_task_templates` with `create_on_event_code`, `subject_kinds [pack_record]`, `assignee_role_template` (`PackClockReviewTemplates.cs:101-139`, Fleet precedent).
- `RegulatedActorGate` refuses every non-person, non-UI source for a regulated type (`PackRecordR12Support.cs:290-312`); a non-regulated type is open to a service account with `pack_records.create`; the actor kind is audited (`records.packrecord.created`).
- Idempotency key `ClientOperationKey` (`Api/Infrastructure/ClientOperations.cs`).

F5- findings (G4):
- F5-REF-52-1: CG1 and CG2 are largely stale at the engine level, but the PACK handler provisioned only `duration` and `working_days` (`PackClockReviewTemplates.cs:69`); RR12 adds the keys (`kind`, `fixed_*`, `cap_*`, `start_event_filter`, `repeat_event_policy`); R3 owns that change, R5 only adds templates.
- F5-REF-52-2: F5 conflict (an API import versus "rules, imports, sync and API cannot act on regulated pack records") is resolved by RR19: the alert is non-regulated; the clock and the leak-rate calculation and repair chain are regulated and person-run.
- F5-REF-52-3: `RegulatedClockDisposalGuard` misses clocks that hang from a review task on a pack record; REF-58 widens it so an open alert clock blocks a retire of the ALD or appliance until decided.
- Risk: an alert from the API must create its clock only once (idempotency).

## Design

- Content: record type `ald_alert` (not regulated; statuses `open`, `resolved`), layout of spec 2.4 (`alert_at` occurrence field, immutable; `appliance` must be coupled to the ALD on that date; `location`; `source` system-set from the actor kind); clock template `ref84.ald_calculation` is SHIPPED BY R3 (30 days, variant length 120, regulated, citation, counting keys start day 0 and last day inclusive, `counting_status unverified`, marked hook R5); R5 starts it with an `on_create` record effect that calls R3's `IReviewClockStarter` (start date = the `alert_at` site-local date, start key `ald_alert:<record id>`), so there is no event filter and no early or double start; list `ref_alert_close_reasons` (`calculated`, `repaired_then_calculated`); notification type `ref_ald_overdue`.
- Create: a person or a service account (`pack_records.create` via the grant) saves the alert; the clock is a review-task clock on the alert record, started once in the same transaction from `alert_at`, not from the recorded-at time; `source_ref ald_alert:<ald id>:<external id or alert_at and location hash>` plus `ClientOperationKey` make replays return the first record.
- Resolve: `POST /ald-alerts/{recordId}/resolve` (person, `refrigerant.approve`) with `closeReason`, `calcRunId` (a stored run of the alert's appliance whose occurred-at is on or after `alert_at`; required for `calculated`), `repairWorkOrderId` and a note (required for `repaired_then_calculated`). It closes the review task and the clock with the reason, adds an entry `resolution`, and links the run. If the run's state is `exceeds`, R4's exceedance chain is already started by the posting person's request (RR11); R5 shows the link, it does not create the exceedance. A run found only by recompute is a task (RR11), not auto-created.
- Overdue: the clock breaches at due, the notice repeats at the admin interval, nothing closes or moves a date by itself.
- Imports and AI: an imported alert shows `source api`; closing, resolving or altering the clock by an API key, rule or AI is 403 `regulated_action_person_only`.
- Audit: new `records.aldalert.resolved`; existing `records.packrecord.created` (actor kind), clock events, `records.regulatedaction.refused`. Permissions: create by `pack_records.create` (service account grant) or `refrigerant.create`; resolve `refrigerant.approve`.
- Retention: R6 defaults. Migrations: none.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: an alert on a Saturday still counts from Saturday; do not start the clock when the office opens [INF].
- Priya Nair [SME]: a noisy sensor can import fifty alerts; each gets its own record but the same alert must never produce two clocks [INF].
- Walter Fontaine [SME]: an imported observation is fine; an imported "closed" is not; only a person closes [INF].

## Acceptance

### REF-52-AC1: manual alert on 5 March starts a clock due 4 April (source acceptance)
- **Given** Alpha, ALD-7 coupled to RC-204, and Marcus Bell with `refrigerant.create`
- **When** Marcus saves an alert with `alert_at` 2027-03-05 and location "evaporator coil, circuit B"
- **Then** a review task and the clock `ref84.ald_calculation` exist for the record, due 2027-04-04 (start day 0, last day inclusive), the record shows `source manual`, and the clock stores the site time zone and content version

### REF-52-AC2: imported alert shows actor type API and starts one clock
- **Given** a service account `ald-gateway` granted `pack_records.create` at Cold Store 2
- **When** it posts the same alert (client operation key K1) five times, and a second alert with key K2 for 2027-03-06
- **Then** the first yields one record (`source api`, audit actor kind API), one task and one clock, replays return the first record unchanged; the second creates a separate record and clock; no `records.regulatedaction.refused` is written for the create

### REF-52-AC3: only a person resolves, with a run
- **Given** the alert of AC1 and a stored `leak_rate_rolling` run for RC-204 occurred 2027-03-20 with state `exceeds`
- **When** the gateway tries to resolve, a rule action tries to resolve, and Marcus resolves with reason `calculated` and that run
- **Then** the first two are 403 `regulated_action_person_only`, Marcus's call closes the clock with reason `calculated` before 2027-04-04, writes `records.aldalert.resolved` and the entry `resolution`; the exceedance chain of R4 is shown as linked

### REF-52-AC4: repair first, then calculate
- **Given** an open alert and a corrective work order W-2210 for the leak
- **When** Marcus resolves with `repaired_then_calculated` and no note, then with note "pump-down and braze, calculated after"
- **Then** the first is 422 `note_required`, the second closes the clock, and a run dated before `alert_at` is 422 `run_before_alert`

### REF-52-AC5: overdue repeats, nothing closes itself
- **Given** the open alert of AC1 and no resolution
- **When** 2027-04-05 arrives and again at the admin repeat interval
- **Then** the clock is breached, notifications repeat to the coordinator, the due date and status never change by themselves, and a rule that tries to close the clock is refused and logged

### REF-52-AC6: late import, invalid dates and isolation (negative)
- **Given** a gateway alert dated 2027-02-20 recorded on 2027-03-05, an alert dated tomorrow, an alert naming an appliance not coupled to the ALD on that date, and Bravo's administrator
- **When** each is posted or read
- **Then** the first is saved with `late_entry` true and the clock due 2027-03-22 (counted from 2027-02-20), the second is 422 `occurrence_in_future`, the third 422 `ald_not_coupled`, Bravo gets 404 with the same body as a missing id; NC1 (Marcus reads, 200), NC2 (the gateway posts a valid alert, 201)

## Deferred

The "120" variant is R4's action (REF-40) applied to this clock only by a person's decision (Q-R5-1); a live sensor feed (DB5); pausing the alert clock on mothball (Q-R5-10); automatic calculation on alert (never, RR7).
