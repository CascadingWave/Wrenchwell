---
id: SAF-26
title: "Rarely used procedures"
module: "Pack A Safety (SAF, Module F1)"
priority: Should
phase: run12
slice: "F1"
round: "R3"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-26 (Should, Pack-1); core PMS-05; CORE GAP G6"
tag: PARTIAL
decisions: ["Addendum S1", "Addendum S11", "Addendum S27", "Addendum S30", "SAF-26 recorded deviation (12-month maximum kept)"]
owner-overlap: "SAF-25 clock, PEN-11 whichever-first, SAF-20 pins (R1), SAF-37 lockout record (R5), PEN-26 separation slot, SAF-69 packet (R6)"
screens: []
components: []
---

# SAF-26 - Rarely used procedures

## Requirement

Full source text of the row: "**Rarely used procedures.** An administrator can mark a procedure "used less than once a year" with a reason and a named approver. For such a procedure the due date becomes an **event trigger** (PMS-05): an inspection is due when the procedure is next used. A lockout record or a work order pinned to it counts as use. The setting and its history appear in the audit packet."

Priority cell: Should (Pack-1). Source cell: REG [V] OSHA directive paragraph 5.a(3) ("procedures used less frequently than once a year need be inspected only when used"); CORE PMS-05; SME:WF. Open question cell: The directive is guidance, not the rule text; counsel to confirm the customer wants to rely on it. Note CORE GAP G6.

## Recorded deviation from the source text (ruling S11)

The source and CORE GAP G6 describe a regulated variant with no maximum, due only when used. Ruling S11 keeps the 12-month hard maximum on a marked procedure and does NOT build the "no maximum" variant: a regulated clock must carry a maximum (`ck_pm_schedule_regulated`, `M047:138-139`), and this is the conservative reading. This is a recorded deviation from the SAF-26 text and an open question for counsel (S30, F1 section 7 item 1). What a marked procedure gets: an inspection task created at the first use after the last inspection ("due when used"), AND the 12-month maximum still escalates if there is no use and no inspection.

## Grounding

Tag: PARTIAL. REUSE: "whichever comes first" event plus maximum (PEN-11), approval history through regulated proposals. NET-NEW: use event codes for a procedure, the marker with reason and named approver, the dedupe of use-triggered tasks, the status "event-triggered".

Evidence (G4):
- Whichever-first with an event-only PM: `PmShared.Dates` (`PmShared.cs:~122-132`); PEN-11 entry AC1/AC2 (`docs/requirements/entries/PEN-11.md`).
- Allow-list is fixed code: `PmEventCodes.AssetCheckedOut` (`PmR4Contracts.cs:100`), map `:107-118`, `IsAllowed` `:120`; no code for a lockout record or a pinned work order; the pin table is `app.document_pin` (`MIG/M099_PermitsDocumentsHolds.sql:304`).
- A regulated PM must carry a hard maximum: `ck_pm_schedule_regulated` (`M047:138`); no exemption found in M047 to M100.
- Pack-1 has no lockout record (SAF-37 is Pack-2); S11 adds the code now and R5 raises it.

SAF findings carried for this row (G4):
- F1 "PMS-05 event trigger exists" is true, but the allow-list is code, so an admin cannot add "procedure used"; fixed by adding two codes.
- The setting "used less than once a year" with reason and approver has no column home; regulated PM changes need an approved proposal. Resolved here by a pack record type (below), not a column.
- G6 is half closed: PEN-11 built "whichever comes first"; the "no maximum" variant is not built and stays unbuilt (the deviation above).

## Design

- Event codes (S11): add `lockout.record.opened` and `work_order.pinned` to `ClockEventCodes` and `PmEventCodes`. `work_order.pinned` maps to the audit event of an `app.document_pin` insert (S8, written when the revision is pinned at safety panel acknowledgment); `lockout.record.opened` maps to the `lockout_record` created event (R5 raises it; until R5 ships the code is registered and never fires, recorded as "nothing to enforce yet"). One dictionary line each; structural test PEN07 extended.
- Marker record type `procedure_inspection_marker` (pack data, not regulated, statuses `proposed`, `active`, `ended` with `ended` closing; layout version 1): fields `procedure` (document_ref), `marker_kind` (choice: `rarely_used`), `reason` (text, 3 to 1000 characters, required), `approver` (user_ref, required), `effective_on` (date). Created with `pack_records.create` by an administrator; becomes `active` only when the named approver signs slot 1 (meaning `approved`, group of one, separation rule excluded_sets [performer] so the approver is never the person who proposed; the approver must hold `pack_records.approve`, S22). Ending the marker (back to the annual clock) is a status change to `ended` with a reason by `pack_records.approve`. Every status change keeps history; the audit trail and the marker records go in the packet (SAF-69, R6).
- Effect on the clock (S11): the clock template and the 12-month hard maximum are unchanged. Review task template `safety.proc_inspection_use`: subject_kinds ['pack_record'], `create_on_event_code` in (`lockout.record.opened`, `work_order.pinned`), create only when (a) the procedure has an `active` marker, (b) no open review task of the inspection templates exists for it, and (c) no certified inspection dated on or after the last use exists. Created task: due = the existing clock's hard maximum date (never later), `triggered_by_event` and `triggered_by_ref` recorded (additive nullable columns on `review_task`, new migration, number assigned at build). The register (SAF-33) shows status "event-triggered" while a marked procedure is idle and "due soon" with the triggering use date once a use task is open.
- Dedupe and idempotency: a partial unique index on open review tasks per (org_id, template, subject) makes two uses on the same day produce one task (verified at build; added if missing).
- Endpoints: `POST /pack-records` (type `procedure_inspection_marker`, `pack_records.create`, `.RequiresOperationId()`), `POST /pack-records/{id}/sign` (`pack_records.sign`; approver), `POST /pack-records/{id}/status` (`pack_records.edit`, ending requires `pack_records.approve`). No new route.
- Audit (same transaction): `records.inspectionmarker.activated`, `records.inspectionmarker.ended`, `records.inspectionclock.use_triggered`, plus existing `records.packrecord.created`, `records.packsignature.signed`, `records.packrecord.status_changed`.
- Retention: record type `procedure_inspection_marker`, default keep, anchor `pack_record.created`, no floor (S23: "none stated").
- Refusals (S27): a rule, an import or an AI actor cannot create, sign or end a marker; named and audited with actor_kind.
- RS: retention (loader), audit, signatures (named approver), AI refusal.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: relying on the directive for rarely used procedures is a customer choice; keeping the 12-month maximum is the safer side and the marker must show who approved relying on it and why.
- Marcus Delacroix [SME]: a use that happens in the last week before the maximum creates a task that is already near due; the register must show both dates so the planner is not surprised.

