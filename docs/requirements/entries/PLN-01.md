---
id: PLN-01
title: "Schedule board (day, week, month) with Schedule-to action"
module: "Planning (PLN)"
priority: Must
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/s3_rows.md row PLN-01; W/grounding_B2.md section 1 PLN-01 and Q3; docs/requirements/modules (Module B) PLN-01"
parent: "PLN-01 (Module B). Round R6."
decisions: ["Addendum D15", "Addendum D4", "Addendum D24", "Addendum D2"]
owner-overlap: "PLN-02 (reschedule history and guard), PLN-03 (capacity strip), PLN-04 (frozen week), PLN-06 (readiness chip), WOM-04 transitions (schedule), PLN-09 (site zone)"
screens: ["scr-pln-board", "scr-pln-schedule-dialog"]
components: ["Schedule board (standalone Signals component on CSS grid)"]
---

# PLN-01 - Schedule board (day, week, month) with Schedule-to action

## Requirement

Full source text: "Schedule board: day and week views by technician, crew or location. Every drag-and-drop action has a menu or keyboard action ('Schedule to...')". Run 4 adds a month view on the same grid (Addendum D15).

Screens: scr-pln-board (rows = people, crews or locations; columns = hours in the day view, days in the week and month views; an unscheduled tray beside the grid), scr-pln-schedule-dialog (the Schedule-to dialog: person or crew, date, start, duration; shows the hard-max guard and readiness). Permission area: scheduling (scheduling.view to see, scheduling.move to schedule, reschedule or unschedule; site-scoped). Technicians have no board (they use My day, PLN-07).

REUSE: work order `schedule` transition and `scheduled_start` (Modules.Work WorkOrderService.cs:316, 366; M030_WorkOrderCore.sql), assignment (Modules.Work WorkOrderAssignments.cs), site calendar and business minutes (Tenancy.Contracts BusinessClock.cs), site scope pattern (WorkAccess / AssetAccess), `row_version` 409/412 stale handling, lazy route pattern (frontend app.routes.ts), `@angular/cdk` is already a dependency (frontend package, no drag use found) [V grounding_A sections 4, 6]. NET-NEW: the board component (no calendar, week grid, board or date picker exists; grounded by search for calendar, datepicker, gantt, kanban, cdk-drag, DragDrop, planner), a `scheduled_end` write path (schedule takes start plus duration; today nothing writes `scheduled_end`), menu group Scheduling in nav (MenuGroup.id is a closed union, add deliberately), the `schedule_change` rows written by PLN-02.

Decision: one standalone Signals component on CSS grid, no calendar library (Addendum D15, D27). Drag-and-drop uses `@angular/cdk/drag-drop` only if already installed (confirm at build), otherwise native HTML5 drag. Drag and the Schedule-to dialog call ONE command (same permission, guard, audit and conflict handling). Below 760 px the board is a per-day list with drag off and the menu action on. The route is lazy so the initial bundle stays at 600 kB. Audit: `scheduling.schedulechange.moved` (and `.refused`, PLN-02); assignee changes reuse `workorders.assignment.*`, no double log. Every time shown carries the site zone label; positions use local dates so a DST week renders 23 or 25 hour days correctly.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: planners live in the week view; a board that cannot be used without a mouse fails the row text itself [V grounding_B2].
- Rosalie Thibodeaux [SME]: technicians see no planner screens; they see only their own orders in My day [V grounding_B2].
- Edge cases to cover [INF]: order with no estimate (default block, labelled "no estimate"); multi-day order; crew row (card shown once, capacity split per PLN-03); rows from different sites each in their own site zone; DST week; concurrent move (stale `row_version` returns 409 and names who changed it, no silent overwrite); closed, cancelled or sealed orders are not draggable; frozen week (PLN-04 confirm); regulated PM past its hard max (PLN-02).
- Whether a crew entity exists beyond `app.team` is [U]; lean: rows use teams (team_member dates) [V grounding_A section 4].

## Acceptance

### PLN-01-AC1: Drag schedules an unscheduled order

- **Given** a Planner with scheduling.move and a 3 h unscheduled order in the tray
- **When** they drag it to Tuesday 08:00 on Ana's row in the week view
- **Then** the order is Scheduled for Tuesday 08:00 (site-local, zone label shown) with `scheduled_end` = start + 3 h, assigned to Ana, one `scheduling.schedulechange.moved` audit row holds old and new values, and a "Saved" toast shows

### PLN-01-AC2: Keyboard path gives the identical result

- **Given** a user using only the keyboard
- **When** they select the card, press Enter to open the Schedule-to dialog, pick Wednesday and Ana, and confirm
- **Then** the result, permission check, guard and audit row are identical to a drag, and focus returns to the card

### PLN-01-AC3: Concurrent move is not overwritten

- **Given** two Planners viewing the same week
- **When** the second moves a card the first already moved
- **Then** the second gets a conflict message naming the first and the current slot, the card is not changed, and no audit row is written for the refused move

### PLN-01-AC4: No permission, no drag (negative)

- **Given** a Technician or a user with scheduling.view only
- **When** they open the board or call the move API
- **Then** drag handles and the Schedule-to menu are absent or disabled with a reason, and the API answers 403; for a record at a site outside their scope the API answers 404

### PLN-01-AC5: Narrow viewport and DST

- **Given** a viewport under 760 px, and a week that contains a DST change at the order's site
- **When** the board opens
- **Then** it shows a per-day list with drag off and the menu action on, and in the wide view a 23 or 25 hour day places cards by site-local time without shifting neighbours

### PLN-01-AC6: Tenant isolation

- **Given** organizations A and B
- **When** an A user loads the board or a B user requests an A order's schedule
- **Then** A sees only A's orders and rows, and B gets 404

## Out of scope here

Auto-assignment and optimisation (D5, later); Gantt and dependencies; offline use; push.

## Open questions

- Crew entity: lean teams.
- Drag library: CDK if already installed, else native HTML5 drag.

## Test notes

backend: schedule with duration writes scheduled_end; stale row_version refused. api: 403 without scheduling.move, 404 out of site and across organizations. frontend: board component spec; form key on the dialog. e2e: drag and keyboard path give the same result, @phone per-day list.

## Resolution (Run 4)

- Evidence: Run 4 round R6a (backend, frontend; the R6a commit) on branch feature/20261104-wrenchwell-run4. Schedule board (scr-pln-board): one standalone Signals component on CSS grid, lazy route, @angular/cdk/drag-drop only in its chunk; Day/Week/Month and People/Crews/Locations; unscheduled tray; capacity strip; every card has Schedule to... and Enter opens the dialog, arrow keys move focus; drag calls the same command; stale move answers 412 with the conflict banner; no permission no drag; below 760 px a per-day list; DST weeks positioned by local date; Technicians 403; tenant/site isolation. Tests: ScheduleCommandTests (PLN01_*), BoardAndAvailabilityTests, Run4RoundR6aTests; vitest pln-r6a; E2E run4-r6a (keyboard path, 320 px list).
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
