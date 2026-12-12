---
id: FLT-36
title: "Periodic inspection report as a pack record with six required items checked at signing"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R3"
status: Resolved
source: "F4 file row FLT-36 (F4-E); grounding G3 (FLT-36)"
tag: REUSE
decisions: ["Run 13 Addendum FL15", "Run 13 Addendum FL14", "Run 13 Addendum FL1", "Run 13 Addendum FL4", "Run 12 Addendum S5", "Run 12 Addendum S13"]
owner-overlap: "WOM-48 and WOM-13 (not forked), FLT-10 (empty templates), FLT-16 (identification snapshot, R1), FLT-37 (signature), FLT-39 (failed components), FLT-40 (outside garage), FLT-22 (retention)"
screens: ["Pack record list and detail (existing, type periodic_inspection_report)"]
components: []
---

# FLT-36 - Periodic inspection report

## Requirement

**Periodic inspection report.** The report stores: the individual performing the inspection; the motor carrier operating the vehicle (or the equipment provider); the date; the vehicle (FLT-16 snapshot); each component inspected with its result, marking those not meeting the minimum standards; and the certification of accuracy and completeness. All six items are required; a report missing any is refused at signing. The component list is loaded by the licensee (FLT-10, appendix A not collected). Extension point: WOM-48 (inspection record), WOM-13.

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.21(a)(1) to (6); CORE WOM-48, WOM-13; SME:TB, WF

Open question (F4 file): Appendix A must be read and loaded (release gate, FLT-09)

## Grounding

Tag: REUSE (the Run 12 pattern: pack record type, layout, entries, links; never a fork of WOM-48).

- Record type registered by the manifest (`RecordTypesPackHandler`, `Retention/PackContentHandlers.cs:20`) with `regulated: true`; layout versions via `record_layouts` (`:171`, `rules.record_type.layouts`, M114:53); field kinds `text, decimal, integer, date, bool, choice, datetime, user_ref, document_ref, asset_ref, list` (`Packs.Contracts/PackManifestValidation.cs:20`), per-field `required` (`:383`), repeating `entry_kinds` with statuses and `post_lock` (`:270-277`) stored in `app.pack_record_entry` (M113:69-100); links via `pack_record_link` (M113:29, `ux_pack_record_link_open` `:49`).
- Required at certify refuses signing with a missing item: `certify_incomplete` (`Retention.Contracts/InspectionR12Contracts.cs:25`; Safety R3 spec 3.2).
- The six items map as: inspector = `user_ref` field; carrier = text field; date = field `inspection_date`; vehicle = asset link (`pack_record.asset_id`, M089:41) plus the FLT-16 snapshot; components = entries; certification = the signature (precedent `lockout_inspection`, `FunctionalSpec_Wrenchwell_Safety_R3_PeriodicInspection_v1.md:55`).
- Licensee-loaded component list: signed pack import (S2) of a layout entry kind, or a checklist template (`PackChecklistTemplates.cs`, no standards text shipped).

F4- findings:
- F4-FLT-36a: F4 "WOM-48 / WOM-13 extension point": the core `inspection_record` has no carrier, no certification statement and one result; Safety R3 solved it with a pack record linked to WOM-48 (Addendum S13); same here.
- F4-FLT-36b: F4 "refused at signing" matches required-at-certify, not `required` at create: a pack record created with empty fields is allowed.
- F4-FLT-36c (build check): the required-at-certify validator names empty fields; whether it also supports a minimum entry count ("at least one component") is not read in G3. The Developer adds `min_at_certify` on an entry kind if it is missing (small additive change inside the validator, no new table).

## Design

