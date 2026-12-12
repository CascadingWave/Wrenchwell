---
id: REC-37
title: "Completeness check, manifest and verify-copy"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R3"
status: Resolved
source: "F3 file row REC-37; grounding G3 (REC-37); Addendum PD16"
tag: PARTIAL
decisions: ["PD16", "R10 of G3 (counts and reason codes only)"]
owner-overlap: "REC-36 (copies carry the manifest), REC-54 (R9, protected export), REC-57 (R4)"
screens: ["exports/:id", "packets/:id (Verify copy)"]
components: ["manifest counts, partial and excluded_reasons (ExportService, RecordPacketService)", "POST /packets/{id}/verify", "docs/runbooks/inspection-copy-verify.md", "reporting.packet.hashes_verified event"]
---

# REC-37 - Completeness check, manifest and verify-copy

## Requirement

**Completeness check.** Every copy carries a manifest with record counts and file hashes, and a "verify copy" action re-checks them. A copy never silently drops a record or signature the caller cannot see: it is marked partial and names the reason. Acceptance (F3): an export by a user lacking one site's permission is marked partial with the excluded count; verify copy on a file with one changed byte fails. Priority: Must (Pack-1). Source: 21 CFR 11.10(b); PLT-31.

## Grounding

Tag: PARTIAL. Source: G3 REC-37, re-verified on main 6bc2978c.

- The export manifest holds `files` (SHA-256 each), `row_count`, `files_withheld`, `audit_trail_masked_rows` and a note (`Modules.Exports/ExportService.cs:552-563`); `VerifyHashesAsync` re-hashes the stored zip and every entry and audits `export.hashes_verified` (`:697-728`, route `Api/Endpoints/RecordsEndpoints.cs:144`). Packet manifests list attachments listed versus shipped and files withheld (`Reporting/RecordPacketService.cs:622-639`, per grounding).
- Missing: per-type record counts, a `partial` flag with excluded count and reasons, a verify action for packets (a packet id is not an export manifest, `LoadVisibleAsync` answers 404), an offline recipe for an unprotected zip. A record the caller cannot see is a 404 for single and simply absent for sets.

## Design

- Every manifest (export, audit packet, packet) gains `counts { records_included, records_excluded, signatures_included }`, `partial` and `excluded_reasons[]` of codes only: `no_export_permission_at_site`, `record_type_hidden`, `record_unreadable`, `files_withheld`, `trail_rows_masked`. Never an id or a name (PD16).
- `POST /packets/{id}/verify` (`records.export`) re-hashes the stored file against `file_object.sha256` and each entry against `manifest.files`, audits `reporting.packet.hashes_verified`; 410 for an expired packet file; another organization's id is 404 and writes no audit row.
- `docs/runbooks/inspection-copy-verify.md`: a 10-line offline recipe with `sha256sum` over the manifest entries for an unprotected zip.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): "partial" must never read as complete, so the excluded count is always printed, even when zero [SME]. Platform lens (Priya Nair persona): reason codes must not reveal that a hidden record exists, so codes are generic [SME].

## Acceptance

### REC-37-AC1: a user lacking one site's permission gets a partial copy with the count
- **Given** Alpha (synthetic) with sites North Plant and South Plant, 40 signed records at North and 10 at South, and Hana Ito holding `records.export` at North only
- **When** Hana requests an `inspection_set` over both
- **Then** the manifest shows `records_included` 40, `records_excluded` 10, `partial` true and `excluded_reasons` containing only `no_export_permission_at_site`; no South record id, title or name appears anywhere in the copy; a user with both sites gets `partial` false and `records_excluded` 0

### REC-37-AC2: verify copy fails on one changed byte and passes on an untouched file (negative control)
- **Given** a stored packet and a copy of its zip with one byte flipped
- **When** `POST /packets/{id}/verify` runs on the stored packet after its stored file is altered, and on an unaltered packet
- **Then** the altered one answers failed and names the entry, the unaltered one passes, and each run writes one `reporting.packet.hashes_verified` row; an export verify of a flipped file still fails (existing behaviour)

### REC-37-AC3: tenant isolation and repeat verify
- **Given** Alpha's packet id and Nadia Cole, administrator of organization Bravo
- **When** Nadia verifies Alpha's packet id, and Hana verifies the same packet twice
- **Then** Nadia gets 404 and no audit row is written in either organization; Hana's two runs return the same result and write two audit rows; a packet past its 30 days answers 410

### REC-37-AC4: the offline recipe reproduces the hashes
- **Given** an unprotected export zip and the recipe in the runbook
- **When** the test follows it with `sha256sum` over each manifest entry
- **Then** every hash equals the manifest value; changing one byte makes exactly that entry differ

## Resolution (Run 15 R3)
Resolved in the Run 15 R3 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R3 STOP IDLE); evidence: tests REC37_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
