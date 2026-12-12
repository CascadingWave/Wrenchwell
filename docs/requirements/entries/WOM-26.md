---
id: WOM-26
title: "Safety panel with pinned procedure revision and acknowledgment"
module: "Work orders (WOM)"
priority: Should
phase: run3
slice: S2
status: Closed
resolution: "R4 (tests a2464f0, c1d3fb6; code 424a445, b4f370e, 8ed3041, R4 close commit); integration Run3 943/943, E2E run3-r4a, run3-r4b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 88; REG 29 CFR 1910.147 (records concept); decision D7; Run 3 Architecture Addendum D8"
parent: "WOM-26 (Module A). Depends on WOM-27, WOM-08, WOM-52, WOM-13, document register (AST-19)."
decisions: ["D7", "D8", "D12"]
owner-overlap: "WOM-26 owns the panel and acknowledgment record; WOM-27 owns the start gate; the Safety pack (later) owns lockout content"
screens: ["scr-wom-execute", "scr-wom-detail"]
components: []
---

# WOM-26 - Safety panel with pinned procedure revision and acknowledgment

## Requirement

Full source row text (Module A line 88): "A safety panel holds hazards, required PPE, permits required and a lockout/tagout procedure reference pinned to a specific procedure revision. The technician's acknowledgment at start is logged with who and when. The system records; it does not claim compliance."

Screens: scr-wom-execute (panel above the steps; Acknowledge) and scr-wom-detail (read-only panel for planners). Permission area: `work_orders` (execute for acknowledgment).

REUSE: the document register with revisions (`app.document`, `document_revision`, Modules.Assets/Documents.cs) for the pinned procedure revision [V grounding A section 5]. NET-NEW: panel content on the order (hazards, PPE, permits required), the pinned revision reference, the acknowledgment record. Lockout/tagout content stays in the Safety pack (D7 of the BR); core ships common blocks only. WOM-26 is Should but is built as a minimal panel with WOM-27, which is Must and needs it (Addendum D8).

Decision: the order shows the pinned revision, never the latest; if the procedure is revised while the job is In progress, the technician is warned and the record keeps the revision acknowledged.
Decision (RS: audit): the acknowledgment is technician-owned (MOB-09): stored with who, when and the revision, never edited; removing it is refused and only an addendum corrects it.
Decision: screens never say "compliant"; the words are "recorded".

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: the system records, it does not claim compliance; a superseded revision mid-job warns but the record keeps the one acknowledged [V grounding B1].
- Rosalie Thibodeaux [SME]: the panel is short, shown first, readable with gloves and glare [V].
- Priya Nair [SME]: a document from another organization cannot be pinned; the pin is an organization-scoped reference [INF].
- Asset safety flag (AST-11) raises the order's flag to the most restrictive on a multi-asset order [V grounding B1].

## Acceptance

### WOM-26-AC1: Pinned revision shown

- **Given** an order with a lockout procedure reference pinned to revision 3 while revision 4 exists
- **When** the technician opens the order
- **Then** revision 3 is shown and labelled as the pinned revision

### WOM-26-AC2: Acknowledgment logged

- **Given** a technician starting work
- **When** they acknowledge the safety panel
- **Then** who, when and the revision are stored and `workorders.safety.acknowledged` is written

### WOM-26-AC3: Acknowledgment cannot be removed (negative)

- **Given** a stored acknowledgment, a planner, and a user of organization B
- **When** the planner tries to edit or remove it, and organization B tries to read it
- **Then** the edit is refused with a pointer to the addendum path, organization B receives 404, and the acknowledgment is unchanged

### WOM-26-AC4: Revision superseded mid-job

- **Given** the procedure is revised while the job is In progress
- **When** the technician reopens the order
- **Then** a warning shows the newer revision and the record still shows the revision acknowledged

### WOM-26-AC5: Phone and slow link

- **Given** a technician on a 320 px phone on a slow link
- **When** they tap Acknowledge and the response is lost
- **Then** one acknowledgment exists after retry, the button is at least 44 px, and no screen text claims compliance

## Out of scope here

Lockout/tagout content (Safety pack). Permit engine (WOM-27 start gate covers presence and currency only).

## Test notes

backend: pinned revision, acknowledgment immutability. api: 404, refusal text. e2e (@phone): panel first, acknowledge.
