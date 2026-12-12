---
id: HCF-44
title: "Out-of-range reading requires a note and creates a work order"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Should
phase: run13b
slice: "F6"
round: "R3"
status: Resolved
source: "F6 row HCF-44; G4 HCF-44; Addendum HR20"
tag: PARTIAL
decisions: ["HR20","HR27","PEN-44"]
owner-overlap: "HCF-43, WOM-14, RangeActionAsync"
screens: ["Round work order step (existing)"]
components: ["note_required_on_range step property","RangeActionAsync (existing)"]
---

# HCF-44 - Out-of-range reading requires a note and creates a work order

## Requirement

A reading outside the licensee's range is flagged, requires a note, and creates a work order. The product does not decide whether a product, drug or food item is safe. Priority Should.

## Grounding

Tag: PARTIAL. Basis main 09ddf9dd, paths relative to `backend/src/<Project>`.

- Out of range keeps the reading and sets `out_of_tolerance` shown as outside range (`Work/WorkOrderStepService.cs:672,768`), creates one reused follow-up order, audits `workorders.step.range_actioned` (`:202-203,246-270`). Note is optional, max 2000 (`:47,123-124`); a required note is not found by `note_required|RequireNote` in Work.

## Design

Code (about 15 lines): step property `note_required_on_range`, stored with the step version (column M291 if typed, else jsonb), set from pack content; the recorder answers 422 `note_required_on_range` when a number outside its limit has an empty or whitespace note, storing nothing. In range, the note stays optional. The follow-up order is the existing deduplicated one. Wording: "outside range", never safe or unsafe. Audit: `workorders.step.range_actioned` as built. Concurrency: step row version; two saves outside range give one follow-up. Replay: same operation id returns the first answer.

## Acceptance

### HCF-44-AC1: out of range without a note is refused
- **Given** a reading limit of 18.0 to 24.0 and the step requiring a note
- **When** the technician saves 27.3 with no note
- **Then** 422 `note_required_on_range`, nothing stored, no work order

### HCF-44-AC2: with a note, one work order
- **Given** the same step
- **When** she saves 27.3 with note "door left open during delivery"
- **Then** the reading shows "outside range", one follow-up order is linked, `workorders.step.range_actioned` has one row, and saving 27.5 again keeps one open follow-up

### HCF-44-AC3: in range needs no note (negative control)
- **Given** the same step
- **When** she saves 21.0 with an empty note
- **Then** it is accepted with no flag and no order

### HCF-44-AC4: cross-org
- **Given** step S-901 of a work order in org B
- **When** org A saves a reading on it
- **Then** 404 identical to an unknown id

## Deviations and open points

None beyond the round spec section 11.

## Deferred

A product-safety verdict; reading alerts by SMS (D8).

## Build notes (Run 13b R3)

Resolved in round R3 (commits 2b4c7dc8 red-first tests and the R3 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR3*Tests.cs, Tests.Structural/Run13bRoundR3Tests.cs and Tests.Unit/Healthcare/ValueCheckRulesTests.cs. Forks F1550 to F1558 in the run status file.
