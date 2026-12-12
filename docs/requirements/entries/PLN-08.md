---
id: PLN-08
title: "Calendar exclusions: holidays and plant shutdown days"
module: "Planning and scheduling (PLN)"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B2.md section 1 row PLN-08; grounding_A.md section 2 (business calendar); Addendum Run 4 D5, D4, D24; Module B row PLN-08"
parent: "PLN-08 (Module B). Round R1."
decisions: ["Addendum D4", "Addendum D5", "Addendum D24", "PK9"]
owner-overlap: "PLN-09 date arithmetic, PMS-03 hard maximum, PMS-10 generation, PLN-03 capacity (R6), PEN-01 working-day clocks"
screens: ["scr-pln-calendar-exclusions"]
components: []
---

# PLN-08 - Calendar exclusions

## Requirement

Full source text: "Calendar exclusions: holidays and plant shutdown days affect PM generation and capacity. Exclusions never move a regulated PM's hard maximum: the PM still comes due before the maximum and the planner is warned (PR03 3.9)".

Screen: scr-pln-calendar-exclusions (list, add and remove site calendar exceptions with date range, type holiday or shutdown, half-day flag). Permission area: scheduling (scheduling.administer to add or remove, scheduling.view to read).

REUSE (confirmed): the site business calendar with weekly pattern and exceptions `closed` and `extra_working_day`, yearly repeat, in `backend/src/Wrenchwell.Modules.Tenancy.Contracts/BusinessClock.cs` and `backend/src/Wrenchwell.Modules.Tenancy/SiteCalendarService.cs` (tables business_calendar, business_calendar_day, business_calendar_exception) [V grounding_A section 2]. NET-NEW: the screen, a range-add and a type label over the existing exception shape (Developer decides whether a column is needed), the roll rule applied at PM generation (consumes PMS-10 in R3), business-DAY arithmetic (add business days, next working day) in the shared date class built under PLN-09, events `scheduling.calendarexception.added` and `scheduling.calendarexception.removed`. Capacity effect (PLN-03) arrives in R6; the exclusion is the data source.

Decision: working days are Monday to Friday minus the site's exclusions (PK9). A non-regulated PM due on an excluded day follows the PM's roll rule (forward, back or none) and the move is recorded. A regulated PM is only pulled earlier, never past its hard maximum, and the planner is warned (D5). An exclusion added over already generated orders lists the affected orders and moves nothing. Exceptions are retired (removed from effect, history kept), never hard-deleted.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: a shutdown week must warn, not silently reschedule people; nothing moves by itself [V grounding_B2].
- Walter Fontaine [SME]: the hard maximum is never moved by a holiday; the PM comes due earlier [V grounding_B2 PLN-08].
- Observed holidays (the Monday after a Sunday holiday) are stored as explicit dates, no hidden rule [INF].
- Half-day closures count as working with reduced capacity; the capacity effect is R6 [INF].
- Which holiday set a new site starts with (none; the administrator enters them) [INF]. No legal calendar is shipped, no claim of completeness [U].
- Roles/audit: RS. Only scheduling.administer adds or removes; every change is audited.

## Acceptance

### PLN-08-AC1: Add and remove an exclusion

- **Given** a user with scheduling.administer at Site A
- **When** they add a shutdown 24 to 26 December (type shutdown) and later remove it
- **Then** `scheduling.calendarexception.added` and `scheduling.calendarexception.removed` are audited with site, range, type and actor, the removal keeps the history row, and the list shows the site zone label on the dates

### PLN-08-AC2: Non-regulated PM follows its roll rule

- **Given** a non-regulated monthly PM due on 25 December (holiday), roll rule forward, and weekends non-working
- **When** generation evaluates the due date
- **Then** the effective due date is 26 December or the next working day after the holiday block, the original due date and the move are recorded, and with roll rule "none" the date stays and the order is flagged "falls on a closed day"

### PLN-08-AC3: Regulated PM never passes its hard maximum

- **Given** a regulated PM with hard maximum 31 December and a shutdown 24 to 26 December covering the target date 26 December
- **When** generation runs
- **Then** the order is due on 23 December or from 27 to 31 December, never after 31 December, the planner sees a warning naming the exclusion, and the hard maximum value is unchanged

### PLN-08-AC4: Exclusion over generated orders moves nothing

- **Given** 14 generated orders scheduled on a day that becomes an exclusion
- **When** the exclusion is added
- **Then** the screen lists the 14 affected orders, no order is rescheduled, and the planner decides each

### PLN-08-AC5: Invalid range refused (negative)

- **Given** a user with scheduling.administer
- **When** they add an exclusion whose end is before its start, or that overlaps an identical existing one for the same site and type
- **Then** the save is refused with an inline error on the date field and nothing is written

### PLN-08-AC6: Permission refusal, tenant and site isolation (negative)

- **Given** a Planner without scheduling.administer, a user of organization B, and a site outside the caller's sites
- **When** the Planner posts an exclusion, the B user requests A's exclusions, and the out-of-site user requests Site C
- **Then** the Planner gets 403, the B user and the out-of-site user get 404, and nothing is written

## Out of scope here

Capacity reduction on the board (PLN-03, R6). Leave and absences (PLN-03). A shipped national holiday list.

## Open questions

- Whether the roll rule default for non-regulated PMs is forward (lean) or none.

## Test notes

unit: next working day, add business days across a shutdown, month end. integration: isolation class with negative control, 404 cases. e2e: add and remove an exclusion on scr-pln-calendar-exclusions.

## Progress note (Run 4 R1)

- AC1, AC5, AC6 and the AC4 listing part are built and tested in R1b/R1c (exclusions API with ranges, scr-pln-calendar-exclusions, CalendarExclusionApiTests, E2E run4-r1). AC2-AC4 depend on PM generation (round R3: PMS-10) and are completed there; the entry stays Open until then.

## Resolution (Run 4)

- Evidence: Run 4 round R3 (R3a 9368d6b; R3b and the R3 close commit) on branch feature/20261104-wrenchwell-run4. R1 built AC1, AC5, AC6 and the listing; R3 adds generation over exclusions: non-regulated dues roll per exclusion_roll (forward default, none flags falls_on_closed_day), regulated only earlier and never past the hard maximum, original_due_local_date recorded, an exclusion over generated orders lists them and moves nothing. Tests: Integration Run4/CalendarExclusionApiTests, PmGenerationTests PLN08_AC2-AC4; E2E run4-r1.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
