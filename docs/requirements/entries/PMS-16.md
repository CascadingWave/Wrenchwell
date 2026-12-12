---
id: PMS-16
title: "PM finding at completion"
module: "Preventive maintenance (PMS)"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B1.md row PMS-16 (decision PD15); grounding_A.md sections 1 and 4; Addendum v1 D2, D21"
parent: "PMS-16 (Module B). Evidence PR03, PD15. Round R3."
decisions: ["Addendum D2", "Addendum D21", "PD15", "D4"]
owner-overlap: "PMS-12 (completion), WOM-04 closeout, existing WorkOrderFollowUps, WOM-50 (failed inspection follow-up)"
screens: ["scr-pm-detail"]
components: []
---

# PMS-16 - PM finding at completion

## Requirement

Full source text: "A PM finding is captured at completion (nothing found, minor, major); major creates a follow-up work order. No value is pre-selected; 'nothing found' is a one-tap choice recorded as an explicit finding, never a blank (accepted by the Orchestrator 2026-10-31, PR03)."

Screens: work order detail closeout (existing; the finding control on PM orders), scr-pm-detail (findings per cycle). Permission area: scheduling.view to read findings; recording follows the work order's existing closeout permission. Reports of findings per PM are Run 6.

REUSE: follow-up creation through `backend\src\Wrenchwell.Modules.Work\WorkOrderFollowUps.cs` (source `follow_up`, idempotent) which uses the one creation routine; closeout fields on the work order. Failure how_detected `pm_task` exists in `Config\Seed\baseline-config.json` line 237 [V grounding_A]. NET-NEW: the finding value (nothing | minor | major, optional note) stored on the cycle fact and the order, and the closeout requirement that a PM order carries one.

Decision: the control has no default; closing a PM order without a choice prompts, but the prompt blocks only that field and never blocks finishing safety steps (D4). Major creates exactly one linked corrective order, deduplicated per PM order. The finding level is audited with `scheduling.pminstance.completed` and the follow-up with the existing `workorders.workorder.created`. For regulated inspection closeout the finding levels map to pass/fail handling in WOM-50 (D21).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: three choices, no typing; "nothing found" must be one tap [V PD15].
- Anil Raman [SME]: findings feed interval tuning later, so a blank is worse than an explicit "nothing found" [V].
- Marcus Delacroix [SME]: major findings become backlog items, linked to the origin [INF].
- Requiring the finding on every PM order versus only when an interval is regulated is [U]; lean required for all PM orders.

## Acceptance

### PMS-16-AC1: No preselection, prompt on close

- **Given** a PM order ready to close
- **When** the closeout form opens and the user submits without choosing
- **Then** no option is preselected, the submit shows an inline error on the finding field, and the order stays open

### PMS-16-AC2: Nothing found is explicit

- **Given** a technician on a 320 px phone
- **When** they tap "Nothing found"
- **Then** the explicit value `nothing` is stored (never null), the tap target is large, and no note is required

### PMS-16-AC3: Major creates one follow-up

- **Given** a PM order with finding Major
- **When** the closeout is saved, then saved again after a network retry
- **Then** exactly one corrective order exists, linked to the PM order and asset, created by the creation routine with source follow_up, and the cycle fact records the follow-up id

### PMS-16-AC4: Safety steps are not blocked (negative)

- **Given** a PM order with all safety items done and no finding chosen
- **When** the user tries to finish the safety steps
- **Then** finishing them is not blocked by the missing finding; only closing the order asks for it

### PMS-16-AC5: Minor note and isolation

- **Given** a Minor finding with a note in organization A
- **When** the A planner opens scr-pm-detail and a user from organization B requests the cycle
- **Then** A sees level and note, no follow-up is created for Minor, and B receives 404

## Out of scope here

Findings reports and interval tuning (Run 6); offline sync (not in this release).

## Open questions

- Required for all PM orders (lean) or only inspections.

## Test notes

backend: dedupe of follow-up per order, closeout validation. e2e: @phone one-tap flow.

## Resolution (Run 4)

- Evidence: Run 4 round R3 (R3a 9368d6b; R3b and the R3 close commit) on branch feature/20261104-wrenchwell-run4. Closeout PM finding (pmFinding nothing|minor|major, no default; 422 pm_finding_required), Major creates exactly one linked follow-up (idempotent), safety steps never blocked by the missing finding, level and note on the PM detail Cycles tab. Tests: PmCompletionTests PMS16_AC1-AC3, PmCloseoutSiblingTests, PmR3GapTests PMS16_AC4; vitest work-orders-r3b and pm-r3b PMS16_AC5 (Developer sibling test); E2E run4-r3 (closeout Minor with a note).
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
