---
id: HCF-31
title: "Door checklist and licensee-built door rounds"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "F6"
round: "R3"
status: Resolved
source: "F6 row HCF-31; G4 HCF-31; Addendum HR19"
tag: REUSE
decisions: ["HR19","HR1","HR2","D21","PMS-24"]
owner-overlap: "HCF-14/15 (licensee frequency), HCF-30, HCF-32, PMS-24 routes, WOM-13"
screens: ["Checklist template library","Route builder (existing)","Round work order (existing)"]
components: ["hcf.door_round template","route PM (licensee)","step on_fail follow_up"]
---

# HCF-31 - Door checklist and licensee-built door rounds

## Requirement

A pack checklist template with items taken from the source: positive latching hardware present and no roller latch (pass or fail each), a photo, a free note, and a text step showing the licensee's own definition of positive latching (NFPA is not collected; the licensee types it). Frequency is the licensee's. A failed item creates a work order. A round of doors is a licensee-built route (one work order per round, a result per door). Priority Must.

## Grounding

Tag: REUSE. Basis main 09ddf9dd, paths relative to `backend/src/<Project>`.

- Routes built: PM kind `route` (`Scheduling.Contracts/PmContracts.cs:30`), 2 minimum stops (`Scheduling/PmScheduleR5.cs:9-19`), maximum `route_stop_max` 100 (`Data/Seed/system-seed.json:586`, read `PmScheduleR5.cs:45-47`), one site per route (`:95`); one route order per cycle, result per stop, skip with reason, deduplicated follow-up.
- Pack templates: `Work/PackChecklistTemplates.cs:18`, steps from `step_type,label,required,on_fail` (`:153-155`); on_fail values (`Work.Contracts/ChecklistContracts.cs:61-71`).
- A pack PM needs an interval (`Scheduling/PackPmDefinitions.cs:113`), so the pack cannot ship a route or a frequency.

## Design

Content only. Template `hcf.door_round` (kind inspection): steps `positive_latching_hardware_present` and `no_roller_latch` (check, required, on_fail follow_up), `photo`, `note` (text), `licensee_definition` (text, label says typed by the customer, never pre-filled). CFR wording only in `citation`. No PM, route, interval or NFPA text ships (structure test). The licensee builds routes from door assets (several routes above 100 doors; screen help says so), sets frequency and source (HCF-14/15). Audit and permissions as the existing route and checklist paths; foreign door ids in a route are 404 as built. Concurrency: row versions as built.

## Acceptance

### HCF-31-AC1: template shape
- **Given** the Healthcare pack switched on at North Campus
- **When** Dev Patel opens template `hcf.door_round`
- **Then** it has the two pass or fail items, a photo, a note and an empty definition text step, no frequency, and the items carry no CFR clause outside `citation`

### HCF-31-AC2: a round with a failed door
- **Given** a licensee route of 12 flagged doors and a round work order
- **When** the technician marks door D-114 "no roller latch" as fail and the other 11 pass
- **Then** exactly one follow-up order is created and linked to D-114 and the round work order keeps 12 results

### HCF-31-AC3: cap and negatives
- **Given** a route with 101 doors, and a pack manifest with a door PM carrying an interval
- **When** the route is saved and the pack is loaded
- **Then** the route is refused with the stop limit message, and the structural test fails the manifest (no shipped interval)

### HCF-31-AC4: cross-org
- **Given** door D-901 of org B
- **When** org A adds it as a route stop
- **Then** 404 identical to an unknown id

## Deviations and open points

None beyond the round spec section 11.

## Deferred

A door round with a shipped frequency; a route builder from flagged doors (optional helper, O4 in the round spec).

## Build notes (Run 13b R3)

Resolved in round R3 (commits 2b4c7dc8 red-first tests and the R3 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR3*Tests.cs, Tests.Structural/Run13bRoundR3Tests.cs and Tests.Unit/Healthcare/ValueCheckRulesTests.cs. Forks F1550 to F1558 in the run status file.
