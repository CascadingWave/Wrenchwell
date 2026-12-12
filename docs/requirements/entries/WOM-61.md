---
id: WOM-61
title: "Project entity"
module: "Work orders (WOM) - Projects (E6)"
priority: Could
phase: run4
slice: S3
status: Closed
source: "Business_Requirements/cmms-business-requirements-J-competitive-gap-additions.md J3 WOM-61; W/grounding_B2.md section 2 WOM-61 and Q4"
parent: "WOM-61 (Module J, supersedes WOM-56). Round R8."
decisions: ["Addendum D23", "Addendum D24", "Addendum D25"]
owner-overlap: "WOM-62 (roll-ups), WOM-63 (progress and closing), WOM-03 project work order type, parent_work_order_id (follow-ups, untouched)"
screens: ["scr-prj-list", "scr-prj-form", "scr-prj-detail"]
components: []
---

# WOM-61 - Project entity

## Requirement

Full source text: "A project groups related work orders (for example a shutdown or a major repair) with a name, owner, sites, planned start and end, and status. Work orders can be parent and child within a project. A project is not a Gantt scheduler in version one".

Screens: scr-prj-list, scr-prj-form, scr-prj-detail. Permission area: projects (projects.view, projects.create, projects.edit, projects.administer). Baseline: Planner all but administer; Supervisor adds projects.administer; Technician sees only the project name on an order.

Build-if-capacity rule (Could): build minimally in the LAST round (R8) only if R1 to R7 finish with capacity. If not built, the entry records the deferral reason: Could priority, 1.0 = Must + Should, parts need Run 5, budget needs reporting (Addendum D23). Status at build time: either Open with built evidence, or Open marked deferred with that reason.

REUSE: the seeded `project` work order type (baseline-config.json), `parent_work_order_id` (used only for follow-ups today and untouched here), site scope and RLS, audit writer [V grounding_A section 4, 7]. NET-NEW: the `project` entity (no table exists; grounded by search: project = seed type plus one comment), nullable `project_id` on `work_order` (new migration), membership, three screens (lazy routes).

Decision: minimal entity, no Gantt, dependencies or kitting. One project per order. Orders are linked and unlinked by a person with projects.edit. Closing a project changes only its status (WOM-63). Owner leaving prompts reassignment. No user delete; retention follows D25 where applicable.

State table, project (Draft > Active <> On hold > Closed | Cancelled):

| From | To | Event | Roles | Guard | Timer |
|---|---|---|---|---|---|
| Draft | Active | activate | projects.edit | name, owner, sites set | none |
| Active | On hold | hold | projects.edit | reason | none |
| On hold | Active | resume | projects.edit | none | none |
| Active or On hold | Closed | close | projects.administer | open orders listed, none auto-closed | none |
| Draft, Active or On hold | Cancelled | cancel | projects.administer | reason | none |

Audit: `projects.project.created`, `projects.project.edited`, `projects.project.activated`, `projects.project.held`, `projects.project.closed`, `projects.project.cancelled`, `projects.membership.added`, `projects.membership.removed`.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: shutdowns need grouping long before they need a Gantt [V grounding_B2].
- Rosalie Thibodeaux [SME]: technicians see the project name and nothing more [V Module J].
- Edge cases [INF]: a child whose parent is in another project is rejected; depth at most 3 with no cycles; a child outside the project dates warns.

## Acceptance

### WOM-61-AC1: Link orders to a project

- **Given** a Planner with projects.edit and an Active project "Boiler shutdown"
- **When** they link five orders
- **Then** the project lists five members, the name shows on each order, and `projects.membership.added` is audited per link

### WOM-61-AC2: Cross-project parent refused (negative)

- **Given** a child order whose parent belongs to another project
- **When** the user links the child
- **Then** the link is refused with the reason and nothing changes

### WOM-61-AC3: Close lists open orders

- **Given** a project with open child orders
- **When** an authorized user closes it
- **Then** a warning lists the open orders, the project becomes Closed, no order changes, and `projects.project.closed` is audited

### WOM-61-AC4: Permission and site scope

- **Given** a Technician and a Planner limited to Site A
- **When** the Technician calls the project create API and the Planner opens a Site B-only project
- **Then** the first gets 403 and the second gets 404

### WOM-61-AC5: Tenant isolation

- **Given** organizations A and B
- **When** a B user requests an A project id
- **Then** the answer is 404

## Out of scope here

Gantt, dependencies, kitting; roll-ups (WOM-62).

## Open questions

- Whether to build at all: decided at the start of R8 by remaining capacity.

## Test notes

backend: link rules (depth, cycles, one project per order). api: 403/404. isolation test class with negative control for project. e2e only if built.

## Resolution (Run 4)

- Evidence: Run 4 round R8 (backend, frontend, demo and docs; the R8 commit) on branch feature/20261104-wrenchwell-run4. Project entity (M056 app.project, state Draft / Active / On hold / Closed / Cancelled with a state trigger; nullable work_order.project_id, parent_work_order_id untouched): link orders (bulk, per-order refusals), a work order and its parent never in different projects (refused in SQL both directions, 422), close lists the open orders and closes none, projects.* permissions with site scope (404 outside), tenant isolation; scr-prj-list / scr-prj-form / scr-prj-detail under one lazy parent and one Work orders menu item. Tests: ProjectTests, R8IsolationTests, Run4RoundR8Tests; vitest prj-r8, menu-run4-r8; E2E run4-r8.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).

## Gate 4 hardening (Run 4)

- Evidence: Gate 4 commits 43bcc15 (Compliance/Security fixes, M057) and 5d72177 (self-close review fixes) on branch feature/20261104-wrenchwell-run4. G4-C4: a project site removal never lists order numbers outside the caller's view and needs projects.edit at that site. Cheap gap: the work order list has a Project filter and Add work order has a Project field (lazy; bundle 597.12 kB). Tests: Gate4Stream3Tests, wo-project-pick-g4.spec.ts.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the Gate 4 head); not yet live-verified in an orchestrator walk (Gate 5).
