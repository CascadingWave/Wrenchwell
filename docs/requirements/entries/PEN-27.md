---
id: PEN-27
title: "Several acknowledging people on one record (group acknowledgments)"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R3"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-K-pack-enablement.md PEN-27 (CG-21; F1 G15, F4 FG11; SAF-29, 41; FLT-32); grounding K3.md PEN-27"
tag: PARTIAL
decisions: ["Addendum D6", "Addendum D7", "Addendum D9", "Addendum D10", "Addendum D28"]
owner-overlap: "PEN-25 (the record_signature table and slot assignments), PEN-19, PEN-20 (signer_mode), PEN-24, work order addenda acknowledgments (unchanged)"
screens: ["Pack record detail (R2) signature panel lists expected people and who has signed"]
components: ["RecordSignatureService (group slot)", "record_signature", "record_slot_assignment", "signature_slot_rule.signer_mode"]
---

# PEN-27 - Several acknowledging people on one record

## Requirement

Full source text: "**Several acknowledging people on one record.** One record (a group meeting, a group lockout) can hold acknowledgments from several named people, each identified, each with time and meaning. Workaround: one record per person"

Priority: Should (Later). Open question in source: none.

## Grounding

Tag: PARTIAL. REUSE: many signers per subject are already allowed for work order subjects; role `acknowledger`, meaning `acknowledged`; the append-only safety acknowledgement pattern. NET-NEW: the same on a record that is not a work order, a roster, and a "who has not yet acknowledged" read.

Evidence:
- `ux_signature_signed` keys on subject, role and signer, so several signers on one subject are allowed and a double tap does not sign twice (`M038` header comment, index line 94).
- `signer_role 'acknowledger'` and meaning `acknowledged` exist (`SignaturesSafety.cs:131`, `baseline-config.json:160`); used by addenda (`WorkOrderAddenda.cs:161`, `SignatureValues.RoleAcknowledger`).
- `app.work_order_safety_ack`: one row per acknowledgement with user, `occurred_at` and a jsonb snapshot, append-only (`M038:129-148`).
- Not found by `attendee`, `attendance`, `toolbox`, `group` in the signing or safety code.

SAF findings for this row:
- SAF-27a: a group meeting and a group lockout are not records in the core; PEN-27 can only be delivered on `app.record_signature` (PEN-25), because `app.signature` requires a work order.
- SAF-27b: the unique key prevents one person signing twice in the same role on one subject; a person who must acknowledge twice (two meetings) needs a different record per meeting.

## Design

No new table beyond PEN-25; a group is a slot setting and a roster.
- `signature_slot_rule.signer_mode = 'group'` (PEN-20) with optional `min_signers`. The roster is `app.record_slot_assignment` (PEN-25): each named person is one row for that slot.
- Rules in `RecordSignatureService`: a group slot accepts only assigned people (403 `signature_not_expected` for anyone else); each person signs once (unique key `(subject, slot_no, signer_user_id)`; a replay with the same operation id returns the stored row, another attempt is 409 `signature_already_signed`); every signature carries the person's printed name, time, meaning, session id and the same record version rule as a single slot. The slot is complete when every active assignment has signed, or when `min_signers` is reached if set; completion writes `records.slot.completed` in the transaction of the last signature. The next slot (PEN-20 order) opens only when the group slot is complete. A person withdrawn from the roster (reason required) no longer counts; a person added later is a new assignment, audited.
- Each person is identified at the level the type requires (step-up per PEN-21; sign-only accounts per PEN-25 for people without a login).
- Reads: `GET /records/{recordId}/signatures` (`records.view`) and `GET /records/{recordId}/signatures/pending` (`records.view`) return the expected people with state `signed` or `pending`; the pending list names only roster members of that record.
- Audit events: `records.signature.signed`, `records.slot.completed`, `records.slotassignment.assigned`, `records.slotassignment.withdrawn`. Retention: `record_signature` (PEN-25). RS: signatures, audit. Screens: the signature panel of the pack record detail (round R2 screen) shows the roster; no new route.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: a group lockout record is judged by whether each named person can be shown to have acknowledged it, not by a head count [INF].
- Rosalie Thibodeaux [SME]: twelve people signing on twelve phones in a pre-shift meeting has to take seconds each, or the record is filled in later from memory [INF].