## Acceptance

### SAF-26-AC1: mark, approve, event-triggered
- **Given** procedure ECP-031 (last certified inspection 2026-03-31, clock due 2027-03-31), administrator Dana Okafor and approver Priti Shah who holds `pack_records.approve` at Plant 1
- **When** on 2026-06-10 Dana creates a marker with reason "Seasonal line, run twice a year at most" naming Priti, and Priti signs on 2026-06-11
- **Then** the marker is `active` from 2026-06-11, `records.inspectionmarker.activated` is written, and the register shows ECP-031 as "event-triggered" with next due "when used, maximum 2027-03-31"

### SAF-26-AC2: use creates the task, maximum kept
- **Given** the active marker of AC1
- **When** work order WO-5521 pins ECP-031 at safety panel acknowledgment on 2026-11-03 (event `work_order.pinned`), and a second pin by WO-5530 arrives the same day
- **Then** exactly one review task exists, due 2027-03-31 (the maximum, not later), with `triggered_by_ref` WO-5521, one `records.inspectionclock.use_triggered` row, status "due soon"; and with no use and no inspection the procedure turns overdue on 2027-04-01 even though it is marked (the deviation is stated on the register row)

### SAF-26-AC3: approver cannot be the proposer (negative)
- **Given** Dana, who holds `pack_records.approve` and created the marker, names herself as approver
- **When** Dana signs slot 1
- **Then** the signature is refused with 409 `separation_of_duties`, "The approver must be a different person from the person who marks the procedure.", `records.signature.refused` is audited, the marker stays `proposed`; a rule or AI service account attempting the same sign gets 403 and an audit row with its actor_kind

### SAF-26-AC4: isolation with a negative control
- **Given** the active marker in Alpha, an administrator of organization Bravo, and an Alpha user without Plant 1 access
- **When** each calls `GET /pack-records/{id}`
- **Then** both get 404 with the same body as an unknown id; control NC1 an Alpha Plant 1 user with `pack_records.view` reads it (200)

### SAF-26-AC5: audit atomic, idempotent create
- **Given** a create request with `X-Client-Operation-Id` 0192f0aa-2600-7000-8000-000000000001 sent twice, and a case where the audit writer fails on the activation
- **When** both calls and the failing activation run
- **Then** one marker exists and one created row; in the failing case the marker stays `proposed` and no `records.inspectionmarker.activated` row exists

## Deferred

The "no maximum, due only when used" variant is not built (deviation above). Owner: a later run after counsel confirms (F1 section 7 item 1, ruling S30); it needs `ck_pm_schedule_regulated` re-created as "hard max OR (event trigger AND exemption reason)".

## Resolution (Run 12 R3)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters 6af8abc2 and 6ddf89b7 before R3; schema f5bfa931 (M122) and M123 in e43952f7; red tests by the QA Engineer subagent before the code 07bd87d3 and 6e4ad124; code e43952f7 (inspection engine), 082b0023 (marker guard, KPI version as a person-approved draft F743, release notes), daeea342 (screens); E2E run12-r3.
- Suites: unit 2481; integration Run12.R3* 69/69, whole INT/Run12 464/465 at the R3 checkpoint then SAF33_AC2 green after F740, Run9/Run6 regression 557/557, KPI/reporting 744/744 and 83/83 on the final calculator; structural sweep of every class scanning the touched files green; frontend 2192/2192; E2E run12-r3 3/3 + slowmo, run12-r1, run12-r2, run3-r4b, route-sweep-r6 green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The 12-month hard maximum is kept on marked procedures (S11, DR-8; recorded deviation, counsel question). The orchestrator closes after merge.
