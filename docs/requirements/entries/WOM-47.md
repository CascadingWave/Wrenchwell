---
id: WOM-47
title: "Asset status out of service with required reason and return-to-service sign-off"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R6 (R6a red 26ceb49, code 7caca55, E2E fix fd23497; R6b red 26f5bef, code and R6 close commit); full suite 3811/3811 (unit 1432, structural 187, integration incl. Run3 1270), frontend 738/738, E2E 154/154 on a fresh database (run3-r6a, run3-r6b green; MOB-24 3 taps measured by the Playwright harness at 320 x 640, not practitioner-validated), 0 failed requests on 36 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3 s2_rows.md WOM-47; cmms-business-requirements.md line 124; Architecture Addendum v1 D8, D14; round R6"
parent: "WOM-19 (single downtime record); WOM-28 (verification); Module C AST-15 (asset status). Open-question cell: D2a: who may sign."
decisions: ["D2", "D2a", "D8", "D14", "PD1"]
owner-overlap: "WOM-47 owns the work order side of out of service and return to service; the asset status service owns the record; WOM-19 owns downtime merge; WOM-28 owns the sign-off rule"
screens: ["scr-wom-closeout", "scr-wom-verify", "scr-wom-execute", "scr-wom-detail"]
components: []
---

# WOM-47 - Out of service and return to service

## Requirement

Source row text (grounding_B1.md, WOM-47): "Asset status out of service, set by a failed inspection or a defect report, with a required reason. Use resumes only after a recorded return-to-service sign-off by a permitted role. Out-of-service start and end are recorded automatically as downtime. The automatic downtime is the single downtime record for that interval with source out-of-service (see WOM-19); it never creates a second record next to a manual one." Priority Must, phase 1a, evidence REG 1910.178(q)(1), 1910.119(j)(5), 396.11(a)(3); SME:WF, AR, RT; PR03 4.1; open-question cell D2a: who may sign.

Reuse status: REUSE and EXTEND `Modules.Assets/AssetService.Status.cs` (status events `in_service, out_of_service, standby, retired, disposed`, append-only `asset_status_event` with ReasonValueId and `SignoffRef: Guid?`; the comment at line 15 states the return-to-service sign-off by a permitted role is built with work orders, AST-15). The work order supplies the `SignoffRef` (the verification signature of WOM-28) and a source of work_order or failed inspection. Downtime merge is WOM-19. NET-NEW: triggers from a failed inspection step (WOM-14/WOM-48) or a defect report to set out of service, and the return-to-service gate on the asset status change.

Screens: 'Take out of service' with reason on scr-wom-execute and scr-wom-closeout; return-to-service sign-off on scr-wom-verify; asset status shown on scr-wom-detail and the asset detail status history. Permission area: work_orders (verify) and the existing asset status permission. Audit events: workorders.closeout.out_of_service, workorders.closeout.returned_to_service (plus the existing asset status events).

Decision (RS, roles and audit): return to service requires a sign-off by a user other than the person who did the repair when the work was safety-critical or the asset is not low-risk (D2a, D10); low-risk assets allow the repairing technician to sign with a recorded reason. Decision: an out-of-service asset with an open defect cannot be marked in service without the sign-off reference; the API refuses with a coded error. Decision: overdue regulated PM items (PD1) are listed on the return-to-service screen when Module B exists; in Run 3 the list is empty by design.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Terrence Boudreaux [SME]: a vehicle with a defect is blocked from dispatch until a certified repair; the sign-off role differs by asset risk (D2a) [V grounding_B1 WOM-47].
- Walter Fontaine [SME]: overdue regulated PM items must show on return to service (PD1) [V grounding_B1].
- Raymond Guidry [INF]: downtime from this path is the same record as WOM-19 (never a second one).
- The words 'compliant' and 'certified' are not used on the screens [INF from WOM-26 note].
- Dispatch blocking beyond the status flag is a fleet-pack concern [U].

## Acceptance

### WOM-47-AC1: Out of service needs a reason and starts downtime

- **Given** a failed safety step or a defect report on an In progress order
- **When** the user marks the asset out of service
- **Then** a reason from the list is required, an `asset_status_event` is written with the order as source, downtime starts automatically as the single record for the interval, and workorders.closeout.out_of_service is audited

### WOM-47-AC2: Return to service needs a sign-off

- **Given** an out-of-service asset linked to a Completed order
- **When** a different qualified person with the permitted role signs on scr-wom-verify
- **Then** the status returns to in service with SignoffRef set, downtime ends at the sign-off time, and workorders.closeout.returned_to_service is audited; an attempt without sign-off, or by the repairer on a non-low-risk asset, is refused

### WOM-47-AC3: Single merged record (SME edge)

- **Given** a manual downtime entry (WOM-19) overlapping the out-of-service interval
- **When** both exist
- **Then** one merged record exists, with the two sources listed in its history, and the downtime total for the interval is not doubled

### WOM-47-AC4: Permission and isolation (negative)

- **Given** a user without the status permission, the repairing technician on a safety-critical order, and a user of organization B
- **When** each tries to return the asset to service
- **Then** the first is refused (403), the repairer is refused (409 with code), organization B gets 404, and the asset stays out of service

### WOM-47-AC5: Phone, 320 px

- **Given** a technician on a 320 px screen
- **When** they mark an asset out of service on a failing link
- **Then** the screen says 'Not saved' with Retry, the asset status is not shown as changed, and one status event exists after the retry

## Out of scope here

Dispatch blocking for vehicles, overdue PM list content (Module B), asset hold records (CG-30; a light hold is PEN-37), pack-specific sign-off roles.

## Open questions

- D2a who may sign for each risk class beyond the Run 3 default.

## Test notes

backend: status event source, merge, sign-off gate. api: 403/404/409. isolation: existing status table plus order links. e2e (@phone): out of service in few taps.

## Run 9 amendment (AM-06)

AM-06 (Run 9 round R5, Addendum D17, 2026-11-14): A light hold (PEN-37) is a separate record and creates no downtime; out of service keeps its current meaning. The hold record is built by PEN-37 (app.hold; it never writes an asset status event, so it is no downtime unless a person marks it as downtime); out of service, its reason, its downtime and the return-to-service sign-off are unchanged. The earlier text above stays; this entry stays Closed. Recorded in docs/requirements/run9-amendment-log.md.
