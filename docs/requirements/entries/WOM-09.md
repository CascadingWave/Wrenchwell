---
id: WOM-09
title: "Assign work to people or groups, in batches, or leave in an unassigned queue"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R3 (tests 33e203b, 3c5e929; code 3114b11, 55571c0, R3 close commit); integration Run3 708/708 + link limits, E2E run3-r3a, run3-r3b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 55; Run 3 Architecture Addendum D1, D12"
parent: "WOM-09 (Module A). Depends on WOM-11 (qualification warning), WOM-33 (assignment notice), WOM-37 (bulk assign), WOM-41 (who may pick)."
decisions: ["D1", "D12", "D5", "D6"]
owner-overlap: "WOM-09 owns assignment and the unassigned queue; WOM-11 owns the qualification warning; WOM-33 owns the notice; WOM-37 owns the bulk list action"
screens: ["scr-wom-assign", "scr-wom-my-work", "scr-wom-bulk"]
components: []
---

# WOM-09 - Assign work to people or groups, in batches, or leave in an unassigned queue

## Requirement

Full source row text (Module A line 55): "Work can be assigned to one or more people or to a group, in batches, or left in an unassigned queue that permitted technicians can pick from."

Screens: scr-wom-assign (assignment with qualification warning), scr-wom-my-work (technician list, phone first, includes the unassigned queue the person may pick from) and scr-wom-bulk (batch assign). Permission area: `work_orders` with `work_orders.assign` for planners and a pick verb for technicians [INF].

REUSE: teams `app.team` and `app.team_member` (Modules.Identity/TeamsAndIpAllow.cs) as the group; site-scoped permission helpers; `INotifier` for the planner notice [V grounding A sections 4, 7]. NET-NEW: `work_order_assignment` (person or team, assigned_by, assigned_at, ended_at), the unassigned queue query, the pick action. No auto-assignment (D5).

Decision: the pick action uses the work order row version; the second technician receives "already taken", never a silent double assignment.
Decision: a group assignment names who owns time entry and completion: the technician who starts the work records time and marks Completed; other members may add their own time entries.
Decision (RS: roles): a technician may pick only orders at a site where they hold the pick permission and, if the type requires a qualification, the warning of WOM-11 applies but does not block.
Decision: when an assignee is deactivated (PLT-15) their open orders are flagged and shown to the planner, and may be returned to the unassigned queue by a planner action, not automatically.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: two technicians pick the same job at the same moment; the second sees "already taken" [V grounding B1].
- Marcus Delacroix [SME]: a group assignment needs a rule for who owns time entry and completion [V].
- Priya Nair [SME]: the unassigned queue must list only orders at the technician's sites; a forced id from another site answers 404 [V].
- Walter Fontaine [SME]: every assignment, reassignment and pick is an audit row with who and when [INF].

## Acceptance

### WOM-09-AC1: Pick from the unassigned queue

- **Given** an unassigned work order at the technician's site
- **When** a permitted technician picks it on a phone
- **Then** it is assigned to them, the planner is notified, and `workorders.assignment.picked` is written

### WOM-09-AC2: Batch assignment to a group

- **Given** a planner selects ten orders
- **When** they assign the batch to a team
- **Then** all ten show the team as assignee, one `workorders.assignment.assigned` event per order is written, and an order the planner cannot assign is listed as refused while the rest succeed

### WOM-09-AC3: Concurrent pick and permission (negative)

- **Given** two technicians pick the same order at the same moment, a technician without the pick permission, and a user of organization B
- **When** each acts
- **Then** one succeeds and the other sees "already taken", the unpermitted technician gets 403, organization B gets 404, and exactly one assignment exists

### WOM-09-AC4: Deactivated assignee

- **Given** an assignee is deactivated
- **When** the planner opens their orders
- **Then** the orders are flagged as having no active assignee and can be returned to the unassigned queue with `workorders.assignment.released`

### WOM-09-AC5: Phone and slow link

- **Given** a technician on a 320 px phone on a slow link
- **When** they tap Pick and the save fails
- **Then** the row shows Not saved with Retry, the retry creates one assignment (client operation id), and the list does not scroll sideways

## Out of scope here

Auto-assignment (D5). Skills routing (PLN-15). The qualification warning itself (WOM-11).

## Test notes

backend: row-version race on pick, group ownership rule. api: permission and 404 across sites and organizations. e2e (@phone): pick and retry. Isolation test for `work_order_assignment`.
