---
id: WOM-34
title: "Approval before work, by type or cost threshold"
module: "Work orders (WOM)"
priority: Should
phase: run3
slice: S2
status: Closed
resolution: "R3 (tests 33e203b, 3c5e929; code 3114b11, 55571c0, R3 close commit); integration Run3 708/708 + link limits, E2E run3-r3a, run3-r3b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 102; PR03 5.7; Run 3 Architecture Addendum D1, D12, D13"
parent: "WOM-34 (Module A). Depends on WOM-02 (estimated cost), WOM-04, WOM-06, WOM-33, WOM-41."
decisions: ["D1", "D12", "D13"]
owner-overlap: "WOM-34 owns approval rules and the Pending approval step; WOM-04 owns the status matrix; WOM-33 owns the notice"
screens: ["scr-wom-approval", "scr-wom-add", "scr-wom-detail"]
components: []
---

# WOM-34 - Approval before work, by type or cost threshold

## Requirement

Full source row text (Module A line 102): "Approval before work, by type or cost threshold. The work order carries an **estimated cost** (WOM-02) that the threshold tests. An **emergency exemption** lets work start without prior approval, with after-the-fact approval required within an admin-set time and reported. **Default: no thresholds** (none set until an admin sets them)."

Screens: scr-wom-approval (approver queue, approve or decline with reason) with settings for thresholds, scr-wom-add and scr-wom-detail (status Pending approval). Permission area: `work_orders` with `approve` (existing action `approve`, sensitive) held by Supervisor/Approver.

REUSE: the Actions vocabulary (`approve` is a sensitive action) and the separation-of-duties idea in TransferService.cs:289; approver lookup pattern `ApproversAsync` (TransferService.cs:339-340); rule data via `RuleLookup` for thresholds [V grounding A sections 3, 4, 7]. NET-NEW: `work_order_approval` (requested_by, decided_by, decision, reason, after_the_fact flag), threshold settings by type and cost, the lapsed after-the-fact list.

Decision: default is no thresholds; with none set, no approval is required.
Decision (RS: roles, audit): the requester of the order cannot approve their own order; a delegate approves only inside a recorded delegation (PLT-17); each decision is audited with `workorders.workorder.approved` or `workorders.approval.declined`.
Decision: if the estimate grows after approval and crosses the threshold, approval is requested again and the order returns to Pending approval.
Decision: an emergency exemption starts work without approval but creates an after-the-fact approval due within the admin-set time; lapsed ones appear on a list for the supervisor and operations leader.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: an estimate that grows past the threshold after approval must re-trigger approval [V grounding B1].
- Raymond Guidry [SME]: after-the-fact approvals that lapse must appear on a list [V].
- Priya Nair [SME]: approver rights are per site; an approver outside the site cannot see the order (404) [V].
- Approval means before work; verification means after work. The screens keep the two words apart [V grounding B1 section 4].

## Acceptance

### WOM-34-AC1: Threshold sends the order to Pending approval

- **Given** an admin-set threshold of an amount for a type, and an order with an estimated cost above it
- **When** the order is submitted
- **Then** it goes to Pending approval, the approvers are notified, and an approval by an approver sets Approved with `workorders.workorder.approved`

### WOM-34-AC2: No thresholds, no approval

- **Given** no thresholds are set
- **When** an order of any cost is created
- **Then** no approval is required and no approval record exists

### WOM-34-AC3: Own approval and tenant (negative)

- **Given** the requester of the order, a user without `work_orders.approve`, and an approver of organization B
- **When** each tries to approve
- **Then** the requester is refused, the unpermitted user gets 403, organization B gets 404, and the status does not change

### WOM-34-AC4: Emergency exemption and lapse

- **Given** an Emergency order started without approval and an admin-set window
- **When** the window passes without a decision
- **Then** the order appears on the lapsed after-the-fact list, the supervisor is notified once, and `workorders.approval.lapsed` is written

### WOM-34-AC5: Phone and slow link

- **Given** an approver on a 320 px phone on a slow link
- **When** they approve from the notice link and the save fails
- **Then** the screen shows Not saved with Retry, one approval results, and the estimated cost and reason are visible without sideways scroll

## Out of scope here

Rules-engine approvals (PLT-55 to 61, Run 4). Multi-level approval chains (not in the row).

## Test notes

backend: threshold check on estimate change, lapse job with a fake clock, own-approval refusal. api: 403/404. e2e (@phone): approve and retry.
