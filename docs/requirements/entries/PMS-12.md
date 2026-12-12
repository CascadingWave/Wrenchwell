---
id: PMS-12
title: "Completion, next due and skip"
module: "Preventive maintenance (PMS)"
priority: Must
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B1.md row PMS-12; Addendum v1 D11; grounding_A.md sections 1 and 4"
parent: "PMS-12 (Module B). Evidence SME:MD, SME:WF. Round R3."
decisions: ["Addendum D3", "Addendum D4", "Addendum D5", "Addendum D11", "DB1", "PD15"]
owner-overlap: "PMS-02 (due arithmetic), PMS-03 (hard max), PMS-16 (finding), PMS-10 (generation), PMS-14 (suspend), PLN-14 (facts)"
screens: ["scr-pm-detail"]
components: []
---

# PMS-12 - Completion, next due and skip

## Requirement

Full source text: "Completing a PM updates the next due date; floating PMs recalculate from the actual completion. A PM can be skipped only with a reason and permission; a skip releases the parts reservations of that work order (PR03 5.4). Completion cases (PR03 4.5): fixed, early: next due stays on the fixed schedule and the early completion is recorded. Fixed, on time or late: next due stays on the fixed schedule; a late completion is counted late. Floating: next due is recalculated from the actual completion date. Regulated: the hard maximum (PMS-03) is measured from the previous completion; whether early completion resets the clock is set per rule (to be set with a practitioner); a regulated PM is not floating (PMS-02)."

Screens: scr-pm-detail (instance, cycles, skip action), work order detail (existing; the skip action and the PM origin chip). Permission area: scheduling (skip of a non-regulated cycle needs scheduling.edit; skip of a regulated cycle needs scheduling.approve and a second approval by a different person).

REUSE: the work order state table `Work.Contracts\WorkOrderStateTable.cs` (completion is a transition event consumed by the instance), audit writer in the caller's transaction, `IBusinessClock`/site date. NET-NEW: the completion handler on the instance (idempotent on work order id), skip transition and reason list, the early-completion rule per PM, and the `scheduling.pminstance.completed` / `skipped` events. The parts release is the `wo.parts_planned` family event with a no-op adapter in Run 4 (D12), so skip emits the event and a test proves it fires.

Decision (D11): advance on completion of the generated order. Fixed: next due from the due date; Floating: from the completion date (site-local). Early completion of a regulated PM does not extend compliance by default (next due still counts from the previous due date; RS). Late completion is counted late and the next anchor stays; if the next anchor is already past, the cycle generates immediately flagged overdue (catch-up policy, D10). Skip needs a reason and permission, keeps the cycle key (never regenerated), and is audited. A completion date corrected by addendum recomputes next due and keeps the original.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: fixed means the calendar owns the date; floating means completion owns it; mixing them in one PM confuses planners [V DB1].
- Walter Fontaine [SME]: early completion must never quietly extend a regulated deadline; skipping a regulated cycle needs a second person [V D11].
- Anil Raman [SME]: record early, on time and late as facts for interval tuning [INF].
- Whether "completed" or "closed" is the trigger is [U]; lean Completed (closeout level satisfied), idempotent by order id.

## Acceptance

### PMS-12-AC1: Fixed schedule, early and late

- **Given** a fixed monthly instance due 15 Apr
- **When** the order is completed on 10 Apr, and in another instance on 20 Apr
- **Then** both have next due 15 May, the first is recorded early, the second counted late, and `scheduling.pminstance.completed` is audited with the causing order

### PMS-12-AC2: Floating recalculates from completion

- **Given** a floating 30-day instance with min and max window
- **When** it is completed on 20 Apr, however late
- **Then** next due is 20 May (never beyond the hard max if one applies) and the recomputation is audited with before and after

### PMS-12-AC3: Regulated early completion does not extend

- **Given** a regulated annual PM, last done 1 Jun 2025, due 1 Jun 2026
- **When** it is completed on 1 May 2026 with the default early rule
- **Then** next due counts from the previous due date (1 Jun 2027), the hard maximum is measured per the PM's stored rule, the rule applied is recorded on the cycle, and it is flagged for Owner as an RS default

### PMS-12-AC4: Skip needs reason and permission (negative)

- **Given** a user with scheduling.view only and another with scheduling.edit
- **When** the first tries to skip, and the second skips with no reason
- **Then** both are refused (permission, then an inline error on the reason field) and nothing changes; a skip with a reason by the second user records `scheduling.pminstance.skipped`, advances the instance per mode, keeps the cycle key, and emits the parts-release event

### PMS-12-AC5: Regulated skip and idempotent completion

