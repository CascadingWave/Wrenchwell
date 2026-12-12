---
id: PEN-04
title: "Pause and resume by pack rule"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: run9
slice: "K"
round: "R1"
status: Resolved
source: "Grounding K1 PEN-04; Module K PEN-04; CG-02; F5 CG2; REF-34"
tag: PARTIAL
decisions: ["D4", "D28", "D29", "D31", "Addendum premise 2"]
owner-overlap: "PMS-21 deadline clock, WOM-06 response clock (pattern reused), PMS-14 auto-suspend (not touched), PEN-02 instants, PEN-07 event consumer (pause and resume events), AM-02"
screens: ["scr-clk-template-form (existing, pause fields)", "clock card on the work order and the clock list (existing, shows pause history)"]
components: []
---

# PEN-04 - Pause and resume by pack rule

## Requirement

Full source text: "**Pause and resume by pack rule.** A pack template can define a pause (for example mothballing) with a pause event, a resume event, a reason and the actor. Paused time is not counted. Pause and resume are audited and shown on the clock. Regulated clocks stay exempt from the **automatic** suspend in PMS-14; only a pack-defined pause is allowed. **Acceptance:** a clock with 20 days left, paused 10 days and resumed, shows 20 days left on resume"

## Grounding

- Tag: PARTIAL. REUSE (pattern): the response clock has states, `paused_at`, `resumed_at`, `counted_minutes` (M030:309-311), audit names `workorders.clock.paused` and `workorders.clock.resumed` (`WorkOrderStateTable.cs:168-169`, used at `WorkOrderClocks.cs:56,59`; event-catalog.md:162-163), pure logic in `ResponseClock.cs`. NET-NEW for deadline clocks: a paused state, pause rows, paused-time arithmetic, template pause rules, event-driven pause and resume.
- `deadline_status IN ('running','extended','satisfied','breached','closed','transferred')` has no paused value (M046:342; `DeadlineStatuses`, `ClockContracts.cs:309-318`). Clocks spec 6.2 says "Pause and resume are not in this run" (D20), now overtaken by D4.
- PMS-14 suspends PM instances only (`PmGenerator.cs:184-189`, `outOfService && !p.Regulated`); no code pauses a deadline clock automatically.
- SAF-K1-09: the K text "regulated clocks stay exempt from the automatic suspend" assumes an automatic clock suspend exists; it does not, so the exemption is vacuously true. Resolution: this entry keeps it true by construction: there is no automatic path, and the only pause path is the pack-defined one that checks `pause_allowed` on the version.
- SAF-K1-10: deadline clocks store a due date, not remaining time. Resolution: resume shifts `due_local_date` by the paused span in site-local days (day clocks) or `due_at` by the absolute paused span (hour clocks).

## Design

Data (additive; clock-engine migration):
- `app.clock_template_version`: `pause_allowed boolean NOT NULL DEFAULT false`, `pause_reason_required boolean NOT NULL DEFAULT true`, `pause_event_code text NULL`, `resume_event_code text NULL` (allow-listed event codes, see PEN-07), `pause_extends_cap boolean NOT NULL DEFAULT false`. CHECK: event codes only when `pause_allowed`.
- `app.work_order_clock.deadline_status` CHECK widened with `'paused'` (drop and re-add under the same name); `paused_total_days integer NOT NULL DEFAULT 0`.
- New append-only table `app.work_order_clock_pause` (org_id, id, clock_id (FK to clock), pause_kind `user|event`, pause_event_ref, reason, paused_by, paused_by_kind, paused_at, resumed_by, resumed_by_kind, resumed_at, end_kind `resume|closed`, days_shifted integer, due_before date, due_after date, due_at_before/after timestamptz). Composite PK, FORCE RLS, no DELETE grant, a trigger allows exactly one update (resume) and freezes the row after. A partial unique index allows one open pause (`resumed_at IS NULL`) per clock.

Service (`DeadlineClocks.PauseAsync` and `ResumeAsync`):
- Pause: clock status `running` or `extended`; the version must have `pause_allowed`; reason required when `pause_reason_required`; writes the pause row and sets `paused`. Resume: shifts the due: day clocks `due_local_date = resume_local_date + (due_local_date_at_pause - pause_local_date)`; a capped clock's `cap_local_date` stays unless `pause_extends_cap`, and the due never passes an unshifted cap; hour clocks `due_at += resumed_at - paused_at` (absolute). The explanation gets a line with the span. The version's roll rule is applied again only when it is not `none`.
- A paused clock is skipped by the breach job and by warnings; closing a paused clock closes the open pause row (`end_kind closed`); order cancel behaves the same.
- Event-driven pause and resume are consumed by the ClockEventStarter job (PEN-07): an audit row matching `pause_event_code` or `resume_event_code` of a running clock's version pauses or resumes it (actor kind system job, `pause_event_ref` names the audit row, reason copied from the event).

API: `POST /work-orders/{id}/clocks/{clockId}/pause` and `/resume` (`work_orders.approve`); `POST /clocks/instances/{clockId}/pause` and `/resume` for clocks without a work order (`clocks.administer`); body `reason`; header `X-Client-Operation-Id` for idempotent retries; response 409 `clk_invalid_transition` for a wrong state and 409 `clk_pause_not_allowed` when the version has no pause rule.

