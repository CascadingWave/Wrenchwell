---
id: PMS-08
title: "Combined or nested PMs"
module: "Preventive maintenance (PMS)"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B1.md row PMS-08 and Q4; Addendum v1 D9, D10"
parent: "PMS-08 (Module B). Evidence SME:MD. Round R3."
decisions: ["Addendum D9", "Addendum D10", "DB3"]
owner-overlap: "PMS-10 (generation), PMS-11 (consolidation counting), PMS-12 (completion), PMS-03 (regulated stays separate), PMS-01"
screens: ["scr-pm-form", "scr-pm-detail"]
components: []
---

# PMS-08 - Combined or nested PMs

## Requirement

Full source text: "Combined or nested PMs: tasks at different frequencies stack into one work order per asset visit."

Screens: scr-pm-form (parent and child links, consolidation window), scr-pm-detail (child task groups and consolidated cycles). Permission area: scheduling (scheduling.edit to link; scheduling.approve not needed for non-regulated links).

REUSE: the job plan reference (checklist template version pinned, D1) and `app.checklist_template` steps in the Work module; the one creation routine for the single stacked order. NET-NEW: parent/child PM links, consolidation window, child task groups on the order, and the `consolidated` outcome on `pm_cycle`.

Decision (D9): a parent PM absorbs due child PMs of the SAME asset into one order with child task groups; the window is the same due date or overlap within lead time [INF]. Each source schedule advances separately on completion. The cycle of an absorbed child is recorded Consolidated on `pm_cycle` (`scheduling.pmcycle.consolidated`). Never across assets. Never for regulated PMs: a regulated task keeps its own order, record, hard max and clock. A skipped task group leaves only that child schedule unadvanced.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: the annual visit covers the monthly tasks; one asset visit, one order [V].
- Walter Fontaine [SME]: a regulated task is never hidden inside a stack [V DB3].
- Anil Raman [SME]: an included task is reset only if its task group was completed [V].
- The merge window definition is [U]; lean same due date or lead-time overlap.

## Acceptance

### PMS-08-AC1: Stacked visit

- **Given** a monthly PM and a quarterly PM on the same asset, both due in March
- **When** the sweep generates
- **Then** one order exists with both task groups, the child cycle is recorded Consolidated, and `scheduling.pmcycle.consolidated` is audited

### PMS-08-AC2: Each schedule advances separately

- **Given** the stacked order
- **When** it is completed
- **Then** the next due dates of both schedules advance by their own rules

### PMS-08-AC3: Skipped group

- **Given** the quarterly task group is skipped with a reason
- **When** the order is completed
- **Then** the quarterly next due is unchanged, the monthly advances, and the skip is audited

### PMS-08-AC4: Regulated never consolidated (negative)

- **Given** a regulated PM falling in the same window as a non-regulated parent
- **When** the sweep generates
- **Then** the regulated cycle gets its own order with its own hard max, and the link is refused with a message if a user tries to nest it

### PMS-08-AC5: Not across assets or tenants

- **Given** two assets with PMs in the same window and a schedule in organization B
- **When** generation and an out-of-site view are tried
- **Then** each asset gets its own order, nothing crosses organizations, and an out-of-site schedule id answers 404

## Out of scope here

Kits and parts (Run 5).

## Open questions

- Merge window definition.

## Test notes

backend: consolidation matrix, regulated exclusion. e2e: stacked order view.

## Progress note (Run 4 R3)

- Built in R3: AC1, AC2, AC4 and the cross-asset half of AC5 (a child PM due the same day on the same asset is absorbed into the parent's order with both checklists; each schedule advances by its own rule; never regulated; never across assets). Tests: PmCompletionTests PMS08_AC1/AC4. Remaining: AC3 (skipping one task group inside the stacked order) not built; the parent link is not yet on the PM API (set by SQL in tests). Stays Open.

## Resolution (Run 4)

- Evidence: Run 4 round R4 (R4a backend, R4c gaps, R4b frontend; the R4 commit) on branch feature/20261104-wrenchwell-run4. R3 built AC1, AC2, AC4; R4 adds AC3 (POST /scheduling/pm/cycles/{id}/skip-group on a consolidated child: child skipped with cancel_cause skipped_group, next due unchanged, parent advances, audit skipped with group) and the parent link on the PM API with validation (K52) and the form field; AC5 out-of-site schedule 404 as for every PM route. Tests: PmLeftoverTests K52/K53, PmCompletionTests PMS08_AC1/AC4, vitest pm-r4b (parent field, Skip task group).
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
