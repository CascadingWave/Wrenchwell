---
id: HCF-32
title: "Door exception report"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Should
phase: run13b
slice: "F6"
round: "R3"
status: Resolved
source: "F6 row HCF-32; G4 HCF-32; Addendum HR14, HR18"
tag: NET-NEW
decisions: ["HR18","HR14","HR27","HR7"]
owner-overlap: "HCF-30, HCF-31, RPT-23, PLT-31, pack_settings M213"
screens: ["Reports: Door exceptions (see applicability notice)","Dashboard tile"]
components: ["pack_door_exceptions report source","hcf.door.check_interval_days setting","hcf.door_exceptions report definition and tile"]
---

# HCF-32 - Door exception report

## Requirement

A report lists flagged doors with (a) a prohibited hardware type, (b) no check recorded in the licensee's interval, (c) a failed check with no closed work order. Priority Should.

## Grounding

Tag: NET-NEW. Basis main 09ddf9dd, paths relative to `backend/src/<Project>`.

- Report definitions name a registered source (`Reporting/PackReportingHandlers.cs:69-93`, registry `:103,158`); no door source exists (not found by `door|prohibited` in Reporting).
- Failed step and follow-up order: `Work/WorkOrderStepService.cs:202-203,246`.
- Interval has one owner: protected pack setting via `Config/PackSettingsPackHandler.cs:12` (reasoned draft plus second administrator; Fleet example `fleet.pack.json:2870`).

## Design

Code: one registered read-only source `pack_door_exceptions` under the caller's RLS and site scope; rows per flagged door with `exception_kinds[]`, last check, interval and its source; kind (a) from the same evaluator as HCF-30; (b) only when `hcf.door.check_interval_days` is set, else an `interval_not_set` row; (c) latest result fail and follow-up order not closed with closeout. Filters in the source: site, building (location subtree), kind, date range (HR14). Titles carry the applicability notice tag, no verdict words (HCF-47). Export through the export service. No stored state, no audit for reads. Foreign sites 404.

## Acceptance

### HCF-32-AC1: three kinds, one row
- **Given** door D-114 (corridor flag, roller latch), D-120 (flagged, last round 45 days ago, interval 30 days) and D-121 (flagged, failed latching item, follow-up order still open)
- **When** Dev Patel runs the report
- **Then** each door appears once with kinds `prohibited_hardware`, `no_check_in_interval` and `failed_check_open_order`, and a flagged healthy door D-122 is absent

### HCF-32-AC2: interval not set (negative)
- **Given** the setting `hcf.door.check_interval_days` is not set
- **When** the report runs
- **Then** no `no_check_in_interval` kind is derived and one `interval_not_set` row appears so nothing is hidden

### HCF-32-AC3: closed follow-up clears the kind
- **Given** D-121's follow-up order is closed with closeout
- **When** the report re-runs
- **Then** D-121 no longer shows kind (c)

### HCF-32-AC4: cross-org and wording
- **Given** org B flagged doors and the exported file
- **When** org A runs and exports the report
- **Then** no org B door appears, a site the caller cannot see answers 404, and the export header contains the applicability notice and none of the words compliant, compliance status or score

## Deviations and open points

None beyond the round spec section 11.

## Deferred

A door check calendar or reminder (licensee PM reminders cover it).

## Build notes (Run 13b R3)

Resolved in round R3 (commits 2b4c7dc8 red-first tests and the R3 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR3*Tests.cs, Tests.Structural/Run13bRoundR3Tests.cs and Tests.Unit/Healthcare/ValueCheckRulesTests.cs. Forks F1550 to F1558 in the run status file.

Data-model limit (stated, FX3-7): a door round recorded on a work order is attributed to every door on that order (a work order step names no asset line when the round is not repeated per asset); a round covering several doors therefore counts as a check of each of them, and a failed item marks each of them until its follow-up closes. Use one order per door, or a repeat-per-asset round, when the attribution must be per door.
