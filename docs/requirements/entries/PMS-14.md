---
id: PMS-14
title: "Suspend, resume and retire a PM"
module: "Preventive maintenance (PMS)"
priority: Must
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B1.md section 2 row PMS-14; Addendum Run 4 D10, D12, D24; grounding_A.md section 3 (asset status events)"
parent: "PMS-14 (Module B). Round R2."
decisions: ["Addendum D12", "Addendum D10", "Addendum D24", "PD1", "PD1 accepted 2026-10-31"]
owner-overlap: "PMS-21 clocks (open clock decisions), WOM-47 out of service, PMS-01 state table, PMS-13 retire approval for regulated, INV reservations (Run 5 events)"
screens: ["scr-pm-suspend", "scr-pm-detail"]
components: []
---

# PMS-14 - Suspend, resume and retire

## Requirement

Full source text: "A PM can be suspended, resumed or retired with a reason. An asset set to out of service (WOM-47) or retired suspends its non-regulated PMs automatically and records it. Regulated PMs and deadline clocks (PMS-21) are exempt from auto-suspend and keep running, because the shop visit is often when the inspection happens. Regulated clocks are exempt from the automatic suspend; a pack-defined pause (PEN-04) is not an automatic suspend. A non-regulated PM can opt in to keep running (PEN-12). Before an asset is retired or disposed, every open clock needs a recorded decision (complete, close with reason, or transfer); retire is blocked until each has one. Return to service shows all overdue regulated items and open clocks before the status can be set back (PR03 3.4). Suspend and retire release parts reservations (PR03 5.4). (Accepted by the Orchestrator 2026-10-31, PD1.)"

Screens: scr-pm-suspend (dialog: suspend, resume, retire with the open-order decision), scr-pm-detail (status chip, instance list). Permission area: scheduling (scheduling.suspend to suspend and resume, scheduling.administer to retire, scheduling.approve for a regulated retire under PMS-13). Events: `scheduling.pmschedule.suspended`, `.resumed`, `.retired`; `scheduling.pminstance.skipped` and `.rebased`; clock decisions use the existing `workorders.clock.*`.

