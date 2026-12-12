---
id: PMS-10
title: "Generation: lead time, generate-now, look-ahead"
module: "Preventive maintenance (PMS)"
priority: Must
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B1.md row PMS-10 and cross-row Q4, Q5, Q8; grounding_A.md sections 1 and 2; Addendum v1 D2, D3, D10, round R3"
parent: "PMS-10 (Module B). Evidence SME:MD, SME:RT."
decisions: ["Addendum D2", "Addendum D3", "Addendum D4", "Addendum D10", "DB2"]
owner-overlap: "PMS-01 (definition, targets), PMS-02 (due dates), PMS-11 (open-order rule), PMS-12 (completion), PMS-14 (suspend), PMS-15 (season), PLN-04 (freeze), PLN-08 (exclusions), PMS-17 (look-ahead demand)"
screens: ["scr-pm-lookahead", "scr-pm-detail"]
components: []
---

# PMS-10 - Generation: lead time, generate-now, look-ahead

## Requirement

Full source text: "Generation: work orders are created a set number of days before due (lead time per PM, default 14 days), with generate-now and a look-ahead list of upcoming PMs (30, 60, 90 days). Work orders generated after the schedule freeze are not break-ins (PLN-04)."

Screens: scr-pm-lookahead (upcoming cycles 30/60/90 days, group by week or asset, generate-now button), scr-pm-detail (cycles and generated work orders). Permission area: scheduling (scheduling.view for the look-ahead; generate-now needs scheduling.generate (registry, addendum A1); the sweep runs as the system actor).

REUSE: the one creation routine `WorkOrderCreation.CreateFromAsync` in `backend\src\Wrenchwell.Modules.Work\WorkOrderCreation.cs` (idempotent by client uuid and payload equality, system actor allowed, source `pm`, `generated`, `pm_schedule_id` already declared) reached through a NEW interface `IWorkOrderGenerator` in Work.Contracts (D2); the Worker per-org loop `backend\src\Wrenchwell.Hosting\OrganizationJobs.cs` with `IUnitOfWork.RunAsync` and the system actor pattern (`WorkOrderClockJobs.cs`); `IClock`, site date from `WorkOrderNotices.SiteDateAsync`. NET-NEW: the generation job class, the `pm_cycle` table with unique (org_id, instance_id, cycle_key) (M047), the real FK from work order to pm_schedule and the immutable `pm_cycle_id`, and the look-ahead query. Grounded by search for "pm_schedule", "recurrence", "cron": no hits other than the columns named.

Decision: the sweep is a pure function of instance state and "today" in the SITE zone (D4, D10); it runs on the periodic cycle and at startup. Generation inserts the `pm_cycle` row with ON CONFLICT DO NOTHING, creates the work order and advances next_due in one transaction; the work order id is derived from the cycle row; generate-now uses the same key (D3). A savepoint per instance keeps one bad instance from failing the org cycle. Orders start Draft or Approved per the PM's `auto_approve` setting; the system actor never approves (D2). The look-ahead is computed, not stored, and shows the hard-max date beside the target date for regulated PMs. Audit: `scheduling.pmcycle.generated` (actor kind system, or human for generate-now), `scheduling.pminstance.created` when a class target resolves a new asset. Missed-cycle handling and open-order handling are the rules of PMS-11 and D10, tested here.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: generate at due minus lead time and never materialise further ahead; the look-ahead shows what is coming without creating clutter [V grounding_B1 Q4].
- Rosalie Thibodeaux [SME]: show technicians only what is due soon; 500 orders must not become 500 notices (digest, see PLN-10) [V].
- Walter Fontaine [SME]: after worker downtime a regulated PM generates immediately, flagged overdue, and is never silently skipped [V D10].
- Colette Landry [SME]: "today" is the site-local date; the sweep must run after each site's local midnight, so it is hourly or finer [INF].
- Whether technicians may see a generated order before its lead window is [U]; lean: the order appears at the lead window, not earlier.
- Generate-now permission verb is scheduling.generate (addendum A1); Planner and Supervisor hold it.

