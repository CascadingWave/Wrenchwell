---
id: PEN-40
title: "Flags and custom fields on locations and storerooms"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R4"
status: Resolved
source: "Module K PEN-40 (Should, Run 2); CG-32; F6 HG2; HCF-12, 43; grounding K5 PEN-40"
tag: PARTIAL
decisions: ["Addendum D18", "Addendum D28", "Addendum D30"]
owner-overlap: "PEN-39 (same guard), PLT-36 custom fields, LOC location screens, PEN-37 (location as hold target), PEN-43 and PEN-46 (attach by location flag, storeroom flag), INV storerooms (stock_location)"
screens: ["existing location detail and edit (extended: fields and flags)", "existing storeroom detail (extended)"]
components: ["LocationFields service (new, Modules.Locations)", "app.location_pack_flag (new)", "platform.pack_flag_definition.applies_to (additive column)"]
---

# PEN-40 - Flags and custom fields on locations

## Requirement

Full source text: "**Flags and custom fields on locations.** Locations (and storerooms) can carry pack flags and custom fields, for example "emergency power supplied" or "controlled environment" or "toxic materials stored". Today custom fields are stated for work orders, parts and asset classes only". Priority: Should (Run 2). Open question: none.

## Grounding

Tag: PARTIAL.

- REUSE: custom field definitions already allow locations; the value table already allows `record_type = 'location_node'`; the pack flag registry and the pack-on check. NET-NEW: the value writer and reader for locations, a location flag table, the same for storerooms.
- Definitions: `custom_field_definition.applies_to CHECK (applies_to IN ('asset','location_node'))` and `custom_field_value.record_type` the same (M008 generated:49-53, 68-72), re-added as ('asset','location_node','work_order','work_request') by M029_WorkCheckWidening.sql:15-23; `CustomFieldService.cs:21` `AppliesToValues = ["asset", "location_node", "work_order"]`.
- Writers exist only for assets (Modules.Assets/ClassFields.cs:84,162,213) and work orders (Work/WorkOrderCustomFields.cs); Modules.Locations does not reference CustomFieldValue.
- Seal: `tg_a_custom_field_value_sealed` (M045_ImportedAndCustomValueSeal.sql item 3) judges only `work_order`; asset and location_node values are untouched.
- Flags: `app.asset_pack_flag.asset_id` only (M008:144-148); no location flag table. Storerooms are `app.stock_location` (M059:337), not location nodes.

SAF findings for this row:

- SAF-40a: K and the gap list say custom fields exist for "work orders, parts and asset classes only"; in code the location_node definition type has been in the schema since M008 and in the admin service. The gap is the value path, the screens and flags.
- SAF-40b: `ClassFields` limits asset custom fields by `asset_class_id`; a location definition cannot use it (CustomFieldService.cs:110), which is correct.
- SAF-40c: parts are not a custom field target in M029; the INV-01 reference in the gap text is not backed by code. Parts are out of this row.

## Design

Additive changes in the R4 migration (number assigned at build; hand-written SQL; lock file hash added):

- New table `app.location_pack_flag`: `org_id`, `id` (UUIDv7), audit columns, `row_version`; `location_node_id uuid` FK `(org_id, location_node_id)`; `stock_location_id uuid` FK `(org_id, stock_location_id)`; CHECK exactly one of the two is set; `pack_flag_definition_id uuid` (platform table, existing FK style as asset_pack_flag); `note text`; `cleared_at`, `cleared_by`; unique live index per target and flag; never deleted (no DELETE grant); FORCE RLS `ww_tenant_isolation`; standard triggers; `tg_immutable_keys` on target and flag columns. Entity partial, `SchemaCatalogExtras` row, retention record type `location_pack_flag` (event created, purge false). One table serves locations and storerooms (D18).
- `platform.pack_flag_definition` gains `applies_to text NOT NULL DEFAULT 'asset'` CHECK in ('asset','location','any'). It is a platform table without org_id, additive only; existing rows backfill to asset. A flag may be set on a location only when applies_to is location or any.
- CHECK widening (drop and re-add the same-named constraint NOT VALID, then VALIDATE; M029 and M066 pattern): `custom_field_definition.applies_to` and `custom_field_value.record_type` add `stock_location` so storerooms carry fields.

Service (Modules.Locations, new `LocationFields`; a cross-module call to the custom field validation goes through its Contracts interface): reads and writes `custom_field_value` with `record_type = 'location_node'` (or `stock_location` for a storeroom), validating type, required and list values with the same rules as asset values. Flag methods mirror `AssetService.SetPackFlagAsync` and `ClearPackFlagAsync`: the pack must be on for the location's site (`packs.IsActiveAsync(pack, siteId)`), the flag must apply to locations, and the call goes through `ProtectedAttributeGuard.EnsurePerson` from PEN-39 (RS: AI and imports cannot set). The location response payload gains `fields` and `packFlags`.

Endpoints:

