---
id: PLN-02
title: "Dates, reschedule history and hard-max guard"
module: "Planning (PLN)"
priority: Must
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/s3_rows.md row PLN-02; W/grounding_B2.md section 1 PLN-02; Module B PLN-02 (PR03 3.9, 5.4, 7.5)"
parent: "PLN-02 (Module B). Round R6."
decisions: ["Addendum D15", "Addendum D5", "Addendum D6", "Addendum D4"]
owner-overlap: "PLN-01 (board command), PMS-03 (hard maximum), PMS-13 (protected attributes), PLN-04 (freeze), PLN-09 (site-local dates), WOM-07 (due date)"
screens: ["scr-pln-schedule-dialog", "scr-pln-board", "scr-wom-detail"]
components: []
---

# PLN-02 - Dates, reschedule history and hard-max guard

## Requirement

Full source text: "A work order has a due date, a scheduled date and time, and an estimate. Rescheduling keeps history; a reason is prompted only on a manual reschedule to a date after the original date (PR03 3.9). A reschedule or drag that would pass the hard maximum of a regulated PM warns or blocks (admin-set per PM) and never moves the maximum. Reschedule re-checks parts reservations (PR03 5.4). Writes to the due date record the actor type (PR03 7.5)".

Screens: scr-pln-schedule-dialog (reason prompt, guard message), scr-pln-board (flagged cards), scr-wom-detail (schedule fields and history panel). Permission area: scheduling (scheduling.move to reschedule; the guard mode is set per PM by scheduling.administer under the PMS-13 change gate).

REUSE: `scheduled_start` and the `schedule` transition (Modules.Work WorkOrderService.cs:316, 366), `config_list` kind reason for the reschedule reason list (Modules.Config; the WOM-05 pattern), actor kinds (`ActorKinds`, SharedKernel Core.cs), audit writer in the caller's transaction (Audit.Contracts) [V grounding_A sections 1, 4, 5]. NET-NEW: append-only `schedule_change` rows (from, to, reason, actor, actor kind, guard result), the hard-max comparison (reads the PM's hard maximum from PMS-03 data, never a literal), the parts re-check as a seam (S3 records "not checked" until Run 5; Addendum D12 events).

Decision: moving earlier needs no reason; moving later by a person needs a reason from the admin list; a rule or import move needs no prompt and records the actor kind (rule, import). Block mode refuses a move past a regulated hard max with a message citing the maximum and its source, and `scheduling.schedulechange.refused` is audited. Warn mode asks for confirmation and a reason; the order stays flagged. The PM's maximum is never changed by a move (changing it is a protected attribute, PMS-13, RS). The due date of a regulated generated order is not editable here; recommend no (RS, conservative). Dates compare in the site zone as local dates (D4). Audit: `scheduling.schedulechange.moved`, `scheduling.schedulechange.refused`.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Brennan [SME]: a drag past the legal limit must be refused with the limit quoted, and nothing the planner does may move the limit [V grounding_B2].
- Marcus Delacroix [SME]: prompting a reason on every move teaches planners to type junk; prompt only on later manual moves [V Module B].
- Edge cases [INF]: bulk reschedule evaluates each order and lists the blocked ones; exclusions (PLN-08) never move a regulated maximum; a rule or import move records the actor kind; moving back out of the frozen week is not a break-in (PLN-04).
- Whether the due date of a non-regulated order may be edited by the planner is [U]; lean: yes with audit (WOM-07).

## Acceptance

### PLN-02-AC1: Earlier move needs no reason

- **Given** an order scheduled March 10
- **When** a Planner moves it to March 8
- **Then** no reason is asked, `schedule_change` keeps both values, and `scheduling.schedulechange.moved` is audited

### PLN-02-AC2: Later manual move needs a reason

- **Given** the same order
- **When** a Planner moves it to March 12 with no reason, then again with a reason from the list
- **Then** the first attempt is refused with an inline error on the reason field and nothing changes; the second saves with the reason; a rule-made move to March 12 needs no prompt and records actor kind rule

### PLN-02-AC3: Hard max blocks (negative)

- **Given** a regulated PM with hard max March 31 in block mode
- **When** a Planner drags its order to April 2, in the dialog or by keyboard
- **Then** the move is refused, the message cites March 31 and its source, `scheduling.schedulechange.refused` is audited, and the PM's maximum is unchanged

### PLN-02-AC4: Hard max warns

- **Given** the same PM in warn mode
- **When** the Planner confirms the move to April 2 with a reason
- **Then** the order is moved, flagged past the maximum, the override is audited with the reason, and the supervisor sees the flag on the board

### PLN-02-AC5: History and parts seam

- **Given** an order moved three times
- **When** the history panel is opened and a reschedule is saved
- **Then** the panel lists each change with from, to, reason, actor and actor kind in site-zone time, and the parts re-check shows "not checked" until stock exists

### PLN-02-AC6: Tenant isolation and site scope

- **Given** organizations A and B, and a user limited to Site A
- **When** they read a history of a Site B or other-organization order
- **Then** the API answers 404

## Out of scope here

Real stock reservation re-check (Run 5); deadline-clock changes (rules cannot alter clocks, PLT-58).

## Open questions

- Due date edits on regulated orders: lean no.

## Test notes

backend: guard modes with a table of dates; reason rule; actor kind recorded; hard max never written by a move. api: 404 across organizations and sites, 403 without scheduling.move. e2e: block and warn paths, keyboard.

## Resolution (Run 4)

- Evidence: Run 4 round R6a (backend, frontend; the R6a commit) on branch feature/20261104-wrenchwell-run4. Schedule-to dialog and command (decision table SC1-SC10): scheduled_end = start + estimate or default block, earlier move no reason, later manual move needs a reason, hard maximum block refuses with the cited date and records a refused schedule_change row, warn needs confirm + reason (override), append-only schedule_change history on the dialog and work order detail, parts seam PmRescheduled, idempotent clientOperationId, tenant and site scope. Tests: ScheduleCommandTests, R6aIsolationTests; vitest pln-r6a; E2E run4-r6a.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).

## Gate 4 hardening (Run 4)

- Evidence: Gate 4 commits 43bcc15 (Compliance/Security fixes, M057) and 5d72177 (self-close review fixes) on branch feature/20261104-wrenchwell-run4. G4-C1 (K159): the Run 3 schedule transition is refused 409 schedule_use_planning for PM-cycle orders and at freeze-rule sites; the detail Schedule button opens Schedule to... (CR-6: keyed on pmCycleId). G4-C2 (K162): due-date changes of regulated or hard-max PM orders need work_orders.override. G4-C5: every evaluated actor gives the reasons, and isOverride follows the hard-max warning. G4-C9: the guard checks the scheduled end date. Tests: Gate4Stream3Tests, Gate4SelfReviewTests CR6_*, schedule-route-g4/cr6 specs.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the Gate 4 head); not yet live-verified in an orchestrator walk (Gate 5).
