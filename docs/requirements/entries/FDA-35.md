---
id: FDA-35
title: "Equipment that supports a preventive control gets stricter handling"
module: "Pack D Food (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R7"
status: Resolved
source: "F2 file row FDA-35 (REG 117.140(a), 117.150(a)(1), (b)(1); DB1, DB3; SME:MD, WF); grounding G5 (FDA-35); Addendum PD22, PD32"
tag: PARTIAL
decisions: ["PD22", "PD1", "PD32", "DB1", "DB3", "D4", "D8", "HR17"]
owner-overlap: "FDA-34 (control reference), FDA-17 and FDA-25 (R6, customer PMs targeted by flag), FDA-28 (R6, return gate), PMS-22 (escalation), FDA-56 (R8, automation limits)"
screens: ["assets/:id (flag)", "notifications"]
components: ["flag_definitions food.supports_preventive_control", "IWorkOrderFailureObserver (Work.Contracts)", "FoodControlFailureObserver", "notification type food_control_equipment_failure", "class_config_fallback return_with_overdue"]
---

# FDA-35 - Equipment that supports a preventive control gets stricter handling

## Requirement

**Equipment that supports a preventive control gets stricter handling.** An asset flagged "supports a preventive control" has its PMs treated as regulated-style: hard maximum if the customer sets one, early warning, escalation, never consolidated (DB3). A breakdown or a failed inspection on such an asset notifies the food safety role at once (in-app and email), because the customer's corrective action steps may apply. The notice does not say any control failed. Acceptance (F2): a failure work order on a flagged asset sends the notice; an overdue PM escalates through PMS-22. Priority: Must (Pack-1). Source: 21 CFR 117.140(a), 117.150(a)(1), (b)(1); DB1, DB3; SME:MD, WF.

## Grounding

Tag: PARTIAL. Re-verified on main 6bc2978c unless marked.

- Flag definitions and the person-only set with audited refusal `assets.packflag.refused`; flag-keyed class fallback (`Assets/PackContentHandlers.cs:14-70`, `Assets/ClassConfigFallback.cs:19-47`; shape `healthcare.pack.json:124-150`). PM target by flag, regulated PMs never consolidated, hard maximum and citation required (per grounding, not re-read: `PmContracts.cs:41`, `PmScheduleSupport.cs:90-102`).
- No hook exists for a created work order; a newly failed step is at `Work/WorkOrderStepService.cs:198-208`; rules cannot read regulated facts and are not pack data (per grounding).
- Work order sources include `failed_step`, `follow_up`, `calibration` (`Work.Contracts/WorkOrderContracts.cs:328-345`); closeout level `breakdown` exists (`WorkOrderStateTable.cs:53`).

## Design

- Flag `food.supports_preventive_control` (protected, person-only with a reason) with `class_config_fallback.return_with_overdue`.
- `IWorkOrderFailureObserver` in `Work.Contracts`, called in the creating transaction when a failure work order is created, a step newly fails, or an inspection fails; the Food observer runs inside a savepoint, sends `food_control_equipment_failure` once per source (dedupe `food_control_failure:<kind>:<id>`), audits `food.control.failure_noticed`, and never blocks the order, step or inspection.
- Fixed text: "A failure was recorded on equipment that supports a control. Review it against your own plan." No sentence says a control failed or food is affected. In-app and email, no SMS.
- Stricter PM handling is the existing regulated PM the customer makes (flag-targeted, typed citation, hard maximum, early warning, PMS-22 escalation). R7 ships no PM and no interval.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Planner lens (Marcus Delacroix persona): the customer makes the PMs regulated; the pack must not decide an interval [SME]. Quality lens (Walter Fontaine persona): notice wording must not read as an admission that a control failed [SME].

## Acceptance

### FDA-35-AC1: failure work order on a flagged asset notifies
- **Given** Alpha Foods, site Plant 1, pasteurizer PS-01 carrying the flag, and Priya Nair holding the food safety role
- **When** a technician's checklist step on PS-01 fails and a follow-up order is created
- **Then** Priya receives one in-app and email notice with the fixed text, `food.control.failure_noticed` is audited once with the source ids, and the order and the step are saved as normal

### FDA-35-AC2: no notice for an unflagged asset, pack off, or observer failure (negative)
- **Given** an unflagged conveyor CV-4, and the same flagged PS-01 at a site where the food pack is off
- **When** a failure order is created on each, and separately the observer throws on PS-01 at Plant 1
- **Then** no notice is sent for CV-4 or at the pack-off site; when the observer throws the failure order is still created, the error is logged, and no partial notice row remains

### FDA-35-AC3: replay and several sources send one notice per source
- **Given** a failed step that already sent a notice
- **When** the step is re-recorded five times, two at once, and then the inspection of PS-01 fails
- **Then** one notice exists for the step and one for the inspection (two in total), each with its own dedupe key

### FDA-35-AC4: the flag is person-only (negative)
- **Given** an automation rule, an import batch and an API key each trying to set the flag on CV-4
- **When** each runs
- **Then** each is refused, `assets.packflag.refused` is written, and the flag is not set; Priya setting it with a reason succeeds

### FDA-35-AC5: tenant isolation and PM escalation
- **Given** Bravo's flagged asset and Nadia Cole of Bravo, and a regulated customer PM targeted at the flag with Alpha's hard maximum passed
- **When** a failure order is created on Bravo's asset, and Alpha's PM is overdue
- **Then** the notice goes only to Bravo's food safety role and none to Alpha's Priya; Alpha's PM escalates through PMS-22 and is not consolidated with another PM

## Resolution (Run 15 R7)
Resolved in the Run 15 R7 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R7 STOP IDLE); evidence: tests FDA35_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