- **Given** a regulated cycle, and an order completed twice by a retry
- **When** a planner with only scheduling.edit tries to skip the regulated cycle, and the completion handler runs twice
- **Then** the skip is refused until a different person with scheduling.approve approves, and the instance advances exactly once

### PMS-12-AC6: Corrected completion and tenant isolation

- **Given** a closed order whose completion date is corrected by addendum, and a user in another organization
- **When** the addendum is saved and the other user requests the instance
- **Then** next due and hard max are recomputed with the original retained, and the other organization receives 404

## Out of scope here

Real stock reservation release (Run 5); the finding at completion is PMS-16.

## Open questions

- Early-completion reset rule for regulated PMs (practitioner; default does not extend).
- Trigger definition: Completed vs Closed.

## Test notes

backend: advance table by mode, catch-up when next anchor already past, idempotent on order id. api: permission and 404. integration: parts-release event fires.

## Progress note (Run 4 R3)

- Built in R3: AC1-AC5 (fixed, floating and regulated advance on completion; skip with reason and permission; regulated skip request approved by another person; idempotent completion; a non-regulated cycle not yet generated can be skipped and is recorded skipped, fork K46; regulated needs the generated cycle). Tests: PmCompletionTests PMS12_*, PmR3GapTests PMS12_K46 x2, vitest pm-r3b, E2E run4-r3. Remaining: AC6 (a corrected completion date by addendum does not yet recompute the next due) and the parts-release event of AC4 (no parts contract until Run 5). Stays Open.

## Resolution (Run 4)

- Evidence: Run 4 round R4 (R4a backend, R4c gaps, R4b frontend; the R4 commit) on branch feature/20261104-wrenchwell-run4. R3 built AC1-AC5; R4 adds AC6 (a completion date corrected by the Run 3 addendum path raises completion_corrected: the cycle keeps completed_local_date, appends to corrections and sets corrected_completed_local_date; next due and hard max recomputed per mode; other organization 404) and the AC4 parts-release event (IPmPartsEvents.OrderReleased on skip and cancel; no-op adapter until Run 5). Reopen of a completed cycle (K47) and retire convert (K48) also built. Tests: PmLeftoverTests (K47, K48, K50, K51), PmR4SiblingTests, PmCompletionTests PMS12_*.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).

## Gate 4 hardening (Run 4)

- Evidence: Gate 4 commits 43bcc15 (Compliance/Security fixes, M057) and 5d72177 (self-close review fixes) on branch feature/20261104-wrenchwell-run4. G4-A3: a regulated skip request and its rejection are audited in the same transaction (scheduling.pminstance.skipped, skip_state requested or rejected; ruling K161, with the self-review note CR-3 left to the Orchestrator). Disclosed edit: PmCompletionTests skip audit counts. Tests: Gate4Stream1Tests G4A3_*.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the Gate 4 head); not yet live-verified in an orchestrator walk (Gate 5).

## Review fix round 1 (Run 4)

- Evidence: Review fix round 1 commits fa29172 and 49833e5 on branch feature/20261104-wrenchwell-run4. F1: a closeout Return (Completed -> In progress) restores the cycle like a Reopen. A non-regulated cycle is reopened and its progress restored. A regulated cycle keeps its first completion (K47), with audit cause order_returned_regulated_kept. A re-completion advances once. F2: Decline of a generated PM order cancels the cycle with cause order_declined (M058) through the cancel path; OpenOrderCount and the instance state are right, and a regulated instance is not advanced (CY4). F5: a corrected completedAt needs an explicit offset and may not be before the order's creation or first start; the K50 next-due recompute follows the accepted value. Tests: ReviewFix1Tests F1_*/F2_*/F5_*.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the round head); not yet live-verified in an orchestrator walk (Gate 5).

## Review fix round 2 (Run 4)

- Evidence: Review fix round 2 commit (see the round 2 STOP IDLE) on branch feature/20261104-wrenchwell-run4. G1 (K175): the corrected completion's floor is the first start event, else the first status event; an imported order may be corrected back to its recorded historical completion; never CreatedAt. Tests: ReviewFix2Tests G1_*.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the round head); not yet live-verified in an orchestrator walk (Gate 5).

## Review fix round 3 (Run 4)

- Evidence: Review fix round 3 commit (see the round 3 STOP IDLE) on branch feature/20261104-wrenchwell-run4. H3 (K183): a completed_at correction with no status history to anchor it is refused 422. C4 (K184, Ruling for Owner, RS): an imported order's correction cannot go before its imported completion. Tests: ReviewFix3Tests H3_*.
- Disposition: resolved, verified by automated tests (red-first at d38e672 plus siblings, full regression at the round head); not yet live-verified in an orchestrator walk (Gate 5).