- Pack data only (manifest `record_types`, `record_layouts`, `signature_slot_rules`; marked `unverified` per FLT-09): record type `periodic_inspection_report`, regulated, signature level simple, statuses `open`, `certified` (closing, locked). Layout v1 fields: `inspection_date` (date, required at certify; the retention and PM anchor), `inspector_user` (user_ref, required at certify; the slot signer), `inspector_name_printed` (text, filled from the user), `carrier_name` (text, required at certify; motor carrier or equipment provider), `vehicle` (asset_ref, required, correctable by addendum, the record's `asset_id` stays), snapshot fields `company_number`, `serial_number`, `owner_name` (FLT-16 prefill as of `inspection_date`), `performed_by_kind` (choice own | outside, FLT-40), `report_kind` (choice full | follow_up, FLT-39), `certification_statement_ack` (bool, ticked at signing). Entry kind `component` (fields `component_key` text required and unique within the record, `component_label` text, `result` choice pass | fail, `note` text; `min_at_certify: 1`).
- `lock_on_signing: true`, `slot_signers {1: inspector_user}`, `signature_slot_rules` slot 1 meaning `certified`. The six items are checked at signing: inspector, carrier, date, vehicle, at least one component entry with a result on each entry, and the certification tick; the first empty one is named in 422 `certify_incomplete`.
- Components: no template text is shipped (the layout carries `empty_allowed: true` and zero `template_items`, FL14). The licensee loads its component list as a signed pack content import into the `component` entry kind's `template_items`; at record creation the entries are seeded one per listed component with an empty result; without a loaded list the person adds components by hand.
- Endpoints (existing, area `pack_records`): `POST /pack-records` (`.create`, `X-Client-Operation-Id`), `GET /pack-records/{id}` (`.view`), `PATCH` (`.edit`), `POST /pack-records/{id}/sign` (`.sign`), `POST /pack-records/{id}/addenda` (`.edit`). No new route.
- Audit (reused, same transaction): `records.packrecord.created`, `.updated`, `.locked`, `.closed`, `records.packsignature.signed`, `records.packaddendum.added`. Retention: record type `periodic_inspection_report`, 14 months from `inspection_date`, floor 14 months (FLT-22). RS (signatures, retention): signature person-only (FLT-37), locked on signing, addenda only.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: six items, all required; a report that cannot be produced with the inspector's name and the vehicle is not a report.
- Walter Fontaine [SME]: appendix A is not collected, so the product must refuse to pretend a component list; the licensee loads it and the record says whose list it was [INF].

## Acceptance

### FLT-36-AC1: all six items are required at signing (source acceptance)
- **Given** a report for vehicle TRK-101 with `inspection_date` 2027-03-02, carrier "Alpha Freight Co.", three component entries all with a result, but `inspector_user` empty
- **When** the inspector attempts to sign
- **Then** the answer is 422 `certify_incomplete` naming `inspector_user`; with no component entries the answer names `component`; the record stays open and nothing is locked

### FLT-36-AC2: create with empty fields is allowed, a complete report signs
- **Given** `pack_records.create` and an empty form
- **When** Luis Ortega creates the record on 2027-03-02, completes the six items and signs
- **Then** the create succeeds with status open, the sign succeeds, the record is certified and locked, and `records.packrecord.created`, `records.packsignature.signed` and `records.packrecord.locked` exist from their own transactions

### FLT-36-AC3: the snapshot is as of the inspection date and never follows later changes
- **Given** TRK-101 with company number "T-101" on 2027-03-02, re-tagged "T-0101" on 2027-03-20
- **When** the report dated 2027-03-02 is read on 2027-04-01
- **Then** the snapshot shows "T-101"; a later correction is an addendum with a reason, the original stays

### FLT-36-AC4: the licensee's list seeds entries, the pack ships none (pack rule)
- **Given** the shipped layout (zero template items) and a signed import that loads three components "Service brakes", "Steering", "Tires"
- **When** a record is created before and after the import
- **Then** the first has no entries; the second has three entries with empty results; a structural scan finds no `396.` text outside a `citation` field and no appendix text in the shipped pack file

### FLT-36-AC5: a locked report cannot be edited or reopened
- **Given** the certified report of AC2
- **When** a user PATCHes `carrier_name`, and then adds an addendum with the reason "carrier name misspelled"
- **Then** the PATCH is refused 409 `record_locked` (regulated: `record_sealed_regulated`), the addendum succeeds with `records.packaddendum.added`, and the original value stays beside the addendum

### FLT-36-AC6: isolation with negative control
- **Given** Alpha's report, a user of organization Bravo and an Alpha user outside Depot North
- **When** each calls `GET /pack-records/{id}` and tries to link a document of Alpha
- **Then** both get 404 with the same body as an unknown id; negative control NC1 (Alpha user reads) and NC2 (Alpha inspector signs, 200)

## Deferred

None. Appendix A text and a component list are not shipped by design (FLT-09 release gate); the licensee loads its list.
