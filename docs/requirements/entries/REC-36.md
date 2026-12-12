---
id: REC-36
title: "Inspection copy (one record, a set, an audit packet)"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R3"
status: Resolved
source: "F3 file row REC-36; grounding G3 (REC-36); Addendum PD3, PD16"
tag: PARTIAL
decisions: ["PD3", "PD16", "R1 of G3 (printable HTML is the readable form)"]
owner-overlap: "REC-37 (manifest and verify-copy), REC-40 (the set filter), REC-12 (R1, verify evaluator), REC-14 (R1, as signed), REC-57 (R4, copies produced)"
screens: ["records/:id (Export)", "reports/signatures (Copy these records)", "packets/:id"]
components: ["ExportService.SingleRecordAsync (signatures table, verify.json, signatures.csv)", "packet kind inspection_set (PacketSectionRules, RecordPacketService)", "SignatureView.Evaluate", "docs/api/export-schema-v1.md", "records.inspectioncopy.built and refused events"]
---

# REC-36 - Inspection copy

## Requirement

**Inspection copy.** A permitted user can produce accurate and complete copies in human-readable and electronic form of: one record; a set chosen by record type, date range, signer or meaning; or an audit packet (RPT-17). Each copy holds the record, all signatures with manifestation, the "as signed" content (REC-14), the audit trail, attachments with hashes, retention status, and the result of the signature verification. Formats: PDF for reading, CSV or JSON with a documented schema for electronic use. Acceptance (F3): an automated test exports 100 sample signed records, parses the electronic copy and compares field by field with the readable copy; zero differences; the export is audited. Priority: Must (Pack-1). Source: 21 CFR 11.10(b). Open question: Q1.

## Grounding

Tag: PARTIAL. Source: G3 REC-36, re-verified on main 6bc2978c.

- Single-record export exists for `pack_record` with followers, hidden fields stripped, audit rows `export.requested|completed|downloaded` (`Modules.Exports/ExportService.cs:94-152`); its readable file shows only the record row and the audit trail (`:919-949`), signatures reach `related.json` only. The packet kind `pack_record` renders a Signatures section but strips `signed_content` (`Reporting/PacketSafetyKinds.cs:230-252`, per grounding). No copy carries a verify result.
- No set copy exists; `site_file` is the nearest model (`Retention.Contracts/PackR6Rules.cs:219-244`, `Reporting/RecordPacketService.cs:222-300`). Manifest `schema_version` is "1.0" (`ExportService.cs:29`). No PDF anywhere; no field-level schema document.
- `AsSignedAsync` and `VerifyAsync` exist (`Retention/RecordSigning.cs:797-832`).

## Design

- Printable HTML is the readable form; CSV and JSON are the electronic forms (PD16, a PDF library is not added). The single-record readable file gains a Signatures table and an "As signed" section; the zip gains `verify.json` and `signatures.csv` (name snapshot, meaning, UTC time, level, `hash_alg`, record version, stored-hash result, live result), all hashed in the manifest, schema version "1.1".
- New packet kind `inspection_set` (additive in `Kinds`, `SafetyKinds`, `Sections`) takes a `filter` {record types, from, to, signer, meaning, status, site}; it includes only records the requester may read, applies a size cap that fails closed (422 `packet_too_large`), writes progress, one `records.inspectioncopy.built` row with counts, and audits at request before bytes. Per PD3 a locked record compares the live rebuild with the stored status; an old signature is never re-hashed.
- `docs/api/export-schema-v1.md` documents every key; a structural test pins it.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): an inspector reads the signature name, meaning and time next to the record, and wants to see that a changed record says so [SME]. Whether the customer should contact the agency about its ability to review and copy is not a product matter (Q1).

## Acceptance

### REC-36-AC1: 100 signed records, electronic and readable copies agree
- **Given** Alpha (Northfield Dairy, synthetic) with 100 closed `pack_record` entries each signed by Imani Okoye or Rosalie Vance, and Hana Ito with `records.export` at North Plant
- **When** Hana requests an `inspection_set` for the record type and March 2027, downloads it, and the test parses `verify.json`, `record.json` and `signatures.csv` and compares them cell by cell with the readable HTML tables
- **Then** zero differences; every signature row shows the printed-name snapshot, meaning, UTC time, level and result `verified`; `reporting.packet.created` is audited at request and one `records.inspectioncopy.built` row records 100 records and the signature count

### REC-36-AC2: a changed or tampered signature is reported in the copy
- **Given** one record whose stored `signed_content` was altered through owner SQL in a scratch copy, and one whose live record changed after signing
- **When** the single-record export is produced for each
- **Then** the first reports `stored_content_altered` and the second `changed_after_signing` in both the readable table and `verify.json`; an unaltered record reports `verified`; the manifest lists both new files with their hashes

### REC-36-AC3: hidden types, unreadable sites and non-readers (negative control)
- **Given** a record type hidden from Rosalie by a visibility rule, a record at a second site where Hana lacks `records.export`, and an organization Bravo user Nadia Cole
- **When** Hana requests a set spanning both sites, Rosalie requests the hidden type's copy, and Nadia requests a set by Alpha's record type code and an Alpha record id
- **Then** Hana's set omits the second-site record and counts it excluded (never lists it); Rosalie and Nadia get 404 for the single record and an empty, counted set; control: Hana's own-site records are all included

### REC-36-AC4: replay, cap and audit before bytes
- **Given** the same set request sent twice, a set over the packet cap, and a forced audit-write failure
- **When** each runs
- **Then** the repeats produce two jobs with identical counts and two audit rows; the over-cap request is refused 422 `packet_too_large` with one `records.inspectioncopy.refused` row in its own unit and nothing queued; the audit failure yields no file

## Resolution (Run 15 R3)
Resolved in the Run 15 R3 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R3 STOP IDLE); evidence: tests REC36_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
