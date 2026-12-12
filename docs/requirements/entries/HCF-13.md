---
id: HCF-13
title: "Emergency gas and water supply facilities"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Should
phase: run13b
slice: "F6"
round: "R1"
status: Resolved
source: "F6 file row HCF-13 (REG [V] 482.41(a)(2); SME:WF; LENS); grounding G2 (HCF-13); Addendum HR1, HR3"
tag: REUSE
decisions: ["HR1", "HR3", "HR2", "DC4"]
owner-overlap: "HCF-11 (same class mechanism), HCF-14 (test templates attach to these classes)"
screens: ["Asset class admin and asset tree (as built)"]
components: ["asset_classes items emergency_gas_supply and emergency_water_supply (content)", "empty inspection checklist templates (content)"]
---

# HCF-13 - Emergency gas and water supply facilities

## Requirement

The pack provides starter classes for the facilities the source requires ("facilities for emergency gas and water supply") so they appear in the asset tree with test and inspection templates (HCF-14). What counts as such a facility is for the licensee.

Priority (F6): Should (Pack-1).

## Grounding

Tag: REUSE (same path as HCF-11).
- Class items and provisioning as HCF-11 (`Modules.Assets/EquipmentR12.cs:25-125`).
- Checklist templates may ship empty: `Work/PackChecklistTemplates.cs:46-52,69` (`empty_allowed`).
- Gap: none.

## Design

- Items `emergency_gas_supply` and `emergency_water_supply` in the same class list as HCF-11 (children of "Life-safety equipment"), `citation` "482.41(a)(2); counsel to confirm" only in a `citation` property, no required fields, protected fields and `expected_flags` as HCF-11, and one empty `inspection` checklist template each (`empty_allowed`, `starter`, starter label from `content.starterLabel`; no steps, no frequency, HR2).
- Help text: "what counts as an emergency gas or water supply facility is your decision" (no medical gas standards named, G2 found none in the source).
- No migration, no code, no new route. Audit `asset_class.created`, checklist `template.created` as built.

## Acceptance

### HCF-13-AC1: classes and empty templates appear
- **Given** the pack switched on at Plant 1 (Alpha)
- **When** the provisioner runs
- **Then** classes "Emergency gas supply" and "Emergency water supply" exist under "Life-safety equipment"; each has one checklist template with zero steps flagged starter and unverified; nothing is scheduled

### HCF-13-AC2: no frequency is shipped
- **Given** the shipped content
- **When** `HealthcarePackStructureOnlyTests` runs
- **Then** no PM definition, interval or `hard_max_value` exists for these classes

### HCF-13-AC3: licensee decides what counts (negative)
- **Given** Ines creates asset "Cistern pump skid" in the water class and another asset "Nurse call panel" in the same class by mistake
- **When** either is saved
- **Then** both save; the product does not judge which belongs; the licensee can change the class (person-only, protected `class`, audited)

### HCF-13-AC4: shadow control
- **Given** Alpha has a tenant class named "Emergency water supply" already
- **When** the pack is switched on
- **Then** that class is kept as is and reported "class kept as is"; no duplicate

### HCF-13-AC5: cross-organization isolation
- **Given** a Bravo user
- **When** Bravo lists classes and the checklist template of Alpha's "Emergency gas supply" by id
- **Then** the list shows only Bravo's classes; the template id answers 404 same body as an unknown id

## Deferred

What the customer treats as its emergency gas supply (F6 open question).

## Build notes (Run 13b R1)

Resolved in round R1 (commits 6e3a6010 tests, 74efb2c6 code and the R1 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR1*Tests.cs and Tests.Structural/Run13bRoundR1Tests.cs, HealthcarePackStructureOnlyTests.cs. Kept-class report as HCF-11 (F1525).
