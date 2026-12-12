---
id: WOM-48
title: "Standard inspection record"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R4 (tests a2464f0, c1d3fb6; code 424a445, b4f370e, 8ed3041, R4 close commit); integration Run3 943/943, E2E run3-r4a, run3-r4b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 125; REG 1910.119(j)(4)(iv), 1910.179(j)(2)(iii), 396.21(a), 117.305; PR03 1.4, 4.6; Run 3 Architecture Addendum D7"
parent: "WOM-48 (Module A). Depends on WOM-13, WOM-42 (occurred-at), WOM-25, WOM-03, WOM-52."
decisions: ["D1", "D7", "D12", "D17"]
owner-overlap: "WOM-48 owns the inspection record type; WOM-13 owns the checklist that produces it; WOM-49 and PEN-13 own retention and registration"
screens: ["scr-chk-inspection-record"]
components: []
---

# WOM-48 - Standard inspection record

## Requirement

Full source row text (Module A line 125): "A standard **inspection record** type used by any checklist: date and time, inspector identity or signature, equipment identifier, description, result, and actual readings as numbers with units. Inspection date and time is the occurred-at (WOM-42), not the server time; the equipment identifier is stored on the record as it was at the time (later tag changes do not alter it)."

Screen: scr-chk-inspection-record (read-only record view and print basis, linked from scr-wom-execute). Permission area: `checklists` and `work_orders` view; export under the existing export action.

REUSE: `asset_tag_history` (an asset tag is recorded over time, so the identifier at the time is derivable) and the Retention record-type catalog [V grounding A section 5, grounding B2 PEN-13]. NET-NEW: the inspection record produced when an inspection-type checklist completes, `recorded_at` set by the server and never editable, `occurred_at` entered by the user (default now). The record type is registered in the retention catalog like a pack type would be (PEN-13), with the `regulated` flag.

Decision: "inspection record" is the UI word; the work order type inspection and the record type are different things.
Decision (RS: audit, retention): the equipment identifier is copied onto the record at the time; a later tag change does not alter it; the record is sealed on completion, and corrections are addenda.
Decision: a reading outside its tolerance flags the result; action extensions (instrument, method) are a pack gap (CG-35), not built.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: the identifier at the time must survive tag renames; readings keep units [V grounding B1].
- Colette Landry [SME]: leak inspections need method and instrument fields, which are a pack gap [V].
- Anil Raman [SME]: occurred-at drives the history, not the server clock; late entries show both times [INF].
- The system records; it does not state that an inspection satisfies any regulation [SME].

## Acceptance

### WOM-48-AC1: Record fields stored

- **Given** an inspection checklist completed with a number step in bar
- **When** the technician finishes
- **Then** occurred-at, inspector, equipment identifier, result and readings with units are stored, recorded-at is the server time, and `workorders.inspection.recorded` is written

### WOM-48-AC2: Identifier survives a tag change

- **Given** the asset tag changes after the inspection
- **When** the record is viewed
- **Then** the identifier shows the value at the time of the inspection

### WOM-48-AC3: Sealed and tenant isolated (negative)

- **Given** a completed inspection record, a planner, and a user of organization B
- **When** the planner tries to edit a reading and organization B opens the record
- **Then** the edit is refused with the addendum path, organization B receives 404, and the record is unchanged

### WOM-48-AC4: Out of tolerance flagged

- **Given** a reading outside its range
- **When** it is recorded
- **Then** the result is flagged with the value as typed, and the technician may create a follow-up (WOM-14)

### WOM-48-AC5: Phone and late entry

- **Given** a technician on a 320 px phone on a slow link who enters an inspection done 30 minutes ago
- **When** they set occurred-at earlier than now and save
- **Then** both times are stored and shown, a failed save shows Retry with entries kept, and one record results

## Out of scope here

Instrument and method fields (CG-35). Offline creation (Run 8). Pack-defined fields (Run 9).

## Test notes

backend: occurred-at versus recorded-at, identifier snapshot, seal. api: 404, addendum refusal. e2e (@phone): inspection with readings.