REUSE (confirmed): asset status events and out-of-service episodes (`backend/src/Wrenchwell.Data/OutOfServiceEpisodes.cs`, `app.asset_status_event`), asset status in_service | out_of_service | standby | retired | disposed; the per-org sweep job host (`backend/src/Wrenchwell.Hosting/OrganizationJobs.cs`) to react to asset events; `workorders.clock.*` events; the child-asset rule of Run 2 (retire or transfer of a parent needs edit rights at every child's site). NET-NEW: the PM state table transitions with guards, per-instance suspend states (manual, auto cause), the retire decision on open orders and open clocks recorded and audited, domain events pm.suspended, pm.retired, pm.rescheduled with a no-op parts adapter (Run 5 consumes) and a test that they fire (D12, D22).

State table (part of the PM schedule table in PMS-01): Active to Suspended (scheduling.suspend; reason required; optional end date), Suspended to Active (scheduling.suspend; resume re-bases the next due per the PM's rule: fixed goes to the next anchor on or after the resume date, floating counts from the resume date; missed cycles during suspension are recorded as a gap, not overdue), to Retired (scheduling.administer; guard: a decision recorded for each open order and each open clock: cancel, keep, or convert; regulated retire also via PMS-13 approval). Auto-suspend by asset events applies to non-regulated instances only, with the cause recorded; regulated PMs and open clocks keep running.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: regulated clocks are never auto-suspended; retire is blocked while a clock lacks a decision [V grounding_B1 PMS-14].
- Marcus Delacroix [SME]: resume after a long suspension must not dump three overdue orders on the planner [V AC5 of the draft].
- Rosalie Thibodeaux [SME]: open orders of a suspended PM stay visible to the assignee until the planner cancels them [INF].
- Return-to-service sign-off display is WOM-47 territory; this entry only supplies the overdue regulated list through an interface [INF].
- Roles/audit/retention: RS. Every suspend, resume and retire is audited with reason and cause (human or system); retired PMs are retained, never purged (D25).

## Acceptance

### PMS-14-AC1: Manual suspend with reason

- **Given** an Active non-regulated PM and a user with scheduling.suspend at the PM's site
- **When** they suspend it with a reason and an end date
- **Then** the state is Suspended, `scheduling.pmschedule.suspended` is audited with reason and actor, no new orders generate during suspension, and the domain event pm.suspended fires to the no-op parts adapter

### PMS-14-AC2: Asset out of service suspends only non-regulated instances

- **Given** an asset with one non-regulated and one regulated PM instance and an open leak clock
- **When** the asset is set out of service
- **Then** the non-regulated instance auto-suspends with cause "asset out of service" audited by the system actor, the regulated instance and the clock keep running and may go overdue, and the planner gets one notice

### PMS-14-AC3: Resume re-bases without a pile of overdue orders

- **Given** a fixed monthly PM suspended for three months
- **When** it is resumed
- **Then** the next due is the next anchor on or after the resume date in the site zone, no three overdue orders are created, the gap is recorded on pm_cycle, and `scheduling.pmschedule.resumed` is audited

### PMS-14-AC4: Retire needs a decision per open order and open clock (negative)

- **Given** a PM with two open orders and an asset with an open leak repair clock
- **When** a user with scheduling.administer tries to retire the asset's PM without choosing a decision for each
- **Then** the retire is refused naming each undecided item, and with decisions cancel, keep and convert recorded the retire succeeds and `scheduling.pmschedule.retired` carries the decisions

### PMS-14-AC5: Regulated retire needs approval

- **Given** an Active regulated PM
- **When** an Administrator with scheduling.administer requests retire
- **Then** it becomes a PMS-13 proposal approved by a different person before the state changes, and the PM keeps generating until approved

### PMS-14-AC6: Transferred asset changes the zone

- **Given** an asset moved to a site in another time zone
- **When** the next due is recomputed
- **Then** it is computed in the new site's zone, history is unchanged, and open orders stay with their original dates

### PMS-14-AC7: Permission, site and tenant isolation (negative)

- **Given** a Planner without scheduling.suspend, a user at another site, and a user of organization B
- **When** each tries to suspend the PM
- **Then** the Planner gets 403 with the control disabled and a reason, the other two get 404, and the state does not change

## Out of scope here

Return-to-service sign-off wizard (WOM-47); parts reservation release (Run 5 consumes the events); clock chaining (PMS-21).

## Open questions

- What happens to open orders of a suspended PM (lean: stay open, planner may cancel).
- Resume re-base for floating PMs (lean: count from the resume date).

## Test notes

backend: state table, auto-suspend handler on asset events, retire guard, event firing test with the no-op adapter, isolation class. e2e: suspend and resume on scr-pm-suspend.

## Progress note (Run 4 R2)

- Built in R2 (commits 49fcf81, 2106713 and the R2b commit): AC1, AC4, AC5, AC7 built and tested (suspend/resume/retire with per-item decisions; regulated retire through an approved "Retire:" proposal, fork K33).
- Remaining: AC2 (asset out of service suspends non-regulated instances) and AC6 (transferred asset) need the R3 sweep; AC3's order-level part (no pile of orders) is proven at generation in R3. The entry stays Open until then (fork K31).

## Progress note (Run 4 R3)

- R3 adds AC2 (asset out of service suspends only non-regulated instances, resumes on return) and AC6 (transferred asset follows the new site zone): PmGenerationTests PMS14_AC2/AC6; after downtime one order, not a pile (PMS10_AC2). Remaining: AC3 'the gap is recorded on pm_cycle' (outcome suspended_excluded exists in the schema but is not written on resume). Stays Open.

## Resolution (Run 4)

- Evidence: Run 4 round R4 (R4a backend, R4c gaps, R4b frontend; the R4 commit) on branch feature/20261104-wrenchwell-run4. R2/R3 built AC1, AC2, AC4-AC7; R4 adds AC3's gap record (resume writes one suspended_excluded pm_cycle row per key due during the suspension, window from suspended_at, no orders) and the parts events on suspend/retire/reschedule. Tests: PmLeftoverTests K54, K51; PmLifecycleTests PMS14_AC3.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
