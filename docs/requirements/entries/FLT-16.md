---
id: FLT-16
title: "Identification snapshot copied as of the record's occurred-at"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R1"
status: Resolved
source: "F4 file row FLT-16 (F4-B); grounding G1 (FLT-16); CORE WOM-48, AST-05"
tag: PARTIAL
decisions: ["FLD7", "Run 13 Addendum FL2", "Run 13 Addendum FL4", "PEN-17", "SAF-28 pattern (Run 12)"]
owner-overlap: "WOM-48 (inspection equipment identifier), AST-05 (effective-dated tag), PEN-17, FLT-12, FLT-13, FLT-23 and FLT-26 (occurred-at, R2), FLT-35 to FLT-43 and FLT-49 (users of the snapshot, R3 and R4)"
screens: []
components: ["PackRecordService (prefill, snapshot resolver)", "PackLayout.PrefillFields", "AttributeValueService.InForceAsync", "asset_tag_history"]
---

# FLT-16 - Identification snapshot copied as of the record's occurred-at

## Requirement

**Identification snapshot.** A DVIR, an inspection report, a roadside report and a bus test store the vehicle's company number, serial number and owner as they were at the time of the record; a later tag or owner change never alters the old record. Extension point: WOM-48, AST-05.

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.21(a)(4); 396.3(b)(1); CORE WOM-48, AST-05; PR03 4.6

Open question (F4 file): none

## Grounding

Tag: PARTIAL. REUSE: tag snapshot on the core inspection record, layout `prefill_from`, lock on signing, effective-dated tag and attributes with an as-of read. NET-NEW: prefill supports one source only (serial number), and copies the current value at create, not the value at the record's instant.

- Core inspection copies the tag: `Work/WorkOrderInspections.cs:31,39,51` (`EquipmentIdentifier`), column `equipment_identifier` (`M030_WorkOrderCore.sql:127`, `M037_Checklists.sql:681`); no serial, owner or tag in force at occurred-at.
- Pack record prefill: `PackLayout.PrefillFields` (`Retention/PackRecordR12Support.cs:63-68`), applied at create in `PackRecordService.cs:132-143` with one constant `PrefillSerialNumber = "asset.serial_number"` (`:95`); any other source returns null (`:137-139`).
- Lock on signing `app.pack_record.locked_at` (M114:18-20); addenda only (`pack_record_addendum`).
- Tag as of a date: `app.asset_tag_history` `valid_from/valid_to` (`Entities.g.cs:1616-1632`); owner as of a date `AttributeValueService.InForceAsync(assetId, asOf)` (`AttributeValues.cs:41`).
- `serial_number`, `manufacturer`, `model` are plain columns overwritten by edit and audited, not effective-dated (`AssetService.cs:~250-262`).

F4- findings:
- F4-FLT-16-1: WOM-48 and AST-05 guarantee only the tag; serial number and owner snapshots are a Fleet need the core does not meet (additive, R1).
- F4-FLT-16-2: a bus test or periodic inspection done through a core work-order checklist (`inspection_record`) would not get serial or owner; Fleet uses pack records for all four record kinds (FL15, FL21, FL7).
- F4-FLT-16-3: the snapshot was not tied to occurred-at; a late DVIR with an earlier occurred-at would copy a later tag. R1 resolves tag and attributes as of occurred-at. Serial number, make and model have no history, so they are copied as they stand at the time the record is entered; a correction of a serial number is audited and an addendum corrects old records.

## Design

