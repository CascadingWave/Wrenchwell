---
id: REC-14
title: "View as signed"
module: "Pack D Regulated electronic records (REC)"
priority: Should
phase: run15
slice: "F3"
round: "R1"
status: Resolved
source: "F3 file row REC-14; grounding G1 (REC-14); Addendum PD7"
tag: REUSE
decisions: ["PD7 (audit.view stays the permission, D38)", "PD1 (reads never stop)", "RC9"]
owner-overlap: "REC-04 (the switch-off fix makes this work for an off pack), REC-10 (hash match), REC-36 (inspection copy includes both, R3)"
screens: ["sig-verify (as-signed tab)"]
components: ["GET /signatures/{id}/as-signed", "GET /record-signatures/{id}/as-signed", "RecordSignatureService.AsSignedAsync"]
---

# REC-14 - View as signed

## Requirement

**View as signed.** For any signed record a permitted user can open the content exactly as it stood when each signature was applied, beside the current content if it has had addenda. The inspection copy (REC-36) includes both. Priority: Should (Pack-1). Source: S11 11.10(b), 11.70; SME:WF. Acceptance (F3): an addendum is added after signing; "view as signed" still shows the original values; the hash matches.

## Grounding

Tag: REUSE; CG9 refuted. Re-verified on main 6bc2978c.

- `GET /signatures/{id}/as-signed` and `GET /record-signatures/{id}/as-signed` (`Api/Endpoints/SigningR3Endpoints.cs:30-35`, permission `audit.view`) return the stored content text, the signed `recordVersion` and `hashAlg`; a legacy signature answers `content_not_stored` with a notice; fields hidden from the reader are stripped from a copy only, the stored text and hash untouched (`Retention/RecordSigning.cs:821-831`). The live record is shown beside it; addenda are listed on the record. The screen is `frontend/.../signing/sig-verify.ts`.
- The only gap is D1: for a switched-off pack the route answers 404 (`RecordSigning.cs:844`); fixed under REC-04.
- Permission: `audit.view` is the gate (D38); an author viewing their own record's as-signed copy needs it too: ruling for Owner (RC9), no change.

## Design

- No code beyond the REC-04 fix. The tests prove the content shown is the stored text, that the hash matches after an addendum, and the visibility edges.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Records lens (Walter Fontaine persona): the question is "what did the approver see on 3 March", answered from the stored content, not rebuilt from the audit trail [SME].

## Acceptance

### REC-14-AC1: an addendum after signing leaves as-signed untouched
- **Given** the signed, locked record `RR-1` and an addendum added by Dana Ortiz with a reason
- **When** Sam Reyes (`audit.view`) opens as-signed and verify for each signature
- **Then** as-signed shows the original values and the signed version, the hash in the answer equals the stored `record_hash`, verify is `verified`, and the live record shows the addendum beside it

### REC-14-AC2: hidden fields and legacy signatures
- **Given** a field hidden from Sam by visibility rules and a signature made before Run 9 with no stored content
- **When** Sam opens as-signed for each
- **Then** the first copy omits the hidden field while the stored text and hash are unchanged, and the legacy signature answers the notice `content_not_stored` and is never reported verified

### REC-14-AC3: unknown, other-site, external and cross-organization callers see the same 404
- **Given** Nadia Cole of Bravo, Ravi Menon scoped to Plant 2, an external account, and a pack that has been switched off
- **When** each opens as-signed for an Alpha Plant 1 signature, and Sam opens as-signed for a signature of the switched-off pack
- **Then** the first three answer the same 404 body as a random id and verify never confirms existence; Sam's call answers 200 after the switch-off (fails today)

## Resolution (Run 15 R1)
Resolved in the Run 15 R1 commit on feature/20261129-wrenchwell-run15 (see Podium-ModuleStatus.md / dev_status R1 STOP IDLE for the sha); evidence: tests REC14_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
