---
id: WOM-08
title: "Work order safety flag"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R5 (R5a code 0d5f323; R5b tests fadf3ad; R5b code and R5 close commit); full suite 3465/3465 (unit 1289, structural 161, integration 2015 incl. Run3 1097), frontend 710/710, E2E 144 on a fresh database (run3-r5a and run3-r5b green), 0 failed requests on 27 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3/work/s2_rows.md row WOM-08; docs/requirements/modules/cmms-business-requirements.md line 54; A9 safety precedence; PR03 3.1"
parent: "WOM-08 (Module A). Evidence SME:WF; INF; PR03 3.1 (raised from Should)."
decisions: ["BR D4", "BR D7", "Addendum D8", "Addendum D10"]
owner-overlap: "WOM-26/27 safety panel and start gate (R3), WRQ-09 request safety concern, WOM-28/29 closeout rules, WOM-33 notifications"
screens: ["scr-wom-add", "scr-wom-detail"]
components: []
---

# WOM-08 - Work order safety flag

## Requirement

Full source text: "A safety flag is independent of priority and affects routing, notifications and closeout rules. The work order flag derives from the asset safety flag, with a recorded override (who, reason); precedence among the safety concepts is in A9."

Screens: scr-wom-add (flag derived and shown), scr-wom-detail (flag, override action, history). Permission area: work_orders (edit; override is a specific verb work_orders.override).

REUSE: asset safety flag `app.asset.safety_critical` (grounding_A section 5); audit via `IAuditWriter`. NET-NEW: the work order flag column, override record (who, reason, time) and routing and closeout hooks. A9 precedence: rank 1 asset safety flag, rank 2 safety-critical work order type, rank 3 work order flag derived from rank 1 with override by a permitted role and reason, rank 4 request safety concern (WRQ-09) sets the flag on approval unless overridden with a reason. Asset or part criticality does not imply safety.

Decision: on a multi-asset order, one flagged asset gives the flag (most restrictive wins). Decision: the override needs a permitted role and a reason, and cannot be done by the person who reported the concern or who is the subject of the report. RS (roles, audit, safety). Audit: workorders.workorder.safety_flagged, workorders.workorder.safety_override (old and new value, reason).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: four concepts use the word safety; use the A9 names exactly; a flagged asset on a multi-asset order sets the flag [V grounding_B1].
- Terrence Boudreaux [SME]: a vehicle with an open defect must not return to service until the flag clears through sign-off (WOM-47, later round) [V].
- The system records; screens never say "compliant" [V WOM-26 text].
- The set of "designated people" to notify comes from request/site settings and is [U] until WOM-33 and WRQ-09 land; Run 3 notifies the site's designated reviewers.

## Acceptance

### WOM-08-AC1: Flag derives from the asset

- **Given** an asset with the safety flag and a planner creating an order on it
- **When** the order is saved
- **Then** the order flag is set from the asset, shown on scr-wom-detail, and `workorders.workorder.safety_flagged` is audited with source asset

### WOM-08-AC2: Override needs permission and reason (negative)

- **Given** a flagged order, a user without work_orders.override, and a permitted user
- **When** each tries to clear the flag, the permitted user first without a reason
- **Then** the first gets 403, the second is refused with an inline reason error, and with a reason the flag clears and `workorders.workorder.safety_override` records who, why and the old value

### WOM-08-AC3: Most restrictive on several assets

- **Given** an order with two assets, one flagged
- **When** it is saved
- **Then** the order is flagged, and removing the flagged asset re-derives the flag unless an override exists

### WOM-08-AC4: Reporter cannot clear their own concern

- **Given** an order whose flag came from a request safety concern submitted by user U
- **When** U (even holding the override permission) tries to clear it
- **Then** the action is refused and audited as a denied attempt

### WOM-08-AC5: Phone visibility and tenant isolation

- **Given** a technician on a 320 px phone and an organization B user
- **When** the technician opens a flagged order and B requests it
- **Then** the safety flag is visible in the first screen before the steps, and B gets 404

## Out of scope here

Safety panel content, acknowledgement and start gate (WOM-26/27, R3); verification rules for flagged work (WOM-28/29, R5); out-of-service (WOM-47).

## Open questions

- Who counts as "designated people" for flagged orders before WOM-33 lands: site designated reviewers (lean).

## Test notes

backend: derivation, most-restrictive, override rules. api: 403, 404. e2e: flag shown first on @phone.
