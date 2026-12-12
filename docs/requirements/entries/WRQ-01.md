---
id: WRQ-01
title: "Authenticated requesters submit and track requests"
module: "Work requests (WRQ)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R2 (tests 93964c5, 452e1b2; code def71ab, 0478726, 97340f5; R2 close commit after 97340f5); integration Run3 529/529 and E2E run3-r2a, run3-r2b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3/work/s2_rows.md row WRQ-01; docs/requirements/modules/cmms-business-requirements.md line 27"
parent: "WRQ-01 (Module A). Tags CMP 4/4 (free requesters); decision P2 licensed product, DS5, DH4."
decisions: ["Addendum D2", "Addendum D12", "BR P2", "BR DH4"]
owner-overlap: "WRQ-02 anonymous path shares the form, WRQ-03 fields, WRQ-08 status and notices, WOM-41/PEN-31 roles"
screens: ["scr-wrq-staff-add", "scr-wrq-detail"]
components: []
---

# WRQ-01 - Authenticated requesters submit and track requests

## Requirement

Full source text: "Authenticated requesters can submit and track requests. There is no per-requester licence limit."

Screens: scr-wrq-staff-add (the single-section request form, shared with the public form), scr-wrq-detail (requester view with status and visible comments). The requester's own list is a filtered view of the request list. Permission area: requests (view own, create).

NET-NEW: no request aggregate, table or screen exists [V grounding_A section 1]; `work_request` with children `request_attachment` and a status history. REUSE: the Requester baseline role (holds only assets.view and locations.view today; extended per WOM-41), site scope (`EffectiveAccess.HasForSite`), numbering (reference code, a different format from the work order number), `X-Client-Operation-Id` idempotency (signed-in path), `INotifier`.

Decision: no seat or licence check anywhere in the request path (P2). Decision: the form offers only sites in the requester's scope and the server refuses a hand-edited site id. Decision: a signed-in request is created Submitted (no email confirmation needed) with a reference code. Audit: requests.request.submitted.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: a requester at one site filing against an asset at another site must be refused server-side, or the planner triages requests from sites he cannot see [V grounding_B2].
- Rosalie Thibodeaux [SME]: the requester sees status without asking; silence causes repeat requests [V Q2].
- Priya Nair [SME]: an unknown or other-tenant request id answers not found with no hint (PLT-09) [V].
- Whether requesters can edit a request after submit is [U]; lean: add information through a comment, not an edit.

## Acceptance

### WRQ-01-AC1: Submit and see it listed

- **Given** a signed-in user with the Requester role and a site in their scope
- **When** they submit a request with a description and location
- **Then** it is created Submitted with a reference code, appears in their own list and in no other user's list, and `requests.request.submitted` is audited

### WRQ-01-AC2: No licence limit

- **Given** 500 users with the Requester role in one organization
- **When** all submit
- **Then** no seat or licence error occurs

### WRQ-01-AC3: Site scope and other tenant (negative)

- **Given** a Requester with scope to site 1, and a user of organization B
- **When** the Requester posts a hand-edited site 2 id, and B opens an A request id
- **Then** the post is refused (422 or 404 per scope rule) and nothing is stored, and B gets 404 with no hint

### WRQ-01-AC4: Track status

- **Given** a submitted request later approved by a planner
- **When** the requester opens scr-wrq-detail
- **Then** they see the new status and only requester-visible comments, never internal ones

### WRQ-01-AC5: Phone submit on a slow link

- **Given** a requester on a 320 px phone whose link drops on Save
- **When** they tap Retry after the link returns
- **Then** one request exists (client id), the typed text was kept, and the screen showed "Not saved" before retry

## Out of scope here

Anonymous submission (WRQ-02), duplicate suggestions (WRQ-15), notices (WRQ-08).

## Open questions

- Requester edit after submit: lean no (comment instead).

## Test notes

backend: scope check, idempotent create. api: 404 and refusal cases. isolation: request tables with negative controls. e2e: submit and list, @phone.