## Acceptance

### PMS-10-AC1: Lead window in the site zone

- **Given** an Active instance due 30 Jun at a site in America/Chicago with lead time 14 days and a user with scheduling.view
- **When** the sweep runs at 15 Jun 23:00 and again at 16 Jun 00:30 site time
- **Then** no order exists after the first run, exactly one order exists after the second with due date 30 Jun, source pm, generated true, a `pm_cycle` row, and `scheduling.pmcycle.generated` is audited with actor kind system

### PMS-10-AC2: Missed cycles after worker downtime

- **Given** a fixed weekly instance and a worker that was down for three weeks (two cycles missed) and a regulated monthly instance whose lead window opened during the downtime
- **When** the worker restarts
- **Then** the non-regulated instance gets ONE order for the latest overdue cycle and the earlier cycles are recorded as missed on `pm_cycle` (`scheduling.pmcycle.missed`, counted late), the regulated instance generates immediately flagged overdue, and nothing is silently skipped

### PMS-10-AC3: Idempotent retry and generate-now

- **Given** an instance with a generated order for cycle key 2027-06-30
- **When** generate-now is clicked twice, the sweep runs twice concurrently on two workers, and a failed transaction is retried
- **Then** exactly one order and one `pm_cycle` row exist for that key, the second generate-now shows the existing order, and an advisory lock per org means only one worker runs the org at a time

### PMS-10-AC4: Open order from the previous cycle (negative)

- **Given** the previous cycle's order is still open when the next lead window opens, consolidation is off, and two orders are already open for the instance
- **When** the sweep runs
- **Then** no third order is created (cap of 2 open per instance), the instance carries a visible flag, and for a regulated PM the cap and consolidation are not applied (it generates and is never suppressed)

### PMS-10-AC5: Freeze, season and suspension

- **Given** a week that is Frozen (PLN-04), a suspended PM, and a cycle outside the seasonal window (PMS-15)
- **When** the sweep runs after the freeze point
- **Then** the order generated into the frozen week is not flagged break-in, the suspended instance generates nothing, and the out-of-window cycle is deferred to the window start

### PMS-10-AC6: Look-ahead, scope and isolation

- **Given** instances in two sites and a user with scheduling.view at Site A only; a second organization with its own instances
- **When** the user opens scr-pm-lookahead with 90 days selected and requests an out-of-site instance by id
- **Then** only Site A cycles are listed, regulated rows show target and latest-allowed dates, the out-of-site id answers 404, and organization B rows are never returned

## Out of scope here

Parts reservations (Run 5; `wo.parts_planned` event only, D12/D22); condition triggers (PMS-06).

## Open questions

- Generate-now permission verb scheduling.generate (settled by addendum A1).
- Technician visibility before the lead window (lean: not before).

## Test notes

backend: pure function of state and today across downtime, unique cycle key, advisory lock, savepoint per instance. integration: two workers, regulated flag. api: 404 across sites and organizations. e2e: generate-now twice.

## Resolution (Run 4)

- Evidence: Run 4 round R3 (R3a 9368d6b; R3b and the R3 close commit) on branch feature/20261104-wrenchwell-run4. PmGenerator sweep (lead window in the site zone, catch-up with missed cycles, per-org advisory lock, INSERT ... ON CONFLICT on uq_pm_cycle_instance_key, order id = cycle id), Generate now, look-ahead API and scr-pm-lookahead. Tests: Integration Run4/PmGenerationTests (PMS10_AC1-AC6, O7 concurrent/restart/retry, DST spring-forward E1, month-end E2, heartbeat); vitest pm-r3b (look-ahead, Generate now once); E2E run4-r3 (desktop chain, phone look-ahead 320 px).
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
