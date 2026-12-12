---
id: REC-11
title: "Change after signing: edit freeze (Option A), addenda, no silent change"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R1"
status: Resolved
source: "F3 file row REC-11; grounding G1 (REC-11); Addendum PD2"
tag: PARTIAL
decisions: ["PD2 (RS: Option A, freeze extended to Run 9 types, disclosed test change)", "WOM-30", "WOM-31", "Run 12 CSE-7 (F1067)", "F1077"]
owner-overlap: "REC-10 (a frozen record keeps verifying), REC-12 (ordinary edits are not mismatches), REC-50 (addenda only, R4), PD28 (corrective action addenda, R7)"
screens: ["pack-detail (edit refused message)"]
components: ["PackRecordService.EnsureNotPartiallySignedAsync (layout-less types now frozen)", "records.regulatedaction.refused", "disclosed test amendment RFIX2_R2_9"]
---

# REC-11 - Change after signing

## Requirement

**Change after signing.** A record at Part 11 style level is locked once its final required signature is applied (WOM-30); corrections are dated addenda with a reason. Where a record may still be edited between signatures, an edit to signed content marks the earlier signature "not valid for current content" and requests the signature again; the earlier signature stays in the history, marked superseded, never erased (WOM-31). An addendum never alters the signed version; if the record type requires it, the addendum is signed too. Priority: Must (Pack-1). Source: S11 11.70, 11.10(e); WOM-30; WOM-31; PD20; SME:WF. Per Addendum PD2 (Option A) the case "edited between signatures" cannot arise: the edit freeze that Run 12 gave layout types extends to Run 9 types, with no schema change; the acceptance is worded as the refusal.

## Grounding

Tag: PARTIAL. Re-verified on main 6bc2978c.

- Layout types lock at the final required signature, take addenda only, cannot be reopened when regulated (`Retention/PackRecordService.cs:863-891`, `:360-362,592-600` per grounding); an edit after the first slot signature is refused 409 `record_partially_signed` with one `records.regulatedaction.refused` row (`EnsureNotPartiallySignedAsync`, `:955-970`).
- Run 9 types (no layout) are exempt: `if (row.LayoutVersion is null) return;` (`:964`); an edit after a slot signature leaves the signature on an older version, shown `signedVersionCurrent false`; the test `tests/.../Run9/RFix2RecordsTests.cs:235-251` pins it. The signature is not marked superseded and the slot is not re-requested (`RecordSigning.cs:299` `AlreadySigned`; unique indexes ignore the version, `M095:467-468`); the pending-signature blocker treats an older-version signature as still pending (`R7PackRecordHooks.cs:34-35`).
- Work orders have supersede (`SignatureService.SupersedeAsync`, per grounding) and a signed addendum path (`Work/WorkOrderAddenda.cs`, per grounding); a pack addendum has no signature path (not found by `Signature` in `AddAddendumAsync`).

## Design

- Option A: delete the early return at `:964` so a Run 9 type with a signed slot refuses an edit and an entry with 409 `record_partially_signed` and one refusal row. Slots with `allow_after_lock` keep their exception. No new table, no index swap, no M266.
- Disclosed test amendment: `RFIX2_R2_9` and every other Run 9 test that edits after a slot signature change to expect the refusal, in the same commit as the code, with a register entry (PD2). `signedVersionCurrent` stays in the view.
- Corrections after the final signature are addenda (existing). A pack addendum with its own signature is R4 (REC-50) and R7 (PD28).
- Option B (supersede and re-sign) is not built (spec section 12).

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Records lens (Walter Fontaine persona): a record edited at 14:00 after the author signed at 13:55 must not silently carry a signature that no longer matches; refusing the edit is the conservative answer [SME]. Field lens: the refusal message names the addendum path so the technician is not stuck.

## Acceptance

### REC-11-AC1: an edit after the first signature is refused on a Run 9 type
- **Given** a Run 9 fixture type `rr_test_note2` with two slots (no layout), Dana Ortiz signs slot 1 of record `RN-1`
- **When** Dana edits a field before Lena Park signs slot 2
- **Then** the edit is refused 409 `record_partially_signed`, exactly one `records.regulatedaction.refused` row names Dana and the actor kind, the record stays at its version, and Dana's signature still shows `signedVersionCurrent true`; before this round the edit was accepted

### REC-11-AC2: the locked record takes an addendum, the signed version is untouched
- **Given** the record fully signed and locked
- **When** Dana adds a dated addendum with a reason, and a request tries the field edit and the reopen route
- **Then** the addendum is stored, both other calls are refused (`record_locked`, `sealed_regulated`), and the as-signed content and the verify result of every signature are unchanged

### REC-11-AC3: replay and parallel signing
- **Given** slot 1 open on `RN-1` and Dana with operation id OP-9
- **When** the same signing is sent three times, two at the same instant, and Lena and a colleague sign slot 2 at the same instant
- **Then** one signature exists for slot 1 (replays return it), and for slot 2 one wins and the other is refused 409 `signature_already_signed`

### REC-11-AC4: cross-organization and the disclosed test change
- **Given** Nadia Cole of Bravo and the amended Run 9 test
- **When** Nadia edits and signs the Alpha record by id, and the amended `RFIX2_R2_9` runs
- **Then** Nadia gets the same 404 as for a random id and nothing changes; the amended test expects the refusal and a register entry names the change (disclosed amendment)

## Resolution (Run 15 R1)
Resolved in the Run 15 R1 commit on feature/20261129-wrenchwell-run15 (see Podium-ModuleStatus.md / dev_status R1 STOP IDLE for the sha); evidence: tests REC11_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
