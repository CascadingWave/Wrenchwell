---
id: FDA-05
title: "Food-contact classification (three values, default unset, reported)"
module: "Pack D Food (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R5"
status: Resolved
source: "F2 file row FDA-05 (F2.2); grounding G4 (FDA-05); Addendum PD22"
tag: PARTIAL
decisions: ["PD22", "RR23 (exclusive flag groups)", "AST-12", "FD5"]
owner-overlap: "FDA-06 (protection and notice), FDA-13 (R6 attaches by these flags), FDA-16 (R6 flag-keyed fallback), FDA-09 and FDA-10 (read the live flag), FDA-54 (R8 reports)"
screens: ["assets/:id (flags)", "assets/scan", "work-orders/:id (asset line)", "food (unclassified assets list)"]
components: ["flag_definitions food.food_contact_surface, food.food_area_no_contact, food.not_food_area", "flag_exclusive_groups food_contact_class", "AssetService.SetPackFlagAsync and ClearPackFlagAsync (reason_required)", "ScanResult.packFlags", "IPackRowSource pack_food_unclassified"]
---

# FDA-05 - Food-contact classification

## Requirement

**Food-contact classification** on each asset (a pack flag) with three values: food-contact surface, in a food area but not in contact, not in a food area. Default is unset, and a report lists unset assets. The customer decides each value. Acceptance (F2): a user with permission sets the value with a reason; the asset screen, label scan and work order show it; an unset asset appears on the data-quality list. Priority: Must (Pack-1). Open question: a fourth value "packaging contact" (a later content version, PD22).

## Grounding

Tag: PARTIAL. REUSE: pack flags, exclusive group, set and clear by a person. NET-NEW (small): required reason, unset report source, display on scan and work order. Source: G4 FDA-05, re-verified.

- Set and clear: `Assets/AssetService.cs:451-519`; routes `Api/Endpoints/AssetEndpoints.cs:98-101`; exclusive group refuses a second live flag with 409 `flag_family_conflict` (`Assets/PackFlagGroups.cs:20-34`; `AssetService.cs:473`). Three flags in one group give three values with unset = none live.
- The note is optional (500); clear takes no note; the bulk route needs a reason of 3 to 1000 (`PackFlagBulk.cs:47-48`). F2 wants a reason on each set.
- `expected_flags` is a class pack_config key read for pack classes only and asks for every listed flag, so it cannot say "at least one of three" for licensee classes (G4 FDA-05); the unset list needs a new row source (model `LifeSafetyUnflaggedRows`, `Healthcare/HealthcareReportRows.cs:220`).
- Label scan `Labels/LabelService.cs:196` `ScanResult` and the work order asset line carry no pack flags today (per grounding).

## Design

- Content: three `flag_definitions` (`applies_to asset`, `protected true`, `family food`, `exclusive_group food_contact_class`, `reason_required true`, citation); no Food code in core.
- Flag content key `reason_required` is read from the pinned content version at the asset's site (as `exclusive_group` is); set requires a note of 3 to 500 (422 `flag_reason_required`), clear gains an optional body `{note}` required when the key is true; the clear audit row stores it.
- Row source `pack_food_unclassified` (assets at sites where Food is on with none of the three flags live; site scope, external-account refusal, truncation) plus report definition `food.unclassified_assets`.
- Additive read-only `packFlags [{code,label}]` on `ScanResult` and the work order asset line; the Food menu opens the list.
- A flag set where the pack is off is refused 422 (existing).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Floor lens (Rosalie Thibodeaux persona): the technician scanning a pump must see the class on the first screen, in words, without extra taps [SME]. Records lens (Walter Fontaine persona): unset must stay visible as a list so the plant sees its gaps; the product never guesses a class [SME].

## Acceptance

### FDA-05-AC1: set each value with a reason; display on asset, scan and order
- **Given** Prairie Foods (organization Alpha, synthetic), Plant 1 with Food on, asset Filler pump FP-12 with no flag, and Priya Nair with `assets.edit`
- **When** Priya sets `food.food_contact_surface` with the note "Product path, per line walk"
- **Then** the asset detail, the scan result for FP-12 and the asset line of a new work order show "Food-contact surface" in words, `asset.pack_flag_set` is audited with the flag, the note and the actor, and the asset leaves the unclassified list

### FDA-05-AC2: a second value and a missing reason are refused (negative)
- **Given** FP-12 carries `food.food_contact_surface`
- **When** Priya sets `food.not_food_area`, then clears the first with no note, then sets with a 2-character note
- **Then** the first answers 409 `flag_family_conflict` naming the live flag, the clear answers 422 `flag_reason_required`, the short note answers 422, and nothing changes; after clearing with a reason and setting the new value, two audited acts with two reasons exist

### FDA-05-AC3: the unset list and the pack-off rule
- **Given** Plant 1 with 12 assets, 5 classified, and Plant 2 where Food is off
- **When** Priya runs `food.unclassified_assets`, and a person tries to set a flag on a Plant 2 asset
- **Then** the report lists exactly the 7 unclassified assets of Plant 1 with the definition text, a Plant 2 asset never appears, the Plant 2 set is refused 422 "pack is not switched on", and a classified asset leaves the list the moment its flag is set

### FDA-05-AC4: replay and two people at once (concurrency)
- **Given** two people, Priya and Dana Ortiz, set `food.food_contact_surface` on FP-12 at the same instant, with operation ids OP-A and OP-B, then OP-A is replayed
- **When** both calls run
- **Then** exactly one live flag exists, the loser answers 409 "already set", the replay writes no second row, and the asset row lock orders the group check

### FDA-05-AC5: tenant isolation with a control
- **Given** Alpha's asset FP-12, Nadia Cole (Bravo administrator), Ravi Menon scoped to Plant 2 only
- **When** each sets the flag on FP-12 and each runs the unclassified report
- **Then** both get 404 for the set (same body) and neither report lists an Alpha Plant 1 asset; control: Priya at Plant 1 sets and reads, 200

## Resolution (Run 15 R5)
Resolved in the Run 15 R5 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R5 STOP IDLE); evidence: tests FDA05_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
