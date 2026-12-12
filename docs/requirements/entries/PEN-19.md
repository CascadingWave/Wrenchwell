---
id: PEN-19
title: "Signature record content (version, named hash algorithm, admin verify, as-signed view)"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: run9
slice: "K"
round: "R3"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-K-pack-enablement.md PEN-19 (CG-15; F3 CG2, CG9; REC-05, 10, 14, 38); grounding K3.md PEN-19"
tag: PARTIAL
decisions: ["Addendum D7", "Addendum D3", "Addendum D28", "Addendum D29"]
owner-overlap: "WOM-25 (capture and storage), WOM-51 (levels), PEN-25 (record_signature table), PEN-20 (slots), PEN-24 (human signer), audit chain (AUD)"
screens: ["scr-sig-verify (thin detail on the existing audit list and detail pattern)"]
components: ["SignedContentRegistry", "SignatureVerifier", "RecordSignatureService", "AuditEntry (optional signature fields)", "signature block component (screen, print)"]
---

# PEN-19 - Signature record content

## Requirement

Full source text: "**Signature record content.** Each signature stores the signer's **printed name as of signing**, the meaning, the time, the **version of the record signed**, and a **hash of the signed content with the hash algorithm named**. The signature shows in every readable form of the record (screen, print, export). An admin action **verifies** a signature against the record, and an "as signed" view is rebuilt from the audit trail. **Acceptance:** changing a signed field after signing makes the verify action fail and the as-signed view still shows the signed content"

Priority: Must (Run 2). Open question in source: none.

## Grounding

Tag: PARTIAL. REUSE: printed-name snapshot, meaning snapshot, signing time, SHA-256 over RFC 8785 canonical JSON, the signature list and print table. NET-NEW: the record version, the named algorithm, the stored signed content, the admin verify action, the as-signed view, a signature block in export, and re-verification of every signature kind.

Evidence (grounding K3.md, code read at main c0c0c70):
- `signer_name` snapshot set at signing, `SignatureService.cs:110` and `:193`; test `WOM25_GivenSignerRenamedLater_WhenSignatureRead_ThenPrintedNameIsTheSnapshot` (`tests/.../Run3/SignatureTests.cs:256`).
- Hash: `SignaturePolicy.RecordHash` = SHA-256 of `CanonicalJson.Serialize(content)` (`SignatureContracts.cs:76`); the algorithm is implied only by `octet_length(record_hash) = 32` (M038).
- `HashMatchesAsync` returns true for every subject except `work_order_step` (`SignatureService.cs:480-485`): closeout, verifier, addendum, inspection and return-to-service signatures are never re-verified.
- Audit columns `sig_signer_id`, `sig_meaning`, `sig_time`, `sig_record_version_hash` exist (`M005_Audit.generated.sql:37-40`, in the row hash at `AuditWriter.cs:196-199`) but `AuditEntry` (`AuditContracts.cs:7-15`) cannot set them.
- Print table `wo-print.ts:115-122`; no signature in `ExportService` or Reporting (grep found only webhook HMAC).

SAF findings for this row:
- SAF-19a: the code has no "version of the record signed" field; this is a column add, not a verify of existing data. Existing rows get no version (NULL).
- SAF-19b: "changing a signed field makes verify fail" is true today only for checklist steps; every closeout-style hash exists and nothing re-checks it.
- SAF-19c: "as signed view rebuilt from the audit trail" is not possible: the audit row holds metadata and the hash only. The signed content must be stored at signing (D7). The audit row keeps carrying only the hash (plus the sig_* columns).

## Design