- Generalised `prefill_from` (closed list, validated at load; anything else is refused by the layout validator): `asset.tag`, `asset.serial_number`, `asset.manufacturer`, `asset.model`, `attribute:<code>`. Resolution in `PackRecordService.CreateAsync` (generic, data-named, no pack branch): `asset.tag` from `asset_tag_history` as of the record's `occurred_at`; `attribute:<code>` from `InForceAsync(assetId, occurredAt)`; the plain columns as they stand at entry. As-of instant = the record's `occurred_at` layout field when the layout has one and it is filled, else the record's creation time; evaluated in the site's time zone for the date comparison.
- Fleet data (R1 declares, R2 to R4 layouts use it): fields `company_number` (`attribute:company_number`), `asset_tag` (`asset.tag`), `serial_number`, `owner_name` (`attribute:owner_name`), `ownership`.
- A source with no value in force at that instant stores empty and the response lists it in `snapshotGaps`; the record is not refused.
- Snapshot fields are read-only after create (`snapshot_field_immutable` 422 before lock; 409 `record_locked` after); the record stays correctable only by addendum (as built). Later tag, owner or serial changes never touch old records.
- Audit: `records.packrecord.created` payload gains `snapshot {field, source, asOf, value}` rows (existing event, same transaction). Retention: as the record type. RS: audit, isolation; the pack-record signature hash covers the snapshot fields (they are layout fields).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: when a lease ends and the owner changes, the DVIRs written under the old lease must still show the old name, or the file reads as wrong [INF].
- Walter Fontaine [SME]: a copied value on a signed record is evidence; a live lookup is not, because it changes underneath the signature [INF].

## Acceptance

### FLT-16-AC1: values as of the record's time (source acceptance)
- **Given** vehicle T-101 with tag "T-101" until 2027-03-31 and "T-901" from 2027-04-01, owner attribute "Delta Lease Co" until 2027-03-31 and "Gulf Truck Leasing" from 2027-04-01, serial number "1FUJGLDR5KLTEST01", site America/Chicago
- **When** on 2027-04-03 a driver enters a late test record with occurred-at 2027-03-30 21:40 Chicago
- **Then** the record stores tag "T-101", owner "Delta Lease Co" and serial number "1FUJGLDR5KLTEST01"; a record with occurred-at 2027-04-02 08:00 stores "T-901" and "Gulf Truck Leasing"

### FLT-16-AC2: a later change never alters the old record
- **Given** the 2027-03-30 record signed and locked
- **When** on 2027-05-01 the tag becomes "T-950", the owner "Bayou Fleet Finance" and the serial number is corrected to "1FUJGLDR5KLTEST02", and someone tries to edit the stored snapshot fields
- **Then** the record still shows "T-101", "Delta Lease Co" and "...01"; the edit is refused 409 `record_locked`; an addendum with reason is the only way to correct it (`records.packaddendum.added`)

### FLT-16-AC3: a source with no value, an unknown source (negative)
- **Given** a vehicle that has no owner attribute value in force on 2027-01-05, and a candidate layout whose field says `prefill_from: "asset.colour"`
- **When** a record with occurred-at 2027-01-05 is created, and the candidate layout is loaded
- **Then** the record is created with owner empty and `snapshotGaps = ["owner_name"]`; the layout is refused at load, path `record_layouts[0].fields[3].prefill_from`, "source asset.colour is not allowed"

### FLT-16-AC4: isolation with negative control
- **Given** T-101 in Alpha, an administrator of Bravo, and an Alpha user at Depot South only
- **When** each creates a record naming T-101 as its asset, and reads the snapshot of Alpha's record
- **Then** both get 404 with the same body and no record or snapshot is returned; negative control NC1 (a driver at Depot North creates, 201) and NC2 (reads, 200)

### FLT-16-AC5: audit in the same transaction
- **Given** record creation with a snapshot and a failing audit writer in the test host
- **When** the record is created
- **Then** with the failing writer no record remains; with the normal writer one `records.packrecord.created` row lists each snapshot field, its source, the as-of instant and the value

### FLT-16-AC6: same instant, two records (idempotency of the read)
- **Given** two drivers entering records for T-101 with the same occurred-at 2027-03-30 21:40
- **When** both save at the same time while the tag changes at that instant
- **Then** both read the history under the same transaction isolation level, each record stores one consistent tag and owner pair (never tag from the old period and owner from the new), and neither creation fails

## Deferred

The `occurred_at` and late-flag columns and the DVIR layout are built by FLT-23 and FLT-26 (R2); R1 builds the resolver and tests it with a test layout. Snapshot use by the roadside report and bus test layouts is data in R3 and R4.
