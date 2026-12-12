---
id: PMS-15
title: "Seasonal window"
module: "Preventive maintenance (PMS)"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B1.md section 2 row PMS-15; Addendum Run 4 D5, D4"
parent: "PMS-15 (Module B). Round R2."
decisions: ["Addendum D5", "Addendum D4", "PD23"]
owner-overlap: "PMS-01 active dates, PMS-02 trigger, PMS-03 hard maximum, PLN-09 site-local dates, PMS-17 forecast (R4)"
screens: ["scr-pm-form", "scr-pm-detail"]
components: []
---

# PMS-15 - Seasonal window

## Requirement

Full source text: "Seasonal window: a PM is active only in set months."

Screens: scr-pm-form (month picker for the window, plus a preview of the next dates), scr-pm-detail (window shown in the header). Permission area: scheduling (scheduling.edit).

REUSE: the PLN-09 date class and site zone for the in-window test; the pm_schedule fields for active dates. NET-NEW: the allowed months set on pm_schedule (which may wrap the year end), the rule that an out-of-window cycle is deferred to the window start (D5), the save-time conflict check against a regulated hard maximum.

Decision (D5): a cycle is generated only if its DUE date, in the site-local date, falls in an allowed month; a due date outside the window moves to the first day of the next window (the window start), recorded as a deferral on pm_cycle. The window never moves a hard maximum; a regulated PM whose window cannot satisfy the maximum is refused at save.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: a cooling PM that runs April to September should not generate in January and should not be silently dropped either [INF].
- Walter Fontaine [SME]: a season cannot excuse a regulated maximum [V grounding_B1 PMS-15].
- Window start versus anchor for the deferred due date: lean the first day of the window [INF].
- Southern hemisphere sites use the same month set; no hemisphere logic [INF].
- Roles/audit: RS as PMS-01.

## Acceptance

### PMS-15-AC1: Out-of-window dues are not generated

- **Given** a cooling PM with window April to September and a monthly fixed trigger
- **When** the due dates for October to March are evaluated
- **Then** no cycle is generated for them, the first due after the window is the first day of April in the site zone, and the deferral is recorded

### PMS-15-AC2: Window wrapping the year end

- **Given** a heating PM with window November to February
- **When** dates around New Year are evaluated
- **Then** 15 December, 5 January and 20 February are in-window, 1 March is not, and the wrap works in a leap year

### PMS-15-AC3: Boundary is the site-local date

- **Given** a site in Pacific/Auckland and a due date of 30 September local that is still 30 September 11:00 in UTC the day before
- **When** the in-window test runs at the boundary
- **Then** the test uses the site-local date, a due date at local 00:30 on 1 October is out of window, and the zone label shows on the preview

### PMS-15-AC4: Regulated PM with an impossible window is refused (negative)

- **Given** a regulated PM with a 12 month hard maximum
- **When** the user sets a window of April to May only and the last completion makes the maximum fall in November
- **Then** the save is refused with a message naming the conflict, and nothing is stored

### PMS-15-AC5: Empty or invalid window refused (negative)

- **Given** the form
- **When** the user selects no month, or a month list with a hole that the picker cannot express
- **Then** the save is refused with an inline error, and a window with all twelve months is treated as no window

### PMS-15-AC6: Permission and isolation (negative)

- **Given** a user without scheduling.edit and a user of organization B
- **When** they change the window of an organization A PM
- **Then** the first gets 403, the second gets 404, and `scheduling.pmschedule.edited` is not written

## Out of scope here

Forecast across windows (PMS-17, R4); non-month windows such as date ranges.

## Open questions

- Deferred due date: first day of window or the original anchor day (lean first day).

## Test notes

unit: in-window table including wrap, leap year, Auckland boundary. integration: deferral recorded on pm_cycle, isolation. e2e: window picker.

## Progress note (Run 4 R2)

- Built in R2 (commits 49fcf81, 2106713 and the R2b commit): AC4, AC5, AC6 built and tested; AC1/AC2/AC3 as PmCalendar rules (deferral to the window start, wrap over the year end, site-local boundary).
- Remaining: AC1-AC3 as non-generation need the R3 generator. The entry stays Open until then (fork K31).

## Resolution (Run 4)

- Evidence: Run 4 round R3 (R3a 9368d6b; R3b and the R3 close commit) on branch feature/20261104-wrenchwell-run4. R2 built AC4-AC6 and the calendar rules; R3 proves AC1-AC3 at generation: no cycle outside the season window, deferral to the window start in the site zone. Tests: PmGenerationTests PMS15_AC1, unit PmCalendarTests (year wrap, leap year, site-local boundary).
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
