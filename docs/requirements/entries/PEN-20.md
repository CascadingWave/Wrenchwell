---
id: PEN-20
title: "Signature meanings and ordered slots as pack data"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: run9
slice: "K"
round: "R3"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-K-pack-enablement.md PEN-20 (CG-15; F3 CG3, CG8; REC-08, 29); grounding K3.md PEN-20"
tag: PARTIAL
decisions: ["Addendum D1", "Addendum D6", "Addendum D11", "Addendum D28"]
owner-overlap: "PEN-13 and PEN-14 (record type registry and level, round R2), PEN-19, PEN-21, PEN-25 (record_signature), PEN-26 (exclusion sets share the table), WOM-25"
screens: ["scr-sig-slots (read-only list and detail of slot rules)"]
components: ["SlotRuleRegistry", "SigningCore (slot check)", "signature_slot_rule", "Signature meaning config list"]
---

# PEN-20 - Signature meanings and ordered slots as pack data

## Requirement

Full source text: "**Signature meanings and ordered slots as pack data.** A record type lists its allowed **meanings** (reviewed, approved, responsible, authored) and an **ordered set of signature slots**. A slot cannot be signed before the one ahead of it. **Acceptance:** signing slot 2 first is refused with a message naming slot 1"

Priority: Must (Run 2). Open question in source: none.

## Grounding

Tag: PARTIAL. REUSE: the "Signature meaning" config list, the signer role vocabulary, the unique index against double signing. NET-NEW: slots, their order, the slot check, a refusal code that names the slot.

Evidence:
- Meanings list `ConfigListNames.SignatureMeaning` (`ChecklistTemplateService.cs:718`), `MeaningsAsync` (`SignatureService.cs:442-447`), resolved by code, label or id (`:450-458`); six system values at `baseline-config.json:157-162`; organizations may add values, system values cannot be retired.
- `SignatureValues.SignerRoles = [completer, verifier, inspector, approver, acknowledger]` (`SignaturesSafety.cs:132`) and the DB CHECK on `signer_role` (`M038:61`).
- `SignAsync` (`SignatureService.cs:54-142`) performs no "earlier signature step signed first" check; only the closeout flow orders completer before verifier through its state table (Closeout spec lines 49-50). Not found by `slot`, `SignOrder`, `previous signature`.
- `ux_signature_signed (org_id, subject_type, subject_id, signer_role, signer_user_id) WHERE state='signed'` (`M038:94`) limits one person per role; it is not a slot model.

SAF findings for this row:
- SAF-20a: of the K meanings (reviewed, approved, responsible, authored) only `approved` exists in the seed. `reviewed`, `responsible`, `authored` are new config list values, supplied as pack data. The signing rules read the six system codes by code, so a pack value must not reuse a system code with a different sense; a slot may reference the existing `approved`.
- SAF-20b: the acceptance message needs a new refusal code; nothing like it exists in `SignatureCodes`.

## Design

Data (new migration, number assigned at build): `app.signature_slot_rule`, one table for slot definition and, in PEN-26, the exclusion sets (D11).
- Columns: `org_id`, `id` (UUIDv7), `record_type_id` (FK to the record type catalog), `slot_no integer CHECK (slot_no >= 1)`, `slot_label text`, `meaning_id` (config list value id), `signer_role` (the five existing roles), `required boolean DEFAULT true`, `signer_mode text CHECK IN ('single','group')` (PEN-27), `min_signers integer NULL`, `excluded_sets text[]` and `allow_override`, `override_notice_role_id`, `procedure_ref_field` (PEN-26), `require_identity_attestation boolean DEFAULT false` (PEN-23), `sign_only_max_days integer NULL` (PEN-25), `effective_from date`, `effective_to date NULL`, audit columns, `row_version`.
- Keys and rules: PK `(org_id, id)`; unique `(org_id, record_type_id, slot_no) WHERE effective_to IS NULL`; FORCE RLS `ww_tenant_isolation`; no DELETE grant; `tg_bump_row_version`, `tg_reject_delete`, `tg_reject_truncate`, `tg_immutable_keys`; rows in force are frozen except `effective_to` (a change is a new row from a later date, never an edit). A signature stores `slot_rule_id`, so the rule used is always known.
- Registration: filled by a pack's seed content when the pack is switched on (D1). `SlotRuleRegistry.RegisterAsync` validates before storing anything: record type exists, slot numbers run 1..N without gaps, meaning exists in the config list, role in the five, exclusion keys in the allowed set. Refusal is 422 `slot_rule_invalid` and nothing is stored. Pack meanings (`reviewed`, `responsible`, `authored`) are added to the "Signature meaning" config list by the same seed; the platform ships none (D30). Tests use the fixture pack `test_pack`.
- Slot order: slot k can be signed only when every earlier slot with `required = true` is complete (single: one signature; group: PEN-27). The check lives in `SigningCore`, called by the record signing path; the work order path is unchanged (no rows for the work order record type, so no behaviour change there).
- Refusal: 409 `signature_slot_out_of_order`, text "Slot 1 (Author, authored) must be signed first." Meaning in the request, if sent, must equal the slot's meaning, else 422 `signature_meaning_not_allowed`.
- Reads: `GET /records/{recordId}/signature-slots` (`records.view`): per slot label, meaning, state (open, blocked with reason, signed with who and when). `GET /signing/slot-rules?recordType=` (`records.view`). No write endpoint: slot rules are pack data.
- Audit events: `records.slotrule.registered` (registration), `records.signature.refused` (order refusal, reason code in the payload). Retention: none of its own; table is reference data (exemption row in `docs/audit/table-registration.md`, reason class "reference data"); the signatures that use it follow `record_signature`.
- Screen: `scr-sig-slots`, read-only list and detail inside the lazy admin routes, permission `records.view`. RS: signatures and audit.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: the order of sign-off is part of the control; a reviewer who can sign before the author has nothing to review [INF].
- Marcus Delacroix [SME]: optional slots must exist, or one missing optional sign-off blocks the whole chain and people work around it [INF, U].

