---
id: HCF-16
title: "Test results are inspection records"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "F6"
round: "R1"
status: Resolved
source: "F6 file row HCF-16 (WOM-48, WOM-14, WOM-47, PMS-16; REG [V] 482.41(a)(1), (d)(2); SME:WF, MD); grounding G2 (HCF-16); Addendum HR2"
tag: REUSE
decisions: ["HR2", "D4", "D2a", "WOM-30"]
owner-overlap: "HCF-14 (template), HCF-24 (restoration needs a linked inspection record, R2), HCF-42 (addenda only, R4), HCF-50 (out of service, R3)"
screens: ["Work order checklist (as built)", "Inspection record view (as built)"]
components: ["inspection_record and inspection_reading (as built)", "WorkOrderStepService on_fail handling (as built)", "OutOfServiceService.SetByCheckAsync (as built)"]
---

# HCF-16 - Test results are inspection records

## Requirement

Each test or inspection is a core inspection record: date and time of occurrence, performer, asset identifier as it was then, result, readings with units. A failed item can create a follow-up work order and, for classes the licensee chooses, set the asset out of service. "Nothing found" is an explicit one-tap finding. The record cannot be edited, only corrected.

Priority (F6): Must (Pack-1).

## Grounding

Tag: REUSE (all four sub-behaviors built); one wording difference.
- Record: `app.inspection_record` and `app.inspection_reading` (M037; `Data/HandWritten/Checklists.cs:368-440`): `OccurredAt` with late-entry flag and reason, inspector, `EquipmentIdentifier` as it was then, result pass|fail|flagged, readings with number, unit, tolerance; retention types `inspection_record` (regulated) and `inspection_reading` (`Wrenchwell.Data/Seed/system-seed.json:218-219`); written by `Work/WorkOrderInspections.cs`.
- Failed item: per-step `on_fail` none|follow_up|notify|follow_up_and_notify|out_of_service (`Work.Contracts/ChecklistContracts.cs:61-69`). `Work/WorkOrderStepService.cs:190-197`: a newly failed out_of_service step creates the follow-up order and sets the asset out of service in the same transaction through `OutOfServiceService.SetByCheckAsync` (`Assets/EquipmentR12.cs:143`; person only; audit `assets.outofservice.set_by_check`).
- Nothing found: `WorkOrderStepService.NothingFoundAsync` (`:531-565`, audit `checklists.step.nothing_found`); closeout needs an explicit finding (`Work/CloseoutService.cs:243`).
- Variance (ruling): F6 says "only given an addendum". The inspection record is frozen and a correction is a NEW superseding record (`Checklists.cs:368-372`; `WorkOrderInspections.cs:64` `SupersedesId`); both versions stay visible. Addenda exist on pack records and tracker instances only. Kept as built; disclosed.
- Fleet and HVAC `completion_sources` cannot be used: a tenant PM cannot carry it (G2); a licensee PM completes on work order completion.

## Design

- Data only: the licensee's template step marks `on_fail` per class (the "classes the licensee chooses" are template data, not code); starter empty templates keep all steps absent.
- Tests (red-first, on a Healthcare fixture): failed step with `follow_up` creates a linked work order; failed step with `out_of_service` also sets the asset out of service, person-only; "nothing found" writes one `checklists.step.nothing_found` row; a closed inspection record cannot be edited (409) and a correction is a superseding record with both visible; a failure from a rule or import cannot set the result.
- No migration, no route. Permissions: `work_orders.execute`; foreign inspection ids 404.

## Acceptance

### HCF-16-AC1: failed item creates a follow-up work order (source acceptance)
- **Given** work order PM-EP-0007 for asset "Emergency power source 1" with template step "Transfer under load" (`on_fail: follow_up`) and Tomas Reyes performing
- **When** he marks the step fail with reading "transfer time" 14 s and completes the work order
- **Then** an inspection record exists with occurred-at, inspector Tomas, identifier as then "EPS-001", result fail and reading 14 s; a follow-up work order is linked; the record accepts no edit (409), only a superseding record

### HCF-16-AC2: out of service on fail, person only
- **Given** the same template with `on_fail: out_of_service` for step "Battery pack test"
- **When** Tomas fails that step, and separately a rule tries to fail it
- **Then** the asset goes out of service with `assets.outofservice.set_by_check` audited; the rule attempt is refused and audited; return to service follows HCF-50 (R3)

### HCF-16-AC3: nothing found is explicit
- **Given** a work order with no findings
- **When** Tomas closes it without a finding, then taps "nothing found"
- **Then** the first close is refused (explicit finding required); the second writes one `checklists.step.nothing_found` row and closes

### HCF-16-AC4: correction keeps both versions (variance control)
- **Given** a closed inspection record with a wrong reading 41 instead of 14
- **When** a supervisor files a correction
- **Then** a new record with `SupersedesId` is created; both are readable; the original is unchanged

### HCF-16-AC5: foreign organization control (negative)
- **Given** a Bravo user and an Alpha inspection record id
- **When** Bravo calls `GET /inspection-records/{id}`
- **Then** 404 same body as an unknown id; control: Bravo reads its own, 200

### HCF-16-AC6: replay
- **Given** a completion submitted with operation key `done-0007`
- **When** it is resent 3 times
- **Then** one inspection record and one follow-up order

## Deferred

Addendum (not superseding record) on checklist inspection records: not built; disclosed difference (the tracker path has addenda for regulatory PMs).

## Build notes (Run 13b R1)

Resolved in round R1 (commits 6e3a6010 tests, 74efb2c6 code and the R1 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR1*Tests.cs and Tests.Structural/Run13bRoundR1Tests.cs, HealthcarePackStructureOnlyTests.cs.
