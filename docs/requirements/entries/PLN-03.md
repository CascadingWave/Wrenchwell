---
id: PLN-03
title: "Availability, leave and capacity"
module: "Planning (PLN)"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/s3_rows.md row PLN-03; W/grounding_B2.md section 1 PLN-03; Module B PLN-03"
parent: "PLN-03 (Module B). Round R6."
decisions: ["Addendum D16", "Addendum D24", "Addendum D4"]
owner-overlap: "PLN-01 (capacity strip on the board), PLN-08 (site holidays), PLN-15 (crafts), PLN-10 (digest on overlap)"
screens: ["scr-pln-availability", "scr-pln-board"]
components: []
---

# PLN-03 - Availability, leave and capacity

## Requirement

Full source text: "Technician availability: shifts, work schedules and absences; capacity against estimated hours; an overload warning, not a block".

Screens: scr-pln-availability (working hours template per person, leave entries), scr-pln-board (capacity strip). Permission area: scheduling (scheduling.availability to create, edit or remove entries; scheduling.view to see capacity). A leave reason is shown to a Planner only as "Absent" unless the user also holds the administer verb [SME].

REUSE: site business calendar and exceptions (Tenancy.Contracts BusinessClock.cs; tables business_calendar, _day, _exception), team membership dates and qualification expiry (app.team_member, app.qualification) [V grounding_A sections 2, 4]. NET-NEW: `person_availability` (working-hours template per person with effective dates, plus leave and absence entries with type and dates; none exists, grounded by search for shift, availability, leave, holiday, working hours), the capacity calculation (available hours minus scheduled estimated hours per day), the capacity strip as numbers plus a CSS bar (no chart library).

Decision: leave approval is out of scope; entries are made by a Planner or Supervisor (Addendum D16, RS: roles). Site holidays and shutdown days come from the site calendar, never retyped. Over-allocation is a warning, never a block. No schedule defined shows "capacity not set" and no warning. Orders with no estimate count as 0 hours and show "n unestimated". Audit: `scheduling.availability.created`, `scheduling.availability.edited`, `scheduling.availability.removed`. A leave entry added over scheduled orders badges the cards and sends one digest to the Planner; nothing moves.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: "do not count hours I cannot work" is the whole point of capacity [V grounding_B2].
- Rosalie Thibodeaux [SME]: leave reasons are private; a planner needs to know "absent", not why [SME].
- Edge cases [INF]: part-day absence; night shift attributed to its start date; crew capacity is the sum of members; entries for an inactive person are refused; leave spanning a DST change; overlapping leave entries merge in the display.
- Skill levels and absence-request approval are after Run 4 [INF].

## Acceptance

### PLN-03-AC1: Over-allocation warns, does not block

- **Given** Ana works 8 h on Tuesday and has 6 h booked
- **When** a Planner schedules a 4 h order to her that day
- **Then** the strip shows "10 h scheduled, 8 h available", a warning appears, and the save succeeds

### PLN-03-AC2: Leave day asks for confirmation

- **Given** Ben has leave on Wednesday
- **When** a Planner schedules an order to Ben on Wednesday
- **Then** the board marks him unavailable, asks for confirmation, and on confirm saves with a flag

### PLN-03-AC3: Leave over booked work

- **Given** Ana has three orders on Thursday
- **When** a Supervisor enters leave for Thursday
- **Then** the three cards show a badge, the Planner gets one digest, nothing moves, and `scheduling.availability.created` is audited

### PLN-03-AC4: No schedule, no false capacity

- **Given** a person with no working-hours template
- **When** the board is opened
- **Then** the strip says "capacity not set" and raises no overload warning

### PLN-03-AC5: Permission and tenant isolation (negative)

- **Given** a Technician, a Planner without scheduling.availability, and a user from another organization
- **When** each tries to create a leave entry, or reads another organization's entries
- **Then** the first two are refused (403) and the third gets 404; no entry is written

### PLN-03-AC6: Capacity respects site scope

- **Given** a Planner limited to Site A
- **When** the capacity strip and its API load
- **Then** only Site A people appear and Site B totals are not included in any sum

## Out of scope here

Leave approval workflow; overtime; skill levels; OR conditions.

## Open questions

- Absence requests by technicians: lean supervisor entry only.

## Test notes

backend: capacity arithmetic table (part day, night shift, unestimated). api: 403/404 cases. e2e: warning path.

## Resolution (Run 4)

- Evidence: Run 4 round R6a (backend, frontend; the R6a commit) on branch feature/20261104-wrenchwell-run4. Availability, leave and capacity (scr-pln-availability): working-hours templates (no overlap, 23P01 -> 422) and leave entries (reason private to scheduling.availability), remove with reason; capacity = pattern minus leave minus closed site days, unestimated counted 0 and flagged, no pattern = capacity not set and no warning, crew = sum of members; over-allocation warns only; a leave day or outside working hours asks for confirmation; leave entered over booked jobs flags the cards and sends one planner notice, moving nothing; site scope and isolation. A multi-day order counts on its start day (the spec's 'spread evenly' default, marked to confirm, is not built - listed). Tests: BoardAndAvailabilityTests; vitest pln-r6a; E2E run4-r6a.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).

## Gate 4 hardening (Run 4)

- Evidence: Gate 4 commits 43bcc15 (Compliance/Security fixes, M057) and 5d72177 (self-close review fixes) on branch feature/20261104-wrenchwell-run4. G4-C3: availability entries for every site need scheduling.availability on all sites, and their reason text shows only to all-sites holders. Tests: Gate4Stream3Tests.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the Gate 4 head); not yet live-verified in an orchestrator walk (Gate 5).
