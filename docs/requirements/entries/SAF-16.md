---
id: SAF-16
title: "Procedure record: header, isolation points, sections, attached-document variant"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
pack_tag: "Pack-1"
phase: run12
slice: "F1"
round: "R1"
status: Resolved
source: "F1 file row SAF-16 (F1-B); CG-G4; grounding G2 (SAF-16, shared findings); G5 section 0 items 1 and 6"
tag: PARTIAL
decisions: ["Run 12 Addendum S1", "Run 12 Addendum S5", "Run 12 Addendum S6", "Run 12 Addendum S22", "Run 12 Addendum S27", "F1 SFD4", "PEN-13", "PEN-35", "PEN-36"]
owner-overlap: "AST-19 documents (Closed), PEN-35 and PEN-36 (revisions and controlled register), PEN-13 (pack records), SAF-17 (links), SAF-19 (revisions), SAF-24 (permissions), SAF-18, SAF-28 and SAF-37 (use the S5 extensions)"
screens: ["Procedure list", "Procedure detail", "Procedure print page"]
components: ["ww-pack-notice"]
---

# SAF-16 - Procedure record: header, isolation points, sections, attached-document variant

## Requirement

**Procedure record.** A procedure has: identifier, title, statement of intended use, the equipment it covers, the energy sources (type and magnitude), a list of **isolation points** (identifier, energy type, location, device, whether it can be locked out or only tagged), shutdown steps, isolation steps, steps for placing, removing and transferring lockout or tagout devices and who is responsible, stored-energy relief steps, verification and testing steps, and release-to-service steps. The pack checks that each section is present and not empty; **it does not judge whether the content is adequate**. The administrator can mark which sections are required. A procedure may instead be an attached document with the same header fields and a revision. Extension point: AST-19 (documents with revision history), AST-12 flags (CORE GAP G4 for revision semantics).

Priority (F1 file): Must (Pack-1)

Source (F1 file): REG [V] 1910.147(c)(4)(ii)(A) to (D), (d)(1) to (d)(6), (e)(1) to (e)(2), (b) definition of energy isolating device; OSHA directive STD 01-05-019, documentation paragraph (procedure identifies the specific types of energy and, for a common procedure, the equipment covered by type and location); SME:WF

Open question (F1 file): Whether the stored-energy and release sections should be required by default

## Grounding

Tag: PARTIAL. REUSE: document and revision record (PEN-35), controlled register (PEN-36), pack record type registry (PEN-13). NET-NEW: structured sections with a list of isolation points, a section-required check, the pack record extensions of ruling S5 that every Safety round needs (field kinds, `pack_record_link`, `pack_record_entry`, layout version, required-at-certify, lock on signing).

- Pack record has flat fields only: kinds `text, decimal, integer, date, bool, choice` `Wrenchwell.Data/Setup/SystemSeeder.Packs.cs:12`, `Modules.Retention/PackRecordSupport.cs:211-244`; `required` enforced at create `:215-217`.
- One `asset_id` and one `location_node_id`, no work order or repeating rows: `SQL/M089_PackRecords.sql:34-55`.
- A signature signs the record version and every edit bumps it: `Modules.Retention/PackRecordService.cs:133-134`, `RecordSigning.cs:213`; so mutable per-line data must live in child rows (G5 s0 item 6).
- Revision record: `app.document_revision` `state, approved_by, approved_at, revision_note (500), effective_date` `SQL/M099_PermitsDocumentsHolds.sql:223-233`; frozen by `tg_document_revision_frozen` `M099:237-252`; controlled register `app.controlled_document` (owner, review interval, `document_type_value_id`) `M099:347-366`.
- Isolation points, energy sources, intended use: not found by `isolation`, `energy_source`, `intended_use`, `repeat` over M099, `Documents.cs`, `PackRecordFields`; `app.record_timed_entry` (M100:413) is a time series, not a line list.

SAF findings:
- SAF-16a: AST-19 is Closed (Run 2) and already had `revision_no`, `superseded_at`, `effective_date`; Run 9 added state, approver and freeze.
- SAF-16b: "each section present and not empty" is handled by `required` for flat text only; the isolation point list cannot be a field.
- SAF-16c: "the administrator can mark which sections are required": `required` is pack data, not an admin setting; no tenant override exists.

## Design

Procedure = a controlled document of kind `energy_control_procedure` (document type value from manifest `document_kinds`, SAF-19) with revisions, plus one header pack record per revision. The header is the pack record type `energy_control_procedure` (family `safety_energy_control`, regulated, lock on approval) linked to its revision by `pack_record_link`.

