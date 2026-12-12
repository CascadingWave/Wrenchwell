---
id: HCF-43
title: "Controlled-environment areas and readings with licensee ranges"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Should
phase: run13b
slice: "F6"
round: "R3"
status: Resolved
source: "F6 row HCF-43; G4 HCF-43; Addendum HR20"
tag: REUSE
decisions: ["HR20","HR1","HG2","HG9","DB5"]
owner-overlap: "HCF-44, PMS-24 routes, M097 location flags, PEN-44 limit sets"
screens: ["Location detail (flag)","Round work order readings (existing)","Limit sets (existing)"]
components: ["hcf_controlled_environment location flag","hcf.controlled_environment_round template","loader step keys unit_code, limit_key, on_out_of_range"]
---

# HCF-43 - Controlled-environment areas and readings with licensee ranges

## Requirement

A location can be flagged ventilation, light and temperature controlled area (the licensee decides which). A round records readings with units for the controls the licensee lists, by manual entry. Acceptable ranges are typed by the licensee with a source; none ships. Imported readings are Later (DB5). Priority Should.

## Grounding

Tag: REUSE. Basis main 09ddf9dd, paths relative to `backend/src/<Project>`.

- Location flags built (M097): `Data/HandWritten/Run9R4.cs:76`, `Locations/LocationFields.cs:164` (person-only); no shipped pack uses one yet.
- Number step with unit, min, max (`Work/ChecklistTemplateService.cs:585-601`); limit sets per class or pack, person only, with citation and effective date (`Work/InstrumentsAndLimits.cs:126,141`, lookup `Work/WorkOrderChecklists.cs:131-153`); `on_out_of_range` values (`Data/HandWritten/Run9R6.cs:222-225`); pack steps cannot carry them today (`Work/PackChecklistTemplates.cs:153-155`).

## Design

Data: flag `hcf_controlled_environment` (`applies_to: location`); template `hcf.controlled_environment_round` with one number step, `limit_key: hcf_environment_reading`, `on_out_of_range: follow_up_and_notify`, `note_required_on_range: true`, no unit and no limit shipped. Code (about 20 lines): the pack loader passes `unit_code` (resolved to the `unit_of_measure` value id), `limit_key`, `on_out_of_range` to `StepDefinitionInput`; valid on number steps only; unknown unit code is a loader problem. Licensee copies the template per control and types each limit set with its source. Manual entry. Foreign location ids 404. Audit as built.

## Acceptance

### HCF-43-AC1: flag a controlled area and run a round
- **Given** Pharmacy Prep marked `hcf_controlled_environment` by Dev Patel, and a route with that location as a stop
- **When** the technician enters 21.5 for the temperature step
- **Then** the reading and its unit are stored with the round work order and no follow-up exists (limit set 18.0 to 24.0 typed by the licensee with source "customer SOP 12")

### HCF-43-AC2: loader carries the step keys (red first)
- **Given** the pack content with `limit_key`, `unit_code` and `on_out_of_range` on a number step
- **When** the pack is switched on
- **Then** the published step has the unit, the limit key and the action; a text step carrying `limit_key` is a loader problem (negative)

### HCF-43-AC3: nothing numeric ships
- **Given** the loaded Healthcare content
- **When** the structural test scans limit sets and steps
- **Then** no min, max or unit value is present in the pack

### HCF-43-AC4: cross-org
- **Given** location L-901 of org B flagged controlled
- **When** org A sets the flag or adds it to a route
- **Then** 404 identical to an unknown id

## Deviations and open points

None beyond the round spec section 11.

## Deferred

Imported or sensor readings (DB5); shipping any range or unit; deciding that an item is safe.

## Build notes (Run 13b R3)

Resolved in round R3 (commits 2b4c7dc8 red-first tests and the R3 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR3*Tests.cs, Tests.Structural/Run13bRoundR3Tests.cs and Tests.Unit/Healthcare/ValueCheckRulesTests.cs. Forks F1550 to F1558 in the run status file.
