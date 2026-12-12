---
id: PLN-05
title: "Backlog views with aging"
module: "Planning (PLN)"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/s3_rows.md row PLN-05; W/grounding_B2.md section 1 PLN-05; Module B PLN-05 (PR03 2.4)"
parent: "PLN-05 (Module B). Round R6."
decisions: ["Addendum D15", "Addendum D17", "Addendum D24"]
owner-overlap: "PLN-06 (owns the definition of ready; this row never restates it), PLN-01 (drag from backlog to board), PLN-14"
screens: ["scr-pln-backlog"]
components: []
---

# PLN-05 - Backlog views with aging

## Requirement

Full source text: "Backlog views: ready backlog (planned, parts available, permits cleared, as defined by PLN-06) and planned backlog, with aging".

Screen: scr-pln-backlog (tabs Ready and Planned; on-hold orders shown separately). Permission area: scheduling (scheduling.view; list is limited to the sites the user can view).

REUSE: the existing table pattern with filter chips, saved filters, sticky header and row count (frontend features/work-orders wo-list), `ListContracts` planning seams (Work.Contracts ListContracts.cs:140-151), site scope lists (`SitesAsync`) [V grounding_A sections 5, 6]. NET-NEW: the backlog query over open orders joined to the PLN-06 readiness result, aging in site-local days from the planned date (buckets are rule data, not literals), pinning of regulated items near their hard maximum, a lazy route.

Decision: the Ready tab shows exactly the orders PLN-06 marks Ready; the definition is not repeated here. Formulas are labelled "interim v1" until the reporting slice. Aging uses the site zone date (D4). Regulated items within the warning window of their hard max are pinned to the top. Pagination with sticky header and row count (UI Standard 9.3, 9.6). No audit rows (reads only); no cost columns without the cost permission.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: a ready list that includes orders with unknown parts misleads the crew; parts show "not checked" until Run 5 and the order is not Ready [V grounding_B2].
- Gwendolyn Hebert [SME]: parts availability arrives with stock in Run 5 [V].
- Edge cases [INF]: user limited to one site sees one site's rows and counts; on-hold orders excluded from aging; empty state names the next step; large backlog pages without a full load.

## Acceptance

### PLN-05-AC1: Ready tab and aging

- **Given** 10 planned orders of which PLN-06 marks 4 Ready
- **When** a Planner opens scr-pln-backlog
- **Then** the Ready tab lists exactly those 4 with age in site-local days, and the Planned tab lists all 10

### PLN-05-AC2: An order leaves Ready

- **Given** a Ready order whose permit lapses
- **When** the list reloads
- **Then** the order shows under Planned with the reason from PLN-06

### PLN-05-AC3: Site scope in rows and counts (negative)

- **Given** a user limited to Site A
- **When** the backlog and its row count load, or a Site B order is requested directly
- **Then** Site B rows and counts are absent, and the direct request answers 404

### PLN-05-AC4: Regulated pinning and empty state

- **Given** a regulated order within its hard-max warning window, and a site with no planned orders
- **When** the backlog loads for each
- **Then** the regulated order is pinned first with its maximum shown, and the empty site shows an empty state with a next step

### PLN-05-AC5: Tenant isolation

- **Given** organizations A and B
- **When** a B user requests an A backlog filter or order id
- **Then** the answer is 404 and no A count appears

## Out of scope here

The definition of Ready (PLN-06); backlog KPI computation (Run 6).

## Open questions

- Age bucket boundaries: rule data, defaults to confirm.

## Test notes

backend: query with site scope and aging in site zone. api: 404 across sites and organizations. e2e: tabs, saved filter.

## Resolution (Run 4)

- Evidence: Run 4 round R6b (backend, frontend; the R6b commit) on branch feature/20261104-wrenchwell-run4. Backlog (scr-pln-backlog): Ready / Planned (not yet ready) / On hold tabs with counts, server paging, aging buckets from rule data (scheduling.backlog), regulated items near the hard maximum pinned first, readiness and hard-max chips, filter chips and saved views in the person preference store, Schedule to... per row, CSV export; site scope applies to rows and counts; isolation. Tests: BacklogReadinessTests (PLN05_*); vitest pln-r6b; E2E run4-r6b.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
