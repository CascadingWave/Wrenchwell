---
id: WOM-27
title: "Safety steps and permits may block starting work"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R4 (tests a2464f0, c1d3fb6; code 424a445, b4f370e, 8ed3041, R4 close commit); integration Run3 943/943, E2E run3-r4a, run3-r4b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 89; REG 1910.146(e)(1); decisions D4, D4a, PD4; Run 3 Architecture Addendum D8"
parent: "WOM-27 (Module A). Depends on WOM-26, WOM-52, WOM-11, WOM-04 (In progress transition)."
decisions: ["D4", "D4a", "PD4", "D8", "D12"]
owner-overlap: "WOM-27 owns the start gate; WOM-26 owns the panel; the permit engine (CG-28) is not a WOM row and only presence and currency are checked here"
screens: ["scr-wom-execute"]
components: []
---

# WOM-27 - Safety steps and permits may block starting work

## Requirement

Full source row text (Module A line 89): "Safety steps and required permits may block **starting** work (a permit must exist and be current: not expired or canceled); they never block **closing** finished work. Skipped steps are recorded. Each permit template is set to hard stop or warn-and-require-reason (D4a approved: a legally required permit is a hard stop with no override; an internal permit warns and requires a reason). **Enforcement by mode (accepted by the Orchestrator 2026-10-31, PD4):** online, the check fails closed (a hard-stop permit that cannot be confirmed current blocks the start). Offline, the check reads the last-synced permit cache: the start is blocked when the cache is older than an admin-set staleness limit, otherwise it is allowed and flagged at sync, where a permit that expired or was canceled meanwhile is reported to the supervisor."

Run 3 builds the online part only (online-only product, no offline cache; offline enforcement is Run 8). Screen: scr-wom-execute (Start action with a named list of what is missing). Permission area: `work_orders` execute; permit template settings under `work_orders.administer` [INF].

REUSE: the order status transition guard pattern (per-service status checks, DB CHECK) and `IAuditWriter` [V grounding A section 2]. NET-NEW: a minimal permit block on the order (required permit type, number, valid from and to, status current, expired, cancelled), the hard stop versus warn mode per permit template, skipped-step records. Staleness limit applies to Run 8 and is not built.

Decision (RS: safety, audit): the start check fails closed online: a hard-stop permit that cannot be confirmed current blocks the start with no override; an internal permit warns and requires a reason, and the supervisor is notified.
Decision: a skipped safety step is recorded with who, when and reason and never blocks closing.
Decision: the screen lists what is missing in words, not only a disabled button (UI Standard 9.4).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: a legally required permit is a hard stop with no override; the system records, it does not certify the permit [V grounding B1].
- Rosalie Thibodeaux [SME]: when blocked she must see exactly which permit or step and who to call [INF].
- Raymond Guidry [SME]: warn-and-reason overrides are visible to the supervisor in a list [INF].
- The staleness limit for the offline mode is to be set with a practitioner [U] and belongs to Run 8.

## Acceptance

### WOM-27-AC1: Expired hard-stop permit blocks the start

- **Given** a work order whose required legally required permit has expired
- **When** the technician taps Start
- **Then** the start is refused with the permit named and no override control, the status stays unchanged, and `workorders.workorder.start_blocked` is written

### WOM-27-AC2: Internal permit warns and requires a reason

- **Given** an internal permit that is missing
- **When** the technician starts and enters a reason
- **Then** the start proceeds, the reason is stored, the supervisor is notified, and `workorders.workorder.started` records the override

### WOM-27-AC3: Cannot be bypassed (negative)

- **Given** a direct API call to the start transition, a user without execute permission, and a user of organization B
- **When** each attempts to start the blocked order
- **Then** the server applies the same check and refuses the first, returns 403 to the second and 404 to the third

### WOM-27-AC4: Closing is never blocked

- **Given** finished work with a skipped safety step
- **When** the technician marks Completed
- **Then** completion is not blocked and the skipped step is recorded

### WOM-27-AC5: Phone and slow link

- **Given** a technician on a 320 px phone on a slow link
- **When** the permit check cannot be confirmed because the request times out
- **Then** the app does not start the work, shows "Could not confirm the permit, try again", offers Retry, and never treats the timeout as a pass

## Out of scope here

Offline permit cache and staleness limit (Run 8). Permit engine and lockout content (Safety pack). Closing rules (WOM-28).

## Test notes

backend: fail-closed check, hard stop versus warn modes. api: server-side enforcement 403/404. e2e (@phone): blocked start, timeout case.