Pack record extensions (ruling S5; defined in the spec section 2, used by SAF-16, 18, 28, 37 and later):
- (a) field kinds `datetime` (UTC instant, shown in site time zone), `user_ref`, `document_ref` (document id, optional revision number), `asset_ref`, validated against the organization (and site access for assets), 422 `field_ref_invalid` otherwise.
- (b) `app.pack_record_link` (org_id, id, pack_record_id, link_kind in work_order, asset, permit, document, document_revision, pack_record, inspection, incident; target_id, target_revision_no null, role null, ended_at null). Composite PK, FORCE RLS, no DELETE, audited. One open link per (record, kind, target).
- (c) `app.pack_record_entry` (org_id, id, pack_record_id, entry_kind, seq, fields jsonb, status, actor_user_id, actor_kind 'human', occurred_at, recorded_at, status_changed_at, status_changed_by, status_reason). Append-only: only the status trio may change, by the layout's allowed transitions. Entries are not subject to the work order child seal; they honour the parent record's lock only for entry kinds not marked `post_lock`.
- (d) `app.pack_record.layout_version`, stamped at create (SAF-14).
- (e) `required_at: "certify"` fields are checked when a locking signature or revision approval is applied, naming each empty field; `required` keeps meaning "at create".
- (f) lock on signing: see SAF-18 (`locked_at`, `locked_by_signature_id`, status `locked`).

Procedure layout `energy_control_procedure` (layout version 1, structure only): header fields `identifier` (text, required), `intended_use` (text), `equipment_covered` (text), `form` (choice structured | attached, default structured); section fields `shutdown_steps`, `isolation_steps`, `device_steps` (placing, removing, transferring, who is responsible), `stored_energy_steps`, `verification_steps`, `release_steps` (text, max 4000); entry kinds `energy_source` (energy_type choice, magnitude text) and `isolation_point` (identifier text unique in the record, energy_type choice, location text, device text, lock_capability choice lockable | tag_only). All sections and at least one `energy_source` and one `isolation_point` are `required_at certify`. For `form` attached the section texts and isolation points are not required, the header and one energy source still are.
- Admin marks sections required: an organization setting `procedure_required_sections` (list of section codes) in the existing config values store, default all sections; changing it needs `documents.administer` and a reason (10 to 500 characters), audited `records.procedurerequirement.changed`. The check at approval uses the stricter of layout and setting for "required"; the admin can switch a section off only through this audited setting (resolves F1 open question: stored-energy and release are required by default).
- API (area permissions in SAF-24): `POST /procedures` (idempotent with `X-Client-Operation-Id`; creates document, controlled register row, draft revision 1 and the header record in one transaction), `GET /procedures`, `GET /procedures/{documentId}` (composite: document, revisions, header of the selected revision, entries, links), `POST /procedures/{documentId}/revisions` (draft revision N+1 with the header and entries copied from the latest approved revision), header edits by `PATCH /pack-records/{id}` and entries by `POST /pack-records/{id}/entries`, `PATCH /pack-records/{id}/entries/{entryId}/status`, `GET /pack-records/{id}/entries`, link routes `POST /pack-records/{id}/links`, `POST /pack-records/{id}/links/{linkId}/end`, `GET /pack-records/{id}/links`.
- Screens (lazy `safety` route family, existing list and detail patterns): Procedure list (`safety/procedures`), Procedure detail (`safety/procedures/:id`: header form from layout, isolation point table with add and withdraw while draft, revisions, links, approve), Procedure print page (`safety/procedures/:id/print`). All carry the notice (SAF-12).
- Audit (same transaction): `records.packrecord.created`, `records.packrecord.updated`, `records.packentry.added`, `records.packentry.status_changed`, `records.packrecordlink.added`, `records.packrecordlink.ended`, plus the document events of SAF-19. Retention record types: `energy_control_procedure` (pack type on `app.pack_record`), `pack_record_link` and `pack_record_entry` (follow `pack_record`, purge false). Protected attributes: header and entries are person-only (S27); `lock_capability` and isolation point lists change only on a draft revision.
- RS: audit, retention (new record types), isolation (two new tenant tables), signatures (the lock follows the approval signature).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: the product checks that a section is present, never that it is adequate; the isolation point list must be rows an auditor can read one by one.
- Rosalie Thibodeaux [SME]: the technician reads this on a phone; keep the print page to one scrollable sheet with the revision at the top.

