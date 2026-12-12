---
id: FLT-51
title: "File after disposal"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R4"
status: Resolved
source: "F4 file row FLT-51 (F4-H); FG1; grounding G4 (FLT-51)"
tag: PARTIAL
decisions: ["FL5", "FL6", "FL22", "FLD5", "FL30"]
owner-overlap: "FLT-17 (disposal, R1), FLT-21 (retention of core records, later_of two periods, R3), FLT-47 (anchored retention), FLT-50 (packet), AST-15 (disposal date and reason), PLT-23, D10, D10a (purge only by explicit policy)"
screens: ["Files in retention (report page on the existing report runner)", "Vehicle detail (existing; disposed vehicles stay reachable)"]
components: []
---

# FLT-51 - File after disposal

## Requirement

**File after disposal.** After disposal (FLT-17) the vehicle file stays retrievable and the packet still builds, with the disposal date and reason on the cover sheet, until retention ends (FLT-21) or a legal hold lifts. A disposed vehicle appears in a "files in retention" list with the date each file may be reviewed for purge; purge only by explicit customer policy (D10a). Extension point: PLT-23, AST-15.

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.3(c); CORE D10, D10a, AST-15

Open question (F4 file): none

## Grounding

Tag: PARTIAL. REUSE: disposal date and reason on the asset, the `asset.disposed` anchor, `pack_record.asset` relation, record types with `purge:false`, legal holds, the stamps list. NET-NEW (additive): a vehicle-level "files in retention" list, a verified and tested packet build for a disposed vehicle, and the core-record retention (shared with FLT-21).

- Disposal date and reason: Assets/AssetService.Status.cs:302-308 (date required and not in the future, reason from a values list), :326 `asset.DisposalDate`; anchor `AssetDisposed` reads `DisposalDate` (Retention/RetentionAnchors.cs:104) and pairs only with a relation (:43 `PairsWithRelation`).
- Packet after disposal: no status exclusion of retired or disposed assets is visible in `RecordPacketService.AssetSiteAsync`, `VisibleToAsync` or `AssetPartsAsync` (lines 519-540); not exercised by a test the grounding could name. Unverified; tested in this entry.
- Files in retention list: `GET /records/stamps` lists stamps per record (Api/Endpoints/RecordsEndpoints.cs:58; filters record type, status, from, to, page, sort), not per vehicle; `GET /records/retention/pending-anchors` lists pack records waiting for an anchor (PackRecordEndpoints.cs:96). No vehicle rollup of "date each file may be reviewed for purge".
- Purge only by policy: record types `purge:false` (system-seed.json:183 for `asset`; pack types `purge:false`); Retention/RetentionService.cs:440 "cannot be purged"; legal hold overrides (`IsHeldAsync`, scope kinds include `record_type_range`).
- Core records of the vehicle file (work orders `closed`, `inspection_record`, `inspection_instance` `created`, seed lines 199, 213, 245) cannot carry "later of record plus 1 year, disposal plus 6 months" today: the anchored pass reads pack records only (RetentionService.cs:760), and the `work_order.asset` relation is registered and never evaluated (RetentionAnchors.cs:47, :66).

Findings:
- F4-FLT-51a: "AST-15 disposal date is the retention anchor": the `asset.disposed` source exists for pack records; for work orders it is registered and never evaluated. The extension of the anchored pass to core records with two periods is FL6 and is built in R3 (FLT-21); this entry depends on it and tests the outcome for the vehicle file.
- F4-FLT-51b: whether the packet builds for a retired or disposed asset is unverified in code; this entry adds the test and any fix.
- F4-FLT-51c: "disposal date edit by AI never": the date cannot change after disposal except through the asset status route (a user route); the protected list is FLT-56 (R1).

## Design

