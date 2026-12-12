---
id: WOM-04
title: "Work order statuses and transition matrix"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R1a 79ca831 (tests 99fc579, schema 4128ed2); integration Run3 + E2E run3-r1.spec.ts green; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3/work/s2_rows.md row WOM-04; docs/requirements/modules/cmms-business-requirements.md line 50; A9 status transition matrix (accepted 2026-10-31); PD19, PD20"
parent: "WOM-04 (Module A). Evidence SME:MD; CMP; PR03 8.4."
decisions: ["Addendum D1", "BR PD19", "BR PD20"]
owner-overlap: "WOM-05 reasons, WOM-28/30/31 completion, closeout and reopen, WOM-37 bulk status, WOM-42 timestamps, WRQ-06 approval consume the matrix"
screens: ["scr-wom-detail", "scr-wom-status-reasons", "scr-wom-list"]
components: ["status-tracker"]
---

# WOM-04 - Work order statuses and transition matrix

## Requirement

Full source text: "Statuses default to: Draft, Pending approval, Approved, Planned, Scheduled, In progress, On hold, Completed, Closed, Cancelled, **Declined** (one name for a refused request or work order; the earlier name \"Rejected\" is retired). Admins may hide statuses they do not use, **but not one that an enabled feature needs** (for example Pending approval while approvals are on, On hold while holds are used, Completed while verification is required); the system blocks hiding it and says why. Each transition follows the matrix in A9, is permission-controlled, timestamped and logged. A reopened work order returns to In progress (accepted by the Orchestrator 2026-10-31, PR03)."

Screens: scr-wom-detail (status tracker and the transitions the user may take), scr-wom-status-reasons (admin: status visibility and reason lists), scr-wom-list (status filter). Permission area: work_orders (edit, approve, close plus verbs work_orders.verify, work_orders.reopen).

NET-NEW: no generic state machine exists; lifecycles are per-service checks plus a DB CHECK [V grounding_A section 2]. Copy the state-table pattern of FunctionalSpec_Wrenchwell_Custody_v1 (Transition, From, To, Who, Guards, Timer, Audit event) into the work order spec. REUSE: the freeze-trigger pattern `tg_custody_returned_freeze` for Closed, `ww-status-tracker` in shell/wizard, `ConcurrencyException` (412) with `row_version`. Matrix (A9): Draft to Pending approval, Approved, Cancelled; Pending approval to Approved, Declined, Cancelled; Approved to Planned, Scheduled, In progress, On hold, Cancelled; Planned and Scheduled to each other, In progress, On hold, Cancelled; In progress to On hold, Completed, Cancelled; On hold to the status it came from, Cancelled; Completed to Closed or back to In progress; Closed to In progress by reopen only; Cancelled and Declined to none.

Decision: the UI words are Cancelled and Declined; "Rejected" and "canceled" are legacy wording (grounding_B1 section 3 item 19). Decision: On hold stores the prior status per hold in the hold record, so a hidden or repeated prior status still resolves (falls back to Approved with a notice if the prior status was hidden later). Audit event names: workorders.workorder.submitted, approved, declined, planned, scheduled, started, held, resumed, completed, closed, cancelled, reopened.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: "on hold returns to where it came from" needs the prior status stored per hold, including a second hold in a row [V grounding_B1].
- Rosalie Thibodeaux [SME]: a technician sees only the transitions available to them (start, hold, complete), not the whole matrix [V].
- Walter Fontaine [SME]: Closed is reachable only through Completed and any required verification; no shortcut in bulk (WOM-37) [INF].
- Whether a hidden status can be un-hidden with open orders in it is [U]; lean: yes, orders keep their status.

## Acceptance

### WOM-04-AC1: Legal transition per the matrix

- **Given** an Approved order and a planner with work_orders.edit
- **When** they move it to Scheduled
- **Then** the order is Scheduled, the status time is recorded, and one audit event `workorders.workorder.scheduled` carries old and new status

### WOM-04-AC2: Illegal transition and permission refused (negative)

- **Given** an In progress order, a user choosing Closed, and a Technician without work_orders.close
- **When** each attempts the move
- **Then** In progress to Closed is refused with the message that Completed and any required verification come first, the Technician gets 403, the order is unchanged and no audit event is written

### WOM-04-AC3: Hold returns to where it came from

- **Given** a Scheduled order put On hold with a reason
- **When** the hold is released
- **Then** it returns to Scheduled, and `workorders.workorder.released` names both statuses

### WOM-04-AC4: Hiding a needed status is blocked

- **Given** approvals are on and an administrator on scr-wom-status-reasons
- **When** they hide Pending approval
- **Then** the save is blocked with the reason stated, and hiding an unused status succeeds with `workorders.status.hidden` audited

### WOM-04-AC5: Concurrent change and tenant isolation

- **Given** two planners with the same row version, and a user of organization B
- **When** both decide on the order and B asks for its id
- **Then** the second planner gets 412 with the current status shown, no double transition happens, and B gets 404

### WOM-04-AC6: Phone transitions

- **Given** a technician on a 320 px phone
- **When** they open scr-wom-detail
- **Then** only start, hold and complete are shown as large buttons and the tracker wraps without sideways scroll

## Out of scope here

Approval rules (WOM-34, R3); verification and reopen windows (WOM-28, WOM-31, R5/R6); bulk status (WOM-37, R7).

## Open questions

- Whether a status hidden after use can be restored: lean yes (no data change).

## Test notes

backend: matrix table-driven test of every pair, freeze trigger. api: permissions, 412, 404. e2e: transitions, hide-block message, @phone.
