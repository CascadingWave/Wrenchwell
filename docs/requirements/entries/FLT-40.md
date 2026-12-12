---
id: FLT-40
title: "Inspection by an outside garage or leasing company recorded on the same report record"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R3"
status: Resolved
source: "F4 file row FLT-40 (F4-E); grounding G3 (FLT-40)"
tag: PARTIAL
decisions: ["Run 13 Addendum FL18", "Run 13 Addendum FL15", "Run 13 Addendum FL16", "Run 13 Addendum FL23", "Run 12 Addendum S16", "FLT-44 (R4)"]
owner-overlap: "WOM-48, AST-19 (documents), WOM-35 (outside vendor, not built), RPT-15 and RPT-16 (register source), FLT-36 (report layout), FLT-44 (garage inspector evidence, R4), FLT-52 (R4 board reads the source here)"
screens: ["Pack record detail (existing, outside-inspection fields)", "Report viewer (existing, one new report definition)"]
components: []
---

# FLT-40 - Inspection by an outside garage or leasing company

## Requirement

**Inspection by an outside garage or leasing company.** An inspection performed by an agent (commercial garage, fleet leasing company, truck stop or similar) is recorded with the entity name and address, the inspector's name, the report date, the result per component (entered by a permitted user or imported as the scanned report with its key fields), and the scanned report as an attachment. A field "report kept by" and a "copy on file here" tick show whether the carrier has obtained a copy; a vehicle whose last inspection was done by another party and has no copy on file appears on the compliance board, because the carrier must be able to produce the report on demand. Extension point: WOM-48, AST-19, WOM-35 (outside vendor), RPT-15.

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.17(e); 396.21(b)(1) to (3); SME:TB

Open question (F4 file): Must the carrier hold evidence of the garage's inspectors? See FLT-44 and section 7

## Grounding

Tag: PARTIAL. REUSE: pack record entries and fields, the scanned report as a document reference, the person-only gate. NET-NEW: outside fields on the report layout, conditional signer slot, the "copy missing" register source.

- Core tracker records a contractor inspection (`performed_by_kind` internal or contractor, `inspector_company`, `inspector_name`, certificate number, expiry, `certificate_file_id`; `InspectionService.cs:229-300`, `AddExistingAsync :612-684`) but demands a certificate expiry (`:~626`), a certificate concept a 396.17 report does not have.
- Scanned report: an asset Document with revisions (`Assets/Documents.cs`, AST-19 and PEN-35, `app.document_link` target asset M099:255) referenced by a `document_ref` field (`PackRecordService.cs:623-625`) or link kind `document` or `document_revision` (M113:29); per-component results are entries (FLT-36).
- Import cannot act on regulated pack records (`RegulatedActorGate`, `PackRecordR12Support.cs:216-253`).
- WOM-35 outside vendor work is not built (AM-20: "Module A row, no entry file", `docs/requirements/entries/AM-20.md:13`); `app.vendor` exists (Purchasing, M062) but no field kind or link kind points to a vendor (`FieldKinds`, `link_kind` lists), so the entity is text.
- Visibility through RPT-15 and `pack_review_register`-style sources (`Reporting/ComplianceReports.cs`, `PackReportingHandlers.cs`).

F4- findings:
- F4-FLT-40a: F4 "WOM-35 (outside vendor)" as an extension point does not exist; the Run 12 addendum already ruled the pack carries its own entry for the same reason (S16, G11); the entity is entered as text on the record (Addendum FL18).
- F4-FLT-40b: F4 "AST-19 attachments" is satisfied as a `document_ref` field, not as a file on the pack record (pack records hold no files).
- F4-FLT-40c: imported scanned reports with key fields: an import cannot create a regulated record (S27); the scan is attached by a person to a record a person enters.

## Design

