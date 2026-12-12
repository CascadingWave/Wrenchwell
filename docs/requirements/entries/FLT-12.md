---
id: FLT-12
title: "Vehicle record with required attributes per class, saved only when complete"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R1"
status: Resolved
source: "F4 file row FLT-12 (F4-B); grounding G1 (FLT-12); CORE AST-14, AST-09, AST-05"
tag: PARTIAL
decisions: ["FLD7", "Run 13 Addendum FL1", "Run 13 Addendum FL2", "Run 13 Addendum FL3", "Run 13 Addendum FL4"]
owner-overlap: "AST-09 (class custom fields), AST-14 (no entry or code), AST-05 (effective-dated tag), PEN-17 (effective-dated attributes), FLT-13, FLT-16, FLT-56, FLT-57"
screens: ["Asset create and edit form (existing, required markers from class)", "Fleet vehicles (lazy route fleet/vehicles, existing asset list pattern)"]
components: ["AssetService (create, edit, class change)", "ClassRequirementService (new, Assets)", "EquipmentR12 asset_classes handler (pack_config)", "app.asset_class.pack_config", "AssetImportTemplates"]
---

# FLT-12 - Vehicle record with required attributes per class, saved only when complete

## Requirement

**Vehicle record.** A vehicle asset class (shipped empty, DC4) with required fields: company number if the vehicle is so marked, make, serial number, year. A vehicle in the fleet class cannot be saved without make, serial number and year. Company number is required when the "marked" box is ticked. Extension point: AST-09, AST-14, AST-05 (effective-dated tag). **Acceptance:** Given a new fleet-class vehicle with no serial number, when saved, then the save is refused with the missing field named.

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.3(b)(1); CORE AST-14, FLT crosswalk; SME:TB

Open question (F4 file): none

## Grounding

Tag: PARTIAL. REUSE: asset columns (manufacturer, model, serial number, tag), effective-dated tag, class custom fields with `required`, pack attributes (PEN-17), the asset-classes pack handler. NET-NEW (additive core glue, Round 1): required attributes per class (core columns and attributes, conditional), provisioned from the manifest and enforced at save.

- Core columns `Manufacturer`, `Model`, `SerialNumber`, `Tag` (tag effective-dated by `app.asset_tag_history`: `M008_AssetCore.generated.sql:204`, `Entities.g.cs:1493-1540,1616-1632`). There is no year column (not found by `year`, `ModelYear`).
- Required exists only for class custom fields: `ClassFieldValues.ResolveForCreateAsync` `Modules.Assets/ClassFields.cs:55-78` (`"{Label} is required for class {Name}."`); quick create sets `NeedsCompletion` (`AssetService.cs:127,134`).
- The pack class handler creates a class from `code`, `name`, `portable` only (`EquipmentR12.cs:23-95`); `app.asset_class.pack_item_code` (M127:17).
- Attributes materialize at switch-on (`Retention/PackContentMaterializer.cs:44-65`), `app.attribute_definition` (`M092:19-37`: decimal, integer, text, date, bool, choice; `protected`; `effective_dated`; no required column); values `app.attribute_value_history`, `Assets/AttributeValues.cs:23`.
- `UpdateAsset` overwrites `AssetClassId` (`AssetService.cs:~250`), CSV import can change class (`AssetImportTemplates.cs:165,308`).

F4- findings:
- F4-FLT-12-1: "company number" is not defined. R1 rules: the company number is its own effective-dated text attribute `company_number`, and "marked" is a bool attribute `marked` (default false); the asset tag stays the internal tag (always required, unique). A fleet that paints its tag on the unit ticks marked and enters the same value. The snapshot (FLT-16) copies the company number attribute as of the record instant and the tag separately. Reversible: the source of the snapshot is pack data.
- F4-FLT-12-2: "year" is not a column; it is an integer attribute `year` (not effective-dated).
- F4-FLT-12-3: AST-09 "class in force at the time" is not built (no class history); the class is overwritten on edit. FLT-56 protects the class of a fleet vehicle instead of building history; records keep their own snapshot.
- F4-FLT-12-4: AST-14 has no entry and no code; this entry builds the required-attribute mechanism it would have provided.
- F4-FLT-12-5: a technician quick create is flagged `NeedsCompletion`, so a vehicle could exist without make or serial; the refusal needs the full-create path (see Design).

## Design

