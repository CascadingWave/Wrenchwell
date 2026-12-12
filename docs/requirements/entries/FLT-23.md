---
id: FLT-23
title: "DVIR record: one signed report per vehicle operated"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R2"
status: Resolved
source: "F4 file row FLT-23 (F4-D); grounding G2 (FLT-23, P3, P5); FG5, FG8 (stale, see Grounding)"
tag: PARTIAL
decisions: ["FLD1", "FLD7", "Addendum FL1", "Addendum FL4", "Addendum FL8", "Addendum FL9", "Addendum FL14", "Run 12 S1", "Run 12 S5", "Run 12 S27"]
owner-overlap: "FLT-16 (identification snapshot, R1), FLT-14 (coupling, R1), FLT-15 (meters, R1), FLT-24, FLT-26, FLT-57 (R1), FLT-58 (R5), FLT-22 (retention, R3), WOM-13, WOM-25, WOM-48, PEN-19/20 (record signatures)"
screens: ["Driver DVIR form (new thin web screen)"]
components: []
---

# FLT-23 - DVIR record: one signed report per vehicle operated

## Requirement

**DVIR record.** One report per vehicle operated. Fields: vehicle (FLT-16 snapshot), driver, date and time (occurred-at and recorded-at, FLT-26), the eleven covered parts and accessories as checklist groups (service brakes including trailer brake connections; parking brake; steering mechanism; lighting devices and reflectors; tires; horn; windshield wipers; rear vision mirrors; coupling devices; wheels and rims; emergency equipment) plus "other", a defect list (item, description, optional photo), optional meter reading (FLT-15), and the **driver's signature** (WOM-25; simple level). The report identifies the vehicle and lists any defect or deficiency that would affect safe operation or cause a breakdown. Extension point: WOM-13 (checklist), WOM-48 (inspection record), WOM-25, PLT-53.

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.11(a)(1)(i) to (xi), (a)(2)(i), (a)(2)(ii); CORE WOM-13, WOM-48, WOM-25; SME:TB, RT

Open question (F4 file): Starter item list: is the eleven-part list enough for a customer's vehicle types? (fleet person)

## Grounding

Tag: PARTIAL. REUSE: pack record, versioned layout, repeating entries, record lock on signing, `pack_record_link`, simple-level record signature, the Module K loader. NET-NEW: the Fleet record type and layout (data), a PIN-capable signature on a pack record, a driver create route for a badge driver (FLT-24), the `defect` entry kind with photo, the starter list label as pack data.

- Pack record, layout, entries and links exist: `app.pack_record` M089:36 (`asset_id` M089:40-42), entries with own actor, `occurred_at`, `recorded_at`, status, `post_lock` (M113; `PackRecordLinksEntries.cs:248,317`), link kinds incl. `work_order`, `asset`, `pack_record`, `inspection` (M113 `link_kind` CHECK).
- Field kinds and rules: datetime, user_ref, document_ref, asset_ref, list, `required_at` (`PackRecordR12Rules.cs:7-16`); `prefill_from` (`PackRecordService.cs:131-138`); slot rules `signature_slot_rules` (`safety_equipment.pack.json:570-581`); `signature_level: "simple"` per type (`safety_equipment.pack.json:404`).
- Checklist group data: manifest `checklist_templates` (`PackChecklistTemplates.cs:28`); record type registration `RecordTypesPackHandler` (`PackContentHandlers.cs:18-20`).
- PIN gap: `SignPackRecord(Meaning, Password, SecondFactorCode, Credential, SecondFactor, RecordVersion)` has no `Pin` (`PackRecordContracts.cs:180`); the signing core passes `Pin = null` (`RecordSigning.cs:115`); WOM-25 PIN path needs a work order (`SignatureService.cs:243`, `M038_SignaturesSafety.sql:45`).
- Pre-use is a sibling, not the DVIR: one submission per PM cycle, today only (`InspectionService.cs:738`, `:760`).

Findings:
- F4-FLT-23-a: the row cites "WOM-25; simple level"; WOM-25 signatures all require a work order (`M038:45`). The DVIR signature is a record signature (PEN-19/20) and that path takes no PIN today (G2 P3).
- F4-FLT-23-b: "WOM-13 and WOM-48": both exist but the pre-use inspection record is per PM cycle (`InspectionService.cs:738`); an inspection is an optional linked record, not the DVIR.
- F4-FLT-23-c: "occurred-at and recorded-at (FLT-26)": `pack_record` has no occurred-at column; only entries carry `occurred_at` (see FLT-26).
- F4-FLT-23-d: the starter-label tripwire is hard-coded to the Safety string (`PackLoaderContracts.cs:62`, `PackManifestValidation.cs:576-577`); a Fleet starter list would be refused (becomes pack data, FL14).

## Design