Data (new migration, number assigned at build; additive, no applied migration edited):
- `app.signature` (work order signatures, sealed table): add `record_version integer NULL`, `hash_alg text NULL DEFAULT 'sha256-jcs' CHECK (hash_alg IS NULL OR hash_alg IN ('sha256-jcs'))`. A constant default makes existing rows read `sha256-jcs` (the backfill) without an UPDATE, so `tg_signature_frozen` does not fire. `record_version` = the order row_version read in the same transaction as the insert. Both columns are write-once at INSERT; the freeze trigger already refuses later change.
- `app.signature`: add `signed_content text NULL` (the exact RFC 8785 canonical text that was hashed). PROPOSED, see "Conflict flags" in the functional spec section 10: D7 names `record_signature` as the content store, but work order signatures are in `app.signature`. NULL for rows signed before this run (legacy).
- `app.record_signature` (created by PEN-25, this round): `record_version integer NOT NULL`, `hash_alg text NOT NULL CHECK (hash_alg = 'sha256-jcs')`, `record_hash bytea CHECK (octet_length = 32)`, `signed_content text NOT NULL`. Canonical text is stored as text, not jsonb, because jsonb reorders keys and would break byte-exact re-hashing. Decimals inside content are strings with a declared scale (D3).
- Signed content schema (record signatures): `{schema:1, recordTypeCode, recordId, recordVersion, status, fields, slotNo, meaningCode, meaningLabel, signerUserId, signerName, signedAt}`; `recordVersion` is inside the hash, so a changed version is detectable.

Service and code:
- `SignedContentRegistry` maps a subject type to an `ISignedContentBuilder` (existing builders adapted: `StepHash` `SignatureService.cs:506`, closeout `Content(w, round)` `CloseoutService.cs:475`, addendum `WorkOrderAddenda.cs:222`, out of service `CloseoutOutOfService.cs:89`, inspection record, work order approval, plus the new pack record and certification builders). A structural test requires a builder for every value of `SignatureValues.SubjectTypes` plus `work_order_addendum`.
- `SignatureVerifier.VerifyAsync(kind, id)` returns one result: `verified`, `changed_after_signing` (live rebuild differs from `record_hash`), `stored_content_altered` (hash of stored text differs from `record_hash`), `superseded_stored_only` (state superseded: only the stored text is checked, live content may legitimately differ), `not_verifiable_legacy` (no builder path for the shape). A legacy row without stored content is still verified by live rebuild; its as-signed view answers "as-signed content not stored (signed before Run 9)".
- `HashMatchesAsync` is replaced by the registry; `SignatureView` gains `recordVersion`, `hashAlg` (additive; `docs/api/CHANGELOG.md` additive entry; openapi regenerated).
- `AuditEntry` gains optional signature fields filled for signature audit rows (`sig_signer_id`, `sig_meaning`, `sig_time`, `sig_record_version_hash`). Rows without them hash exactly as before (existing chain verification must stay green).
- Print and export: one signature block (printed name, meaning label, time in the site time zone, record version, algorithm name, first 12 hex of the hash, level, slot number) used by the work order print table, the pack record detail and print, and the record export JSON (`signatures` array). The tenant export already includes `app.record_signature` as an org-owned table.

Endpoints (permission area.verb):
- `POST /signatures/{id}/verify` and `POST /record-signatures/{id}/verify`: `audit.view` (read-only and repeatable; the Auditor role already holds it). Each writes one audit row with the result. The record must be visible to the caller (same 404 as reading it).
- `GET /signatures/{id}/as-signed` and `GET /record-signatures/{id}/as-signed`: `audit.view`.
- `GET /records/{recordId}/signatures`: `records.view` (PEN-25).

Audit events (same transaction): `workorders.signature.verified` (work order kinds), `records.signature.verified` (record kinds), and the existing `workorders.signature.signed` payload gains `recordVersion` and `hashAlg`.
Retention: `signature` (existing) and `record_signature` (new, regulated, PEN-25). Screen: `scr-sig-verify` (route under the lazy audit routes, `audit.view`) showing result, hash, algorithm, version, and the as-signed content; Verify button. RS: signatures, audit and export. Protected attributes: `record_hash`, `hash_alg`, `record_version`, `signed_content` are never accepted from a client and never updated.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: a signature that cannot be checked later is a name on a page; the as-signed view must come from stored content so it survives a later edit [INF].
- Priya Nair [SME]: name the algorithm in the row so a future change of algorithm does not orphan old hashes [INF].

## Acceptance

