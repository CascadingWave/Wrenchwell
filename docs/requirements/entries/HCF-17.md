---
id: HCF-17
title: "Protected attributes"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "F6"
round: "R1"
status: Resolved
source: "F6 file row HCF-17 (AST-08, AST-11, AST-12, PMS-13, PLT-22; DI2; PR03 3.5, 7.5, 7.9; SME:WF); grounding G2 (HCF-17); Addendum HR3, HR28, RR2"
tag: REUSE
decisions: ["RR2", "HR3", "HR28", "DI2", "S4"]
owner-overlap: "HCF-11 (flag and class), HCF-15 (PM attributes), HCF-33 (door flags, R3), HCF-48 (AI limits, R3)"
screens: ["Asset detail flags (as built)", "PM schedule form (as built)"]
components: ["flag_definitions healthcare.life_safety protected true (content)", "pack_config protected_fields class and flag: (content)", "AssetService.GuardFlagAsync and ProtectedAttributeGuard (as built)", "RegulatedActorGate (as built)"]
---

# HCF-17 - Protected attributes

## Requirement

The life-safety flag, the regulated flag, the hard maximum, the source text and the effective date on life-safety PMs are protected: import, bulk edit, class-wide edit and rules change them only through approval, every change records the actor type, and AI never changes them.

Priority (F6): Must (Pack-1).

## Grounding

Tag: REUSE (two mechanisms), with two premise corrections.
- Flag: set and clear are person-only ALWAYS; refusal audited `assets.packflag.refused` in its own unit (`Modules.Assets/AssetService.cs:438-440`, `GuardFlagAsync`; `ProtectedAttributeGuard` refuses import, rule, sync, API key, AI). Import never sets a flag (`Assets/AssetImportTemplates.cs:36-41`). Class change is person-only via `protected_fields: ["class"]` (`ClassPackRules.cs:119-133`). `flag:<code>` validates in `protected_fields` (`ClassPackConfigContracts.cs:118,206`).
- PM attributes: protected names `Scheduling/PmScheduleSupport.cs:32-45`; CSV import of a change to an active regulated PM becomes a proposal or is refused (`PmScheduleImport.cs:488-492`); class-wide edits are target changes, also protected; every PM records `created_actor_kind` (`PmScheduleSupport.cs:856`); AI refused (`:849-853`). Module J rules act on work orders only and regulated facts are denied (`Automation/AutomationEvaluator.cs:366,370`).
- Premise corrections: (i) no approval queue exists for FLAGS; every non-person path is REFUSED with an audit row (RR2); the PMS-13 proposal governs PM attributes only. (ii) F6 "bulk edit": no asset bulk edit exists (not found by bulk in `Modules.Assets`).

## Design

- Data only: `protected: true` on the flag; `protected_fields` `class` and `flag:healthcare.life_safety` on each pack class (HCF-11).
- Pinned by tests only (Run 14 shapes): import row, rule, API key, sync replay, AI each REFUSED with one `assets.packflag.refused` row; a PM import changing a regulated life-safety PM becomes a proposal; class change by an API key refused; person change writes `asset.pack_flag_set` with actor kind `human`. AI limit: `RegulatedActorGate` over life-safety writes and the `NeverSettable` pins of Run 14 (HR28) extended to the flag and PM attributes.
- Refusal, not queue (ruling for Owner, same as Run 14 RR2): disclosed against F6 "approval".
- Audit: `asset.pack_flag_set`, `assets.packflag.refused`, `security.access_denied`. Permissions: `assets.edit` plus person-only. Foreign asset ids 404 (the guard runs after existence and tenant lookup in the same way as built; refusal for a foreign id is 404, not 403).
- No migration.

## Acceptance

### HCF-17-AC1: every non-person path is refused
- **Given** asset "Sprinkler riser A" (Alpha) without the flag
- **When** an import row, a Module J rule action, an API key call, a sync replay and an AI actor each try to set `healthcare.life_safety`
- **Then** all five are refused; five `assets.packflag.refused` rows (one each, actor kind recorded); the asset still has no flag

### HCF-17-AC2: a person may change it, audited
- **Given** Ines (administrator) with the asset above
- **When** she sets, then clears the flag with reasons
- **Then** `asset.pack_flag_set` and the clear row are written with actor kind `human`, time and reason; the data-quality item (HCF-11) appears and clears

### HCF-17-AC3: PM attributes via proposal; import and AI refused
- **Given** an Active regulated life-safety PM "Sprinkler flow test" with hard maximum 4 months
- **When** a CSV import tries to change the hard maximum to 12 months, and an AI actor tries the same
- **Then** the import becomes a `proposal_required` proposal (nothing applied), the AI attempt is refused and audited; the PM keeps 4 months

### HCF-17-AC4: class-wide edit is protected
- **Given** class "Sprinkler system" with `protected_fields: ["class"]`
- **When** an API key tries to move 12 assets to another class
- **Then** refused for every asset; no asset changed; audited

### HCF-17-AC5: cross-organization control (negative)
- **Given** a Bravo administrator and an Alpha asset id
- **When** Bravo posts `POST /assets/{Alpha id}/flags`
- **Then** 404 same body as an unknown id; no refusal row is written in Alpha's data; control: Bravo flags its own asset, 200

### HCF-17-AC6: replay
- **Given** a flag set with operation key `flag-0001`
- **When** sent 3 times
- **Then** one `asset.pack_flag_set` row

## Deferred

An approval queue for flags is not built (RR2). Imports and rules carrying an approval are therefore refused, not queued.

## Build notes (Run 13b R1)

Resolved in round R1 (commits 6e3a6010 tests, 74efb2c6 code and the R1 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR1*Tests.cs and Tests.Structural/Run13bRoundR1Tests.cs, HealthcarePackStructureOnlyTests.cs.