- Data: the `asset_classes` item `vehicle` (code `vehicle`, name "Vehicle", not portable, `starter: true`) gains `pack_config` (additive nullable jsonb column `app.asset_class.pack_config`, copied from the manifest at switch-on, re-applied when a newer content version is pinned): `required_fields: [{field, label, min?, max_offset_years?, when?}]` with `field` one of `manufacturer`, `model`, `serial_number`, `attribute:<code>`; `when {field, op: equals|not_equals|in, value}` (same shape as layout `required_when`).
  - Vehicle R1 values: `manufacturer` "Make", `serial_number` "Serial number", `attribute:year` "Year" (min 1900, max next calendar year in the site's time zone), `attribute:company_number` "Company number" with `when {attribute:marked equals true}`, `attribute:owner_name` "Owner or person furnishing the vehicle" with `when {attribute:ownership not_equals carrier_owned}` (FLT-13).
  - `attribute_definitions`: `year` (integer), `marked` (bool, default false), `company_number` (text, effective-dated), `ownership` (choice: carrier_owned, leased, owner_operator, other; effective-dated), `owner_name` (text, effective-dated). Protected flags per FLT-56.
- Enforcement: new `ClassRequirementService` (Assets) called by `AssetService` on full create, edit, class change into the class and the CSV import row; it returns all missing fields at once as the standard 422 validation problem `errors[<field>]` ("Serial number is required for class Vehicle."). Quick create into a class that has `required_fields` is refused 422 `class_requires_full_record`. Existing vehicles saved before the pack: the first edit demands the fields (no backfill, no data change).
- Attributes are written with the asset in one transaction: create and edit requests take an `attributes[]` list `{code, value, effectiveFrom?}` (additive to the existing attribute service, same rules: one value per subject, attribute and date; correction needs a reason of 10 or more characters).
- Permission: create and edit keep `assets.create` and `assets.edit` per site; on a class with `action_verbs.edit_identification` (FLT-57) the identification fields additionally need `fleet.edit` at the asset's site.
- Audit: `assets.vehicle.identification_changed` (before and after of make, model, serial number, year, company number, marked, in one row) in the same transaction, plus the existing asset and attribute events. Retention: the asset record type as built. RS: roles (fleet.edit), audit.
- Screens: asset form shows required markers and the conditional fields from the class config (existing form pattern); Fleet vehicles list at `fleet/vehicles` (existing list pattern: tag, company number, make, serial number, year, ownership, status), lazy.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: make, serial number and year are the three things a roadside officer asks for first; a vehicle without them in the system is a vehicle you cannot defend [INF].
- Rosalie Thibodeaux [SME]: a technician in the yard adds a trailer from a phone; if the form refuses with a clear field name she fixes it in a minute, but a silent quick-create that leaves a half record is worse [INF, U].

## Acceptance

### FLT-12-AC1: save refused with the missing field named (source acceptance)
- **Given** organization Alpha, Depot North, pack `fleet` on, class Vehicle provisioned, and Hannah Pruitt with `assets.create` and `fleet.edit` at Depot North
- **When** on 2027-02-02 Hannah saves a new asset of class Vehicle with tag T-101, make "Freightliner", year 2019, `marked` false and no serial number
- **Then** the answer is 422 with `errors.serialNumber = ["Serial number is required for class Vehicle."]`, no asset row, no attribute row and no audit row for the asset are written

### FLT-12-AC2: a complete vehicle saves and the pieces land together
- **Given** the same user and tag T-101
- **When** she saves make "Freightliner", model "Cascadia", serial number "1FUJGLDR5KLTEST01", year 2019, ownership carrier_owned, marked false
- **Then** 201; the asset has the serial number and make, attribute `year` = 2019 and `ownership` = carrier_owned are written, one `assets.vehicle.identification_changed` row is written in the same transaction, and the vehicle shows in `fleet/vehicles`

### FLT-12-AC3: company number is required only when marked (conditional, negative)
- **Given** vehicle T-101 saved with marked false
- **When** Hannah edits it with marked true and no company number, then with marked true and company number "101"
- **Then** the first is 422 `errors.companyNumber = ["Company number is required when the vehicle is marked."]` and nothing changes; the second saves, the attribute `company_number` = "101" is effective-dated from the save date 2027-02-03; unticking marked later does not delete the value

### FLT-12-AC4: year range and the other save paths
- **Given** the date 2027-02-03 (next calendar year is 2028), a quick create, an existing asset "Pump 7" of class Pump, and a CSV import row for a Vehicle without a year
- **When** year 2031 is saved; a technician quick-creates an asset with class Vehicle; Hannah moves Pump 7 to class Vehicle without a serial number; the import runs
- **Then** the year is 422 "Year must be between 1900 and 2028."; the quick create is 422 `class_requires_full_record`; the class change is 422 naming serial number, make, year; the import rejects the row with the same field names and imports the other rows

### FLT-12-AC5: permission per site, isolation with negative control
- **Given** Luis Ortega with `assets.edit` but no `fleet.edit` at Depot North, Hannah with `fleet.edit` at Depot North only, and an administrator of organization Bravo
- **When** Luis edits the serial number of T-101; Hannah edits the serial number of vehicle T-301 at Depot South; Bravo's administrator reads and edits T-101
- **Then** Luis gets 403 (verb missing at the site), Hannah gets the same 404 as Bravo's administrator for the out-of-site and the foreign asset, no row changes; negative control NC1 (Hannah reads T-101 at Depot North, 200) and NC2 (Hannah edits it, 200)

### FLT-12-AC6: concurrent edits and rollback
- **Given** two edits of T-101 with the same `rowVersion`, and a failing audit writer in the test host
- **When** both are sent, and then a valid edit is sent with the failing writer
- **Then** the first wins, the second gets the existing 409 concurrency answer with the current view; with the failing writer the asset, attribute and audit changes all roll back together

## Deferred

None for the record rules. A class history ("class in force at the time", AST-09) is not built; FLT-56 protects the class and FLT-16 snapshots identification, which covers the Fleet need.
