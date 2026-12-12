---
id: REC-09
title: "Signing screen: what is signed, one signature per record version"
module: "Pack D Regulated electronic records (REC)"
priority: Should
phase: run15
slice: "F3"
round: "R1"
status: Resolved
source: "F3 file row REC-09; grounding G1 (REC-09); Addendum PD4, PD6"
tag: PARTIAL
decisions: ["PD4 (content shape v2, pack record entries only)", "PD6 (statement is data, placeholder never shown)", "RC4 (entries, not links)", "SME Q11 (one signature per record)"]
owner-overlap: "REC-10 (verifier reads the stored schema), REC-48 (customer statement, R4), REC-16 (ceremony, R2), REC-02 (statement item)"
screens: ["pack-detail slot sign dialog", "pack-detail record-level sign dialog"]
components: ["GET signature-policy additive fields", "SigningStatementResolver", "PackRecordService.SignedContentV2", "content_schema v2", "VerifyResults.ContentSchemaUnsupported"]
---

# REC-09 - Signing screen

## Requirement

**Signing screen.** Before the credential prompt the screen shows what is being signed (record identifier, summary of content, version), the meaning, the signer's printed name, and the customer's signing statement if one is set (REC-48). One signature slot covers one whole record version, not each checklist step: a 40-step inspection is signed once, and step results are covered by the signed hash (REC-10). Step-level signature steps (WOM-13) remain available where a customer wants them. Priority: Should (Pack-1). Source: S11 11.50; WOM-13; WOM-25; SME:RT, WF. Open question Q11 (do customers accept one signature per record) stays recorded; this is built as data and the existing step signatures stay.

## Grounding

Tag: PARTIAL. Re-verified on main 6bc2978c.

- One slot covers the whole version: `SignedContent` is the `fields` object plus id, type, version, site, status, title (`Retention/PackRecordService.cs:1108-1112`); a stale version is refused 409 `record_version_changed` (`RecordSigning.cs:268-269`).
- The dialogs show slot title, meaning label and credential boxes (`frontend/.../pack-detail.ts:268-297`); no printed name, version, summary or statement; no `signing statement` anywhere in `backend`, `frontend` or `docs` other than F3 (per grounding).
- GAP: the signed content covers `fields` only, NOT the repeating `pack_record_entry` rows (steps, devices, isolation points), so "step results are covered by the signed hash" is false for entry-based types today. Entries become immutable at lock (`M113` header; `Data/HandWritten/Run12SafetyR1.cs:34-56`) but an earlier slot's verify does not see them.
- Work-order closeout signatures hash the closeout round fields only (`Work/CloseoutService.cs:520-524`, per grounding); unchanged here (PD4).

## Design

- `GET /pack-records/{id}/signature-policy` and `GET /signature-policy` gain `signerName`, `recordVersion`, `recordTitle`, `contentSummary` (type label, status, counts of fields and entries signed; never values), `statement` and `meanings`. The dialog renders them before the password field.
- `SigningStatementResolver` returns a statement only for a content item with `text_status "supplied"` and a body; a placeholder returns null and nothing is shown (R4 adds the customer's own statement as a pack setting through the same resolver).
- Content shape v2 (PD4): for a record whose layout declares entry kinds, signing builds `SignedContentV2` = v1 plus `content_schema: "v2"` and `entries: [{seq, kind, status, ref_entry_id, fields}]` for entries whose kind is not `post_lock`. Other record types keep the v1 bytes. The verifier picks the builder from the STORED `content_schema`; unknown value = `content_schema_unsupported`; an old v1 signature is never re-hashed. The other callers of `SignedContent` (`FleetDriverService.cs:842`, `ProcedureHeaders.cs:136`) keep v1.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Field lens (Rosalie Thibodeaux persona): one signature per record keeps gloved typing to one credential entry [SME]. Records lens (Walter Fontaine persona): a measured value that needs its own signature stays available through the step signature (disagreement 6 in F3, working default one per record) [SME]. Counsel decides what the statement says; the product never ships one.

## Acceptance

### REC-09-AC1: the dialog shows what is signed before the credential field
- **Given** the fixture record `RR-4` at version 3 titled "Line 2 inspection" with 40 entries, signed-in signer Lena Park, and a content version whose statement item is `supplied` with a synthetic body
- **When** Lena opens the slot dialog (frontend test with the policy read mocked)
- **Then** name "L. Park", version 3, title, a summary "40 entries, 12 fields", the meaning label and the statement appear above the password field; with a `placeholder` statement item no statement line appears at all

### REC-09-AC2: one signature covers all 40 entries; a later change is detected (new for v2)
- **Given** `RR-4` signed once by Lena with one credential entry, content `content_schema` "v2"
- **When** the owner-context harness changes one entry's field value, then another test changes only a field of a v1 record type signed before this round
- **Then** verify of the v2 signature answers `changed_after_signing`, an untouched v2 record verifies, an old v1 signature of a record with entries still verifies (control), and a stored `content_schema` of "v9" answers `content_schema_unsupported`

### REC-09-AC3: stale version refused; isolation
- **Given** Dana edits `RR-4` to version 4 (before any slot is signed) while Lena's dialog still shows version 3, and Nadia Cole of Bravo
- **When** Lena submits and Nadia calls the policy read for the Alpha record
- **Then** Lena's submit is refused 409 `record_version_changed` and no row is written, and Nadia's read answers the same 404 as for a random id

## Resolution (Run 15 R1)
Resolved in the Run 15 R1 commit on feature/20261129-wrenchwell-run15 (see Podium-ModuleStatus.md / dev_status R1 STOP IDLE for the sha); evidence: tests REC09_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
