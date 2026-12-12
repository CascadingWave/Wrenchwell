---
id: WOM-14
title: "Failed or flagged step creates a follow-up and notifies"
module: "Work orders (WOM)"
priority: Should
phase: run3
slice: S2
status: Closed
resolution: "R4 (tests a2464f0, c1d3fb6; code 424a445, b4f370e, 8ed3041, R4 close commit); integration Run3 943/943, E2E run3-r4a, run3-r4b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 66; Run 3 Architecture Addendum D7"
parent: "WOM-14 (Module A). Depends on WOM-01, WOM-13, WOM-32, WOM-33, WOM-47, WOM-08."
decisions: ["D7", "D12"]
owner-overlap: "WOM-14 owns the built-in behaviour of a checklist step; WOM-32 shares the follow-up creation routine; WOM-33 delivers the notice"
screens: ["scr-wom-execute", "scr-chk-template-editor"]
components: []
---

# WOM-14 - Failed or flagged step creates a follow-up and notifies

## Requirement

Full source row text (Module A line 66): "A failed or flagged step can create a follow-up work order and/or notify designated people."

Screens: scr-wom-execute (Create follow-up on a failed step) and scr-chk-template-editor (per step: notify roles, allow follow-up). Permission area: `work_orders` (create) for the follow-up and `checklists` (edit) for step settings.

REUSE: `INotifier` and escalation targets of role, team or user [V grounding A section 7]. NET-NEW: `work_order_step` failure link, the shared creation routine with closeout follow-up (WOM-32). Built in; the workflow rules engine (PLT-55 to 61) is not used.

Decision: one follow-up may cover several failed steps (the technician selects them), to avoid flooding the backlog.
Decision: if an open follow-up already exists for the same asset and step, it is offered first and a second one is created only on an explicit choice.
Decision: failing a safety step can offer to put the asset out of service (WOM-47); that is a separate confirmed action with a reason, not automatic.

Amendment AM-24 (Run 9): the requirement now reads "A failed step, or a reading outside its stored limits (limits from pack data or the asset class), creates a flag and, by an explicit setting per step, notifies designated people and can create a follow-up work order (PEN-44)." The source line above is kept; status unchanged (Closed).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: one follow-up per failed step floods the backlog; allow one covering several [V grounding B1].
- Walter Fontaine [SME]: failing a safety step must be able to lead to out of service via WOM-47 [V].
- Rosalie Thibodeaux [SME]: the follow-up is one tap from the failed step, with the step's photo and note carried over [INF].
- Priya Nair [SME]: the notified people are only those with access to the record's site [INF].

## Acceptance

### WOM-14-AC1: Follow-up from a failed step

- **Given** a pass/fail step marked fail
- **When** the technician taps Create follow-up
- **Then** a work order is created linked to the parent order and the step, carrying the step note and photos, and `workorders.workorder.follow_up_created` is written on both sides

### WOM-14-AC2: Notify designated roles

- **Given** a step configured to notify named roles
- **When** it fails
- **Then** those people at the site are notified by email and in-app once, and nobody outside the site scope or organization receives anything

### WOM-14-AC3: Duplicate guard and permission (negative)

- **Given** an open follow-up for the same asset and step, and a user without `work_orders.create`
- **When** another failure occurs and the user tries Create follow-up
- **Then** the existing follow-up is offered instead of a new one, and the unpermitted user receives 403

### WOM-14-AC4: One follow-up for several steps

- **Given** three failed steps selected
- **When** the technician creates one follow-up
- **Then** exactly one work order exists, linked to the three steps

### WOM-14-AC5: Phone and slow link

- **Given** a technician on a 320 px phone on a slow link
- **When** they tap Create follow-up twice because the response is slow
- **Then** exactly one follow-up exists (client operation id), and a failed attempt shows Retry

## Out of scope here

Rules-engine automation (PLT-55 to 61). Automatic out of service (WOM-47 handles the explicit action).

## Test notes

backend: shared routine with WOM-32, duplicate guard, recipients. api: 403, idempotent replay. e2e (@phone): create follow-up.
