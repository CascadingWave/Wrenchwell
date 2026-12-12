---
id: FDA-53
title: "Existing records and outside records (link, import)"
module: "Pack D Food F2 (FDA)"
priority: Should
phase: run15
slice: "F2"
round: "R8"
status: Resolved
source: "F2 row FDA-53; grounding G5 (FDA-53); Addendum PD29, PD16; spec R8 3.4, 4.5"
tag: PARTIAL
decisions: ["PD29","PD24","PLT-22","PLT-31","RPT-08","FD6","Q1"]
owner-overlap: "FDA-54 (KPI and report exclusion), FDA-56 (regulated types never imported), FDA-36 (review trigger filter excludes imported), FDA-57"
screens: ["food/outside-records", "imports/new (food_outside_records)"]
components: ["record types fda_outside_record and fda_imported_record","IImportTemplate food_outside_records","IKeyedPackRecords.GetOrCreateAsync (source_ref batch:<id>:<row>)","M330 import kind CHECK widening"]
---

# FDA-53 - Existing records and outside records (link, import)

## Requirement

Records kept elsewhere (a monitoring system, a lab, a paper log) are not duplicated if they hold the required information. The pack can (a) link an outside record by reference with location and owner, and (b) import history by CSV, flagged imported, unsigned and excluded from KPIs by default. Information may be held in several places. Acceptance (F2): a linked reference opens in a record list with owner and location; an imported row carries the batch ID. Priority: Should (Pack-1). Source: 21 CFR 117.330(a), (b) (citation only); PLT-22, PLT-31. Open: Q1 (where monitoring records live).

## Grounding

- Import templates implement `IImportTemplate` (target kind, columns, permission, `ApplyRowAsync`, external key idempotency, same code for dry run and commit) (`Imports.Contracts/ImportContracts.cs:8-45`, re-read); a new kind needs the target-kind CHECK widened (model M255, re-read header).
- A regulated type refuses every non-person; a non-regulated type with `create_by_service_account` accepts a service account (`Retention/PackRecordService.cs:148-170`, re-read). `source_ref` is write-once with a unique index (M236, per grounding).
- The KPI parameter `include_imported` is false by default (`system-seed.json:415`, per grounding). The refrigerant staging table is not reusable.

## Design

- `fda_outside_record` (reference only: location, owner, reference, description; statuses listed, retired; no slot) and `fda_imported_record` (source system, original record date, description, payload text; status imported only; never a slot; `create_by_service_account` true), both `regulated: false`; banners "reference only; held elsewhere" and "imported, unsigned".
- Template `food_outside_records` v1: columns `external_key`, `site_code`, `record_kind`, `location`, `owner`, `reference`, `source_system`, `original_record_date`, `description`; permission `pack_records.create`; Food pack on at the site; cap `food.import_max_rows` (5000 default, data). Writes only through `GetOrCreateAsync` with `source_ref = batch:<id>:<row>`.
- A row naming a regulated Food type is a dry-run row error `regulated_type_not_importable`; one `food.import.row_refused` audit row per batch with counts. Imported rows are excluded from Food KPIs, reports and every review-task trigger filter.
- Ruling for Scott (PD29): direct flagged non-regulated rows, no staging with acceptance; regulated Food records are never imported.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): information may be held in several places, but the screen must say where and who owns it [SME]. Plant QA lens placeholder (Q1): the biggest open question is whether customers want Wrenchwell to hold monitoring records at all; this row only links and imports.

## Acceptance

### FDA-53-AC1: linked reference opens in a record list with owner and location
- **Given** Cedar Valley Foods (organization Alpha, synthetic), site Plant 1 (America/Chicago), the Food pack on and Elena Ruiz
- **When** Elena creates an outside record with location "Lab LIMS, shelf 3", owner "QA Lab", reference "CCP-2027-0302"
- **Then** the record list shows the row with owner and location and the banner "reference only; held elsewhere"; there is no signature slot and no status move other than retired

### FDA-53-AC2: CSV import of history, flagged imported, with the batch id
- **Given** a CSV of 3 rows (`record_kind` imported) and one extra row naming the type code of a Food regulated record
- **When** Elena runs the dry run and then commits
- **Then** the dry run lists 3 valid rows and 1 row error `regulated_type_not_importable`; the commit creates 3 `fda_imported_record` rows each with `source_ref` batch:<id>:<row> and the banner "imported, unsigned"; none can be signed or closed; the Food KPIs and the eight reports do not count them

### FDA-53-AC3: replay, concurrency and tenant isolation (negative: no duplicates, no regulated type)
- **Given** the same committed batch re-uploaded, two commits of one batch at the same instant, a service account, and Nadia Cole (Administrator of organization Bravo) importing a file with the same `external_key` values
- **When** all run, the service account creates an imported row through the keyed create and tries a regulated Food type, and Nadia reads Alpha's batch by id
- **Then** no duplicate rows exist (unique `source_ref`), the re-run reports "unchanged", the second concurrent commit finds the first batch's rows, the regulated type is 403, Nadia's rows are separate (key per organization) and Alpha's batch is 404 for her; control: Elena reads Alpha's batch, 200

## Resolution (Run 15 R8)
Resolved in the Run 15 R8 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R8 STOP IDLE); evidence: tests FDA53_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
