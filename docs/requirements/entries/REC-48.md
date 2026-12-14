---
id: REC-48
title: "Written policy and acknowledgment (blocks Part 11 style signing by default)"
module: "Pack D Regulated electronic records (REC)"
priority: Should
phase: run15
slice: "F3"
round: "R4"
status: Resolved
source: "F3 file row REC-48; grounding G3 (REC-48, ruling R7); Addendum PD1, PD19"
tag: NET-NEW
decisions: ["PD1", "PD19", "PD10", "RC1 (table instead of qualification)", "D13"]
owner-overlap: "REC-46 (controlled document kinds and revisions, R3), REC-57 (signers report shows the gap), REC-47 (qualification)"
screens: ["home banner (pending policy)", "regulated-records/policy/:documentId", "signing screen (refusal text)", "admin/pack-settings"]
components: ["table app.policy_acknowledgment (M290)", "SigningStatementResolver extension (setting signing_statement_text)", "PolicyAcknowledgmentService", "IPolicyAckGate (RecordSigning.SignCoreAsync, PackRecordService.SignVisibleAsync, Work/SignatureService.PreVerifyAsync, PermitSigning)", "pack settings policy_ack_block, policy_ack_document_kinds", "document kind esign_policy"]
---

# REC-48 - Written policy and acknowledgment

## Requirement

The customer uploads its written policy on accountability for actions under electronic signatures as a controlled document with revisions. Each signing-permission holder acknowledges the current revision; a new revision asks again at the next sign-in. The customer chooses whether signing is blocked until the acknowledgment exists (default: blocked for Part 11 style slots). The product writes no policy. Acceptance (F3): a new revision is published; a signer who has not acknowledged it is prompted and, with the block on, cannot sign until they do; the acknowledgment shows user, revision and time. Priority: Should (Pack-1). Source: 21 CFR 11.10(j); SME:WF.

## Grounding

Tag: NET-NEW (the acknowledgment and the block); the document and revision parts reuse REC-46. Re-read on main 6bc2978c.

- A procedure or policy is a register document with `document_kind_code`; the revision in force on a day is `DocumentCurrent.NoOn` (`Assets/DocumentCurrent.cs:14-26`).
- The built retraining flag leaves an earlier qualification VALID (`Identity.Contracts/IdentityR4Contracts.cs:105`; `Identity/QualificationsR4.cs:180`), the opposite of this row. A qualification can name a document revision (`scope_kind document`, `scope_revision`) but an administrator can edit or revoke it (`Identity/Qualifications.cs:151-230`).
- Not found: a user-level acknowledge record, a pending list, a signing precondition that reads an acknowledgment (`SignCoreAsync`, `Retention/RecordSigning.cs:366-401`).

## Design

- New append-only table `app.policy_acknowledgment` (M290): user, document, revision, document kind, title and printed-name snapshots, `file_sha256`, session, DB-clock `acknowledged_at`; unique per person and revision; a trigger refuses a row whose user differs from the creator (nobody acknowledges for another person); frozen, no DELETE grant, FORCE RLS. Differs from the grounding lean (RC1, ruling for Owner).
- `POST /regulated-records/policy-acknowledgments {documentId, revisionNo, fileSha256, confirm}`: person only (refusal row `identity.policyack.refused` for a non-person), personal session only (403 `policy_ack_shared_device`), revision must be the one in force (409 `policy_ack_revision_not_current`), hash must match the stored file (422 `policy_ack_file_changed`), second call 409 `already_acknowledged` (advisory lock plus unique key).
- Gate `IPolicyAckGate` at every signing point of level `part11` when the pack is on at the site and `policy_ack_block` is true (default, protected setting, second administrator to relax): 409 `policy_ack_required` listing the documents; audited `records.signature.refused`. No policy in force means no block; the signers report shows `no_policy`. A revision not yet effective is shown as upcoming and not required.
- Signing statement text (the pointer in the R1 spec): protected setting `regulated_records.signing_statement_text` (default empty, second administrator approval); `SigningStatementResolver` returns the customer text ahead of any content item, else only a `supplied` content item, else none. The product ships no statement text. Tested with R1's REC-09 cases.
- Sign-in stays plain; `GET .../pending` feeds a banner and the signing screen. The policy kinds are the setting `policy_ack_document_kinds` (default `esign_policy`). The product ships no policy text.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Workflow lens (WF): signers read a policy once a year at most; a banner that names the revision and a block only at the moment of signing is tolerable, a sign-in wall is not [SME]. Counsel lens: whether acknowledgment of a revision before its effective date should count is a counsel question; the build requires only the revision in force.

## Acceptance

### REC-48-AC1: a new revision blocks signing until acknowledged
- **Given** Lakeview Plant (Alpha), policy document "E-Signature Accountability Policy" kind `esign_policy` with revision 1 in force and acknowledged by Dana Ortiz, a `part11` slot assigned to Dana, and `policy_ack_block` true
- **When** revision 2 takes effect, Dana opens the signing screen and signs, then acknowledges revision 2 with the file hash shown and signs again
- **Then** the first signing is refused 409 `policy_ack_required` naming revision 2 and `records.signature.refused` is audited; Dana's pending list shows revision 2; after the acknowledgment the second signing succeeds; the acknowledgment row shows Dana, revision 2, DB time and the hash, and `identity.policyack.acknowledged` is audited

### REC-48-AC2: replay, shared device, non-person actors and a simple slot (negative controls)
- **Given** Dana's acknowledgment of revision 2, a shared-device session of Dana, an API key, an automation rule and an import batch acting for Alpha, and a `simple` slot
- **When** Dana acknowledges revision 2 again from two devices at once, the shared-device session and each non-person actor attempt to acknowledge, and Dana signs the simple slot without acknowledging revision 3
- **Then** exactly one row exists and the other calls answer 409 `already_acknowledged` with the first row's id; the shared-device call is 403 `policy_ack_shared_device`; each non-person call is 403 `regulated_action_person_only` with one `identity.policyack.refused` row and nothing stored; the simple slot signs (the block applies to `part11` only); an acknowledgment of revision 1 never satisfies revision 3

### REC-48-AC3: tenant isolation and setting control
- **Given** Alpha's policy and acknowledgments, Nadia Cole (administrator of organization Bravo) and `policy_ack_block` false drafted by Ravi Menon and approved by a second administrator
- **When** Nadia posts an acknowledgment for Alpha's document id and lists Alpha's acknowledgments, and Dana signs a `part11` slot without the acknowledgment with the block off
- **Then** Nadia gets the unknown 404 with the same body as a missing document, nothing is stored, her list is empty; with the block off Dana signs and the signers report shows `policy_ack_missing` true; a direct UPDATE or DELETE on a stored acknowledgment as `ww_app` fails (WW001), and an insert with another person's user id fails (23514)

## Resolution (Run 15 R4)
Resolved in the Run 15 R4 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R4 STOP IDLE); evidence: tests REC48_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