## Acceptance

### PEN-27-AC1: several named people acknowledge one record
- **Given** a record of `test_pack.safety_meeting` (slot 1 group, meaning acknowledged) held at site "Houma Plant" on 2026-11-16, with a roster of Dana Whitfield, Eli Marsh and Sam Ortega
- **When** Dana signs at 06:58, Eli at 07:01 and Sam at 07:04 America/Chicago
- **Then** three `record_signature` rows exist for slot 1, each with its own printed name, time, meaning "acknowledged", session id and record version; the pending list is empty after Sam; `records.slot.completed` is written once, in Sam's transaction

### PEN-27-AC2: who has not yet acknowledged
- **Given** the same record before Sam signs
- **When** a supervisor with `records.view` reads the pending list at 07:02
- **Then** it shows Sam Ortega as pending and Dana and Eli as signed with their times, and slot 2 (a supervisor review) is refused naming slot 1

### PEN-27-AC3: not on the roster, and a double tap
- **Given** Taylor Quinn who is not on the roster, and Dana who already signed
- **When** Taylor signs, and Dana submits again with a new operation id, and once with the same operation id
- **Then** Taylor gets 403 `signature_not_expected` and nothing is stored; Dana's new-operation attempt is 409 `signature_already_signed`; the same-operation replay returns Dana's stored signature; after an administrator adds Taylor (audited `records.slotassignment.assigned`) Taylor can sign

### PEN-27-AC4: tenant isolation with a negative control
- **Given** the record and roster of organization A and users of organization B
- **When** a B user reads the pending list or signs with A's record id, even with a B user listed by the same name
- **Then** 404 and no row; the A supervisor reads the list (negative control)

### PEN-27-AC5: concurrency, last two signers at once
- **Given** a roster of three with two unsigned (Eli and Sam)
- **When** both submit at the same instant, repeated 20 times
- **Then** both signatures are stored every time, `records.slot.completed` is written exactly once, and no run leaves the slot incomplete or completed twice

### PEN-27-AC6: a minimum count and a withdrawn person
- **Given** a group slot with `min_signers = 2` and a roster of three, and another record where Sam is withdrawn from the roster with a reason before signing
- **When** two people sign, and in the other record Dana and Eli sign
- **Then** the first slot completes at the second signature, in the second record it completes without Sam, and `records.slotassignment.withdrawn` carries the reason

## Out of scope here

Attendance capture by badge or QR scan. Roster import. Work order addenda acknowledgments stay as built.

## Open questions

- None.

## Resolution (Run 9 R3)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 586a0d9 (QA, before the code; K524 amendment) and 66849da (slot view); code eddc744 (M095 and the R3 services), 317c26b (test repairs, K604), 66849da (screens, K616, K617), ebc8a6c (slot view, pack-record signing policy), the spec-fix commit after it (K618).
- Suites: unit 2211/2211; structural full 1312/1312; integration Run9 602/602, signature/closeout/addenda/verification/records/notification 432/433 (the red is the pre-existing time-of-day dependent Run 7 test CO_R7_3_AC2, finding R9-F10), identity/session/federation/isolation/grants/provisioning 1676/1677 (R9-F1); frontend unit 1895/1895; E2E run9-r3 3/3 three times (first pass 2/3 on a spec defect), run9-r2 4/4, run9-r1 3/3, config-r3 3/3, route sweep 2/2, sign and closeout chains 16/16; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Signature and identity behaviour is RS for Owner (Gate 5). The orchestrator closes after merge.
