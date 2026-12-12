---
id: HCF-15
title: "A life-safety test PM is regulated only with a typed source and effective date"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "F6"
round: "R1"
status: Resolved
source: "F6 file row HCF-15 (PMS-01, PMS-03, PMS-13; REG [V] 482.41(e)(1); SME:WF, MD); grounding G2 (HCF-15); Addendum HR2"
tag: REUSE
decisions: ["HR2", "RR2", "D4", "PMS-13"]
owner-overlap: "HCF-14 (same PM), HCF-17 (protected attributes), HCF-50 (regulated PMs exempt from auto-suspend, R3)"
screens: ["PM schedule form (as built)", "Proposal inbox for PM changes (as built)"]
components: ["PmScheduleSupport validation (as built)", "PmScheduleService proposal_required path (as built)"]
---

# HCF-15 - A life-safety test PM is regulated only with a typed source and effective date

## Requirement

A PM from a template can be marked regulated and given a hard maximum interval. The system requires the licensee's source text and effective date before the regulated flag is saved, and applies the PMS-13 approval to any later change. The product supplies no interval.

Priority (F6): Must (Pack-1).

## Grounding

Tag: REUSE (PMS-01, PMS-03, PMS-13 built). Wording gap only.
- Save-time refusal at `Scheduling/PmScheduleSupport.cs:97-102` (verified on main 09ddf9dd, lines 99-101): "A regulated PM needs the source citation of its interval."; "A regulated PM needs the date its interval took effect."; never consolidated; the hard maximum is required when regulated (about :90-93); `hardMaxAction` block|warn; regulated early completion defaults to from-previous-due.
- Change control: protected names `PmScheduleSupport.cs:32-45`; editing an Active or Suspended regulated PM's protected fields returns 409 `proposal_required` (`PmScheduleService.cs:142-149`), approved by another person; retire likewise (`:448`).
- Variance: F6 says a PM "can be marked regulated and given a hard maximum"; the core REQUIRES the hard maximum on a regulated PM. Kept as built (stricter).

## Design

- No code. The pack ships no PM and no interval (HR2); the licensee's PM form carries the gate.
- Tests (red-first, Healthcare-named so the pack's behavior is pinned): regulated PM with no citation refused (422 `sourceCitation`), no effective date refused (`intervalEffectiveDate`), no hard maximum refused; a later change to the interval of an Active regulated life-safety PM returns 409 `proposal_required`, an approval by a different person applies it, by the author is refused; shipped content has no interval.
- Audit: PM schedule events as built, including the proposal and decision. Permissions: `pm.manage`; approve needs a second person. Foreign PM ids 404. Concurrency: row version on the schedule; two simultaneous proposals leave one open proposal.
- No migration.

## Acceptance

### HCF-15-AC1: no source text, the save is refused (source acceptance)
- **Given** Marcus drafting a PM on class "Sprinkler system" marked regulated with interval 3 months, hard maximum 4 months, citation empty
- **When** he saves
- **Then** 422 with `sourceCitation` "A regulated PM needs the source citation of its interval." and nothing is written

### HCF-15-AC2: effective date and hard maximum are required too
- **Given** the same PM with citation "Customer program section 7" but no effective date, then with the date 2026-01-01 but no hard maximum
- **When** saved each time
- **Then** the first is 422 `intervalEffectiveDate`; the second is 422 on the hard maximum; with all three present it saves and audits

### HCF-15-AC3: later change needs a second person
- **Given** the saved Active regulated PM and a change of interval from 3 to 6 months by Marcus
- **When** he saves the edit, then a different planner approves the proposal
- **Then** the save is 409 `proposal_required` and the PM keeps 3 months; the approval by another person applies 6 months with both persons in the audit; an approval by Marcus himself is refused

### HCF-15-AC4: the product supplies no interval
- **Given** the pack switched on
- **When** a user opens the new-PM form for a life-safety class
- **Then** interval, citation and hard maximum are empty; no starter value is offered

### HCF-15-AC5: foreign organization control (negative)
- **Given** a Bravo planner and an Alpha regulated PM id
- **When** Bravo reads or proposes a change to that id
- **Then** 404 same body as an unknown id; control: Bravo's own PM, 200

### HCF-15-AC6: replay of a proposal
- **Given** a proposal with operation key `prop-0001`
- **When** sent 3 times
- **Then** one proposal row exists

## Deferred

Mid-year frequency change keeps old instances on their version (as built by PMS-13). Nothing new.

## Build notes (Run 13b R1)

Resolved in round R1 (commits 6e3a6010 tests, 74efb2c6 code and the R1 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR1*Tests.cs and Tests.Structural/Run13bRoundR1Tests.cs, HealthcarePackStructureOnlyTests.cs.
