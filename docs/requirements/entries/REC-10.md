---
id: REC-10
title: "Signature bound to a record version, with hash and algorithm identifier"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R1"
status: Resolved
source: "F3 file row REC-10; grounding G1 (REC-10, suspected defect 2); Addendum PD3, PD4, PD17"
tag: PARTIAL
decisions: ["PD3 (locked record verify)", "PD4 (content shape v2)", "PD17 (hash_alg not widened)", "D33", "K521 (never verified without stored content)"]
owner-overlap: "REC-09 (v2 content), REC-11 (freeze), REC-12 (bulk run uses the same classifier), REC-14 (as-signed), REC-38 (retrieval, R3)"
screens: ["sig-verify (verification tab)"]
components: ["SignatureVerifier.Classify (one owner)", "RecordSignatureService.VerifyAsync", "SignatureService.VerifyAsync", "VerifyResults additions", "PackRecordService.SignedContent and SignedContentV2"]
---

# REC-10 - Signature bound to a record version

## Requirement

**Signature bound to a record version.** Each signature stores the record's version number and a hash of the signed content (field values, checklist results, and the hashes of attached files) with the identifier of the hash algorithm used. The hash is checked every time the record is shown as signed. Priority: Must (Pack-1). Source: S11 11.70; MAP section 2 (P2); SME:WF, PN. Acceptance (F3): copy a signature row onto another record: verification fails and reports a mismatch; change one stored field value in the database: the signature shows "content changed since signed".

## Grounding

Tag: PARTIAL; CG2 mostly refuted. Re-verified on main 6bc2978c.

- Stored on each signature: `record_version`, `record_hash` (32 bytes), `hash_alg` with CHECK `sha256-jcs`, the signed content text (`M089:156-164`, `Retention/PackRecordService.cs:681-690`); SHA-256 of the RFC 8785 canonical JSON (`Work.Contracts/SignatureContracts.cs:104-105`).
- Verify today: no stored content = `content_not_stored`; stored text not hashing to `record_hash` = `stored_content_altered`; live rebuild equal = `verified`, else `changed_after_signing` (`Retention/RecordSigning.cs:800-815`). It is on demand (`audit.view`), not on every display; the work-order view does a live compare (`Work/SignatureService.cs:769-779`, per grounding).
- Copied row: the verifier compares the stored text to the live rebuild of `s.PackRecordId` (`RecordSigning.cs:844-846`); there is no explicit "belongs to another record" result.
- DEFECT D2: `SignedContent` includes `status` (`PackRecordService.cs:1111`); the final signature locks the record by an UPDATE that sets `status = locked` WITHOUT raising `record_version` (`LockAsync`, `:863-873`). After the lock every signature of the record verifies `changed_after_signing`. The Run 9 verify tests use unlocked records (`tests/.../Run9/R3SignatureContentTests.cs:106-131`); no test verifies a locked Run 12 to 14 record.
- No attachment path on pack records (per grounding); entries are not in the hash (REC-09).

## Design

- `SignatureVerifier.Classify` in `Retention.Contracts`: the single owner for pack-record verify, work-order verify and the bulk run. Order: no content, unsupported `content_schema`, stored hash mismatch (`stored_content_altered`), subject key mismatch (`signature_subject_mismatch`, new), live rebuild equal (`verified`), else `changed_after_signing`.
- Locked rule (PD3): when the record has `locked_at` and its `record_version` equals the signature's, the live `status` is accepted if it equals the stored status or the record's locked status; every other field must match. Old content and hashes are never recomputed.
- New values `signature_subject_mismatch`, `content_schema_unsupported` in `VerifyResults`; `hash_alg` stays `sha256-jcs` (PD17: the identifier is recorded, never widened).
- "Checked every time shown as signed": met at verify and by the nightly run; the as-signed and list screens show the verify result when asked (R3 inspection copy); no change to display cost.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Records lens (Walter Fontaine persona): "can anyone have edited it" has no answer without a verify that says yes on an untouched locked record and no on a touched one [SME]. Platform lens (Priya Nair persona): the algorithm identifier on every row lets an algorithm change not strand old signatures; PD17 keeps one value for now.

## Acceptance

### REC-10-AC1: copying a signature row onto another record reports a mismatch
- **Given** two records `RR-1` and `RR-2` of Alpha, signature S1 on `RR-1`, and the superuser harness
- **When** the harness inserts a copy of S1's row (same stored content and hash) pointing at `RR-2`, and Sam Reyes verifies the copy
- **Then** verify answers `signature_subject_mismatch`; the same copy aimed at a record of organization Bravo is refused by the composite foreign key and the row policy

### REC-10-AC2: a changed stored field is named, a changed stored text is named differently
- **Given** a signed record at its signed version
- **When** the harness changes one field value in `app.pack_record`, then restores it and changes the `signed_content` text, then deletes nothing and verifies a legacy signature with no content
- **Then** the results are `changed_after_signing`, `stored_content_altered`, `content_not_stored` in that order; an untouched signature answers `verified` (the verifier can say yes)

### REC-10-AC3: a signature of an unsupported content schema is never verified
- **Given** a stored `content_schema` of "v9" written by the harness into a copy of a signature
- **When** it is verified
- **Then** the answer is `content_schema_unsupported`, never `verified`

### REC-10-AC4: a locked record verifies clean (red first, defect D2)
- **Given** a layout type with two slots and lock on signing, both slots signed so the record is `locked` at the signed version
- **When** Sam verifies each of the two signatures, then the harness sets `status` to another value, then restores it and changes a field
- **Then** both verify `verified` untouched (today `changed_after_signing`), the status change answers `changed_after_signing`, and the field change answers `changed_after_signing`

### REC-10-AC5: isolation and replay
- **Given** Nadia Cole of Bravo and a repeated verify of one signature with one operation id
- **When** Nadia verifies an Alpha signature id, and Sam verifies S1 twice
- **Then** Nadia gets the same 404 as for a random id and the answer never confirms existence; each verify writes its own `records.signature.verified` row and both answer identically

## Resolution (Run 15 R1)
Resolved in the Run 15 R1 commit on feature/20261129-wrenchwell-run15 (see Podium-ModuleStatus.md / dev_status R1 STOP IDLE for the sha); evidence: tests REC10_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