- Pack content (data, `Wrenchwell.Packs.Content/fleet/fleet_dvir.pack.json`, structure only, no standards text): record type `fleet_dvir` (`pack_code fleet`, `table app.pack_record`, regulated true, `signature_level simple`, `status_list` `signed` (closing) and `reported` (closing, FLT-34), `retention` block with the keep period and anchor set by FLT-22 in R3). Layout v1 fields: `vehicle` (asset_ref, required), `driver` (user_ref, filled with the entering user), `occurred_at` (datetime, required), `late_reason` (text), `meter_reading` (decimal, optional, class meter, FLT-15), `coupled_units` (list of asset_ref, copied from the PEN-41 coupling as of occurred-at, FLT-14), `check_kind` (choice `defects_found`, `no_defect`), `source` (choice `driver`, `reported_by`), `id_snapshot` (company number, serial, owner as of occurred-at, FLT-16 mechanism). Entry kinds: `group_result` (group_code, result `ok` or `defect`), `defect` (group_code, item, description, photo `document_ref`, review_first display flag copied from the group, status `open|repaired|repair_unnecessary`, post_lock), `driver_review` (FLT-31).
- Starter list as data: config list `dvir group` with eleven codes and labels exactly as in the row plus `other` (description required when `other` is used); each item carries `starter_label` text supplied by the pack ("starter, review by your fleet person"); the validator reads the label from pack data (FL14), a Fleet item without it is refused at load.
- New record and layout hooks (generic, additive, no Fleet branch in core): `pack_record.occurred_at timestamptz null`, `late_entry boolean`, `late_reason text null` (FLT-26); the type rules class `FleetDvirTypeRules` implements `IPackRecordTypeRules` keyed by record type code `fleet_dvir`.
- Create and sign in one call: `POST /fleet/dvir` (permission `checklists.execute` at the vehicle's site; FLT-24 describes the access design). `FleetDriverService` creates the record, entries and links through an internal service path (no `pack_records.create` for the driver), signs the driver slot with meaning `driver_report` (slot rule `allow_pin: true`, simple level) and locks it on signing, all in one transaction; a wrong PIN or credential writes nothing. Sign path change (additive): `SignPackRecord` gets an optional `Pin`; `RecordSigning.cs:115` passes it to the ceremony; PIN is accepted only where slot data says `allow_pin` and the session is a badge session, never for an advanced-level slot (422 `pin_not_allowed`).
- Idempotency: header `X-Client-Operation-Id` as pre-use; same id returns the same record (200) and writes no second record.
- Audit (same transaction): `fleet.dvir.reported` (vehicle, occurred_at, recorded_at, driver, check_kind, defect count, late flag), plus the existing `records.packrecord.created`, `records.packsignature.signed` (auth method pin or session), `records.packrecord.closed`.
- Retention record type: `fleet_dvir` (pack record type). Protected attributes: none changed here. RS: roles (driver acts through a guarded route, FLT-24), identity (own PIN), signatures (regulated record, person only, locked on signing), audit, retention.
- A pre-use inspection of the same day may be linked as a `pack_record_link` kind `inspection` (optional); the DVIR never replaces it.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: the vehicle is the unit of record; the report must name the vehicle as it was that day, and the product says "records" and "reminds" only [INF].
- Rosalie Thibodeaux [SME]: gloves and end of shift: eleven groups answer ok by default only when the driver confirms the screen, and a defect costs time only when there is one [INF].

## Acceptance

### FLT-23-AC1: a driver signs a DVIR with one defect (source acceptance made concrete)
- **Given** organization Alpha, site Depot North (America/Chicago), tractor T-114 (class vehicle, serial 1FUJGLDR5CLBP8834, owner Alpha Freight LLC), driver Jamal Reyes signed in by badge with role Operator and Driver only, Fleet pack on at Depot North
- **When** on 2027-03-08 at 18:20 America/Chicago Jamal posts `POST /fleet/dvir` for T-114 with occurred_at 18:05, group `tires` result `defect`, a defect "left front tire sidewall bulge", meter 182455 mi, and his own PIN
- **Then** one `fleet_dvir` record exists in status `signed` and locked, the layout version is stamped, driver is Jamal, recorded_at is the server time, id snapshot shows company number and owner as of 18:05, one `defect` entry has status `open`, a `records.packsignature.signed` row names method pin, and `fleet.dvir.reported` is audited in the same transaction

### FLT-23-AC2: the eleven groups and "other" come from pack data
- **Given** the Fleet pack loaded with the group list and the label "starter, review by your fleet person"
- **When** Jamal opens the form for T-114 and posts a report that marks group `other` as defect with an empty description
- **Then** the form lists exactly the eleven named groups plus "other" each showing the starter label, and the post is refused with 422 `fleet_dvir_other_description_required` and writes no record

### FLT-23-AC3: wrong PIN writes nothing (negative)
- **Given** the same driver and vehicle
- **When** Jamal posts the report with a wrong PIN
- **Then** the answer is 403 with the signature refusal body, no `pack_record`, entry, link or hold row exists, `records.signature.refused` is audited, and a posting with a PIN on a record type whose slot has no `allow_pin` is refused 422 `pin_not_allowed`

### FLT-23-AC4: tenant isolation with negative control
- **Given** Alpha's DVIR for T-114 and driver Colin Pratt of organization Bravo, and an Alpha driver with `checklists.execute` only at Depot South
- **When** Colin calls `GET /fleet/dvir/{id}` and `POST /fleet/dvir` for T-114, and the Depot South driver does the same
- **Then** both get 404 with the unknown-id body and see no row; negative control NC1 (Jamal reads his own report, 200) and NC2 (Jamal posts a report for T-114, 201)

### FLT-23-AC5: the record is audited and locked (addenda only)
- **Given** the signed report of AC1
- **When** a person with `pack_records.edit` calls the PATCH route to change the defect description
- **Then** the answer is 409 `record_sealed`, the stored record is unchanged, and a correction is possible only by dated addendum with a reason (FLT-58)

### FLT-23-AC6: retried post is idempotent
- **Given** the post of AC1 carrying `X-Client-Operation-Id` 7c9e6679-7425-40de-944b-e07fc1f90ae7
- **When** the same request is sent twice (the first response lost on a weak connection)
- **Then** both answers return the same record id, exactly one `fleet_dvir` row and one `fleet.dvir.reported` event exist

## Deferred

- Native (phone app) DVIR screens and the device queue: the client half is built in a later run (Run 8 queue contract; FLT-60 is server half and web late-entry only in this run, FL24). Real-device behaviour and photo capture on a device are owed human checks.
