---
id: WRQ-13
title: "Convert a request to a work order carrying all data"
module: "Requests (WRQ)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R3 (tests 33e203b, 3c5e929; code 3114b11, 55571c0, R3 close commit); integration Run3 708/708 + link limits, E2E run3-r3a, run3-r3b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 39; PR03 8.5; Run 3 Architecture Addendum D1, D2, D11"
parent: "WRQ-13 (Module A). Depends on WOM-01/02, WRQ-06, the comment service (WOM-57/60), the file service."
decisions: ["D1", "D2", "D11", "D12", "R-13"]
owner-overlap: "WRQ-13 owns the conversion command; WOM-01 owns work order creation; the comment service owns visibility; the file service owns the stored object"
screens: ["scr-wrq-convert", "scr-wrq-detail", "scr-wom-detail"]
components: []
---

# WRQ-13 - Convert a request to a work order carrying all data

## Requirement

Full source row text (Module A line 39): "Converting a request into a work order carries over all data, photos, comments (each keeping its visibility setting) and the requester link."

Screens: scr-wrq-convert (dialog/page: priority, type, optional assignee, asset check) launched from scr-wrq-detail; the result opens scr-wom-detail. Permission areas: `requests` (`requests.triage`) and `work_orders` (create).

REUSE: `X-Client-Operation-Id` idempotency (Api/Infrastructure/ClientOperations.cs) for the double tap; file objects are linked, not copied (`file_object.AttachedToType/AttachedToId`, stored object stays one) [V grounding A sections 3, 6]; `IAuditWriter`. NET-NEW: the command `ConvertRequestToWorkOrder(requestId, clientOperationId, fields)` in one transaction; the second link row for attachments; the work order `request_id` back link (Addendum D1).

Decision: the requester's suggested urgency is copied as a note, never as the priority; the planner supplies priority and type.
Decision (RS: disclosure): comment visibility is copied exactly and never widened; an internal comment stays internal.
Decision: a request converts once; a second work order from the same request is a follow-up (WOM-32), not a conversion. A request converted by mistake is corrected by merge or cancel, never by delete.
Decision: an asset retired between submit and approve gives the planner a warning and a required choice.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: after converting he may find a duplicate; the link must allow reversing by merge or cancel instead of delete [V grounding B2].
- Walter Fontaine [SME]: internal comments must never become requester-visible after conversion [V].
- Auditor lens [SME]: conversion leaves one audit event on each side, request and work order [V].
- Priya Nair [SME]: the conversion runs inside the caller's tenant transaction; a failure rolls everything back, no half-created work order [INF].

## Acceptance

### WRQ-13-AC1: All data carries over

- **Given** a request with 3 photos, 2 comments (one internal, one requester-visible), an asset, a location and a requester
- **When** a planner converts it
- **Then** the work order shows the 3 photos (same stored objects), both comments with their original visibility, the asset, the location and the requester link, and `requests.request.converted` and `workorders.workorder.created` are written

### WRQ-13-AC2: Exactly one work order on retry

- **Given** the conversion is submitted twice with the same client operation id (double tap or retry)
- **When** both calls arrive
- **Then** one work order exists and the second answer replays the first

### WRQ-13-AC3: Permission and tenant isolation (negative)

- **Given** a user with `requests.view` but not create on work orders, and a user of organization B
- **When** each calls convert on the request
- **Then** the first receives 403, the second 404, and nothing is created

### WRQ-13-AC4: Visibility is never widened

- **Given** an internal comment on a request with a requester link
- **When** the request is converted and the requester opens their status view
- **Then** the internal comment is absent from the requester view and every requester API response

### WRQ-13-AC5: Retired asset and phone case

- **Given** an asset retired after submission, and a planner on a 320 px phone on a slow link
- **When** they convert
- **Then** a warning requires a choice (pick another asset or continue without), the dialog fits at 320 px, and a failed save shows Retry with the entries kept

## Out of scope here

Merge into an existing work order (WRQ-07). Follow-up work orders (WOM-32).

## Test notes

backend: transaction atomicity, link rows for attachments, visibility copy. api: idempotent replay, 403/404. e2e (@phone): convert. Isolation tests for new link tables.
