---
id: REF-31
title: "Day counting: site-local dates, start day 0, last day inclusive, no roll, as clock template data"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R3"
status: Resolved
source: "F5 file row REF-31 (PLN-09; PMS-21; PLN-08; PR03 3.9, 4.4, 4.8); grounding G3 (REF-31); Addendum RR13"
tag: REUSE
decisions: ["RR13", "RR12", "RR4"]
owner-overlap: "REF-29 (templates carry the parameters), REF-32 (zone), REF-34 (resume day), REF-26 (date vectors), PLN-08 and PLN-09 (engine)"
screens: ["Appliance clocks panel (explanation lines)", "Clock template list (counting parameters)"]
components: ["ClockComputation.ComputeDue", "SiteDateMath", "clock template item start_day_counts, end_inclusive, roll", "clock_dates_v1 vectors"]
---

# REF-31 - Day counting

## Requirement

Working default: deadline date = start date plus N calendar days, where both are **site-local dates**; the start day is day 0; completing on the deadline date is on time; no roll for weekends or holidays (exclusions never move a regulated maximum). Month-based lengths use calendar months with the short-month rule. The three choices (does the start day count, is the last day inclusive, does a non-working day move the date) are stored as clock-template parameters, marked unverified until counsel confirms.

Priority (F5 file): Must (Pack-1)

Source (F5 file): PLN-09; PMS-21; PLN-08; PR03 3.9, 4.4, 4.8; SME:CL, AR

Open question (F5 file): Counsel to confirm the counting convention (Q1)

## Grounding

Tag: REUSE (engine) plus pack data and tests. `ComputeDue` is a pure function of rule, site-local start date and calendar (`Work.Contracts/ClockContracts.cs:79-150`); days add to a date, so a span across a US clock change is date arithmetic, not 24-hour blocks; months clamp to the month end through `SiteDateMath.AddMonths` (`Tenancy.Contracts/SiteDateMath.cs:93-100`); `roll none` never moves the date. The engine maximum length is rule data (`clocks.engine max_length 3660`, `system-seed.json:564-565`). Tests exist (`Tests.Unit/Run4/ClockComputeDueTests.cs`, `SiteDateMathTests.cs`).

- F5-REF-31-1: the pack manifest defaults are exactly the working default (`start_day_counts false`, `end_inclusive true`, `roll none`, `PackClockReviewTemplates.cs:209-212`); R3 ships them explicitly on every item.
- F5-REF-31-2: `ComputeDue` writes "No site calendar; Monday to Friday assumed" and a working-day line even with roll none (`:84-88,116-132`); noisy but harmless; the clock panel hides working-day lines for `roll none` templates.
- F5-REF-31-3: the "unverified" marking has no column; it is carried in the citation text, the template chip and the pack notice.

## Design

- Content only: the three parameters on every `ref84.*` item; no counting number in code.
- Tests: the F5 dates run through `ClockComputation.ComputeDue` using the shipped content values and a stub calendar (`clock_dates_v1` vectors, REF-26): 31 Jan 2026 + 30 days = 2 Mar 2026; 1 Nov 2026 + 120 days = 1 Mar 2027; 7 Mar 2026 + 10 days = 17 Mar 2026 (the US clock changes 8 Mar 2026); 31 Jul 2026 + 7 months = 28 Feb 2027; start 31 Dec 2026 chronic (fixed 1 Mar) = 1 Mar 2027; `end_inclusive false` nine-month item due the day before the month anniversary.
- A counsel change to a convention is a new template version (REF-29), never an edit of a running clock.
- No endpoint, no table, no audit event of its own; the panel shows the explanation lines the engine writes.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette (counsel lens) [SME]: three choices, all unverified; make them visible to the person who confirms them, one place [INF, U].
- Priya (admin lens) [SME]: a due date that moves with the weekend is a due date I cannot defend; no roll [INF].

## Acceptance

### REF-31-AC1: the four source date cases (source acceptance)
- **Given** shipped templates with length 30 days, 120 days, 10 days and 7 months and counting parameters start day 0, last day inclusive, roll none, and a site calendar with weekends
- **When** the due dates are computed for start 31 Jan 2026 (30 days), 1 Nov 2026 (120 days), 7 Mar 2026 (10 days) and 31 Jul 2026 (7 months)
- **Then** the due dates are 2 Mar 2026, 1 Mar 2027, 17 Mar 2026 and 28 Feb 2027, and none moves for a weekend or holiday

### REF-31-AC2: completing on the deadline date is on time
- **Given** a `ref84.repair` clock started 1 Mar 2027 with due 31 Mar 2027
- **When** the follow-up passes on 31 Mar 2027 and, in another case, on 1 Apr 2027
- **Then** the first is on time and the second is breached on 1 Apr and stays open and visible, never auto-closed

### REF-31-AC3: counting parameters are data on every shipped template
- **Given** the shipped content
- **When** the structural test reads each `ref84.*` item
- **Then** `start_day_counts`, `end_inclusive` and `roll` are present, equal to the working default, and an item with `roll` other than `none` fails the test for a regulated template

### REF-31-AC4: a convention change creates a new version (negative for running clocks)
- **Given** a running clock with `end_inclusive true` and a content update setting `end_inclusive false` effective 1 Jul 2027
- **When** Dana Whitfield adopts the content
- **Then** the running clock keeps its due date, a clock started 2 Jul 2027 uses the new convention, and the change is audited as a new template version

### REF-31-AC5: permission and cross-organization (negative)
- **Given** a user with `clocks.view` only, and a Bravo administrator
- **When** the first posts `POST /clocks/templates` with a different `roll`, and Bravo reads Alpha's template counting parameters
- **Then** the first gets 403; Bravo gets 404; an administrator with `clocks.administer` in Alpha gets 201 for a customer template without changing the shipped one (NC1, NC2)

### REF-31-AC6: replay and concurrency
- **Given** the same start event processed twice and two requests computing the same due date at once
- **When** the clock is created
- **Then** one clock exists with one due date; the computation is pure so both requests return equal values

## Deferred

Counsel confirmation of the three conventions (Q1) is a release gate, not code. The resume-day convention after a pause is REF-34.
