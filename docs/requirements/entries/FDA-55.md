---
id: FDA-55
title: "Floor view"
module: "Pack D Food F2 (FDA)"
priority: Should
phase: run15
slice: "F2"
round: "R8"
status: Resolved
source: "F2 row FDA-55; grounding G5 (FDA-55); Addendum PD16 (tap target to be set), PD29; spec R8 4.7"
tag: PARTIAL
decisions: ["PD16","MOB-24","MOB-24-R8","PD30"]
owner-overlap: "FDA-13..18 (R6 sanitation and release orders), FDA-25 (R6 PM link makes calibrations orders), FDA-36 (R7 review tasks), FDA-31 (scan landing)"
screens: ["food/floor"]
components: ["FoodFloorService (GET /api/v1/food/floor)","My day seam","ReviewTaskService list","frontend features/food floor list (lazy route)","setting food.floor_tap_target"]
---

# FDA-55 - Floor view

## Requirement

A technician screen for a shift lists the food-pack jobs for that person or crew (sanitation tasks, calibrations due, release checklists pending) in one list, each completed by scan and no more than the closeout taps agreed for routine work. Acceptance (F2): from the list, a sanitation task with no problem completes in no more than the target agreed at kickoff (working default 3 taps for a routine closeout). Priority: Should (Pack-1). Source: MOB-24; PD16. Open: the real tap target is set with a practitioner. Not a second inbox (Rosalie).

## Grounding

- "My day" lists work orders only (`Scheduling.Contracts/PlanningContracts.cs:270-278`, re-read); review tasks list separately (`Work/ReviewTaskService.cs`, per grounding); calibrations are orders once R6 links the PM (PD26).
- Frontend has per-pack lazy folders (`frontend/src/app/features`, re-read: fleet, healthcare, refrigerant, safety).

## Design

- `GET /api/v1/food/floor?siteId=` (area `food`, view): one composed read, no write, no inbox; items assigned to the caller (technician: own and crew; supervisor: site) from My day orders on Food-flag or Food-class assets or Food PMs, open review tasks queued to the caller's roles, and the caller's draft calibration records. Each item: kind, title, asset, due, state words, link target; completion on the existing screens.
- Lazy frontend route `food/floor`; one list; scan button to the existing scan route; initial bundle stays within 600 kB.
- Tap count is measured by an E2E spec against `food.floor_tap_target` (default 3, data, "to be set with a practitioner"); the spec reads the setting, so the number is not in code.
- An Auditor or any user with no assignment sees an empty list.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Floor lens (Rosalie Thibodeaux persona): count the taps, gloves wet, one list, scan to complete [SME]. Planner lens (Marcus Delacroix persona): do not create a second inbox; it is a filter of what exists [SME]. Offline is Pack-2 (PD30); the floor list is online only and the risk for coolers is disclosed.

## Acceptance

### FDA-55-AC1: one list for a technician
- **Given** Cedar Valley Foods (organization Alpha, synthetic), site Plant 1 (America/Chicago), the Food pack on, Tom Becker assigned a sanitation order, a calibration PM order for T-101 and queued to a review role, and Aisha with a draft calibration
- **When** Tom opens the floor list for Plant 1
- **Then** one list shows his three items sorted by due, overdue first, each with kind and state words and a link to its existing screen; Aisha's draft calibration appears only for her; no write happened

### FDA-55-AC2: routine closeout within the tap target
- **Given** `food.floor_tap_target` 3 and a sanitation order with no problem
- **When** the E2E spec completes it from the list by scan
- **Then** the recorded taps are at most the setting; with the setting 2 the same spec fails with the count, proving the number is read from data

### FDA-55-AC3: no assignment, wrong scope and tenant isolation (negative)
- **Given** Ravi Menon (Auditor), a user scoped to another site, the pack off at a third site, and Nadia Cole (Administrator of organization Bravo) with a technician in Bravo
- **When** each opens the floor list for Plant 1 (or the third site), and the Bravo technician requests Alpha's site id
- **Then** the Auditor sees an empty list; the other-site user, the pack-off site and the Bravo technician get 404 (same body as unknown) and no Alpha item appears in her own list; control: Tom's own list shows his items

## Resolution (Run 15 R8)
Resolved in the Run 15 R8 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R8 STOP IDLE); evidence: tests FDA55_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
