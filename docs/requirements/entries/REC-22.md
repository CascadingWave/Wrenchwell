---
id: REC-22
title: "Separation of duties between signature slots"
module: "Pack D Regulated electronic records (REC)"
priority: Should
phase: run15
slice: "F3"
round: "R2"
status: Resolved
source: "F3 file row REC-22; WOM-28; WOM-29; grounding G2 (REC-22); Addendum PD11"
tag: REUSE
decisions: ["PD11", "D2a", "PEN-26", "D11"]
owner-overlap: "REC-29 (sequence), REC-27 (meaning authority), REC-02 (R1 content)"
screens: ["pack records/:id signing dialog"]
components: ["RecordSignatureService.ExcludedAsync", "signature_slot_rules (pack content)", "structural test of shipped content"]
---

# REC-22 - Separation of duties

## Requirement

**Separation of duties.** A record type can require that the signers of two named slots are different people (for example author and approver), and that one person cannot sign two meanings on the same record. Acceptance: the author tries to sign the approval slot of the same record and is refused with the reason; a second qualified user can. Priority: Should (Pack-1). Source: WOM-28; WOM-29; D2a; SME practice (counsel and quality decide where it applies). Under PD11 the `regulated_records` content always sets `earlier_signer`, sets `record_creator` where an author slot exists, and sets `allow_override: false`.

## Grounding

Tag: REUSE.

- Slot rules carry data-defined exclusion sets (`Retention.Contracts/SigningContracts.cs:93-106`); evaluation `Modules.Retention/RecordSigning.cs:514-552`. Refusal `signature_separation_of_duties` 403 with the reason and sets (`:380-386`), audited `records.signature.refused` (`:259`). An override needs `allow_override` and 10 to 1000 characters (`:387-388`).
- `earlier_signer` compares only LOWER slot numbers (`:524-526`). A person who signed slot 2 can still sign an OPTIONAL slot 1 later, so "no two meanings" holds only when every slot is required and order is enforced (RC8).

## Design

- Content only: for every `regulated_records` record type, all slots `required: true`, slot 2 and later `excluded_sets` includes `earlier_signer`, an approval slot after an author slot also `record_creator`, `allow_override: false`.
- Structural test over the shipped `regulated_records` content asserts these three properties on every slot rule. The `PackContentMaterializer` validates shape only (`:190`, per grounding).
- Runtime tests cover the behaviour and the gap in a non-pack fixture (an optional earlier slot), documented in `rc_R2.md`.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): "author and approver are different people" is the question an inspector asks first; counsel decides where the pack applies [SME]. Field lens (Rosalie Thibodeaux persona): a one-person night shift cannot sign two slots; the refusal text must say who else can [SME].

## Acceptance

### REC-22-AC1: author at the approval slot is refused with the reason
- **Given** Alpha's type `calibration_review` (synthetic) with slot 1 author, slot 2 approval (`record_creator`, `earlier_signer`, no override), record R-400 created and signed at slot 1 by Dana Ortiz
- **When** Dana posts a signing to slot 2, then Marcus Lee (qualified, not the author) does
- **Then** Dana is refused 403 `signature_separation_of_duties` with reason and sets, nothing stored, one `records.signature.refused` row; Marcus signs, 200

### REC-22-AC2: an override is refused when the rule says no (negative)
- **Given** the same record and Dana
- **When** she posts the signing with an override reason of 40 characters
- **Then** 403 `override_not_allowed`, nothing stored, and a refusal row with the code

### REC-22-AC3: concurrency and tenant isolation
- **Given** one person trying slots 1 and 2 from two sessions in parallel, and Nadia Cole of Bravo with an Alpha record id
- **When** both parallel signings run, and Nadia posts to the Alpha record
- **Then** exactly one stored signature (the second refused by the row lock and the sets), and Nadia gets 404 with no row; the shipped content structural test passes for every slot rule

## Resolution (Run 15 R2)
Resolved in the Run 15 R2 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R2 STOP IDLE); evidence: tests REC22_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
