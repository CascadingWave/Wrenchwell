---
id: SAF-28
title: "Inspection record content"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
phase: run12
slice: "F1"
round: "R3"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-28 (Must, Pack-1); core WOM-48, WOM-42; F1 table row SAF-02 (owned by core WOM-48)"
tag: PARTIAL
decisions: ["Addendum S1", "Addendum S5", "Addendum S11", "Addendum S13", "Addendum S23", "Addendum S27"]
owner-overlap: "WOM-48 inspection record (core, not forked), PEN-13 pack record registry, PEN-16 linked anchors, SAF-29, SAF-30, SAF-31, SAF-32, SAF-27, SAF-34"
screens: ["Pack record list", "Pack record detail"]
components: []
---

# SAF-28 - Inspection record content

## Requirement

Full source text of the row: "**Inspection record content.** The periodic inspection is an inspection record (WOM-48) with these added fields: procedure and revision inspected; the machine or equipment on which the procedure was being utilized (one or more linked assets); date of inspection (occurred-at, WOM-42; server time of record); each employee included in the inspection; the person performing it; method used (demonstration, random audit, planned observation, other); deviations found; result. Each field is required before the record can be certified (SAF-32)."

Priority cell: Must (Pack-1). Source cell: REG [V] 1910.147(c)(6)(ii); OSHA directive paragraph 5.a ("demonstration ... random audits and planned visual observations"); CORE WOM-48, WOM-42. Open question cell: none.

## Grounding

Tag: PARTIAL. REUSE: the pack record registry (layout, status list, regulated, retention, signature level) and the core WOM-48 record. NET-NEW: pack record type `lockout_inspection` with the fields below, multi-asset link, user and document reference fields, required-before-certify, and the link to a WOM-48 record.

Evidence (G4):
- WOM-48 `app.inspection_record` is bound to a work order and has no extensibility: `work_order_id NOT NULL`, `result IN ('pass','fail','flagged')` (`MIG/M037_Checklists.sql:666-694`); written at `WorkOrderInspections.cs:86` with event `checklists.inspection.recorded` (`ChecklistContracts.cs:149`). The WOM-48 entry lists "Pack-defined fields (Run 9)" as out of scope and no Run 9 entry delivered them.
- Standalone alternative: `app.pack_record` (`MIG/M089_PackRecords.sql`: `record_type_id, site_id, asset_id, location_node_id, title, status, fields jsonb, record_version`); `PackRecordService.CreateAsync` `:81-`; no work order required.
- Field kinds today: text, decimal, integer, date, bool, choice, all string values (`SystemSeeder.Packs.cs:12`, `PackRecordSupport.cs:197-243`); `required` is enforced on every merge including create (`PackRecordSupport.cs:206`).
- Periodic tier `app.inspection_instance` (M051) has its own seal (`tg_inspection_sealed_freeze`, `InspectionService.cs:226-370`) and is not the record used here.

SAF findings carried for this row (G4):
- F1 "inspection record (WOM-48) with added fields" assumes pack fields on WOM-48. Ruling S13: WOM-48 is not forked; the pack record `lockout_inspection` carries the fields and links to a WOM-48 record when one exists.
- "Equipment (one or more linked assets)": `pack_record` has one `asset_id` and string fields; resolved by `pack_record_link` rows of kind asset (S5b).
- "Each field required before certified": required is enforced at create and edit, not at certify; resolved by S5e required-at-certify.

## Design

Record type `lockout_inspection` (pack data through the manifest key for record layouts, versioned, S1; regulated true; statuses `open` and `certified` with `certified` the closing status; signature level per PEN-14 default simple; registered by the pack content loader; layout version stamped on each record, S5d). Fields (layout v1; labels are structure, starter, review by your safety person):
- `procedure` document_ref (required at certify); the revision inspected is stamped at creation as a `pack_record_link` of kind `document_revision` to the revision in force on the inspection date; a newer approved revision before certification shows a banner and does not change the stamp (F1 section 7 item 3 recorded for counsel).
- `equipment`: one or more `pack_record_link` rows of kind `asset` (at least one required at certify); `pack_record.asset_id` holds the first for list display.
- `occurred_at` datetime, site-local (the inspection date); future values refused. `recorded_at` is the server `created_at`, shown, not editable (WOM-42 pattern).
- Employees included: the roster of slot 1 (group review slot, SAF-29); at least one attendee acknowledgment is required before certify (default, counsel question recorded).
- `performed_by` user_ref (required; checked by SAF-27).
- `method` choice: `demonstration`, `random_audit`, `planned_observation`, `other`; `method_note` text (required when method is `other`, a core `required_if` attribute, S5e).
- `deviations_found` choice yes or no (required); when yes at least one deviation entry exists (SAF-31).
- `result` choice: `satisfactory`, `deviations_found`, `not_satisfactory` (required).
- Optional link of kind `inspection_record` to a core WOM-48 record when the inspection was carried out under a work order; the link kind is added to the `pack_record_link` target kind list of S5b if R1/R2 have not already (additive CHECK widening, new migration, number assigned at build). WOM-48 takes no pack fields.
- Core additions (S5, generic): field kinds `datetime`, `user_ref`, `document_ref`, `asset_ref`; attributes `required_to_certify` and `required_if`; certify enforcement runs at the final slot signature and names the first empty field. Create and update accept a draft with empty fields (S5e).
- Tables: none new. Columns used: `pack_record.layout_version`, `locked_at`, `locked_by_signature_id` (S5, built in R1), `pack_record_link`, `pack_record_entry` (R1/R2 define them).
- Endpoints (area `pack_records`): `POST /pack-records` (create, `.RequiresOperationId()`), `PATCH /pack-records/{id}` (edit), `POST /pack-records/{id}/links` (edit; body kind and target_id; site-scoped targets only), `GET /pack-records/{id}` (view). Errors: 422 `fields_invalid` (value shape), 422 `certify_incomplete` at signing naming the empty field (for example "Cannot certify: Method used is empty."), 409 `record_sealed` once locked.
- Audit (same transaction): `records.packrecord.created`, `records.packrecord.updated`; link adds write `records.packrecord.updated` with the link in the payload.
- Retention: record type `lockout_inspection`, default keep, anchor `pack_record.closed`, floor "none stated" (S23); an administrator setting shorter than a floor needs `retention.acknowledge_floor` (not applicable while no floor).
- Screens: existing Pack record list and Pack record detail (form built from `fields_schema`); no new screen.
- Protected attributes: none. RS: audit, retention, signatures (certify path), AI refusal (S27).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: the record must name the machine, date, employees and the person, because those are the facts a certificate has to carry; optional fields would let a blank certificate exist.
- Priya Nair [SME]: a link to an asset or work order the user cannot see must be refused with the same 404, or the link picker becomes a way to probe other sites.

