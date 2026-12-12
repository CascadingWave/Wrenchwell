---
id: WOM-63
title: "Project progress and closing"
module: "Work orders (WOM) - Projects (E6)"
priority: Could
phase: run4
slice: S3
status: Closed
source: "Business_Requirements/cmms-business-requirements-J-competitive-gap-additions.md J3 WOM-63; W/grounding_B2.md section 2 WOM-63"
parent: "WOM-63 (Module J, supersedes WOM-56). Round R8."
decisions: ["Addendum D23", "Addendum D24"]
owner-overlap: "WOM-61 (state table and close), WOM-62 (roll-ups), RPT (project_id as report filter, slice S5)"
screens: ["scr-prj-detail", "scr-prj-list"]
components: []
---

# WOM-63 - Project progress and closing

## Requirement

Full source text: "A project shows progress (work orders by status, overdue count) and can be filtered in reports. Closing a project closes no work order and overrides no sign-off or approval. Roll-ups and lists respect per-site permissions: a user sees only the sites they can view".

Screens: scr-prj-detail (progress, status counts, close action), scr-prj-list. Permission area: projects.view; close and cancel need projects.administer (Supervisor and Administrator).

Build-if-capacity rule (Could): build only in R8 after WOM-61 if capacity remains. If not built, record the deferral reason: Could priority, 1.0 = Must + Should, parts need Run 5, budget needs reporting (Addendum D23).

REUSE: work order status counts and overdue logic (WorkOrderOverdue, site date), site scope and RLS, project state table from WOM-61 [V grounding_A sections 2, 4]. NET-NEW: the progress query (percent complete = (completed + closed) / non-cancelled, formula shown), the cross-site partial-view notice, closing guard behavior. The `project_id` report filter waits for the reporting slice.

Decision: closing a project changes only the project status. Open orders remain open and unchanged, are listed in the warning, and no sign-off or approval is overridden (RS: conservative). After close, new links are blocked. Reopen is not provided in Run 4. Roll-ups and lists never include totals from sites the caller cannot view. Audit: `projects.project.closed` (carries open order count), `projects.project.cancelled`.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Brennan [SME]: closing a project must never close a regulated order underneath [V Module J].
- Priya [SME]: a partial view must say it is partial rather than show a wrong total [V grounding_B2].
- Edge cases [INF]: cancelled orders excluded from the denominator; an overdue count uses site-local dates.

## Acceptance

### WOM-63-AC1: Progress figures

- **Given** a project of 10 orders: 6 closed, 3 in progress, 1 overdue
- **When** the detail screen loads
- **Then** it shows 60 percent with the formula and an overdue count of 1

### WOM-63-AC2: Partial view across sites

- **Given** a user with access to Site A only on a two-site project
- **When** they open the project
- **Then** only Site A orders and totals show with a "partial view" notice, and Site B orders are absent from counts

### WOM-63-AC3: Close overrides nothing

- **Given** a project with 3 open orders, one regulated and awaiting a signature
- **When** an authorized user closes the project
- **Then** all 3 orders stay open and unchanged, no signature or approval is changed, and `projects.project.closed` records the open count

### WOM-63-AC4: Close needs the administer verb (negative)

- **Given** a Planner without projects.administer
- **When** they press Close or call the API
- **Then** the button is disabled with a reason and the API answers 403; a linking attempt on a Closed project is refused with 422

### WOM-63-AC5: Tenant isolation

- **Given** organizations A and B
- **When** a B user requests an A project progress
- **Then** the answer is 404

## Out of scope here

Reopening a project; report filter by project_id (reporting slice).

## Open questions

- None.

## Test notes

backend: progress formula, partial-view filter. api: 403/404/422. built only if WOM-61 is built.

## Resolution (Run 4)

- Evidence: Run 4 round R8 (backend, frontend, demo and docs; the R8 commit) on branch feature/20261104-wrenchwell-run4. Progress and closing: counts by status and overdue with a whole-number percent over visible orders, partial view without a hidden count, close needs projects.administer (Planner 403) and overrides nothing (no order, signature or approval changes; open_orders_at_close recorded), tenant isolation. Tests: ProjectRollupTests (WOM63_*), ProjectTests; vitest prj-r8; E2E run4-r8.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
