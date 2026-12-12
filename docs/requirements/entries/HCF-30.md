---
id: HCF-30
title: "Door class, two protected flags, licensee hardware list, prohibited roller latch"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "F6"
round: "R3"
status: Resolved
source: "F6 row HCF-30; G4 HCF-30; Addendum HR18"
tag: PARTIAL
decisions: ["HR18","HR3","HR1","RR2","DI6"]
owner-overlap: "HCF-11 (classes), HCF-17 (protected attributes, R1), HCF-32, HCF-33, ClassPackRules, AssetService.SetPackFlagAsync"
screens: ["Asset detail (door)","Asset save response","Pack landing (door list help)"]
components: ["hcf_door class","value_checks seam","door_hardware_type config list","hcf.door.prohibited_hardware rule set"]
---

# HCF-30 - Door class, two protected flags, licensee hardware list, prohibited roller latch

## Requirement

A door is an asset of class `hcf_door` with two optional flags, corridor door and door to a room with flammable or combustible materials, and a hardware type from a licensee-editable list. The pack ships `roller_latch` in the list and marks it prohibited on flagged doors (citation 42 CFR 482.41(b)(1)(ii) in the `citation` property only). The licensee sets the flags; the product does not decide which rooms are flammable. Acceptance (F6): a door flagged corridor with hardware roller latch, when saved, is marked prohibited hardware recorded and a work order is offered. Priority Must.

## Grounding

Tag: PARTIAL. Basis main 09ddf9dd, paths relative to `backend/src/<Project>`.

- Class `pack_config` and allowed keys: `Assets/EquipmentR12.cs`, `Assets.Contracts/ClassPackConfigContracts.cs:95-110`; a class with `required_fields` refuses quick create, so none ship.
- Flags are person-only on every path: `Assets/AssetService.cs:438` (`SetPackFlagAsync`), pack must be on for the site `:450`; protected values from non-person sources refused `Assets/ClassPackRules.cs:119-133`, called `AssetService.cs:153-156`.
- Config lists carry `{code,label}` only (`Config/PackConfigLists.cs:21,69-72`): no per-value attribute, so the prohibited set is a rule set, not a list attribute. No existing state for prohibited hardware (not found by `prohibited` in Assets). The data-quality CHECK is closed, so the finding is derived (RR25).

## Design

Data: class `hcf_door`, flags `hcf_door_corridor` and `hcf_door_flammable_room` (protected, in both `protected` and `pack_config.protected_fields` as `flag:<code>`), config list `door_hardware_type` (one value `roller_latch`), text attribute `door_hardware_type` (not protected), ruleSets item `hcf.door.prohibited_hardware` = ["roller_latch"]. Code: generic class key `value_checks` (attribute, rule_set, when_flags_any, finding_label, offer) evaluated by `ClassPackRules.EvaluateValueChecks` on save, on detail read and in the HCF-32 source; returns `value_check_findings[]`; nothing stored. The work order offer reuses create-work-order-from-asset and creates nothing itself (D5). Licensee extends the prohibited set through the rule-set draft and approve path (second person). No pack literal in Modules. Audit: flag set events as built; refusals `records.regulatedaction.refused`. Tenant: foreign door or class id is 404 with the unknown-id body. Concurrency: row version on the door save (409).

## Acceptance

### HCF-30-AC1: roller latch on a flagged corridor door (source acceptance)
- **Given** Maria Ortega (asset editor, site North Campus) with door D-114 flagged `hcf_door_corridor`
- **When** she saves hardware type `roller_latch`
- **Then** the response carries finding `prohibited_hardware` with label "Prohibited hardware recorded" and a create-work-order offer, no work order exists until she accepts it, and the same finding shows on the detail screen

### HCF-30-AC2: unflagged door and other hardware (negative)
- **Given** door D-115 with no flags, and flagged door D-116 with hardware `lever_handle`
- **When** each is saved with `roller_latch` (D-115) and unchanged (D-116)
- **Then** neither returns a finding; after the licensee's second administrator approves `lever_handle` into the prohibited rule set, D-116 shows the finding at the next read

### HCF-30-AC3: flags are person-only
- **Given** an import batch, a rule, an API key and a person each trying to set `hcf_door_corridor` on D-117
- **When** each calls the flag set path
- **Then** the first three are refused 403 `regulated_action_person_only` or `protected_attribute_person_only` with one audit row each and the flag stays unset; the person succeeds (positive control)

### HCF-30-AC4: cross-org and replay
- **Given** door D-901 of org B and a save replayed five times with one `X-Client-Operation-Id` in org A
- **When** org A reads D-901 and replays the save
- **Then** D-901 answers 404 identical to an unknown id, and the replay creates one door and one finding

## Deviations and open points

None beyond the round spec section 11.

## Deferred

Automatic work order on save (D5); deciding which rooms are flammable; any NFPA text.

## Build notes (Run 13b R3)

Resolved in round R3 (commits 2b4c7dc8 red-first tests and the R3 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR3*Tests.cs, Tests.Structural/Run13bRoundR3Tests.cs and Tests.Unit/Healthcare/ValueCheckRulesTests.cs. Forks F1550 to F1558 in the run status file.