## Acceptance

### SAF-28-AC1: a complete record (source acceptance)
- **Given** Plant 1 (America/Chicago), procedure ECP-014 revision 1 in force, assets Press 4 and Press 5, and inspector Bao Tran eligible
- **When** Bao creates the record on 2027-02-10 with occurred_at 2027-02-10 13:30, links Press 4 and Press 5, sets method `demonstration`, deviations_found no, result `satisfactory`
- **Then** the record is `open`, layout version 1, the revision-in-force link is stamped, `recorded_at` is the server time, and `fields` hold only these values; two `asset` links exist

### SAF-28-AC2: required before certified, named empty field (negative)
- **Given** the record of AC1 with `method` removed (saved as a draft, which is allowed) and one attendee acknowledgment present
- **When** Bao signs slot 2 (certify)
- **Then** the sign is refused 422 `certify_incomplete`, "Cannot certify: Method used is empty.", no `record_signature` exists and no audit row is written for the refusal; a `method` of `other` with an empty `method_note` is refused with "Cannot certify: Method note is empty."; an `occurred_at` of 2027-02-11 on 2027-02-10 is refused 422 `fields_invalid`, "Date of inspection cannot be in the future."

### SAF-28-AC3: WOM-48 is not forked
- **Given** WOM-48 record IR-2209 on work order WO-5600 for Press 4 and the pack record of AC1
- **When** Bao links IR-2209 (kind `inspection_record`)
- **Then** the link is stored and shown on the record; `app.inspection_record` has no new column and the WOM-48 write path is unchanged (structural test: no `pack` reference in `WorkOrderInspections.cs`)

### SAF-28-AC4: isolation with a negative control
- **Given** the record in Alpha, an administrator of organization Bravo, an Alpha user without Plant 1 access, and an asset "Press 9" at Plant 2
- **When** each calls `GET /pack-records/{id}`, and Bao calls `POST /pack-records/{id}/links` with the Press 9 id
- **Then** the first two get 404 with the same body as an unknown id; the link call answers 404 (Press 9 is outside Bao's sites) and stores nothing; control NC1 links Press 5 (200)

### SAF-28-AC5: audit atomic, idempotent create, concurrent edit
- **Given** a create with `X-Client-Operation-Id` 0192f0aa-2800-7000-8000-000000000001 sent twice, a forced audit failure case, and two users saving `method` and `result` on row_version 3 within one second
- **When** the requests run
- **Then** one record and one `records.packrecord.created` row; in the failing case no row exists; the first save wins, the second gets 409 with the current version and exactly one `records.packrecord.updated` row exists for version 4

## Resolution (Run 12 R3)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters 6af8abc2 and 6ddf89b7 before R3; schema f5bfa931 (M122) and M123 in e43952f7; red tests by the QA Engineer subagent before the code 07bd87d3 and 6e4ad124; code e43952f7 (inspection engine), 082b0023 (marker guard, KPI version as a person-approved draft F743, release notes), daeea342 (screens); E2E run12-r3.
- Suites: unit 2481; integration Run12.R3* 69/69, whole INT/Run12 464/465 at the R3 checkpoint then SAF33_AC2 green after F740, Run9/Run6 regression 557/557, KPI/reporting 744/744 and 83/83 on the final calculator; structural sweep of every class scanning the touched files green; frontend 2192/2192; E2E run12-r3 3/3 + slowmo, run12-r1, run12-r2, run3-r4b, route-sweep-r6 green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
