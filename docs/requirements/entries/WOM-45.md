---
id: WOM-45
title: "Link to the PM and a generated flag on work orders (seam only)"
module: "Work Orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R7 (R7a red f66cc0f; R7 code commit); full suite 4111 passed (r7_full) with the one stale count fixed and re-run 47/47, frontend 776/776, E2E 168 (e2e_r7_full2 158 plus r7a/r7b/shell-ux1 re-run in full), 0 failed requests on 41 Run 3 pages, initial bundle 599.96 of 600 kB; on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 59; grounding_B1 WOM-45 and section 3 item 12; Architecture Addendum Run 3 D1"
parent: "WOM-01 (work order) and the Module B PMS rows"
decisions: ["D1"]
owner-overlap: "Module B (Run 4) owns PM schedules and generation; this row owns the stored link and flag"
screens: ["scr-wom-detail", "scr-wom-list"]
components: []
---

# WOM-45 - Link to the PM and a generated flag on work orders (seam only)

## Requirement

Recurring work orders belong to the PM module; each generated order carries a link to its PM and a "generated" flag. Run 3 builds the seam only: NET-NEW nullable `pm_schedule_id` (no foreign key target exists until Module B; a plain uuid column, constraint added by Module B) and boolean `generated` default false on work_order (Addendum D1). Nothing in Run 3 generates an order. The detail screen (scr-wom-detail) shows a "Generated from PM" line only when the link is set; the list (scr-wom-list) offers a "Generated" filter column that is empty in Run 3. Behaviour arrives with Module B.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: an order keeps its PM link even after the PM is edited or retired, so history stays traceable [V grounding_B1 WOM-45 seed 2].
- Anil Raman [SME]: generated implies planned work for reporting (WOM-07) [V grounding_B1 WOM-45 seed 3].
- Priya Nair [SME]: the link must not leak across tenants; the column is org-scoped like the row [INF].
- REUSE: work_order table and org RLS pattern from R1; NET-NEW: two columns and display.

## Acceptance

### WOM-45-AC1: Link and flag stored and shown

- **Given** a work order row whose `pm_schedule_id` and `generated` were set by a test fixture (Module B absent)
- **When** a viewer opens scr-wom-detail
- **Then** it shows "Generated from PM" with the PM reference and a Generated badge; an order without a link shows neither

### WOM-45-AC2: Manual creation cannot set the flag

- **Given** a planner on scr-wom-add
- **When** they create an order, or post `generated: true` directly to the API
- **Then** the order saves with generated false and no PM link (the API ignores or refuses the fields with 422) and no audit event claims generation

### WOM-45-AC3: Link survives later PM edits

- **Given** a generated order and a PM record later edited or retired (fixture)
- **When** the earlier order is viewed
- **Then** it still shows the original link and flag, unchanged, and the order's audit history shows no change

### WOM-45-AC4: Generated counts as planned work

- **Given** a generated order
- **When** the planned-work value is read (WOM-07)
- **Then** it is Yes

### WOM-45-AC5: Tenant isolation

- **Given** a generated order in organization A
- **When** a user of organization B asks for it by id
- **Then** the answer is 404 with no hint

## Out of scope here

Generation of orders, PM schedules, the foreign key to the PM table, completion rules. All Module B (Run 4). Seam-only scope per grounding_B1 section 3 item 12.

## Open questions

- None for the seam. The constraint on `pm_schedule_id` is added by the Module B migration.

## Test notes

backend: columns default, API refuses manual generated. api: 404 across organizations. e2e: detail shows the line only with a link (fixture). Isolation suite: no new table.
