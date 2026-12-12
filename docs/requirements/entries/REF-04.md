---
id: REF-04
title: "Appliance record = one independent refrigerant circuit"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R1"
status: Resolved
source: "F5 file row REF-04 (AST-13; S84 84.102, 84.106(c)(2), (l)(1); S82 82.157(l)(1); SME:CL); grounding G1 (REF-04); Run 14 Addendum RR1, RR2, RR27"
tag: PARTIAL
decisions: ["RR1", "RR2", "RR27", "FL2", "FL3", "S19"]
owner-overlap: "AST-02 (parent equipment), AST-13 (appliance fields), REF-05 and REF-06 (attributes), REF-07 (completeness flag), REF-08 (protected values), REF-10 (quick create), REF-50 (ALD class, R5), REF-58 and REF-64 (retire anchor, R5 and R6), FLT-12 and CG18 (a trailer unit is a Fleet vehicle, its circuit a child appliance)"
screens: ["Appliances (refrigerant/appliances)", "Appliance (refrigerant/appliances/:id)", "Asset form and detail (existing, class refrigerant_appliance)"]
components: ["asset class refrigerant_appliance with pack_config", "ClassPackConfigRules (action_verbs.create, action_verbs.edit_protected, positive_attributes)", "AssetService.CreateAsync (class verb order)", "AttributeValueService.SetAsync (edit_protected check)", "GET /refrigerant/appliances", "GET /refrigerant/appliances/{id}/summary", "asset_class.pack_id (M224)"]
---

# REF-04 - Appliance record = one independent refrigerant circuit

## Requirement

**Appliance record = one independent refrigerant circuit.** A unit with two independent circuits has two appliance records under one equipment asset (AST-02) [V S84 84.102 "Refrigerant-containing appliance"]. Fields: owner or operator identity; address (from the site); **category** (commercial refrigeration, industrial process refrigeration, comfort cooling, refrigerated transport, other) [V S84 84.106(c)(2)]; refrigerant type; GWP; full charge in pounds; how the full charge was determined (one of four methods, S84 84.102 "Full charge"); for the range method, the range and its midpoint and how the range was set [V S84 84.106(l)(1)(iv)]; installation date; rule set (REF-03); status.

Priority (F5 file): Must (Pack-1)

Source (F5 file): AST-13; S84 84.102, 84.106(c)(2), (l)(1); S82 82.157(l)(1); SME:CL

Open question (F5 file): Does a customer treat "operating facility" as a site? (Q7)

Acceptance (F5 file): a rooftop unit with two circuits has two records, each with its own charge; saving a covered appliance without category or full charge is allowed but flagged (REF-07); free text cannot replace type or category.

## Grounding

Tag: PARTIAL (the Fleet vehicle pattern is REUSE; two details need glue).
- Fleet attached its vehicle exactly as REF needs: manifest `asset_classes` item with `pack_config` (`fleet.pack.json` asset_classes[0]), handler `AssetClassesPackHandler` (`Modules.Assets/EquipmentR12.cs:23`), class created at switch-on by `PackAssetClassProvisioner` (`Hosting/PackContentRegistration.cs:41`), stored in `app.asset_class.pack_config jsonb` (M211:34-37), parsed by `ClassPackConfig.Parse` (`Assets.Contracts/ClassPackConfigContracts.cs:35-43`); unknown keys refused at load (`:66-72`).
- Child circuit: `parent_asset_id` plus the tree insert (`AssetService.cs:181`); the parent must be live (`:127-128`); own `install_date` column (M008:115); status is the asset status (five values, M008:114).
- Fields: category, type, GWP, charge, method, range and rule set are pack attributes (decimal needs `scale` 0 to 6; values are exact JSON strings, `ck_attribute_value_history`). Owner and address are the organization and the site already on every asset: nothing is copied (F5-REF-04-2).
- A pack class with `required_fields` REFUSES quick create, 422 `class_requires_full_record` (`AssetService.cs:141-143`).
- On create `AssetService` calls `EnsureVerbAsync(edit_identification)` for every pack class (`:154-157`) and the attribute path checks the class verb only for identification and ownership attributes (`AttributeValues.cs:84-87`): one verb cannot both let a technician create a minimal appliance and keep the full charge for a coordinator (F10 in the spec).

F5-REF-04-1: the class ships NO `required_fields` or REF-10 is impossible by construction. F5-REF-04-3: a trailer unit is a Fleet `vehicle` asset and its refrigeration circuit a child `refrigerant_appliance` (CG18): both packs use the same mechanism, ownership of the disposal date against the source-retire date is REF-58. F5-REF-04-4: the identification audit names are vehicle-worded (`assets.vehicle.identification_changed`); reused, recorded as debt, not forked.

## Design

