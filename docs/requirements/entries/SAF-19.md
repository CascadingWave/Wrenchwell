---
id: SAF-19
title: "Revision history: new revision per change, signed approval, author differs from approver"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
pack_tag: "Pack-1"
phase: run12
slice: "F1"
round: "R1"
status: Resolved
source: "F1 file row SAF-19 (F1-B); CG-G4; grounding G2 (SAF-19)"
tag: PARTIAL
decisions: ["Run 12 Addendum S1", "Run 12 Addendum S6", "Run 12 Addendum S23", "Run 12 Addendum S27", "PEN-14", "PEN-15", "PEN-24", "PEN-35", "PEN-36", "AM-08"]
owner-overlap: "AST-19 and PEN-35 (revisions), PEN-14 (signature level), PEN-24 (people only sign), PEN-15 (retention floor), SAF-16, SAF-20, SAF-21, SAF-23"
screens: ["Procedure detail (approve action and revision list)"]
components: []
---

# SAF-19 - Revision history: new revision per change, signed approval, author differs from approver

## Requirement

**Revision history.** A procedure changes only by creating a new revision. Each revision stores number, author, approver, effective date, reason for change, and whether it is a minor edit. Earlier revisions stay readable and printable and cannot be edited or deleted inside their retention. The approver must be a different user from the author (setting, on by default). A revision becomes current only on approval. Extension point: AST-19, WOM-51 (signature), WOM-30 (addenda only), PLT-23 (retention). CORE GAP G4.

Priority (F1 file): Must (Pack-1)

Source (F1 file): REG [V] 1910.147(c)(4)(i); SME:WF (PR01); CORE WOM-26, WOM-30

Open question (F1 file): none

## Grounding

Tag: PARTIAL (nearly REUSE). Revision history, freeze, approver separation setting, supersede and retention exist. NET-NEW: reason and minor-edit fields, separation default on for the kind, a signed approval, a retention floor reachable for this kind.

- Fields and freeze: `document_revision.state/approved_by/approved_at/effective_date` `SQL/M099_PermitsDocumentsHolds.sql:223-232`; `tg_document_revision_frozen` allows only `state, superseded_at, approved_by, approved_at, updated_*, row_version` to change `M099:237-252` (`ERRCODE 'WW001'`); delete refused by retention guard (M009) and `tg_reject_delete`.
- Separation: `app.document.approval_required boolean DEFAULT false` (M099:213); when true the uploader cannot approve `Modules.Assets/Documents.cs:305` (`ApproverMustDiffer`, 409) with a pre-check `EnsureNotUploaderAsync` `Documents.cs:324-341`; default false means the uploader is the approver `Documents.cs:131-139`.
- Approval is a permission action `documents.approve` (`PermitsDocumentsHoldsR5Endpoints.cs:70-82`), not a signature: `record_signature.subject_kind` allows only pack_record or certification (M095 ~455).
- Reason: `revision_note` max 500 `Documents.cs:119-120`; no minor-edit flag (not found by `minor`, `is_minor`, `no_retraining`).
- Retention: `document` type event `superseded`, `document_revision` follows it `Wrenchwell.Data/Seed/system-seed.json:177-178`; a pack floor only attaches to pack-registered types (`M090:3,27`, `RetentionService.cs:268-275`).

SAF findings:
- SAF-19a: F1 says the approver differs "(setting, on by default)"; the setting exists and defaults false; the pack cannot flip a core default, so the kind's manifest data sets `approval_required` true at document creation.
- SAF-19b: F1 cites WOM-51 (signature); document approval is not a signature record today, so ruling S6 extends `subject_kind` additively.
- SAF-19c: a revision is "current only on approval" holds only when `approval_required`; with the kind default it holds for procedures.

## Design

- Manifest key `document_kinds` (SAF-14): `{code energy_control_procedure, label, controlled (true), approval_required true, regulated true (person-only, SAF-23), signature_meaning "approved", retention_record_type energy_control_procedure_revision, retraining_default per_person, header_record_type energy_control_procedure}`. The loader provisions the code as a value in the existing document type config list (`controlled_document.document_type_value_id`) and stores the kind data; document creation of that kind copies `approval_required` from it. Turning it off later for one document needs `documents.administer` and a reason (10 to 500 characters) through the existing `SetApprovalAsync`, audited; approval stays person-only.
- Revisions: a change is only a new draft revision (`POST /procedures/{documentId}/revisions`, SAF-16); fields stored per revision: number, author (`created_by`), approver, effective date, reason for change (`revision_note`, required 3 to 500 characters for this kind, 422 `revision_note_required`), `minor_edit boolean`, `retraining_waived_reason text`, `retraining_waived_by uuid` (the last three additive columns on `document_revision`, writable only while draft, covered by the freeze trigger). Earlier revisions stay readable, printable and cannot be edited or deleted (existing freeze, no DELETE grant, retention guard).
- Approval is a person-only signature (ruling S6): `record_signature.subject_kind` CHECK widened to add `document_revision`; additive nullable `record_signature.document_revision_id` (composite FK), `pack_record_id` becomes nullable with a CHECK that exactly the column named by `subject_kind` is set; `signed_content` holds document id, revision number, SHA-256 of the revision file and the header record version. `POST /documents/{id}/revisions/{n}/approve` (existing route, `documents.approve`) gains an optional body `{meaning, secondFactor, noRetraining {reason}}`; for a document whose kind has `signature_meaning` it runs the signing ceremony (`ISigningCeremony`, level from PEN-14), writes the signature and approves the revision in one transaction, then locks the header record (`locked_at`, `locked_by_signature_id`) and freezes its entries. Required-at-certify checks of the header run first (SAF-16).
- "No retraining needed": `noRetraining.reason` 10 to 500 characters, by a person holding `documents.approve`; stored in `retraining_waived_reason` and audited `assets.documentrevision.retraining_waived`; SAF-21 reads it.
- Retention (ruling S6): the kind's `retention_record_type` is a pack-registered record type on table `app.document_revision` (code `energy_control_procedure_revision`, event superseded, purge false, follows nothing) so the pack can carry a floor and default; the document service stamps with the kind's code when the kind names one, otherwise `document_revision`. Shipped value: no period stated (default keep, SAF-68 in R6 verifies); the mechanism is tested with a fixture kind that has a 24-month floor.
- Audit (same transaction): existing `assets.documentrevision.*` events, `assets.documentrevision.signed` (new), `assets.documentrevision.retraining_waived` (new), `records.packrecord.locked`. Retention: new pack type above. RS: signatures, retention, audit.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: the approver must be a different person and the approved revision must not be changeable; an auditor reads revision 2 as it was on the day.
- Priya Nair [SME]: the signature must cover the file hash, not just a row id, or "approved" is only a flag.

