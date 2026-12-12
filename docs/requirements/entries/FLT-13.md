---
id: FLT-13
title: "Vehicle not owned by the carrier: owner required, changes effective-dated"
module: "Pack B Fleet (FLT)"
priority: Should
phase: run13
slice: "F4"
round: "R1"
status: Resolved
source: "F4 file row FLT-13 (F4-B); grounding G1 (FLT-13); CORE PEN-17, AST-14"
tag: PARTIAL
decisions: ["FLD7", "Run 13 Addendum FL2", "Run 13 Addendum FL3", "Run 13 Addendum FL4", "PEN-17"]
owner-overlap: "PEN-17 (effective-dated attributes), PLT-36 (cited by F4; configuration values, not used), AST-14, FLT-12, FLT-16, FLT-56"
screens: ["Asset detail attributes panel (existing, batch change dialog)"]
components: ["AttributeValueService (InForceAsync, protected check)", "ClassRequirementService (conditional required)", "POST /assets/{id}/attributes/batch (new)", "ProtectedAttributeGuard"]
---

# FLT-13 - Vehicle not owned by the carrier: owner required, changes effective-dated

## Requirement

**Vehicle not owned by the carrier.** An "owner / person furnishing the vehicle" field is required when the ownership flag is not "carrier-owned". Changes of owner or lessor are effective-dated; earlier records keep the name in force at the time. Extension point: AST-14, PLT-36 (effective dating).

Priority (F4 file): Should (Pack-1)

Source (F4 file): REG [V] 396.3(b)(1) last sentence; PR03 4.6; SME:TB

Open question (F4 file): none

## Grounding

Tag: PARTIAL. REUSE: effective-dated attributes with `changed` and `correction` edit kinds and an as-of read (PEN-17), manifest `attribute_definitions`, materialization at switch-on. NET-NEW: the conditional required rule (shared with FLT-12), a batch change so ownership and owner change together, and the person-only check by source.

- `app.attribute_definition` and `app.attribute_value_history` (M092): `edit_kind` changed (new value from a date, one per subject, attribute and date) or correction (reason of 10 or more characters, supersedes once), `recorded_by`, `recorded_at`; as-of read `AttributeValueService.InForceAsync(assetId, asOf)` `Assets/AttributeValues.cs:41-61`; history `AttributeEndpoints.cs:19`.
- Definitions materialize with `ValueType`, `Choices`, `Protected`, `EffectiveDated` (`PackContentMaterializer.cs:48-60`); manifest key `attribute_definitions` exists (`PackLoaderContracts.cs:39`).
- A definition has no `required` or `required_when` (`M092:19-37`); layouts do (`PackRecordR12Support.cs:~50-72`) but on pack record fields only. Not found by `lessor`, `furnish`, `ownership` in `backend/src`.
- Attribute protection checks actor kind only (`AttributeValues.cs:79`), while the pack-flag guard also refuses a person acting through an import, rule or sync source (`SharedKernel/ProtectedAttributeGuard.cs:19-21`).

F4- findings:
- F4-FLT-13-1: PLT-36 is configuration values retired with effective dates, not asset attributes; the right hook is PEN-17 (`attribute_value_history`).
- F4-FLT-13-2: the attribute service protects by actor kind only; if ownership is protected (FLT-56) it needs the source check as well. R1 makes `AttributeValueService` use `ProtectedAttributeGuard.IsAllowed(kind, source)`.
- F4-FLT-13-3: the required rule lives on the class (FLT-12 `required_fields` with `when`), not on the attribute definition, so one mechanism serves both rows and no column is added to `app.attribute_definition`.

## Design

