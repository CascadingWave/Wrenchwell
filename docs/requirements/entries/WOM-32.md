---
id: WOM-32
title: "Follow-up work order created from closeout in one step"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R6 (R6a red 26ceb49, code 7caca55, E2E fix fd23497; R6b red 26f5bef, code and R6 close commit); full suite 3811/3811 (unit 1432, structural 187, integration incl. Run3 1270), frontend 738/738, E2E 154/154 on a fresh database (run3-r6a, run3-r6b green; MOB-24 3 taps measured by the Playwright harness at 320 x 640, not practitioner-validated), 0 failed requests on 36 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3 s2_rows.md WOM-32; cmms-business-requirements.md line 94; Architecture Addendum v1 D7; round R6"
parent: "WOM-01 (creation sources). Row: 'A follow-up work order can be created from closeout in one step, linked to its parent.'"
decisions: ["D7", "Q6", "Q13"]
owner-overlap: "WOM-32 owns the closeout follow-up action; WOM-14 (R4) owns failed-step follow-up and shares the creation routine; WOM-01 owns source = follow-up"
screens: ["scr-wom-closeout", "scr-wom-detail", "scr-wom-add"]
components: []
---

# WOM-32 - Follow-up from closeout

## Requirement

Source row text (grounding_B1.md, WOM-32): "A follow-up work order can be created from closeout in one step, linked to its parent." Priority Must, phase 1a, evidence SME:MD, RT; decisions Q6 MD (one step), Q13; no D-number.

Reuse status: REUSE the creation routine built in R4 for failed-step follow-up (WOM-14; Addendum D7 states the two share one routine, not a rules engine) and the work order creation path of R1/R2 (`work_order` with `source` and parent link). NET-NEW: the 'Needs more work' action on scr-wom-closeout and the two-way parent/follow-up link display on scr-wom-detail. Grounding_A section 1: no work order code existed at HEAD e3c5722, so the routine is built in R1 to R4 and reused here. Numbering via `NumberingService` (`Modules.Config`, widened CHECK per Addendum M029).

What carries over: asset (all asset lines), location, description context, title prefix, photos by reference (the same `file_object`, not copies), and the safety flag derived from the asset. What does not carry: planned flag (a follow-up is unplanned work), signatures, time, failure data, status (starts Draft or Approved per the approval rule).

Screens: action on scr-wom-closeout; links on scr-wom-detail; the created order opens on scr-wom-add prefilled for a quick edit or saves in one step. Permission area: work_orders (create). Audit event: workorders.workorder.follow_up_created, recorded on both orders.

Decision: a follow-up links to the parent and, when from a step, to the step; cancelling the parent leaves the follow-up unaffected. Decision: the parent may be Completed or Closed; follow-ups on a Closed order do not alter the sealed parent (the link is stored on the follow-up).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: a follow-up is unplanned work, so do not inherit the parent's planned flag [V grounding_B1 WOM-32].
- Rosalie Thibodeaux [SME]: carry photos by reference, never retype [V grounding_B1].
- Walter Fontaine [INF]: on a sealed parent the link is stored on the follow-up so the parent row is not touched.
- Marcus Delacroix [INF]: a follow-up must land in the same status workflow as every other creation path (WOM-01 edge).

## Acceptance

### WOM-32-AC1: One step

- **Given** an order at closeout on scr-wom-closeout
- **When** the user chooses 'Needs more work' and confirms
- **Then** a new order is created in one step with asset, location, context and photo references carried over, source = follow-up, planned flag = unplanned, and workorders.workorder.follow_up_created is audited

### WOM-32-AC2: Link visible both ways

- **Given** a follow-up exists
- **When** the parent and the follow-up are viewed
- **Then** each shows a link to the other, and cancelling the parent does not change the follow-up

### WOM-32-AC3: Sealed parent untouched (SME edge)

- **Given** a Closed regulated parent
- **When** a follow-up is created from it
- **Then** the parent row version, signatures and audit chain verification are unchanged, and the link is stored on the follow-up

### WOM-32-AC4: Permission and isolation (negative)

- **Given** a user without work_orders.create, a Read-only/Auditor, and a user of organization B
- **When** each tries the follow-up action by id
- **Then** the first two are refused (403, action absent), organization B gets 404, and no order is created; a repeated submit with the same client operation id creates one follow-up only

### WOM-32-AC5: Phone, 320 px

- **Given** a technician on a 320 px screen at closeout
- **When** they tap 'Needs more work' and confirm on a failing link
- **Then** 'Not created' with Retry shows, nothing is shown as created until the server confirms, and one follow-up exists after the retry

## Out of scope here

Failed-step follow-up and its de-duplication offer (WOM-14), PM-generated orders (WOM-45), approval thresholds (WOM-34 applies as for any new order).

## Open questions

- Whether the follow-up inherits the assignee; lean: no, it starts unassigned.

## Test notes

backend: shared creation routine, carry-over set. api: 403/404, idempotent create. isolation: shares `work_order` class. e2e (@phone): follow-up from closeout.
