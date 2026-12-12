---
id: REC-40
title: "Find signed records by signer, meaning, date, type and status"
module: "Pack D Regulated electronic records (REC)"
priority: Should
phase: run15
slice: "F3"
round: "R3"
status: Resolved
source: "F3 file row REC-40; grounding G3 (REC-40); Addendum PD16"
tag: PARTIAL
decisions: ["PD16", "R3 of G3 (status valid or content_changed)"]
owner-overlap: "REC-36 (set copy takes the same filter), REC-57 (R4 pack reports), REC-05 (R1, name snapshot)"
screens: ["reports/signatures"]
components: ["IPackRowSource pack_signatures (Retention module)", "PackReportSources.Served registration", "report definition regulated_records.signatures_by_signer (pack content)", "Copy these records hand-off to inspection_set"]
---

# REC-40 - Find signed records by signer, meaning, date, type and status

## Requirement

**Find by signer, meaning and date.** A search finds signed records by signer, meaning, date range, record type and status (valid, superseded, content changed), for an inspection request. Acceptance (F3): "all approvals by one user in March" returns the set and exports it through REC-36. Priority: Should (Pack-1). Source: 21 CFR 11.10(b).

## Grounding

Tag: PARTIAL. Source: G3 REC-40, re-verified on main 6bc2978c.

- No cross-record signature search exists. `PackRecordService.ListAsync` filters by type, status and site; signatures are read per record (`Retention/PackRecordService.cs:1406,1672-1678`, per grounding). Pack row sources are code classes implementing `IPackRowSource` registered in `PackReportSources.Served` (`Reporting/PackReportingHandlers.cs:172-179`); `Identity/PackAssignmentWarningsSource.cs` is the model.
- Pack-record signatures are never "superseded" (only work-order signatures have `state`/`superseded_at`); status for pack records is `valid` or `content_changed` (R3 of G3).
- An index on `signer_user_id` exists on `app.record_signature`; an `(org_id, signed_at)` index only if the plan needs it (M283 reserved).

## Design

- Row source `pack_signatures` over `app.record_signature` joined to the record: signature id, record id, type, site, title, printed-name snapshot, signer user id, meaning, `signed_at` UTC (shown in the site zone), level, record version, current version, status. Filters: signer (matches the snapshot name AND the user id), meaning, date range (site business day), record type, level, status.
- Permission `reports.view` plus `pack_records.view` at the site; hidden types excluded; nothing leaks a count to a caller without the site.
- `valid` = record version equals the record's current version; `content_changed` = the record moved on.
- "Copy these records" posts the same filter object to the REC-36 `inspection_set` request; exported rows equal the screen rows.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): an approver changes her surname on Tuesday, an auditor asks for her March approvals on Friday; the search must return them under both names [SME]. A signature crossing a clock change must sort by UTC time.

## Acceptance

### REC-40-AC1: all approvals by one user in March, found under both names, exported through REC-36
- **Given** Alpha (synthetic) where Imani Okoye signed 12 records in March 2027 under the name "Imani Okoye" and was renamed "Imani Okoye-Reyes" on 2027-04-06
- **When** Hana Ito filters by Imani's user id and March, then by the old printed name, then clicks "Copy these records"
- **Then** both searches return the same 12 rows with the printed-name snapshot unchanged, and the resulting `inspection_set` holds exactly those 12 records

### REC-40-AC2: status and clock change
- **Given** one record edited after signing (version moved) and two signatures either side of a clock change night at 06:58 and 07:05 site time
- **When** Hana filters by status
- **Then** the edited record's signature shows `content_changed`, the others `valid`, and the two night signatures sort by UTC order with local display times; no row shows "superseded"

### REC-40-AC3: permission, hidden type and isolation (negative controls)
- **Given** Rosalie Vance without `pack_records.view` at South Plant, a record type hidden from her, and Nadia Cole (administrator of organization Bravo)
- **When** each runs the report with Imani's user id
- **Then** Rosalie sees no South Plant row and no count for it, the hidden type is absent, Nadia gets zero rows from Alpha, and the report runs twice without writing any row

## Resolution (Run 15 R3)
Resolved in the Run 15 R3 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R3 STOP IDLE); evidence: tests REC40_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
