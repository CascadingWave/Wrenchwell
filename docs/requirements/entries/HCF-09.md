---
id: HCF-09
title: "Code edition record"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Should
phase: run13b
slice: "F6"
round: "R1"
status: Resolved
source: "F6 file row HCF-09 (PLT-36, PLT-37; REG [V] 482.41(b)(1)(i), (c), (e)(1)(i) to (xi); SME:WF); grounding G1 (HCF-09); Addendum HR1, HR5 pattern"
tag: PARTIAL
decisions: ["HR1", "HR26", "S4", "WOM-30"]
owner-overlap: "HCF-10 (same shape), HCF-40 (packet lists the in-force edition, R4), HCF-39 (retention keep, R4), HCF-42 (addenda only, R4)"
screens: ["Code editions list and form (healthcare/code-editions)"]
components: ["record type hcf_code_edition and layout (content)", "pack record service (as built)", "report source pack_code_editions (read: in force on a date)"]
---

# HCF-09 - Code edition record

## Requirement

The licensee records, per site and effective date, which edition and interim amendments of NFPA 101 and NFPA 99 it follows, with a document reference. The pack pre-fills nothing except a read-only note of what 482.41(e)(1) names, marked "named in the CFR copy retrieved 2026-10-30; confirm current".

Priority (F6): Should (Pack-1).

## Grounding

Tag: PARTIAL. Reuse pack record types with `document_ref`; net-new are the record type and layout (content) and a small as-of read.
- Effective-dated attributes cannot hang on a site: `app.attribute_definition.subject_kind` is limited to asset and location_node (M092:24,58, per G1). `app.pack_site_setting` (M213:10-30) is scalar only, so it cannot hold a document reference.
- Pack record field kinds `text, decimal, integer, date, bool, choice, datetime, user_ref, document_ref, asset_ref, list, stamp` (`Packs.Contracts/PackManifestValidation.cs:21`, verified); `document_ref` is checked to name an org document (`Retention/PackRecordService.cs:986`); `pack_record_link` (M113) and addenda `pack_record_addendum` (M089).
- Regulated documents are person-only (`Assets/Documents.cs:586-613`).
- Not built: a read-only note field in a layout (not found by read_only or help).

## Design

- Record type `hcf_code_edition` (regulated, person-only via the regulated guard, retention keep), layout v1 fields: `site` (required), `code` choice `nfpa_101|nfpa_99|other` (no default), `edition_year` integer (required), `interim_amendments` text, `document` document_ref (required: the licensee's own reference), `effective_from` date (required), `note`. A newer record supersedes an older one through a `pack_record_link`; no edit, correction by addendum (`pack_record_addendum`).
- The read-only note ("named in the CFR copy retrieved 2026-10-30; confirm current") is a notice statement and `turns_on`/help text in content, not a layout field (no new loader kind). It never names a clause (HR1).
- Read "in force on date X": report source `pack_code_editions` (code, row-source class) returning the latest record per site and code with `effective_from <= X`. It reads the stored rows only; the product does not decide which edition applies.
- A test template "points to" the edition record only through the packet (HCF-40, R4); checklist templates carry citation text only (G1). Disclosed as narrower than F6.
- Audit: pack record events (`pack_record.created`, `pack_record.closed`, addendum as built). Permissions: `pack_records.create` and `pack_records.view` as built; site scope from the record's site; a foreign site or id answers 404.
- Concurrency: the pack record service's row version; two simultaneous supersessions of the same record leave one link (unique link per source row).
- No migration.

## Acceptance

### HCF-09-AC1: record an edition with a document
- **Given** Alpha, pack on, Plant 1, and Ines with `pack_records.create` at Plant 1 and an uploaded document "Life safety edition memo"
- **When** she creates `hcf_code_edition` `{site: Plant1, code: nfpa_101, edition_year: 2012, interim_amendments: "TIA 12-1", document, effective_from: 2026-01-01}`
- **Then** 201; the record shows layout version 1; one `pack_record.created` audit row; the document appears linked

### HCF-09-AC2: supersede, never edit
- **Given** the AC1 record and a later entry for the same site and code effective 2026-09-01 with edition_year 2018
- **When** `GET /reports/pack_code_editions?site=Plant1&asOf=2026-06-01`, then `asOf=2026-10-01`, then an attempt to edit the first record's edition_year
- **Then** the first read returns edition 2012, the second 2018; the edit is refused (regulated record, addendum only); the first record is still readable

### HCF-09-AC3: required fields and pre-fill (negative)
- **Given** Ines
- **When** she saves a record with no document, or with `effective_from` empty, or via API key or import
- **Then** 422 naming the field, or 403 for the non-person paths with one audit row; nothing is pre-filled by the product except the note in the notice text

### HCF-09-AC4: cross-organization and site isolation
- **Given** an Alpha record at Plant 1, a Bravo user, and Lena (Plant 2 only)
- **When** Bravo calls `GET /pack-records/{Alpha id}` and Lena reads Plant 1's report
- **Then** Bravo gets 404 same body as an unknown id; Lena gets an empty list (no Plant 1 rows, no site name leaked); control: a Bravo user reads a Bravo record, 200

### HCF-09-AC5: replay
- **Given** a create with operation key `edition-0001`
- **When** the same request is sent 3 times
- **Then** one record and one audit row exist; the others return the first record

## Deferred

Direct template-to-edition link (packet only). The "not-read" reminder of editions changing is a human release gate (HCF-07).

## Build notes (Run 13b R1)

Resolved in round R1 (commits 6e3a6010 tests, 74efb2c6 code and the R1 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR1*Tests.cs and Tests.Structural/Run13bRoundR1Tests.cs, HealthcarePackStructureOnlyTests.cs.