- Class `refrigerant_appliance` (`portable false`) in `asset_classes` with `pack_config` as in spec 2.6: `required_fields: []`, `protected_fields` (class, the eleven protected attributes), `identification_fields` (manufacturer, model, serial number), `action_verbs {create: refrigerant.create, edit_identification: refrigerant.edit, edit_protected: refrigerant.administer}`, `positive_attributes`, `asset_record_types: [refrigerant_retrofit]`, `record_noun: "refrigerant appliance"`.
- Additive glue (generic, no pack branch; Fleet pinned by tests): `action_verbs.create` replaces `edit_identification` on create when present and `edit_protected` is also required when a protected value is sent; `action_verbs.edit_protected` is checked when a person writes a value in `protected_fields` (attribute set, batch, create, update); `positive_attributes` refuses a zero or negative decimal (422 `value_invalid`); the same keys are validated at load.
- Attributes (spec 2.4): `ref_category`, `ref_refrigerant_type`, `ref_gwp`, `ref_gwp_source`, `ref_full_charge` (scale 4), `ref_charge_method`, `ref_charge_range_low`, `ref_charge_range_high`, and the REF-03 ones; choice values come from content; a value outside the choices is 422 `value_invalid` (free text cannot replace type or category). The midpoint of a range is derived (low plus high over two, exact) and shown, never stored as a fact.
- `asset_class.pack_id` (M224) lets the pack-owned services gate on the switch with no pack-id literal.
- Reads: `GET /refrigerant/appliances` (list with filters) and `GET /refrigerant/appliances/{id}/summary?on=` (values in force on a date, each `set` or `unknown`; owner and address read from the organization and the site).
- Two circuits: two child assets under one equipment asset of the existing classes `HVAC-RTU`, `HVAC-REFRIGERATION` or `HVAC-CHILLER` (`Modules.Catalog/ClassLibrary.json:17-22`).
- Audit: reused `asset.created`, `assets.assetclass.pack_provisioned`, `assets.vehicle.identification_changed`, `records.attribute.changed`, `assets.protectedfield.changed` and `.refused`. Retention: the asset record and attribute history follow the asset (anchor `asset.retired` is replaced by the source-retire date in R6).
- Screens: appliances list, appliance detail with the summary, the asset form for the class (no required markers).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: a rooftop unit with two circuits gets one nameplate charge and a tech enters 30 lb for the unit; the screen must ask for the charge per circuit [INF].
- Anil Raman [SME]: keep the appliance as an asset with its own history so failure data per circuit stays usable [INF].

## Acceptance

### REF-04-AC1: two circuits, two records, each with its own charge (source acceptance)
- **Given** organization Alpha, equipment asset "RTU-4" of class HVAC-RTU at Plant 1, and Dana Whitfield (coordinator template at Plant 1: create, edit, administer)
- **When** she creates "RTU-4 circuit A" and "RTU-4 circuit B" with class `refrigerant_appliance`, `parentAssetId` RTU-4, and sets `ref_full_charge` 18.5 on circuit A and 22.25 on circuit B from 2027-01-01
- **Then** two assets exist under RTU-4 (`parent_asset_id` set on both), each with its own charge history, the summary of circuit A shows 18.5 and of circuit B 22.25, owner and address are read from the organization and Plant 1 (no copy is stored), and nothing asks for a charge on RTU-4 itself

### REF-04-AC2: saving without category or charge is allowed but flagged; quick create works
- **Given** the class with no required fields and Tomas Reyes (Technician baseline with `assets.create` and `refrigerant.create`)
- **When** Tomas saves a quick create "WC-2 circuit 1" (`quickCreate: true`, class, location, parent) and Dana saves "WC-3 circuit 1" with only a name and location in a full create
- **Then** both are 201 (never `class_requires_full_record`), both appear on `GET /refrigerant/appliances?incomplete=true` with their missing items (full charge, category, method, install date), Tomas's carries `needsCompletion` true, and a `missing_field` data-quality item exists for the quick create

### REF-04-AC3: free text cannot replace type or category (negative)
- **Given** the attributes `ref_category` and `ref_refrigerant_type` with their content choices
- **When** Dana sets `ref_category` to "walk in box" and `ref_refrigerant_type` to "freon-ish", then to `commercial_refrigeration` and a type from the choices, and sets `ref_full_charge` to 0 and to -5
- **Then** the first two are 422 `value_invalid` (not one of the choices) and write nothing; the valid values are accepted; the zero and the negative charge are 422 `value_invalid` ("must be greater than zero")

### REF-04-AC4: class verbs separate creating from editing protected values (permissions)
- **Given** Tomas (view and create), Dana (administer), a Fleet vehicle class unchanged by this round, and a user with `refrigerant.edit` only
- **When** Tomas creates an appliance and in the same call sends `ref_full_charge` 30; Tomas sets `ref_category` on an existing appliance; the edit-only user changes the serial number and then the full charge; Dana does the same changes; and a Fleet supervisor creates and edits a vehicle as before
- **Then** Tomas's create with a protected value is 403 naming `refrigerant.administer` and creates nothing, his category write is 403; the edit-only user's serial change is 200 and the charge change 403; Dana's are 200; the Fleet paths behave exactly as before (a pinned unit test)

### REF-04-AC5: isolation and replay (negative control pair)
- **Given** Alpha appliance "RTU-4 circuit A" at Plant 1, a Bravo administrator, and an Alpha user holding `refrigerant.view` only at Plant 2
- **When** each calls `GET /refrigerant/appliances/{circuit A}/summary` and `POST /assets` with `parentAssetId` of the Alpha equipment, and Dana creates "RTU-5 circuit A" twice with the same client id
- **Then** both get 404 with the same body as an unknown id and the Bravo create is "Choose a parent asset."; negative controls NC1 (Dana reads at Plant 1, 200) and NC2 (a Bravo user reads a Bravo appliance, 200); the duplicate client id creates one asset and the second answer is the first body

### REF-04-AC6: class provisioned once; concurrency on the charge
- **Given** the pack switched on at Plant 1 and again at Plant 2, then adopted to a newer content version, and two coordinators setting `ref_full_charge` on the same appliance from the same date at the same time
- **When** the switches, the adopt and the two writes run
- **Then** exactly one class `refrigerant_appliance` exists with `pack_id` set, `assets.assetclass.pack_provisioned` is written once and `.pack_config_updated` once per real change; one of the two writes wins and the other is 409 `attribute_effective_date_taken`

## Deferred

The `retire_guards` key, the `appliance_file` packet block and the source-retire date are R5 and R6 (REF-58, REF-64, REF-66). The ALD class is R5. The question of what counts as an operating facility (Q7) belongs to the one-method-per-site rule (R2, REF-21): R1 treats a site as the facility.
