---
id: REC-07
title: "Shown in every human-readable form"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R1"
status: Resolved
source: "F3 file row REC-07; grounding G1 (REC-07); Addendum PD16"
tag: PARTIAL
decisions: ["PD16", "PD6", "RC6 (work-order readable form deferred)", "no PDF in the product (Addendum section 1)"]
owner-overlap: "REC-05 (the content shown), REC-36 and REC-37 (inspection copy and sets, R3), REC-14 (as-signed), REC-57 (reports, R4)"
screens: ["pack-detail signatures", "pack record print", "permit print", "audit packet", "single-record export"]
components: ["PackRecordPrintView.Signatures", "PackRecordPrintService", "PacketSafetyKinds signatures section (meaning_label column)", "SignedRecordRenderers", "structural renderer scan"]
---

# REC-07 - Shown in every human-readable form

## Requirement

**Shown in every human-readable form.** Name, date, time and meaning appear on the screen view, the printout, the PDF, the audit packet and the readable export of the record. Priority: Must (Pack-1). Source: S11 11.50(b); PLT-24; RPT-17; SME:WF. Acceptance (F3): an automated test lists every view and output template that renders a signed record and fails the build if any omits the manifestation; a new template cannot ship without it. Per the Addendum there is no PDF in the product: the readable forms are the screen, the printable HTML page (browser print), the packet and the export (CSV and JSON); the structural test covers all of them.

## Grounding

Tag: PARTIAL. Re-verified on main 6bc2978c.

- Screen: the pack detail lists signatures with name and the version flag; the work-order signatures tab exists (`Retention.Contracts/PackRecordContracts.cs:148-149`; `Api/Endpoints/SignatureEndpoints.cs:55` per grounding).
- Print page: `PackRecordPrintView` carries only the NEWEST signature's name and time, no meaning and no other signature (`Retention/PackRecordPrintService.cs:53-59`). This fails the row for a record with several slots.
- Packet: the signatures section lists `slot_no, signer_name_printed, meaning, signed_at, level` from the full row minus `signed_content` and `session_id` (`Reporting/PacketSafetyKinds.cs:225-263`).
- Export: a pack record export brings the signature rows through the follower of the retention catalog (`Exports/ExportService.cs:752-776`, rows as `row_to_json` with secrets redacted).
- A work order is not an exportable record type and not a packet kind; its signatures appear on the order screen and in the tenant export only (per grounding). No test lists the renderers (not found by `Manifestation` in `backend/tests`).

## Design

- `PackRecordPrintView.Signatures: [{SlotNo, SignerName, MeaningLabel, Meaning, SignedAt, Level, RecordVersion, VersionCurrent}]` (additive; `SignerName` and `SignedAt` remain for old clients); the print page renders one block per signature, in slot order then time.
- Packet signature columns add `meaning_label`; the export carries `meaning_label` and `content_version_id` through the row (no code: the follower exports the whole row).
- `SignedRecordRenderers`: one static list of the renderer names; one structural test scans every C# file that reads `RecordSignature` or `app.record_signature` into a view or output and requires `signer_name_printed` (or `SignerNamePrinted`) and `meaning` in the same file, with a planted-omission control. A new renderer must be added to the list or the test fails.
- Deferred with reason (RC6, ruling for Scott): a readable form for work-order signatures (print, single export, packet).

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Records lens (Walter Fontaine persona): the printout is what leaves the building; a block that shows only the last signer is the failure he would find first [SME]. Counsel decides whether the browser print satisfies "PDF" for the customer (F3 Q1); no PDF library is added.

## Acceptance

### REC-07-AC1: a record with three slots prints three blocks (red first)
- **Given** a fixture pack record `RR-3` with three slots signed by Dana Ortiz (authorship), Lena Park (approval) and Owen Pratt (responsibility), and the print page opened by Sam Reyes
- **When** Sam opens the print page and `records.packrecord.printed` is written
- **Then** the page shows three blocks, each with printed name, server time, meaning label and level, in slot order; today it shows only the newest signer and no meaning

### REC-07-AC2: the packet and the export show the manifestation
- **Given** the same record with a field hidden from Sam by visibility rules
- **When** Sam builds the packet and runs the single-record export
- **Then** both list name, time, `meaning` and `meaning_label` for every signature, the hidden field is absent from both, and the export row of each signature carries the content version

### REC-07-AC3: the build fails when a renderer omits the manifestation (negative control)
- **Given** the structural scan over the repository and a planted file that reads `RecordSignature` into a view without `meaning`
- **When** the scan runs
- **Then** it flags the planted file and the real files pass; a renderer added without an entry in `SignedRecordRenderers` fails the list test

### REC-07-AC4: cross-organization and replay
- **Given** Alpha's record id and Nadia Cole of Bravo
- **When** Nadia opens the print page and the export for the Alpha id, and Sam opens the print page twice with one operation id
- **Then** Nadia gets the same 404 as for a random id and no file; Sam's two opens each write a `records.packrecord.printed` row (a read is not deduplicated) and show identical content

## Resolution (Run 15 R1)
Resolved in the Run 15 R1 commit on feature/20261129-wrenchwell-run15 (see Podium-ModuleStatus.md / dev_status R1 STOP IDLE for the sha); evidence: tests REC07_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