## Acceptance

### PEN-20-AC1: slot 2 first is refused and names slot 1
- **Given** record type `test_pack.corrective_action` with slots 1 Author (authored), 2 Reviewer (reviewed), 3 Approver (approved), and a record with no signatures
- **When** Eli Marsh submits a signature for slot 2 on 2026-11-16 at 10:05 America/Chicago
- **Then** the answer is 409 `signature_slot_out_of_order` with the message "Slot 1 (Author, authored) must be signed first.", no signature row is stored, and a `records.signature.refused` audit row carries the slot number

### PEN-20-AC2: in order succeeds, skipping a required slot does not
- **Given** AC1 and then Dana signs slot 1 at 10:12
- **When** Eli signs slot 2 at 10:20, and in a second record Dana signs slot 1 and Sam signs slot 3
- **Then** Eli's signature is stored with `slot_no = 2` and the meaning "reviewed"; Sam's attempt on slot 3 is refused naming slot 2

### PEN-20-AC3: meanings are pack data and the request cannot choose another
- **Given** the config list "Signature meaning" with the six system values plus `reviewed`, `responsible`, `authored` from `test_pack`
- **When** a signature for slot 2 names the meaning "approved", and separately a pack seed registers a slot whose meaning code is missing from the list
- **Then** the signature is refused 422 `signature_meaning_not_allowed`; the registration is refused 422 `slot_rule_invalid` and nothing is stored (also for slot numbers 1 and 3 with no slot 2)

### PEN-20-AC4: tenant isolation with a negative control
- **Given** organizations A and B, each with `test_pack` switched on, and a record of A
- **When** a user of B lists slot rules and asks for the slots of A's record id
- **Then** B sees only B's rows, A's record id answers the same 404 as a random id, and a signature attempt by B on it stores nothing; the A user sees A's three slots (negative control)

### PEN-20-AC5: audit of registration and refusal
- **Given** a pack switch-on that registers three slot rules
- **When** the registration completes and AC1 runs
- **Then** one `records.slotrule.registered` row exists per rule in the registration transaction and the refusal row is written with the same transaction as the refusal, with ids and codes, never person text

### PEN-20-AC6: concurrency, slot order under parallel submits
- **Given** an empty record and two parallel requests: slot 1 by Dana and slot 2 by Eli
- **When** both are submitted at the same instant, repeated 20 times
- **Then** in every run slot 2 is stored only if slot 1 was committed before it (otherwise 409 `signature_slot_out_of_order`), the record row lock serializes them, and no run ends with slot 2 signed and slot 1 empty

### PEN-20-AC7: a rule in force is never edited
- **Given** a slot rule in force
- **When** an owner-context UPDATE changes `meaning_id`
- **Then** the freeze trigger refuses it (WW001); a changed rule is a new row with `effective_from`, and existing signatures keep their `slot_rule_id`

## Out of scope here

Checklist signature step ordering (work order path unchanged). Slot rule editing screens (pack data only).

## Open questions

- None; resolved by D1 and D11. Optional slots (`required = false`) are supported so a missing optional slot does not block the chain.

## Resolution (Run 9 R3)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 586a0d9 (QA, before the code; K524 amendment) and 66849da (slot view); code eddc744 (M095 and the R3 services), 317c26b (test repairs, K604), 66849da (screens, K616, K617), ebc8a6c (slot view, pack-record signing policy), the spec-fix commit after it (K618).
- Suites: unit 2211/2211; structural full 1312/1312; integration Run9 602/602, signature/closeout/addenda/verification/records/notification 432/433 (the red is the pre-existing time-of-day dependent Run 7 test CO_R7_3_AC2, finding R9-F10), identity/session/federation/isolation/grants/provisioning 1676/1677 (R9-F1); frontend unit 1895/1895; E2E run9-r3 3/3 three times (first pass 2/3 on a spec defect), run9-r2 4/4, run9-r1 3/3, config-r3 3/3, route sweep 2/2, sign and closeout chains 16/16; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Signature and identity behaviour is RS for Owner (Gate 5). The orchestrator closes after merge.