Audit and retention: `workorders.clock.paused` and `workorders.clock.resumed` (existing names, entity `work_order_clock`, old and new due in the payload). New record type `work_order_clock_pause` (follows `work_order_clock`, regulated true, purge false). RS: audit, retention.

Protected attributes: `pause_allowed` is template data under `clocks.administer`; AI never pauses or resumes a clock (D30, PMS-21 text).

## SME lens notes

AI lenses, not experts; no legal or compliance sign-off.

- Colette Landry [SME]: a mothballed appliance should stop the repair clock, but only when the pack's rule says so, with a reason; a quiet pause is the first thing an auditor asks about.
- Walter Fontaine [SME]: show every pause on the clock card with who, why and how many days were taken off; an unexplained shift in a due date is a finding.

## Acceptance

### PEN-04-AC1: 20 days left, paused 10 days, resumed, 20 days left (source acceptance)

- **Given** a clock of template `test_pack.repair_30` (30 days, pause allowed) started 2027-03-01 at a Chicago site, due 2027-03-31, with 20 days left on 2027-03-11
- **When** a user with `work_orders.approve` pauses it on 2027-03-11 with reason "Appliance mothballed" and resumes it on 2027-03-21
- **Then** the clock shows due 2027-04-10 and 20 days left on 2027-03-21, `paused_total_days` is 10, the pause row records who, why and both times, and the explanation reads "Paused 10 days (2027-03-11 to 2027-03-21); due moved from 2027-03-31 to 2027-04-10"

### PEN-04-AC2: Hour clock paused counts absolute time

- **Given** a 10-hour clock started 2027-06-01T14:00:00Z, due 2027-06-02T00:00:00Z
- **When** it is paused at 2027-06-01T18:00:00Z (6 hours left) and resumed at 2027-06-02T02:00:00Z
- **Then** `due_at` is 2027-06-02T08:00:00Z (resume plus the 6 hours left), shown as "2027-06-02 03:00 CDT"

### PEN-04-AC3: Pause not allowed by the rule (negative)

- **Given** a regulated clock whose version has `pause_allowed` false, running
- **When** a user calls pause
- **Then** the call is refused 409 `clk_pause_not_allowed` ("This clock's rule does not allow a pause"), the clock stays running and no audit row is written; and when a user pauses without a reason on a version with `pause_reason_required`, the call is refused 422 "A reason is required"

### PEN-04-AC4: Paused clock does not breach

- **Given** a paused clock whose original due date 2027-03-31 has passed on 2027-04-02
- **When** the daily breach job runs
- **Then** the clock is not marked breached and no warning is sent; after resume the due date is recomputed and the job treats it as running

### PEN-04-AC5: Cap is not extended unless the version says so

- **Given** a capped clock (30 days after delivery, cap 180 days from the start; start 2027-01-04, cap 2027-07-03) with `pause_extends_cap` false and a 20-day pause that would push the due past the cap
- **When** it is resumed
- **Then** the due date is the earlier of the shifted due and the cap 2027-07-03, and the explanation says the cap won

### PEN-04-AC6: Event-driven pause and resume

- **Given** a version with `pause_event_code` `test_pause` and `resume_event_code` `test_resume` (fixture audit actions on the allow-list) and a running clock on work order WO-77
- **When** the ClockEventStarter job reads the pause event row, and later the resume event row
- **Then** the clock pauses with actor kind system job and `pause_event_ref` naming the event, then resumes; reading the same event rows again changes nothing (idempotent, one pause row)

### PEN-04-AC7: Concurrency, double pause and pause racing resume

- **Given** two users press Pause at the same moment on a running clock, and in a second case a Resume and a Close race on a paused clock
- **When** both requests commit
- **Then** exactly one pause row is open (partial unique index), the loser gets 409 `clk_invalid_transition`, and in the race the winner's state stands with the open pause row ended (`resume` or `closed`) exactly once

### PEN-04-AC8: Audit in the same transaction

- **Given** a pause and a resume
- **When** each commits
- **Then** `workorders.clock.paused` and `workorders.clock.resumed` are written in the same transaction with the old and new due; with a failing audit insert the pause row and the status are not stored

### PEN-04-AC9: Tenant and site isolation with a negative control

- **Given** a paused clock of organization A at site "South"
- **When** a user of organization B and an out-of-site user of A read its pause history or try to resume it, and A's own site user reads it (negative control)
- **Then** both strangers get 404 `not_found` and see no pause row; the owner sees the history

## Deferred

The mothballed asset status that a pack would use as a pause event is built in R5 (PEN-37, D17); R1 proves event-driven pause with fixture event codes.

## Resolution (Run 9 R1)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 001e535 (R1a) and bb5d058 (R1b) by the QA Engineer subagent before the code; code 03f7f06 (calculation registry), bfe6c56 and c726925 (clock engine, review tasks, calculated step, PM hooks, M084-M087), 8eceb1d (screens and E2E).
- Suites: backend unit 2209/2209; structural Run 9 R1 green (AM01_AC3 included once these entries are Resolved); integration Run9 214/214, Clock|Deadline|Pm|Reminder|SiteSchedule 557/557, Checklist|Step|Grants|Provisioning|Isolation 1372/1374 then 46/46 after K569 (the remaining red is the pre-existing order-dependent R9-F1); frontend unit 1799/1799; E2E run9-r1 3/3 three times; route sweep green; clock and PM chains 22/22.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack (not live-auth-owed: no security finding resolved by static proof here). The orchestrator closes after merge.
