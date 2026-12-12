---
id: HCF-11
title: "Life-safety asset classes"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "F6"
round: "R1"
status: Resolved
source: "F6 file row HCF-11 (AST-09, AST-12; REG [V] 482.41(a)(1), (a)(2), (b)(1)(ii), (b)(8); SME:WF); grounding G2 (HCF-11); Addendum HR3"
tag: PARTIAL
decisions: ["HR1", "HR3", "HR17", "RR1", "DC4"]
owner-overlap: "HCF-13 (gas and water classes, same file), HCF-17 (flag protection), HCF-14 (PM by flag), HCF-30 (door class, R3), HCF-50 (return guards, R3)"
screens: ["Asset class admin (as built; shows parent group)", "Asset detail flag prompt (additive banner)", "Life-safety assets missing the flag (report)"]
components: ["asset_classes content with optional parent key", "flag_definitions healthcare.life_safety", "pack_config expected_flags (new key)", "ClassPackConfigContracts key list (additive)", "PackAssetClassProvisioner parent handling (additive)", "DataQuality missing_field item", "report source pack_life_safety_unflagged"]
---

# HCF-11 - Life-safety asset classes

## Requirement

The pack provides a class group "life-safety equipment" (shipped empty) and a suggested class list the licensee may accept or change: emergency power source, emergency lighting, battery lamps and flashlights, emergency gas supply, emergency water supply, sprinkler system, door hardware. Fire alarm and generator are not named in the collected source: they are "licensee-defined, source: NFPA (not collected)". Each asset in these classes carries the life-safety flag (AST-12). Saved without the flag, the system asks for it.

Priority (F6): Must (Pack-1).

## Grounding

Tag: PARTIAL. Reuse: pack class provisioning, pack flag definitions, person-only flag guard, PM targeting by flag. Net-new (small): an optional class parent and a save-time ask.
- Classes: manifest `asset_classes` items `{code,name,portable,pack_config,citation}` validated at `Modules.Assets/EquipmentR12.cs:25-47`, provisioned at switch-on by `PackAssetClassProvisioner` (`:65-125`: found by `PackItemCode`, else by name, else created active with the starter label, audited `asset_class.created`). A same-name existing class is kept as is, so its pack_config is never applied (a tenant class named like a pack class shadows it).
- Library overlap: `Modules.Catalog/ClassLibrary.json` has Generator, UPS, Extinguisher, Emergency light, Panel; none for sprinkler, alarm or medical gas (G2). Name pack classes distinctly.
- Flag: `flag_definitions` `{code,label,applies_to,protected,family,citation}` written by `FlagDefinitionsPackHandler` (`Assets/PackContentHandlers.cs:14-70`). Set and clear: `AssetService.SetPackFlagAsync` (`Assets/AssetService.cs:438`, verified; person only), route `POST /assets/{id}/flags`. No life-safety flag exists yet.
- Class required-field check (`Assets/ClassPackRules.cs:63-80`) reads manufacturer, model, serial_number and attribute codes only, never a flag; flags are set AFTER create (`CreateAsset` has no flag input); any required field makes quick create fail 422 `class_requires_full_record`.
- `app.asset_class` has `parent_class_id` but no group column; the provisioner never sets a parent.

## Design

- Content: `flag_definitions` item `healthcare.life_safety` (applies_to asset, protected true, `citation` "42 CFR 482.41; counsel to confirm"). `asset_classes`: an empty parent item "Life-safety equipment" (no pack_config rows, holds no assets, DC4) and six children `emergency_power_source`, `emergency_lighting`, `battery_lamp`, `emergency_gas_supply`, `emergency_water_supply`, `sprinkler_system`, (the `door_hardware` class is added by R3, HR18, in a later file version). Starter label on each. Fire alarm and generator are NOT shipped; help text says they are licensee-defined (HR3).
- Small code (HR3): an optional `parent` key on a pack class item; the provisioner sets `parent_class_id` when the parent is provisioned in the same file; additive validator rule (parent must be an item code in the same file, no cycle).
- `pack_config` per class: empty `required_fields` (keeps quick create, RR1), `protected_fields: ["class","flag:healthcare.life_safety"]`, `expected_flags: ["healthcare.life_safety"]`.
- "Asks for the flag" (HR3): `expected_flags` is an additive closed key in `ClassPackConfigContracts` (`:92-107` list; flag codes validated like `flag:` entries). After create or class change, an asset in the class without the flag gets a `missing_field` data-quality item (kind exists, `Assets/DataQuality.cs:19`) and the asset page shows a prompt; the report source `pack_life_safety_unflagged` lists them. It never refuses a save (D4).
- No migration (`parent_class_id` exists; data-quality items exist). Retire guards and `return_with_overdue` for these pack classes are R3 (HCF-50, HR17).
- Audit: `asset_class.created` (as built), `asset.pack_flag_set`. Permissions: `assets.edit`; flag set is person-only. Foreign class and asset ids answer 404.

## Acceptance

### HCF-11-AC1: switch-on provisions the group and classes
- **Given** Alpha with the pack off, then switched on at Plant 1 (notice confirmed)
- **When** the provisioner runs
- **Then** one parent class "Life-safety equipment" exists and six children (door hardware is added by R3) with `parent_class_id` set, each audited `asset_class.created` with the starter label; fire alarm and generator classes are not created; running switch-on again creates no duplicate

### HCF-11-AC2: saved without the flag, the system asks (source acceptance)
- **Given** the class "Sprinkler system" and Tomas Reyes (Technician with asset create)
- **When** he quick-creates asset "Sprinkler riser A" in that class with no flag
- **Then** 201 (not refused); a data-quality item `missing_field` names flag `healthcare.life_safety`; the asset page prompts; `GET /reports/pack_life_safety_unflagged` lists it

### HCF-11-AC3: flag change is a person-only action
- **Given** the asset above and Ines (administrator)
- **When** Ines posts `POST /assets/{id}/flags` `{code: healthcare.life_safety}`, then a CSV import row tries the same
- **Then** Ines succeeds with one `asset.pack_flag_set` row and the data-quality item clears; the import path is refused with one `assets.packflag.refused` row (HCF-17)

### HCF-11-AC4: shadowed class is reported, not overwritten (edge)
- **Given** Alpha already has its own tenant class named "Sprinkler system"
- **When** the pack is switched on
- **Then** the existing class is kept untouched (no pack_config applied) and the switch result lists "class kept as is"; the licensee can add the flag by hand

### HCF-11-AC5: cross-organization control
- **Given** an Alpha asset in "Emergency lighting" and a Bravo user
- **When** Bravo calls `GET /assets/{Alpha asset id}` and the unflagged report
- **Then** 404 same body as an unknown id; the report returns only Bravo rows; control: Bravo reads its own asset, 200

### HCF-11-AC6: replay
- **Given** a create with operation key `ls-asset-0001`
- **When** sent 3 times
- **Then** one asset exists and one data-quality item

## Deferred

Group is a parent class only (no group table). "Do customers want fire alarm and generator shipped" is a practitioner question; both stay licensee-defined.

## Build notes (Run 13b R1)

Resolved in round R1 (commits 6e3a6010 tests, 74efb2c6 code and the R1 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR1*Tests.cs and Tests.Structural/Run13bRoundR1Tests.cs, HealthcarePackStructureOnlyTests.cs. Pack class codes carry the prefix hcf_ (F1527); "class kept as is" is reported by the audit row assets.packclass.kept_existing (F1525).