## Acceptance

### SAF-16-AC1: procedure with all sections can be approved; missing section is named (source acceptance)
- **Given** organization Alpha, site Plant 1, user Marcus Webb (author, `documents.create`, `pack_records.create` and `edit`), procedure "LOTO-PRESS-3" draft revision 1 with `intended_use` "Hydraulic press 3 service", one energy source (hydraulic, 2000 psi) and two isolation points (IP-1 electrical disconnect, lockable; IP-2 hydraulic isolation valve, lockable)
- **When** Marcus leaves `stored_energy_steps` empty and a second user submits the approval on 2027-03-01
- **Then** approval is refused 422 `required_fields_missing` "Complete these sections before approval: stored_energy_steps." and after Marcus fills it the approval is accepted (SAF-19)

### SAF-16-AC2: isolation points are rows with their own identity
- **Given** the draft header of AC1
- **When** Marcus adds IP-3 (energy type pneumatic, location "East wall air drop", device "Ball valve 2 in", lock_capability tag_only) and then adds another entry with identifier IP-3
- **Then** the first is stored as entry seq 3 with actor Marcus and `records.packentry.added`; the second is 422 `entry_duplicate` "Isolation point IP-3 already exists in this procedure."; the record's `fields` JSON is unchanged by either entry

### SAF-16-AC3: attached-document variant
- **Given** a procedure with `form` attached, a PDF revision file, identifier "LOTO-COMP-7", intended use and one energy source, and no step sections
- **When** approval is submitted
- **Then** it passes the section check; with no energy source it is refused naming `energy_source`

### SAF-16-AC4: entries append only, field kinds validated, record stays at its layout version
- **Given** a header with `layout_version` 1 and a `user_ref` field pointing to a user of organization Bravo
- **When** Marcus saves the field, then tries to change a stored entry's `device` through the status route, then withdraws an entry with reason
- **Then** the first is 422 `field_ref_invalid`; the second is refused 422 `entry_immutable` (only status changes); the withdrawal sets status `withdrawn` with reason and the original row is kept

### SAF-16-AC5: tenant isolation with negative control
- **Given** Alpha's procedure and an Alpha user whose sites do not include Plant 1, and an administrator of organization Bravo
- **When** each calls `GET /procedures/{id}` and `GET /pack-records/{headerId}/entries`
- **Then** both get 404 with the unknown-id body and no row; negative controls NC1 (Alpha site user reads, 200) and NC2 (Alpha author adds an entry, 201); the two new tables pass the generic isolation theory (FORCE RLS, composite PK, no DELETE grant)

### SAF-16-AC6: audit in the same transaction and idempotent create
- **Given** `POST /procedures` with `X-Client-Operation-Id` 0192f0aa-2222-7000-8000-000000000016
- **When** it is sent twice, and a second case forces the audit writer to fail on the header record
- **Then** the first pair gives one document and one header (second call 200 with the same ids); in the failing case no document, revision or header row exists

### SAF-16-AC7: concurrent entry edits
- **Given** two users editing the same draft header at row_version 4
- **When** both save different section texts in the same second
- **Then** the first saves; the second gets 409 with the current version; exactly one `records.packrecord.updated` row exists for version 5

## Deferred

- Attaching a licensee's own source file to the structured form beyond the existing revision file: not needed (the revision file is the attachment).
- The Pack-2 uses of entries (lockout devices, shift changes) are R5; this round builds the tables, services and tests they rely on.

## Resolution (Run 12 R1)

- Evidence (commits on feature/20261116-wrenchwell-run12): schema 4ec39949 (M113-M117), red tests by the QA Engineer subagent before the code 7eff7288 (R1b), 0fc6d563 (R1c), 51a0d8e8 (R1d), 035c8ec8 (R1f), 3b52f37b and d2afaa4d (R1g, R1h); code 6a675bf9 (R1b loader and notices), 9df0a2a2 (R1c guard, links, entries, lock, role templates), fcb3c16a (R1d procedures, M118), d850c5ec (R1e screens), 4b5a61ee (R1f layout views), 86a5a7b2 and the R1h fix (R1g, R1h); E2E 8ef8c6b7.
- Suites: backend unit 2381/2381; integration INT/Run12 191/191 plus siblings (records, signing, documents, qualifications, review tasks, permissions, packs, visibility) green; structural Run12 R1b-R1f and the guarded shards green; frontend 2135/2135; mobile 901 passed; E2E run12-r1 green on the Developer stack (counts in dev_status.md R1).
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