### PEN-19-AC1: a signature stores version, algorithm and content
- **Given** a record of type `test_pack.corrective_action` at record version 4 in site "Houma Plant" (America/Chicago), and Dana Whitfield, who holds `records.sign`
- **When** Dana signs slot 1 (meaning authored) on 2026-11-16 at 09:30 local (15:30 UTC)
- **Then** the stored row has `record_version = 4`, `hash_alg = 'sha256-jcs'`, `signed_content` whose SHA-256 equals `record_hash`, `signer_name = "Dana Whitfield"`, and `signed_at` of 2026-11-16T15:30:00Z; renaming Dana to "Dana Whitfield-Cole" afterwards leaves the stored name unchanged

### PEN-19-AC2: changing a signed field fails verify and the as-signed view still shows the signed content
- **Given** the signature of AC1 and a test harness that changes the record field `root_cause` from "worn seal" to "operator error" as the database owner (the ordinary edit path refuses it)
- **When** an auditor calls verify and then the as-signed view
- **Then** verify answers `changed_after_signing`, the as-signed view still shows `root_cause = "worn seal"` and record version 4, and the live record shows "operator error"

### PEN-19-AC3: altered stored content is told apart from a changed record
- **Given** the same signature and a harness that edits `signed_content` as the owner
- **When** verify runs
- **Then** the answer is `stored_content_altered`, not `changed_after_signing`

### PEN-19-AC4: every kind is re-verified (table-driven)
- **Given** one signature of each kind: step, completion, verification, return to service, inspection record, addendum, approval, record signature
- **When** a field that feeds each content builder is changed by the owner-context harness and verify runs
- **Then** each answers `changed_after_signing`; a work order signature made before this run (no stored content) answers by live rebuild and its as-signed view says "as-signed content not stored (signed before Run 9)"; a `superseded` signature whose live record legitimately changed answers `superseded_stored_only`

### PEN-19-AC5: tenant and site isolation with a negative control
- **Given** a signature of organization A and an administrator of organization B, and a user of A with no access to the record's site
- **When** each calls verify and as-signed with A's signature id
- **Then** both get the same 404 as for a random id and no audit row is written for B; as the negative control an A auditor with site access gets 200

### PEN-19-AC6: audit written with the verification and signature columns
- **Given** AC1 and AC2
- **When** the signature is stored and later verified
- **Then** `records.signature.signed` carries `sig_signer_id`, `sig_meaning`, `sig_time` and `sig_record_version_hash`, `records.signature.verified` is written in the same transaction as the verify call with the result `changed_after_signing`, and `audit-verify` of the chain still passes

### PEN-19-AC7: readable forms
- **Given** a signed record and a signed work order
- **When** the screen, the print view and the record export are produced
- **Then** each shows the signature block with printed name, meaning, time in the site time zone, record version, "sha256-jcs" and the hash prefix

## Out of scope here

Re-signing flows and signature state changes on record signatures (a record signature is never superseded in this run). Counsel questions are not decided here.

## Open questions

- None; D7 sets the form. Conflict flag: the content store for `app.signature` is proposed as a column (functional spec section 10).

## Resolution (Run 9 R3)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 586a0d9 (QA, before the code; K524 amendment) and 66849da (slot view); code eddc744 (M095 and the R3 services), 317c26b (test repairs, K604), 66849da (screens, K616, K617), ebc8a6c (slot view, pack-record signing policy), the spec-fix commit after it (K618).
- Suites: unit 2211/2211; structural full 1312/1312; integration Run9 602/602, signature/closeout/addenda/verification/records/notification 432/433 (the red is the pre-existing time-of-day dependent Run 7 test CO_R7_3_AC2, finding R9-F10), identity/session/federation/isolation/grants/provisioning 1676/1677 (R9-F1); frontend unit 1895/1895; E2E run9-r3 3/3 three times (first pass 2/3 on a spec defect), run9-r2 4/4, run9-r1 3/3, config-r3 3/3, route sweep 2/2, sign and closeout chains 16/16; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Signature and identity behaviour is RS for Scott (Gate 5). The orchestrator closes after merge.
- This entry: Verify links on work-order signatures in the UI are owed (R9-F9); verify and as-signed are built for every signature kind through /audit/signatures.