## Acceptance

### SAF-19-AC1: revision becomes current only on approval by a different person (source acceptance)
- **Given** procedure "LOTO-PRESS-3" revision 1 approved 2027-03-01, author Marcus Webb drafts revision 2 on 2027-04-10 with reason "Added IP-3 air drop", approver Dana Whitfield holds `documents.approve`
- **When** Dana approves revision 2 on 2027-04-12 with meaning "approved"
- **Then** revision 2 is approved with `approved_by` Dana, `effective_date` 2027-04-12, revision 1 is superseded and still readable and printable, one `record_signature` with subject_kind document_revision and a 32-byte hash exists, and the header of revision 2 is locked

### SAF-19-AC2: author cannot approve own revision (negative)
- **Given** the draft revision 2 of AC1
- **When** Marcus (author, holding `documents.approve`) approves it
- **Then** 409 `approver_must_differ` "The person who wrote this revision cannot approve it."; the revision stays draft and no signature row exists

### SAF-19-AC3: approved revision cannot be edited or deleted (negative)
- **Given** approved revision 2
- **When** Marcus edits its note through the API, and an administrator attempts a delete through the database role
- **Then** the edit is 409 (revision frozen, correct by a new revision); the delete is refused by trigger (WW002); both leave the row unchanged

### SAF-19-AC4: reason for change is required; minor edit is recorded
- **Given** a draft revision 3 with an empty reason
- **When** Marcus submits it for approval, then fills "Typo in IP-2 location" and sets `minor_edit` true
- **Then** the first is 422 `revision_note_required`; after the fix the revision shows `minor_edit` true and still triggers the retraining step of SAF-21 (minor does not waive it)

### SAF-19-AC5: retention floor on the revision type
- **Given** a fixture document kind with revision retention type floor 24 months and revision 1 superseded on 2027-04-12
- **When** the administrator proposes 12 months for that type
- **Then** 422 `retention_below_floor`; with reason and acknowledgment it is accepted as built (PEN-15); a stamped revision is never lowered

### SAF-19-AC6: tenant isolation with negative control
- **Given** Alpha's revision 2 and a Bravo administrator
- **When** Bravo's administrator approves Alpha's revision id and reads its signature
- **Then** both 404 with the unknown-id body; NC1 (Alpha approver, 200) and NC2 (Alpha author drafts revision 3, 201)

### SAF-19-AC7: audit in the same transaction, concurrent approval
- **Given** two approvers submitting at the same second, and a case where the audit writer fails after the signature insert
- **When** both run
- **Then** exactly one approval and one `assets.documentrevision.signed` row exist, the other gets 409 `revision_not_pending`; in the failing case no signature, no state change and no lock persist

## Deferred

None.

## Resolution (Run 12 R1)

- Evidence (commits on feature/20261116-wrenchwell-run12): schema 4ec39949 (M113-M117), red tests by the QA Engineer subagent before the code 7eff7288 (R1b), 0fc6d563 (R1c), 51a0d8e8 (R1d), 035c8ec8 (R1f), 3b52f37b and d2afaa4d (R1g, R1h); code 6a675bf9 (R1b loader and notices), 9df0a2a2 (R1c guard, links, entries, lock, role templates), fcb3c16a (R1d procedures, M118), d850c5ec (R1e screens), 4b5a61ee (R1f layout views), 86a5a7b2 and the R1h fix (R1g, R1h); E2E 8ef8c6b7.
- Suites: backend unit 2381/2381; integration INT/Run12 191/191 plus siblings (records, signing, documents, qualifications, review tasks, permissions, packs, visibility) green; structural Run12 R1b-R1f and the guarded shards green; frontend 2135/2135; mobile 901 passed; E2E run12-r1 green on the Developer stack (counts in dev_status.md R1).
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