- Same record type `periodic_inspection_report` (FLT-36), additional layout fields (pack data): `performed_by_kind` (choice own | outside, required), `entity_name` (text, required_if outside), `entity_address` (text, required_if outside), `inspector_name` (text, required_if outside; filled from the user for own), `report_kept_by` (text), `copy_on_file` (bool, default false for outside), `scan` (document_ref, required at certify when `copy_on_file` is true), `recorded_by` (user_ref, the person who enters an outside report). Per-component results are entries entered by a person with `pack_records.edit`.
- Conditional slot (small additive layout change, `slots_when`): slot 1 meaning `certified` applies when `performed_by_kind` is own (signer `inspector_user`); slot 2 meaning `recorded` applies when outside (signer `recorded_by`). Signing slot 2 locks the record and states in its meaning that the carrier's person recorded an outside report; the outside inspector's certification is the scanned report, which the pack does not judge. The PM completion and derived validity of FLT-35 and FLT-39 work for outside reports (same all-components-pass rule). No WOM-35 record; no vendor link.
- Copy obtained later: an addendum on `copy_on_file` and `scan` (addenda touch layout fields only; the original stays). Retention: the same 14-month default (396.21(b)(1) covers the original or a copy).
- Register source for the board: additive report source `pack_outside_copies` (Reporting, `PackReportSources.Served`) listing vehicles whose latest inspection set was performed by an outside entity with `copy_on_file` false, with entity name, report date and days since; report definition `fleet.outside_copy_missing` (RPT-16, `reports.view`, site scope, 404 pack off). FLT-52 (R4) embeds the same source; if R4 prefers one board dataset the two are merged at build, not duplicated.
- Audit (same transaction): new `records.periodic.outside_recorded` (record id, entity name, report date, copy flag); reused `records.packaddendum.added`, `records.packsignature.signed`, `records.regulatedaction.refused`. RS (roles, audit, identity): no outside party gets a login or signs; entity text is plain data; import refused.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: the paper report is in the garage's office, not ours; the board must show the vehicle until we hold a copy.
- Walter Fontaine [SME]: the record must not claim the garage's inspector certified anything inside our system; it states who recorded it and holds the scan [INF].

## Acceptance

### FLT-40-AC1: an outside inspection is recorded and the missing copy shows (source acceptance)
- **Given** vehicle TRK-101 and an inspection by "Pelican Truck Repair", 77 Dock St, inspector "R. Landry", report date 2027-02-15, five components all pass, `copy_on_file` false
- **When** Dana Whitfield records it and signs slot 2 on 2027-02-16
- **Then** the record is locked with meaning `recorded`, `records.periodic.outside_recorded` exists, and report `fleet.outside_copy_missing` lists TRK-101 with entity, 2027-02-15 and 1 day since

### FLT-40-AC2: required outside fields (negative)
- **Given** an outside record with `entity_name` empty, and one with `copy_on_file` true but no `scan`
- **When** each is signed
- **Then** the first is refused 422 `certify_incomplete` naming `entity_name`; the second names `scan`; neither locks

### FLT-40-AC3: the copy arrives later by addendum
- **Given** the locked record of AC1
- **When** on 2027-03-01 Dana adds an addendum setting `copy_on_file` true and `scan` to the uploaded document "pelican-2027-02-15.pdf" with the reason "Copy received by mail"
- **Then** the original values stay beside the addendum, TRK-101 leaves the report, and `records.packaddendum.added` is written

### FLT-40-AC4: an import cannot create it (negative)
- **Given** a CSV import row that carries an outside inspection with results
- **When** the import runs
- **Then** the row is refused with actor kind import, one `records.regulatedaction.refused` row is written, and no pack record exists

### FLT-40-AC5: outside inspection derives valid through
- **Given** the record of AC1 (all components pass, report date 2027-02-15)
- **When** it is signed
- **Then** valid through is 2028-02-15, the PM of FLT-35 completes with performed date 2027-02-15, and an own-shop record is unaffected by the outside fields

### FLT-40-AC6: isolation with negative control
- **Given** Alpha's outside records and scan documents, a user of organization Bravo, and an Alpha user outside Depot North
- **When** each opens the record, runs the register, and Bravo tries to set `scan` to Alpha's document id
- **Then** each answers 404 with the same body as an unknown id (the document reference too); negative control NC1 (Alpha user runs the register, sees TRK-101) and NC2 (Alpha user adds an addendum, 200)

## Deferred

None. The evidence of the garage's inspectors (F4 open question 7) is counsel's and FLT-44 (R4); no vendor record is built because WOM-35 does not exist (Addendum FL18).