- `GET /locations/{id}/fields` `locations.view`; `PUT /locations/{id}/fields` `locations.edit`.
- `POST /locations/{id}/flags`, `POST /locations/{id}/flags/{code}/clear` `locations.edit`.
- Storerooms: `GET` and `PUT /stock-locations/{id}/fields`, `POST /stock-locations/{id}/flags` and `/flags/{code}/clear`: `inventory.view` for read, `inventory.edit` for write.
- Out-of-site or other-organization ids answer 404 (site rule of the owning module).

Audit events (three segments, same transaction): `locations.location.fields_updated`, `locations.packflag.set`, `locations.packflag.cleared`, `locations.packflag.refused`. Storerooms use the same names with the entity id of the stock location (the audit entity type distinguishes them).

Screens: the existing location detail and storeroom detail gain a Fields card and a Flags card on the existing card pattern; no new route.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Gwendolyn Hebert [SME]: a storeroom flagged "toxic materials stored" must not accept a food-grade part by habit; the flag has to exist on the storeroom, not on a note.
- Walter Fontaine [SME]: "emergency power supplied" changes what a permit asks for; it must be a flag a person set, with a history.

## Acceptance

### PEN-40-AC1: A custom field on a location

- **Given** custom field definition "Controlled environment" (yes or no, applies to locations) and location "Pharmacy store" at site Houma
- **When** an editor saves `controlled_environment = true` on 2026-12-04 and reads the location
- **Then** the value is stored with `record_type = 'location_node'`, returned in `fields`, and `locations.location.fields_updated` is written in the same transaction; a missing required field answers 422 naming the field

### PEN-40-AC2: A pack flag on a location, pack off, wrong target (negative)

- **Given** fixture pack test_pack on at Houma with flag "emergency_power" (applies to location) and flag "life_safety" (applies to asset)
- **When** a person sets "emergency_power" on "Boiler room B", then "life_safety" on the same location, then "emergency_power" at a Raceland location where the pack is off
- **Then** the first is live with `locations.packflag.set`; the second answers 422 `flag_not_for_location`; the third answers 422 "This flag's pack is not switched on for this site."

### PEN-40-AC3: Storerooms carry both

- **Given** storeroom "Chemical store"
- **When** a person with inventory.edit sets flag "toxic_materials" and saves custom field "Hazard class" = "6.1"
- **Then** the flag row has `stock_location_id` set and `location_node_id` null, the field is stored with `record_type = 'stock_location'`, and the audit events are written once each

### PEN-40-AC4: Same guard as PEN-39 (negative)

- **Given** a service account key and an import job actor with locations.edit
- **When** each sets a location flag
- **Then** both answer 403 `protected_attribute_person_only` and `locations.packflag.refused` is written

### PEN-40-AC5: Tenant and site isolation with negative controls

- **Given** organization A's location id, organization B's editor, and an A editor scoped to site Raceland
- **When** B and the Raceland editor read and write the Houma location's fields and flags
- **Then** both get 404 with the unknown-id body and no row is returned or changed (negative control: the Houma editor succeeds)

### PEN-40-AC6: Idempotency and concurrency

- **Given** two editors setting "emergency_power" on "Boiler room B" at the same moment
- **When** both calls run
- **Then** exactly one live flag row exists, one call succeeds and the other answers 409, and the audit has one `locations.packflag.set`

### PEN-40-AC7: Existing behaviour unchanged

- **Given** an asset custom field and a work order custom field
- **When** they are written and the work order is sealed
- **Then** asset and work order behaviour, including `tg_a_custom_field_value_sealed`, is as before and the existing tests pass unamended

## Open questions

- None; D18 sets one flag table for locations and storerooms.

## Resolution (Run 9 R4)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 971dbe3 (QA, before the code; K624 amendment); code 6fe4849 (M097 and the R4 services, screens, QA repairs K624 ext, K639, K640), 2ac452f (X-Client-Operation-Id from the R4 screens, scope names, K641), 68d7aef (GET /visibility-rules/{id}).
- Suites: unit 2211/2211; structural full 1382/1386 then the 4 fixed (slice 653/653, R4 slice 85/85); integration Run9 760/760, R4 set 149/149 and 138/138 after the E2E fixes, Identity|Qualification 211/211, Assets 131/131, Imports 171/171, WorkOrders 419/419, Grants 171/171, Provisioning 30/30, Scheduling|Readiness 33/33, Isolation 1405/1406 then R9-F1 fixed at cause (K639, 11/11 with the document picker); frontend unit 1950/1950; ng build initial 598.32 kB of 600 kB; E2E run9-r4 first pass 1/3 (two product gaps: missing operation ids, scope names; then a missing GET route) then 3/3 three times, route sweep 2/2 (staff 101/109, operator 10/11, 0 errors), run9-r1..r3 + locations-r4 + assets-r4 15/15; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. People, access, external accounts and visibility are RS for Owner (Gate 5: K526-K531, K625-K641). The orchestrator closes after merge.
