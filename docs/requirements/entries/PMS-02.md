---
id: PMS-02
title: "Calendar trigger: fixed and floating"
module: "Preventive maintenance (PMS)"
priority: Must
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B1.md section 2 row PMS-02; grounding_B2.md PLN-09; Addendum Run 4 D4, D5"
parent: "PMS-02 (Module B). Round R2."
decisions: ["Addendum D4", "Addendum D5", "DB1", "PD23", "DE4"]
owner-overlap: "PLN-09 date class, PLN-08 roll rule, PMS-01 form, PMS-03 hard maximum, PMS-12 completion (R3), PMS-15 seasonal window"
screens: ["scr-pm-form", "scr-pm-detail"]
components: []
---

# PMS-02 - Calendar trigger

## Requirement

Full source text: "Calendar trigger with an interval in days, weeks, months or years, set per PM as fixed schedule (due on set dates) or floating (next due counted from the last completion). A regulated PM cannot be floating unless the pack that supplies it states so (PR03 4.5). Date arithmetic follows PLN-09."

Screens: scr-pm-form (trigger panel with a live "next 6 due dates" preview in the site zone), scr-pm-detail (next due per instance). Permission area: scheduling (scheduling.create, scheduling.edit). Events: `scheduling.pmtrigger.added`, `.edited`, `.removed`.

REUSE: the shared server date class built under PLN-09 (add months from the stored anchor, month-end clamp, leap rules, roll forward or back) and the site zone and calendar; `pm_trigger` rows of kind calendar. NET-NEW: pm_trigger parameters (interval n and unit, mode fixed | floating, anchor date, min and max window for floating, `pack_allows_floating` default false), the preview endpoint, the stored next-due date per instance (site-local DATE plus zone id). The trigger kind is a polymorphic column with an extension seam (D8, PMS-06 later).

Decision (D5): fixed means due = anchor + n x interval, independent of completion, computed from the anchor each time (no drift); floating means next due = site-local completion date + interval, with an optional minimum and maximum window; a regulated PM cannot be floating (the pack flag does not exist yet, so default false); month-end rule: last day clamp; weekday and nth-weekday patterns are allowed for fixed. A missed fixed period is not skipped silently: the next due is the next anchor after today and the missed cycle is recorded by generation (R3, D10).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: fixed is the default; the preview of the next six dates is what makes him trust the form [V grounding_B1 PMS-02].
- Walter Fontaine [SME]: a regulated PM is never floating [V].
- Anil Raman [SME]: floating drifts by design; show that on the form [INF].
- The pack flag allowing a regulated floating PM does not exist in 1a; lean false and refuse [INF].
- Tenant/permission refusals: RS as in PMS-01.

## Acceptance

### PMS-02-AC1: Month-end fixed schedule

- **Given** a monthly fixed trigger anchored 31 January at a site in America/Chicago
- **When** the preview shows the next dates
- **Then** they are 28 February (29 in a leap year), 31 March, 30 April, 31 May, each with the site zone label, and the annual trigger anchored 29 February 2028 shows 28 February 2029 and 28 February 2030

### PMS-02-AC2: Floating counts from the actual completion

- **Given** a floating 30 day trigger and an order completed on 20 March (5 days late)
- **When** the next due is recomputed (completion is R3; the rule is verified on the computation)
- **Then** the next due is 19 April, and an early completion also counts from the actual completion date

### PMS-02-AC3: DST day keeps the due date and wall time

- **Given** a weekly fixed trigger at a site in America/Chicago whose due day is the spring-forward date, scheduled at 08:00 local
- **When** the due dates are computed
- **Then** the due date does not shift and the start remains 08:00 local

### PMS-02-AC4: Regulated PM cannot be floating (negative)

- **Given** a PM with the regulated flag on
- **When** the user sets the trigger to floating and saves
- **Then** the save is refused with an inline error naming PMS-02, nothing is stored, and switching the PM to non-regulated first is possible only through PMS-13

### PMS-02-AC5: Invalid interval refused (negative)

- **Given** the trigger panel
- **When** the user enters interval zero, a negative interval, a weekday pattern with no weekday, or an anchor date in an unknown zone
- **Then** each is refused with an inline error and the preview shows nothing for the invalid form

### PMS-02-AC6: Missed fixed periods stay visible

- **Given** a weekly fixed PM not generated for three weeks (worker was down)
- **When** the sweep runs
- **Then** the next due is the next anchor after today and the missed cycles are recorded as missed on pm_cycle, not skipped, per D10

### PMS-02-AC7: Permission and isolation (negative)

- **Given** a user without scheduling.edit and a user of organization B
- **When** they edit a trigger of an organization A PM
- **Then** the first gets 403 and the second gets 404, and no `scheduling.pmtrigger.edited` event is written

## Out of scope here

Meter and event triggers (PMS-04, PMS-05, R4); several triggers (PMS-07); completion handling and generation (R3).

## Open questions

- Window defaults for floating (min and max) are practitioner values.

## Test notes

unit: table tests for the date class through the trigger (Chicago, Auckland, Kolkata, DST, leap). integration: pm_trigger isolation, preview endpoint. e2e: preview on scr-pm-form.

## Progress note (Run 4 R2)

- Built in R2 (commits 49fcf81, 2106713 and the R2b commit): AC1-AC5 and AC7 built and tested (PmCalendar fixed/floating/patterns, preview endpoint and the form's Next 6 due dates; PmCalendarTests 141 cases, PmScheduleApiTests).
- Remaining: AC6 (missed fixed periods stay visible) needs the R3 generator's catch-up. The entry stays Open until then (fork K31).

## Resolution (Run 4)

- Evidence: Run 4 round R3 (R3a 9368d6b; R3b and the R3 close commit) on branch feature/20261104-wrenchwell-run4. R2 built AC1-AC5, AC7; R3 adds AC6: after worker downtime the earlier fixed periods are recorded as missed cycles (scheduling.pmcycle.missed) and listed on the Cycles tab and in the compliance facts, one order for the latest. Tests: PmGenerationTests PMS10_AC2, PMS10_E2 (month end).
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