- Data: attributes `ownership` (choice carrier_owned, leased, owner_operator, other; effective-dated; protected) and `owner_name` (text; effective-dated; protected) from FLT-12; class rule `attribute:owner_name` required `when attribute:ownership not_equals carrier_owned`. Default ownership for a new vehicle: carrier_owned.
- Batch change: `POST /assets/{id}/attributes/batch` (additive; `assets.edit` plus `fleet.edit` on a class that names it): body `{effectiveFrom, editKind: changed|correction, reason?, items[{code, value}]}`; the class rule is evaluated on the resulting set in force on `effectiveFrom`, so ownership and owner change together; all items or none. One value per subject, attribute and date stays (second request for the same date is 409).
- As-of: `InForceAsync(assetId, asOf)` unchanged; FLT-16 uses it for snapshots. Earlier records are never touched.
- Moving to carrier_owned keeps the previous owner in history; the current owner reads empty from the effective date.
- Audit: existing attribute events plus `assets.vehicle.ownership_changed` (old and new owner and ownership, effective date, edit kind, actor kind and source) in the same transaction; refusals by source `assets.protectedfield.refused` (FLT-56). Retention: attribute history follows the asset (as built). RS: roles (fleet.edit), audit, identity of the actor (person only).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: leased and owner-operator units change hands on a lease date, not on the day someone updates the screen; the effective date must be typed, not assumed [INF].
- Priya Nair [SME]: ownership drives what the product prints on records; a bulk import silently flipping it would be an integrity problem [INF].

## Acceptance

### FLT-13-AC1: owner required when not carrier-owned (source acceptance)
- **Given** vehicle T-102 (ownership carrier_owned) in organization Alpha and Hannah Pruitt with `fleet.edit` at Depot North
- **When** on 2027-03-01 she sets ownership "leased" with no owner name, then again with owner name "Delta Lease Co"
- **Then** the first is 422 `errors.ownerName = ["Owner or person furnishing the vehicle is required when ownership is not carrier-owned."]` and nothing is written; the second saves both attributes from 2027-03-01 in one transaction

### FLT-13-AC2: changes are effective-dated, earlier records keep the name
- **Given** T-102 leased from Delta Lease Co since 2027-03-01
- **When** Hannah records "Gulf Truck Leasing" effective 2027-06-01 (kind changed), and a reader asks for the owner as of 2027-03-15 and as of 2027-06-01
- **Then** as of 2027-03-15 the answer is Delta Lease Co, as of 2027-06-01 Gulf Truck Leasing, the history lists both with who and when recorded, and a DVIR made on 2027-04-10 (FLT-16) still shows Delta Lease Co after the change

### FLT-13-AC3: correction needs a reason, one value per date (negative, concurrency)
- **Given** the 2027-06-01 value above
- **When** Hannah corrects it to "Gulf Truck Leasing LLC" without a reason, then with reason "Legal name per lease document", and a second user posts a change with the same effective date 2027-06-01 at the same time
- **Then** the first is 422 (reason of 10 or more characters required), the second supersedes once and the history keeps the old value; the competing change gets 409 (one value per subject, attribute and date)

### FLT-13-AC4: ownership is person-only
- **Given** an API key with `assets.edit` and `fleet.edit` at Depot North, and a CSV import run by Hannah that contains an `ownership` column
- **When** the key posts the batch change, and the import runs
- **Then** the key gets 403 `regulated_action_person_only`; the import row changes no ownership attribute and reports "Ownership of a fleet vehicle cannot change by import"; two `assets.protectedfield.refused` rows are written with actor kind and source

### FLT-13-AC5: isolation with negative control
- **Given** T-102 in Alpha and an administrator of Bravo, and an Alpha user with `assets.view` only at Depot South
- **When** each reads `GET /assets/{id}/attributes` for T-102 and posts a batch change
- **Then** both get 404 with the same body and see no attribute row; negative control NC1 (Hannah at Depot North reads, 200) and NC2 (Hannah posts, 200)

### FLT-13-AC6: audit in the same transaction
- **Given** a failing audit writer in the test host
- **When** Hannah saves an ownership change
- **Then** no attribute row remains; with the normal writer one `assets.vehicle.ownership_changed` row carries old and new values, the effective date 2027-06-01, edit kind and actor

## Deferred

None.
