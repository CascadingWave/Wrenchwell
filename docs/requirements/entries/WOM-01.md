---
id: WOM-01
title: "Work order creation sources"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R4 (tests a2464f0, c1d3fb6; code 424a445, b4f370e, 8ed3041, R4 close commit); integration Run3 943/943, E2E run3-r4a, run3-r4b green on the Developer stack; resolved, not yet live-verified by the orchestrator Deferred part (R7, F131): prefilling required qualifications from a work order template at order level needs a per-order required-qualification store and a merge into the WOM-11 warnings (Run 4); templates store the qualifications and type-level qualifications drive the warnings today."
source: "Runs/Run3/work/s2_rows.md row WOM-01; docs/requirements/modules/cmms-business-requirements.md line 47; Addendum v1 D1"
parent: "WOM-01 (Module A). Evidence CMP 4/4; SME:MD."
decisions: ["Addendum D1", "Addendum D2", "BR D3", "BR D5"]
owner-overlap: "WRQ-06/13 request conversion, WOM-13 template and failed step, WOM-14, WOM-32 follow-up, WOM-45 PM link (behaviour later), WOM-34 approval"
screens: ["scr-wom-add", "scr-wrq-convert", "scr-wom-detail"]
components: []
---

# WOM-01 - Work order creation sources

## Requirement

Full source text: "A work order can be created from an approved request, from scratch, from a template, from a failed checklist step, or by the preventive-maintenance module."

Screens: scr-wom-add (from scratch and from template), scr-wrq-convert (from an approved request), scr-wom-detail (source shown). Permission area: work_orders (create); requests.triage for conversion.

NET-NEW: no work order code exists (grounding_A section 1). Every order carries a `source` value: request, manual, template, failed_step, pm. In Run 3 the sources request and manual are built (R2); template and failed_step land with WOM-13/14 (R3/R5) through the same creation routine, which WOM-32 also uses; pm is a nullable `pm_schedule_id` plus `generated` flag only, behaviour in a later slice (Addendum D1). REUSE: numbering (see WOM-02), client-id idempotent create (MOB-08), `IAuditWriter`.

Decision: all five paths land in the same status workflow (A9); a PM-generated order that is later edited cannot bypass approval. Decision: from scratch starts Draft with the creator recorded; from an approved request the order starts in Approved, or Pending approval where WOM-34 applies, carrying the request data, photos and requester link (WRQ-13). Audit: workorders.workorder.created with source.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: five paths, one workflow; source recorded on every order or reactive versus planned reporting cannot be audited [V grounding_B1].
- Rosalie Thibodeaux [SME]: creating from scratch on a phone needs few fields (title, asset, type) and the rest later [INF].
- A PM-generated order edited later must not skip approval [V].
- Whether Draft is visible to others is [U]; lean: visible to the creator and planners.

## Acceptance

### WOM-01-AC1: From an approved request

- **Given** an approved request and a planner on scr-wrq-convert
- **When** they confirm the conversion
- **Then** one work order exists with source request, the request data, photos and requester link carried, the correct initial status, and audit events on both records

### WOM-01-AC2: From scratch

- **Given** a user with work_orders.create on scr-wom-add
- **When** they save a blank order with title, type and asset
- **Then** it is Draft with source manual and the creator recorded

### WOM-01-AC3: Duplicate and permission refusals (negative)

- **Given** a request already converted, and a Requester without work_orders.create
- **When** a second conversion is attempted, and the Requester calls create
- **Then** the second conversion returns the same order (idempotent) and no second order exists, and the Requester gets 403

### WOM-01-AC4: Source is immutable and approval is not bypassed

- **Given** an order with source pm (test fixture) that needs approval
- **When** a user edits it and tries to move it to In progress
- **Then** the source is unchanged and the move is refused until approved

### WOM-01-AC5: Phone create and tenant isolation

- **Given** a planner on a 320 px phone and a user of organization B
- **When** the planner creates from scratch and B opens the new id
- **Then** the form fits one column and saves, and B gets 404

## Out of scope here

Template and failed-step creation behaviour (WOM-13/14/32, later rounds); PM generation (later slice).

## Open questions

- Draft visibility: lean creator plus planners.

## Test notes

backend: shared creation routine, source values. api: idempotent conversion, 403, 404. e2e: both creation paths, @phone.
