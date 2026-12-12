---
id: PEN-03
title: "Minimum-wait clock"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R1"
status: Resolved
source: "Grounding K1 PEN-03; Module K PEN-03; CG-01; F1 G8; SAF-50"
tag: NET-NEW
decisions: ["D4", "D15", "D28", "D29"]
owner-overlap: "PMS-21 clock close (DC8) and order cancel path, PEN-02 instants, PEN-34 permit engine (consumer, built in a later round), WOM cancel"
screens: ["scr-clk-template-form (existing, new fields: minimum wait and early close)"]
components: []
---

# PEN-03 - Minimum-wait clock

## Requirement

Full source text: "**Minimum-wait clock.** A template can say \"cannot be closed or cancelled before\" a set time (for example a fire watch after hot work). Early close is blocked or needs a reason, set per template. Used by the permit engine (PEN-34)"

## Grounding

- Tag: NET-NEW. Nothing to reuse by name. Not found by: `fire watch`, `min_wait`, `minimum_duration`, `not_before`, `earliest_close`, `close_not_before` in `backend/src` (Grounding K1 PEN-03).
- Surfaces extended: `DeadlineClocks.CloseAsync` (:301-318) already requires a reason (500 characters) and `work_orders.close`; order cancel path `OnOrderCancelledAsync` (:366-388).
- Permit tables exist (`app.permit_template`, `app.work_order_permit`, M038:163-200) with `issued_at`, `expires_at`, `cancelled_at`, `cancel_reason` and no minimum duration; the permit engine is PEN-34 (not in this round).
- SAF-K1-08: a permit is not a clock today (`work_order_permit` has no clock link). A minimum wait on a deadline clock blocks only the clock close and the order cancel, not the permit cancel, until PEN-34 links them. Resolution: PEN-03 delivers the enforced rule on the clock and exposes `earliest_close_at`; PEN-34 (R5) consumes it.

## Design

Data (additive, in the clock-engine migration of PEN-02):
- `app.clock_template_version`: `min_wait_length integer NULL (> 0)`, `min_wait_unit text NULL CHECK IN ('hours','days')`, `early_close text NULL CHECK IN ('block','reason')`; a CHECK requires all three or none. Rule data `clocks.engine.early_close_reason_min_length` (default 10).
- `app.work_order_clock`: `earliest_close_at timestamptz NULL`, computed at start: hours are absolute (`started_at + n hours`); days are n site-local calendar days from the local start time resolved with `SiteDateMath.ResolveLocalTime`.

Service:
- `DeadlineClocks.CloseAsync` and `OnOrderCancelledAsync` check `earliest_close_at`. Mode `block`: 409 `clk_minwait_not_elapsed` with text "This clock cannot be closed before 2027-06-10 15:30 CDT." Mode `reason`: the close needs a reason of at least `early_close_reason_min_length` characters and the audit row carries `early_close: true`. An order cancel that would close a blocked clock is refused with the same code and lists the clock (conservative: the order stays open until the wait has passed).
- No new endpoint; the clock read model adds `earliest_close_at`, `early_close_mode`.

Audit and retention: the existing clock close event (as written by `CloseAsync`) carries `early_close` and the reason; refused attempts write no audit row. No new table, no new record type. RS: audit.

Protected attributes: the three template fields are data under `clocks.administer`; AI never sets them (D30).

## SME lens notes

AI lenses, not experts; no legal or compliance sign-off.

- Walter Fontaine [SME]: the wait period is a safety control; a "block" template must be impossible to bypass with an ordinary close permission. The default in this entry is `block`; `reason` is an explicit template choice.
- Rosalie Thibodeaux [SME]: show the earliest close time on the clock card so the crew does not try and fail in the field.

## Acceptance

### PEN-03-AC1: Early close is blocked (source acceptance, block mode)

- **Given** a template `test_pack.fire_watch` (hours, length 24, `min_wait_length` 1, `min_wait_unit` hours, `early_close` block) and a clock started 2027-06-10 14:30 CDT (19:30Z) at a Chicago site
- **When** a user with `work_orders.close` closes the clock at 15:00 CDT (20:00Z) and again at 15:31 CDT (20:31Z)
- **Then** the first attempt is refused 409 `clk_minwait_not_elapsed` ("This clock cannot be closed before 2027-06-10 15:30 CDT."), no audit row and no status change are written, and the second attempt closes the clock

### PEN-03-AC2: Early close with a reason (reason mode)

- **Given** the same template with `early_close` reason and `early_close_reason_min_length` 10
- **When** a user closes the clock at 15:00 CDT with reason "Hot work cancelled" and another user tries with reason "no"
- **Then** the first close succeeds and its audit row has `early_close: true` and the reason, and the second is refused 422 "Give a reason of at least 10 characters"

### PEN-03-AC3: Cancelling the order cannot end the wait (negative)

- **Given** a work order with a running blocked fire-watch clock, 20 minutes into a 60-minute wait
- **When** a supervisor cancels the work order
- **Then** the cancel is refused 409 `clk_minwait_not_elapsed` naming the clock and the time it may close, and the order and clock are unchanged

### PEN-03-AC4: Days unit across a clock change

- **Given** a template with `min_wait_length` 2 and `min_wait_unit` days and a clock started 2027-03-13 09:00 CST (America/Chicago)
- **When** the clock is read
- **Then** `earliest_close_at` is 2027-03-15 09:00 CDT (14:00Z), two local calendar days later at the same local time, not 48 real hours

### PEN-03-AC5: Isolation with a negative control

- **Given** a blocked clock of organization A
- **When** an organization B user and an out-of-site user of A try to close it, and A's own site user closes it after the wait (negative control)
- **Then** the strangers get 404 `not_found` (never the 409 text, so the wait time is not revealed), and the owner succeeds

### PEN-03-AC6: Audit event carries the early-close flag

- **Given** a clock in reason mode closed early
- **When** the transaction commits
- **Then** the close audit row exists in the same transaction with `early_close: true`; with a failing audit insert the clock stays running

### PEN-03-AC7: Template data is all-or-none (negative)

- **Given** the template form
- **When** an administrator saves `min_wait_length` 1 with no unit or no early-close mode, or length 0, or unit "weeks"
- **Then** each is refused 422 with the field named and nothing is stored

## Deferred

The link from a permit to a minimum-wait clock (so a permit cannot be cancelled early) is PEN-34 in round R5; this entry delivers the clock rule and the read model it needs.

## Resolution (Run 9 R1)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 001e535 (R1a) and bb5d058 (R1b) by the QA Engineer subagent before the code; code 03f7f06 (calculation registry), bfe6c56 and c726925 (clock engine, review tasks, calculated step, PM hooks, M084-M087), 8eceb1d (screens and E2E).
- Suites: backend unit 2209/2209; structural Run 9 R1 green (AM01_AC3 included once these entries are Resolved); integration Run9 214/214, Clock|Deadline|Pm|Reminder|SiteSchedule 557/557, Checklist|Step|Grants|Provisioning|Isolation 1372/1374 then 46/46 after K569 (the remaining red is the pre-existing order-dependent R9-F1); frontend unit 1799/1799; E2E run9-r1 3/3 three times; route sweep green; clock and PM chains 22/22.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack (not live-auth-owed: no security finding resolved by static proof here). The orchestrator closes after merge.
