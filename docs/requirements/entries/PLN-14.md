---
id: PLN-14
title: "KPI data capture"
module: "Planning (PLN)"
priority: Must
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B2.md row PLN-14; grounding_B1.md PMS-11 and Q10; Addendum v1 D3, D19"
parent: "PLN-14 (Module B). KPI definition versioning per RPT-08. Round R3."
decisions: ["Addendum D3", "Addendum D11", "Addendum D19", "DG2"]
owner-overlap: "PMS-11 (overdue rule and definition version), PMS-10, PMS-12, PLN-04 (freeze flags), PLN-02 (reschedule counts), Run 6 reports"
screens: ["scr-pm-compliance"]
components: []
---

# PLN-14 - KPI data capture

## Requirement

Full source text: "KPI data capture: due date, completion date, planned flag, frozen-schedule flag, break-in flag (PLN-04, separate from the reactive flag), and the overdue rule, so PM compliance, schedule compliance, planned work and backlog can be computed and each shown with its formula. PMs generated after the freeze are excluded from break-in counts. The KPI definition is versioned and results are snapshotted by version (PMS-11)."

Screens: scr-pm-compliance (read-only cycle facts view and API; no KPI computation, that is Run 6). Permission area: scheduling (scheduling.view; scheduling.export for CSV (Auditor, Supervisor)).

REUSE: work order columns `planned_work`, `broke_into_schedule`, `kpi_excluded`, `imported`, `due_date` in `backend\src\Wrenchwell.Data\Migrations\Sql\M030_WorkOrderCore.sql` [V grounding_A]; `PlanningSeams` in `Work.Contracts\ListContracts.cs`; `IScheduleFreezePoint` (first consumer arrives with PLN-04). NET-NEW: the `pm_cycle` fact table (D3) with due, generated_at, completed_at (local date plus instant), trigger kind, outcome, regulated flag, grace applied, KPI definition version, site time zone, and the read-only view.

Decision (D19): capture only. Facts are written at generation and completion in the same transaction as the event. A KPI definition version is stored with each snapshot row and old rows never change. Imported orders are excluded by default (kpi_excluded). Reschedule counts and break-in flags are persisted (PLN-02, PLN-04). Retention: `pm_cycle` is a compliance fact, no purge (D25, RS). Audit: facts follow the events already named (`scheduling.pmcycle.generated`, `.consolidated`, `.suppressed`, `.missed`).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Raymond Guidry [SME]: the formula is visible next to any number built from these facts [V DG2].
- Anil Raman [SME]: capture local dates and the on-time result at completion; never rewrite history when a definition changes [V].
- Priya Nair [SME]: one owner per fact; imports excluded by default [V].
- Whether reopened orders create a new fact row or amend the open one is [U]; lean amend with the original retained.

## Acceptance

### PLN-14-AC1: Local date on time

- **Given** a cycle due 10 Mar at a site in America/Chicago
- **When** the order is completed at 23:50 local (UTC 11 Mar)
- **Then** the fact row stores completed local date 10 Mar, the instant in UTC, result on time, and the site time zone id

### PLN-14-AC2: Definition version stays with the snapshot

- **Given** version 1 (grace 0) captured a late result for a 12 Mar completion
- **When** version 2 (grace 2) becomes current
- **Then** the version 1 snapshot stays late, a new capture under version 2 would be on time, and each row names its version

### PLN-14-AC3: Post-freeze generation is not a break-in

- **Given** a frozen week and an order generated into it by the sweep
- **When** the facts are captured
- **Then** frozen flag is true and break-in flag is false; a manual add after the freeze point sets break-in true with `scheduling.schedulefreeze.breakin` audited

### PLN-14-AC4: Imported and cancelled facts (negative)

- **Given** an imported historic order and a cancelled PM order
- **When** the cycle view is opened
- **Then** the imported order is excluded from KPI rows by default, the cancelled outcome is listed with its counting rule, and no row is ever deleted

### PLN-14-AC5: Read access and isolation

- **Given** facts in organizations A and B and a Site A-only user with scheduling.view
- **When** the user opens scr-pm-compliance and requests an out-of-site or organization B cycle by id
- **Then** only Site A rows appear and the other ids answer 404

## Out of scope here

Computation of PM compliance, schedule compliance, planned work and backlog (Run 6).

## Open questions

- Reopened order handling (lean amend, keep original).

## Test notes

backend: capture in same transaction, version stored, flags matrix. api: 404.

## Progress note (Run 4 R3)

- Built in R3: AC1, AC2, AC5 and the cancelled half of AC4 (pm_cycle facts with the site-local completion date, KPI version snapshot, scoped facts route, cancelled outcome listed and never deleted). Tests: PmCompletionTests PLN14_AC1/AC5, PMS11_AC4, PmR3GapTests PLN14_AC4. Remaining: AC3 (frozen-week break-in flag) needs the schedule freeze, not built yet; the imported half of AC4 needs work order import (PMS-18). Stays Open.

## Progress note (Run 4 R4)

- R4 changes nothing here. Remaining: AC3 (frozen-week break-in flag) needs PLN-04 (Round R6); the imported half of AC4 needs a work order import (none in Run 4 so far). Stays Open.

## Resolution (Run 4)

- Evidence: Run 4 round R6a (backend, frontend; the R6a commit) on branch feature/20261104-wrenchwell-run4. R3/R4 built AC1, AC2, AC5 and the cancelled half of AC4; R6a adds AC3 (a PM generated into a frozen week carries the frozen flag and planned flag with break-in false; a manual add after the freeze is a break-in) and the imported half of AC4 (an imported historic order - Run 3 WOM-44 import - never appears in the cycle facts), plus the facts FrozenScheduleFlag, RescheduleCount and LastRescheduleReason from schedule_change. Tests: FreezeTests (PLN14_AC3), PlnKpiImportTests, PmR3GapTests PLN14_AC4, PmCompletionTests.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
