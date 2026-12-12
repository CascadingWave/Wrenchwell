---
id: REC-29
title: "Sequence checks on signature slots"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R2"
status: Resolved
source: "F3 file row REC-29 (S11 11.10(f)); WOM-04; grounding G2 (REC-29); Addendum PD11"
tag: REUSE
decisions: ["PD11", "PEN-20", "RS-3"]
owner-overlap: "REC-22 (separation), REC-27 (meaning authority), REC-11 (R1 edit freeze and signature status), REC-02 (R1 content defines order)"
screens: ["pack records/:id signing dialog (slot list)"]
components: ["RecordSignatureService.SignLockedAsync", "SlotsAsync", "signature_slot_rules (pack content)"]
---

# REC-29 - Sequence checks on signatures

## Requirement

**Sequence checks on signatures.** A record type defines the permitted order of signature slots as data (for example author, then reviewer, then approver). A later slot cannot be signed before an earlier required slot, and a step cannot be skipped. An out-of-order attempt is refused and logged. Acceptance: the approver opens a record whose review slot is empty; the approval slot is not available and a direct call is refused. Priority: Must (Pack-1). Source: 11.10(f); WOM-04.

## Grounding

Tag: REUSE (PEN-20 built; CG8 refuted).

- Ordered slots are data (`signature_slot_rules`, `Data/HandWritten/Run9R3.cs:28-55`, per grounding). `SignLockedAsync` refuses 409 `signature_slot_out_of_order` when an earlier required slot is incomplete, with text naming the slot (`Modules.Retention/RecordSigning.cs:304-308`, text `RecordSigningCodes.OutOfOrderText`), audited `records.signature.refused` (`:259`).
- `SlotsAsync` marks later slots `blocked` with the reason (`:643-664`); group slots and rosters (`:285-299`); a locked record only for `allow_after_lock` slots (`:300-303`). Two signings are serialized on the row lock (`:248`).
- Tests exist (`R3SlotsTests`, per grounding).

## Design

No production change. The `regulated_records` content defines the order and sets every slot `required: true` (a structural test, shared with REC-22). A status-order check (WOM-04) is separate and unchanged. An earlier signature whose content later changed re-opening the order depends on R1 (REC-11) and is tested there (O7 of the spec).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): the approver must not be able to sign into an empty review step, even with a crafted request [SME]. Field lens (Rosalie Thibodeaux persona): the blocked slot's text should name who has to sign first, so the shift can act [SME].

## Acceptance

### REC-29-AC1: the approval slot is blocked and a direct call is refused
- **Given** Alpha's type `calibration_review` (synthetic) with required slots author, reviewer, approver, and record R-700 with only the author signed
- **When** Marcus Lee (approver) reads the slots and posts directly to slot 3
- **Then** slot 3 shows `blocked` with the text naming the reviewer slot, the post is 409 `signature_slot_out_of_order`, nothing stored, one `records.signature.refused` row

### REC-29-AC2: a skipped required slot is refused; an optional one may be skipped (negative and control)
- **Given** a type with an optional slot 2 and a required slot 3, and the same type with slot 2 required
- **When** slot 3 is signed with slot 2 empty in each
- **Then** the optional case signs, the required case is refused 409 `signature_slot_out_of_order`, and each refusal is audited

### REC-29-AC3: two people sign slots 1 and 2 at the same instant (concurrency)
- **Given** slot 1 unsigned and two signers ready for slots 1 and 2
- **When** both post at once, and one request is replayed with the same operation id
- **Then** the row lock serializes them: slot 2 is refused (409) unless slot 1 committed first and then signs, one stored row per slot, no duplicate from the replay

### REC-29-AC4: tenant isolation with a control
- **Given** Alpha's record and slot ids and Nadia Cole of organization Bravo
- **When** Nadia posts to an Alpha slot number and reads the Alpha slot list
- **Then** both answer 404 with no row; control: Alpha's reviewer signs slot 2 in order, 200

## Resolution (Run 15 R2)
Resolved in the Run 15 R2 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R2 STOP IDLE); evidence: tests REC29_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