- Packet after disposal: no new kind. `RecordPacketService` and the `vehicle` kind (FLT-50) resolve a disposed asset like a live one: no status filter on retired or disposed assets; the vehicle stays listed on the Vehicles screen under the "disposed" filter (existing status filter). The cover shows disposal date and reason (from `asset.DisposalDate` and the reason value), the section "files in retention" and, per file, the review date; sections not yet stamped show "waiting for the disposal date" never an empty cell. Rights as FLT-50 (site-scoped); a disposed vehicle's site rights are unchanged.
- Files in retention list (additive, thin): a report source `fleet_files_in_retention` (code, additive, registered like the board in FLT-52) with one row per disposed vehicle and record type: disposal date, reason, record type, count of records, earliest review date (the stamp `review_on` computed from the stamp), count on legal hold, count waiting for an anchor. Drill-down: `GET /records/stamps?assetId={id}` (additive filter, `records.view`) joins through `pack_record.asset_id` and, for core records, the work order asset. Both are pack-agnostic reads of existing stamps.
- Retention (FL6, FLD5): the vehicle-file policy is later of (record date plus 12 months) and (`asset.disposed` plus 6 months), two periods; stamping for core records is built in FLT-21. This entry builds nothing in the stamper; it asserts the list and the packet read what FLT-21 stamped. Until a stamp exists the list says "waiting", it never says the file may be purged.
- Purge only by explicit policy (D10a): all Fleet record types are registered `purge:false`; a purge policy naming one is refused 422 (`cannot be purged`, as built). A review date is a date on which a person may review, not an automatic deletion; the list has no purge action.
- Legal hold: a record under a legal hold shows "on legal hold" and no review date; the packet still builds and the cover notes the hold count (Walter's edge case 6).
- Endpoints: existing `POST /exports` and the file routes (FLT-50), existing report runner routes for `fleet_files_in_retention` (`reports.view` at the vehicle's site), `GET /records/stamps` with the new `assetId` filter (`records.view`). Audit: existing `reporting.packet.created`; list reads are not audited (same as other reports); no new events. RS: retention, export.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: a truck sold in March must still have a file in October; the first audit question is for a vehicle we no longer own.
- Walter Fontaine [SME]: a review date must never be read as a purge date; the list says "may be reviewed" and a legal hold removes the date.

## Acceptance

### FLT-51-AC1: the packet builds after disposal with disposal date and reason (source acceptance)
- **Given** vehicle 207, disposed on 2027-03-15 with reason "Sold at auction", records inside retention, and fleet manager Gina Broussard with `records.export` at Depot North and `reports.export`
- **When** on 2027-10-04 Gina requests a `vehicle` packet for vehicle 207
- **Then** the packet builds and the cover shows "Disposed 2027-03-15, reason: Sold at auction" and the files-in-retention section; the vehicle is found under the Vehicles "disposed" filter

### FLT-51-AC2: the files-in-retention list shows the review date per file
- **Given** vehicle 207 with 90 DVIRs and 2 periodic reports stamped by the anchored pass (later of record date plus 12 months and disposal plus 6 months, so disposal plus 6 months is 2027-09-15), and one work order not yet stamped
- **When** Gina opens the `fleet_files_in_retention` report on 2027-10-04
- **Then** the rows show the record type, count, earliest review date, 0 on hold and, for the work order, "waiting for the disposal date or its record date"; no row offers a purge action

### FLT-51-AC3: purge only by explicit policy (negative)
- **Given** an administrator who tries to create a purge policy for the periodic inspection report record type, and then to purge the vehicle's DVIRs by a job on 2030-01-01
- **When** the policy is saved and the job runs
- **Then** the save answers 422 with the existing "cannot be purged" refusal, the job removes nothing, and nothing in the vehicle file changes

### FLT-51-AC4: a legal hold keeps the file and removes the review date
- **Given** a legal hold placed on 2027-09-20 over the periodic inspection reports of vehicle 207
- **When** the list and the packet are produced on 2027-10-04
- **Then** the list shows those files "on legal hold" with no review date, the packet still builds, and the cover counts 2 files on hold

### FLT-51-AC5: isolation with negative controls
- **Given** Alpha's disposed vehicle 207, an administrator of Bravo and an Alpha user at Depot South only
- **When** each calls `GET /records/stamps?assetId={id}` and runs the files-in-retention report
- **Then** both see no rows for vehicle 207 (the stamps call answers an empty page, the vehicle detail answers 404); negative control NC1 (Gina sees the rows) and NC2 (Gina requests the packet, 202)

### FLT-51-AC6: disposal date edit
- **Given** the disposed vehicle 207 and an AI actor, an import row and a person holding the approval path of FL3 for protected attributes
- **When** the AI actor and the import each try to change the disposal date to 2027-03-01, and the person then corrects it to 2027-03-14 with a reason
- **Then** the AI actor and the import are refused 403 `protected_attribute_person_only` (the FLT-56 guard) and change nothing; the person's correction is audited with actor kind and source and the old and new date; the anchor read by the stamp for the not yet stamped files uses the new date, and an already written stamp is not shortened (409 `retention_period_shortened`)

## Deferred

The stamping of core records (work orders, inspection records) with two periods is built in R3 (FLT-21, FL6); this entry's core-record scenarios run after that work lands. Counsel confirms the "later of the two" reading (FLD5, FL30).
