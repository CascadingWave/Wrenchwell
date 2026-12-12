---
id: MOB-09
title: "Field ownership, conflicts and logged corrections"
module: "Mobile and offline (MOB)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R5 (R5a code 0d5f323; R5b tests fadf3ad; R5b code and R5 close commit); full suite 3465/3465 (unit 1289, structural 161, integration 2015 incl. Run3 1097), frontend 710/710, E2E 144 on a fresh database (run3-r5a and run3-r5b green), 0 failed requests on 27 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3/work/s2_rows.md row MOB-09; docs/requirements/modules/cmms-business-requirements-E-mobile-and-offline.md line 24; PR03 1.1"
parent: "MOB-09 (Module E). 1a is design and server side only; quarantine is 1b and is documented only."
decisions: ["Addendum D16", "BR DE3", "BR D10", "WOM-30"]
owner-overlap: "WOM-17 time, WOM-23 photos, WOM-25 signatures, WOM-30 addenda after close, WOM-42 timestamps"
screens: ["scr-wom-detail", "scr-wom-time-add"]
components: []
---

# MOB-09 - Field ownership, conflicts and logged corrections

## Requirement

Full source text: "**Field ownership for conflicts:** technician-owned fields (time, notes, photos, readings, completion data, signatures) are never overwritten by office edits; office-owned fields (assignment, priority, schedule) take the server value with a notice to the technician; if both change the same field, the planner sees a conflict to resolve. **Office correction path:** when a technician-owned value is wrong, an office user with permission files a **logged correction** (the original value kept, a reason recorded, shown to the technician), never a silent overwrite. **Quarantine:** queued work that arrives from a user who was deactivated (PLT-15) or whose device was revoked (PLT-62) while offline is **held in quarantine**, not applied, until an administrator accepts or rejects each item with a reason; the decision is logged. **1a:** design and server side only (conflict and correction rules in the API); no offline use in the first release"

Screens: scr-wom-detail (correction list, "request a correction" on technician rows), scr-wom-time-add (correction entry point on a time row). Permission area: work_orders (edit; verb work_orders.correct for the office).

NET-NEW: a field ownership map (per field: technician or office) enforced in the API, and a `Correction` record (original value, new value, reason, actor, shown-to-technician flag). REUSE: `row_version` optimistic concurrency (412 `ConcurrencyException`), the append-only audit chain, conflict banner texts (`common.conflictTitle/conflictBody`) [V grounding_A sections 3 and 9]. Quarantine needs a device registry (PLT-62, not present): the rule is documented only; nothing is built (RS: roles, audit; recorded as partial by design).

Decision: a correction never edits the original; both values stay visible and the technician is notified. After close, corrections are dated addenda (WOM-30), not in-place corrections. Acknowledgements and signatures are technician-owned and can only be amended by addendum; a correction that would remove a safety acknowledgement is refused. Audit: workorders.correction.filed, workorders.correction.requested.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: she asks for a fix to a mistyped time and sees both values (Q11) [V grounding_B2].
- Walter Fontaine [SME]: a correction must not remove a safety acknowledgement; addendum only [V].
- Marcus Delacroix [SME]: two planners changing priority must see a conflict, never silent last-write-wins [V].
- Quarantine behaviour for revoked devices is [U] and out of 1a.

## Acceptance

### MOB-09-AC1: Office edit does not overwrite technician data

- **Given** a technician time entry of 2.0 hours
- **When** a planner edits other fields of the order, then files a correction to 1.5 hours with a reason
- **Then** the time entry is untouched by the edit, the correction shows 1.5 with its reason beside the original 2.0, the technician is notified, and `workorders.correction.filed` is audited

### MOB-09-AC2: Office-owned conflict is surfaced

- **Given** two users changing priority from the same row version
- **When** the second saves
- **Then** it is refused with 412 and the server value is returned, so no silent overwrite occurs, and the technician sees a notice if the server value replaced theirs

### MOB-09-AC3: Correction without permission or reason (negative)

- **Given** a user without work_orders.correct, and a permitted user with no reason
- **When** each files a correction on a technician-owned field
- **Then** the first gets 403 and the second is refused with an inline reason error; in neither case does the value change

### MOB-09-AC4: Closed order and tenant isolation

- **Given** a Closed order and a user of organization B
- **When** a correction is filed on a technician field of the Closed order, and B requests the correction list
- **Then** the system offers a dated addendum instead of an in-place correction, and B gets 404

### MOB-09-AC5: Phone request for a fix

- **Given** a technician on a 320 px phone viewing their own time row
- **When** they tap "Ask for a fix"
- **Then** a short form with a reason is shown, the request reaches the office, and both values stay visible

## Out of scope here

Offline queue, device quarantine and administrator accept or reject of queued items (Run 8; no device registry exists).

## Open questions

- None for 1a; quarantine rule recorded for Run 8.

## Test notes

backend: ownership map table test, correction record immutability. api: 412, 403, 404. e2e: correction flow, @phone.
