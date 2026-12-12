---
id: MOB-08
title: "Client-generated record ids and idempotent create"
module: "Mobile and offline (MOB)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R1 (head after this commit; tests 99fc579, d9637d9; code 79ca831, bf016d1, 78ee4e9); integration Run3 286/286 and E2E run3-r1, run3-r1b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3/work/s2_rows.md row MOB-08; docs/requirements/modules/cmms-business-requirements-E-mobile-and-offline.md line 23; PR03 1.1, 6.10"
parent: "MOB-08 (Module E). 1a is design and server side only; offline use is 1b / Run 8."
decisions: ["Addendum D16", "BR DR1", "BR P8", "PLT-22 AC8"]
owner-overlap: "WOM-02 provisional alias and human-readable number, WRQ-02 anonymous submission token, MOB-25 retry, every S2 create endpoint"
screens: []
components: []
---

# MOB-08 - Client-generated record ids and idempotent create

## Requirement

Full source text: "Every record created offline has a **client-generated unique ID** so a retry never creates a duplicate. **1a:** design and server side only (client-generated IDs and idempotent writes are built into the API now); no offline use in the first release. A human-readable, unique work order number cannot be assigned offline: the device shows a **provisional ID** and the **final number is assigned at sync**"

Cross-cutting rule on every S2 aggregate (request, work order, time entry, comment, attachment, checklist result). No screen of its own; it is visible only as safe retry behaviour. Permission area: follows each aggregate.

REUSE: `ClientOperationMiddleware` and `app.idempotency_key` (header `X-Client-Operation-Id`, keyed by organization, principal and id, 72 hour retention rule), UUIDv7 ids with `CHECK uuid_extract_version(id) = 7`, `Ids.New()`, `file_object.client_file_id` [V grounding_A sections 3 and 9]. Gap: the middleware passes requests with no signed-in principal, and no endpoint accepts a client-supplied record id today. NET-NEW: create endpoints accept an optional client UUIDv7 as the primary key; the anonymous intake uses a per-form submission token as the equivalent (WRQ-02).

Decision: uniqueness is per organization (composite key org_id, id). A repeat with the same id and same payload returns the original; the same id with a different payload returns 422. The client id is an idempotency key only, never trusted for authorization. In 1a the human-readable number is assigned at creation (no offline); the provisional alias column is kept for later (WOM-02). Numbers are never reused and reports tolerate gaps.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair [SME]: a client-chosen id is attacker-chosen; validate format, scope it to org_id and never use it for authorization [V grounding_B2].
- Anil Raman [SME]: numbers can skip after late sync; reports must tolerate gaps and never reuse a number [V].
- Rosalie Thibodeaux [SME]: a double tap or a lost response must not create two records [INF].
- Whether UUIDv4 is accepted as well as v7 is [U]; the existing CHECK requires v7, so v7 only.

## Acceptance

### MOB-08-AC1: Retry creates one record

- **Given** a create call carrying client id X
- **When** it is sent twice (lost response)
- **Then** exactly one record and one audit row exist, and the second answer replays the first

### MOB-08-AC2: Same id, different payload (negative)

- **Given** a record created with client id X
- **When** a second create uses X with a different payload, and another uses a malformed or non-v7 id
- **Then** the first is refused with 422 and the original is unchanged, and the second is refused with a format error

### MOB-08-AC3: Per-tenant uniqueness

- **Given** client id X exists in organization A
- **When** organization B posts the same id
- **Then** B gets its own distinct record and A's record is never returned to B

### MOB-08-AC4: Number assigned at creation in 1a

- **Given** a work order created with a client id online
- **When** it is saved
- **Then** the final human-readable number is assigned at creation, the client id is kept as an alias, and no number is reused after a cancelled draft

### MOB-08-AC5: Slow link retry on a phone

- **Given** a 320 px phone on a link that times out after the server committed
- **When** the user taps Retry
- **Then** the screen shows one record, not two, and the form text is kept (MOB-25)

## Out of scope here

Offline queue, sync and provisional-to-final reconciliation (Run 8).

## Open questions

- Whether anonymous submission tokens expire at 30 minutes (lean from grounding_B2 section 5.4) is set in WRQ-02/12.

## Test notes

backend: replay and conflict table, per-org uniqueness. isolation: composite key across tenants with negative controls. api: 422 cases. e2e: double-submit, @phone retry.
