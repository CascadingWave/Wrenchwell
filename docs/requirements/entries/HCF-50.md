---
id: HCF-50
title: "Regulated PMs and clocks keep running out of service; return and retire decisions"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "F6"
round: "R3"
status: Resolved
source: "F6 row HCF-50; G2 HCF-50; Addendum HR17"
tag: REUSE
decisions: ["HR17","HR6","PD1","PMS-14","D4"]
owner-overlap: "HCF-11, HCF-17 (R1), HCF-19..25 (R2), HCF-51, OverdueRegulatedReader, ReturnToServiceGate"
screens: ["Return to service dialog (existing)","Retire dialog (existing)","Asset status"]
components: ["class pack_config retire_guards and return_with_overdue","flag class_config_fallback","OverdueRegulatedReader list_open"]
---

# HCF-50 - Regulated PMs and clocks keep running out of service; return and retire decisions

## Requirement

Life-safety regulated PMs and open impairment clocks are exempt from auto-suspend. Return to service for a life-safety asset shows every overdue regulated item and open impairment before the status can change. Retiring a life-safety asset needs a recorded decision for each open clock. Priority Must.

## Grounding

Tag: REUSE. Basis main 09ddf9dd, paths relative to `backend/src/<Project>`.

- Auto-suspend: only non-regulated instances follow an asset out of service (`Scheduling/PmGenerator.cs:194-199`); no clock pauses on an asset status event unless its template names `pause_event_code` (`Work/ClockEventStarter.cs:95-98`).
- Return: `Scheduling/OverdueRegulatedReader.cs:50-85` (breached only, `:67`); `ReturnToServiceGate` (`Assets/EquipmentR12.cs:218`) reads it only when the class `pack_config` has `return_with_overdue` (`:262`, `:275`); warn with reason 409 `overdue_regulated_reason_required` or block via `block_flags`.
- Retire: class `retire_guards` (`ClassPackConfigContracts.cs:106,121`), `Work/RegulatedClockDisposalGuard.cs`, `Scheduling/RegulatedPmCycleGuard.cs:14-60`, decision per blocker (`Assets/AssetDisposal.cs:24-100`, 409 `retire_blocked`).
- Real gaps: class-keyed config misses licensee-defined classes (generator, fire alarm); reader omits an OPEN impairment not yet past the limit.

## Design

Data on each life-safety class (R1): `retire_guards ["open_regulated_clock","open_regulated_pm_cycle","open_out_of_service"]`, `return_with_overdue {block_flags: [], notice, reason_min: 10, reason_max: 1000}` (warn with a reason, never block). Code, additive and generic: (1) flag definition content key `class_config_fallback` read by `ReturnToServiceGate` and the retire path when the class has no `pack_config`, keyed by a pack flag the asset carries (the life-safety flag ships the same blocks); (2) `OverdueRegulatedReader` option `list_open` from record-type `clock_governance`, listing an open (running, extended, paused) regulated clock with state `open`. Tests: no impairment or fire watch clock template names a pause event; PD1 pinned on a class with no `pack_config`. Conditional M293 if flag definitions are typed rows. Tenant: asset ids of other orgs 404. Concurrency: status change uses the asset row version (409).

## Acceptance

### HCF-50-AC1: return to service lists overdue items and an open impairment
- **Given** emergency generator G-7 (licensee-defined class, life-safety flag) out of service with an overdue regulated monthly test and open impairment IMP-12 at hour 6
- **When** Maria Ortega returns it to service
- **Then** the dialog lists both items, a reason shorter than 10 characters is 409 `overdue_regulated_reason_required`, and a reason of 24 characters completes the return with the reason in the audit

### HCF-50-AC2: clocks and PMs keep running (source acceptance)
- **Given** the regulated PM and the impairment clock above
- **When** G-7 is set out of service
- **Then** the regulated PM instance and the clock are neither suspended nor paused, and a non-regulated PM on G-7 is suspended as before (negative control)

### HCF-50-AC3: retire needs a decision per open clock
- **Given** G-7 with one open impairment clock and one regulated PM cycle
- **When** it is retired
- **Then** 409 `retire_blocked` lists two blockers, and retiring with a recorded decision for each succeeds with `assets.retire` audit; an asset without the life-safety flag retires without the guard

### HCF-50-AC4: cross-org and structure
- **Given** asset G-901 of org B and the loaded impairment clock templates
- **When** org A returns G-901 to service and the structural test runs
- **Then** 404 identical to an unknown id, and no clock template names `pause_event_code`

## Deviations and open points

D4 (warn with reason, not block) is a ruling for Owner; O6 (R2 field names) in the round spec.

## Deferred

Blocking return (block_flags) for life-safety classes; clock pause on asset events.

## Build notes (Run 13b R3)

Resolved in round R3 (commits 2b4c7dc8 red-first tests and the R3 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR3*Tests.cs, Tests.Structural/Run13bRoundR3Tests.cs and Tests.Unit/Healthcare/ValueCheckRulesTests.cs. Forks F1550 to F1558 in the run status file.
