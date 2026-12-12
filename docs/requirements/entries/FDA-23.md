---
id: FDA-23
title: "Cold storage device check (data-quality list)"
module: "Pack D Food (FDA)"
priority: Should
phase: run16
slice: "F2"
round: "R6"
status: Deferred
source: "F2 file row FDA-23 (REG 117.40(e), 117.40(f); SME:AR); Run 15 entry FDA-23 (status Open, not built); grounding Run 16 G4; Addendum PD30; Run 16 scope section 1 L"
tag: NET-NEW
decisions: ["PD1", "PD30", "PEN-41", "RS-R6-4"]
owner-overlap: "FDA-24 (instrument flag, built; sets no device link), FDA-33, FDA-54 (reports), PEN-41 (asset coupling)"
screens: ["reports/food.cold_storage_gaps"]
components: ["food content 1.0.7: asset class food.cold_storage_compartment and report definition food.cold_storage_gaps", "FoodColdStorageGapRows : IPackRowSource (new, Food module)", "PackReportingHandlers.PackFoodColdStorageGaps and Served list", "FoodRegistration"]
---

# FDA-23 - Cold storage device check

## Requirement
A data-quality report lists each freezer or cold storage compartment asset that has no linked temperature device (indicating, measuring or recording), so the customer can see gaps. The product does not decide which compartments need one. Acceptance (F2): a compartment asset without a linked device appears on the list; linking one removes it. Should (Pack-2). Effort S to M, risk Low. No migration.

## Grounding
Re-read on main 9601c810 (G4 section 4). R6 FDA-24 built the instrument flag and attributes but NO link between a storage compartment and a device, so the Run 15 condition "if R6 settles the link" was not met by the letter. Link forms that exist: `asset.parent_asset_id` (`Entities.g.cs:1504`) and the effective-dated asset coupling PEN-41 (`Run9R6.cs:9-27`; `Assets/Couplings.cs:21`). Template: `FoodInstrumentNoScheduleRows` (`Food/FoodR6Rows.cs:140-176`) with the closed Served list (`Reporting/PackReportingHandlers.cs:197-212`) and the report definition shape (`food.pack.json` `food.instruments_no_schedule`). Food content is 1.0.6, so the change ships as 1.0.7. Asset classes are created at switch-on and at content adoption by `PackAssetClassProvisioner` (`Assets/EquipmentR12.cs:92-160`).

## Design
- Content: class `food.cold_storage_compartment` (name "Cold storage compartment", no threshold or number) and report `food.cold_storage_gaps`, source `pack_food_cold_storage_gaps`, formula text stating "The product does not decide which compartments need a device".
- Row source: compartments = assets of the caller's sites in that class, not retired or disposed; linked device = a live measuring instrument (flag true, not retired or disposed) that is a child of the compartment or in a current coupling with it (site business date within started_on and ended_on). Listed when none. Columns: instrument tag, name, site, location, class, "No linked device". Permission `assets.view` (confirm the constant). Read only, site scoped, external actors get no rows, row cap with the truncation notice as the template.
- A tenant class of the same name kept by the provisioner has no pack code and is not found: the report header then says no assets are in the pack's cold storage class (RC-R6-6).
- No threshold, interval or required-device rule is shipped.

## SME lens notes
AI persona lenses, not experts; no compliance sign-off. QA lens: the list is a gap finder, not a finding; a compartment with a hand thermometer outside the system will appear and that is acceptable [SME].

## Acceptance

### FDA-23-AC1: a compartment without a device is listed; linking removes it
- **Given** organization Alpha (synthetic), site Plant 1, compartments Cooler A and Cooler B in the class, Cooler B with a thermometer TH-12 (a measuring instrument) as a child asset, and a user with `assets.view` at Plant 1
- **When** the user opens the report, then TH-13 is coupled to Cooler A starting today, then the coupling is ended
- **Then** only Cooler A is listed first with "No linked device", it is gone on the next read after the coupling starts and listed again after the coupling ends

### FDA-23-AC2: a retired device does not count; a non-instrument does not count
- **Given** Cooler B's only instrument TH-12 retired, and a child asset PUMP-2 that is not a measuring instrument under Cooler C
- **When** the report is opened
- **Then** Cooler B and Cooler C are both listed

### FDA-23-AC3: tenant and site isolation with a control
- **Given** Bravo's Cooler Z and an Alpha user scoped to Plant 2 only
- **When** the Alpha user opens the report
- **Then** no Bravo row and no Plant 1 row appears (absent, not an error); control: a Plant 1 user sees Plant 1 compartments and an external account sees no rows

## Deferred (Run 16, Orchestrator ruling 2026-12-05)
- Optional round R6 is NOT-GO (Orchestrator ruling after the R5 STOP IDLE at a8e11da8; reason: time and repeated pauses; R6 was optional). No code, no migration and no acceptance cases in this run; the item stays deferred to a later run.
