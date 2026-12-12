---
id: WOM-62
title: "Project roll-ups"
module: "Work orders (WOM) - Projects (E6)"
priority: Could
phase: run5
slice: S3
status: Closed
resolved: 2026-11-08
source: "Business_Requirements/cmms-business-requirements-J-competitive-gap-additions.md J3 WOM-62; W/grounding_B2.md section 2 WOM-62 and Q4; Run 5: Runs/Run5/work/grounding_C.md section 1a (WOM-62 roll-ups row), grounding_A.md section 1.1; Addendum Run 5 D6, D18"
parent: "WOM-62 (Module J, supersedes WOM-56). Round R8 (Run 4); RE-OPENED in Run 5 round R3 for the parts roll-up."
decisions: ["Addendum D23", "Addendum D24", "Addendum Run 5 D6", "Addendum Run 5 D18", "RS11"]
owner-overlap: "WOM-61 (membership), RPT-27 (budget line, slice S5), Run 5 parts (INV-15, INV-18, INV-24), WOM-19 and WOM-47 downtime records, WOM-18 cost roll-up"
screens: ["scr-prj-detail"]
components: ["ProjectRollup (parts component)", "CostRollup", "ProjectContracts PartsNote"]
---

# WOM-62 - Project roll-ups

## Requirement

Full source text: "A project rolls up cost, labor hours, parts and downtime from its work orders and shows planned against actual, with a link to a budget line (RPT-27). A capital or maintenance flag on the cost line keeps capital cost out of maintenance-cost percentages while still attributing it to the asset".

Screen: scr-prj-detail (roll-up panel). Permission area: projects.view for hours and counts; the platform cost permission (view_costs) for money.

Build-if-capacity rule (Could): build only in R8 if capacity remains after WOM-61. If not built, record the deferral reason: Could priority, 1.0 = Must + Should, parts need Run 5, budget needs reporting (RPT-27, slice S5) (Addendum D23). Roll-ups are the first thing deferred.

REUSE: `work_order_cost_line`, labour time entries and rates, downtime records (`asset_status_event` as single source), site scope and RLS [V grounding_A sections 3, 4; grounding_C rulings on cost columns and "Rate missing"]. NET-NEW: a read-time aggregate query (no stored totals), the `cost_class` capital or maintenance flag on the cost line (default from project, override with reason), the budget reference field.

Decision (Addendum D23): totals are computed at read time from member orders, filtered by the caller's site permissions and RLS. Parts cost shows "not yet available" until Run 5. The budget link is a reference only until RPT-27. A missing labour rate shows "Rate missing", never 0. Addenda to closed orders are reflected with an as-of date. One downtime record per interval so nothing is double counted. Audit: `projects.project.edited` when planned values or the budget reference change; the cost_class override is audited through the cost line audit with its reason (no project-specific event is in the registry; flagged).

## Run 5 re-opening (parts in the roll-up)

Why re-opened: Run 4 reported part lines but kept them outside the total ("Parts not included"; `backend/src/Wrenchwell.Modules.Work.Contracts/ProjectContracts.cs:144` PartsNote, `frontend/src/app/features/projects/prj-strings.ts:54`) because parts were text and `CostRollup.Compute` ignored part costs (`backend/src/Wrenchwell.Modules.Work.Contracts/CloseoutContracts.cs:128-130`, F96). Run 5 makes parts structured with a cost at issue and at direct purchase (D6, INV-18).

REUSE (confirmed paths): the read-time project roll-up in `backend/src/Wrenchwell.Modules.Work` (Run 4 R8, ProjectRollupTests), `work_order_part_line.unit_cost_usd`, `CostRollup`, `WorkOrderCostView.PartsText`. NET-NEW in Run 5: parts cost per member order from issued, returned and direct lines (quantity x unit cost, rounded to cents half away from zero), the `parts_known` flag per order, and the dropping of the "parts excluded" note only when every counted order has a known parts cost.

Decisions (Addendum Run 5 D6, D18, RS11): the roll-up includes parts cost only for orders CLOSED after this run whose every used line has a cost; an order closed in Run 3 or 4 keeps parts cost "Not available" (sealed records are never altered) and the panel names how many member orders are excluded for that reason; parts cost is shown only with `work_orders.view_costs`; totals stay computed at read time with no stored totals; a returned part lowers the parts cost; the caller's site scope applies. The "parts excluded" note is removed only when parts cost is known for all included orders, otherwise it stays with a count.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Anil [SME]: capital cost stays in the asset total but out of maintenance-cost percentages [V Module J].
- Raymond [SME]: planned against actual must carry the as-of date [SME].
- Edge cases [INF]: unlinking an order drops the totals and is audited; a multi-site project shows only visible sites' totals (WOM-63).
- Gwendolyn Hebert [SME]: a project parts total built from issues and direct purchases must match the ledger; a number that silently drops unknown-cost lines would mislead, so an unknown is shown as unknown [INF].
- Average-cost parts cost on orders closed after this run only is RS11, to confirm [SME].
- Roles, audit, retention: RS. No new stored totals and no new audit event for a read.

## Acceptance

### WOM-62-AC1: Live totals

- **Given** three member orders with costs 1,000, 2,000 and 500 and hours 12, 20 and 5
- **When** a user with cost permission opens scr-prj-detail
- **Then** it shows 3,500 and 37 h computed live, with the as-of time

### WOM-62-AC2: Capital cost classification

- **Given** a 2,000 cost line marked capital
- **When** maintenance-cost percentages and the asset total are computed
- **Then** the line is excluded from the percentage and included in the asset total

### WOM-62-AC3: No cost permission (negative)

- **Given** a user without the cost permission
- **When** they open the project
- **Then** money fields are absent, hours and counts show, and the API omits the fields

### WOM-62-AC4: Unlink changes totals

- **Given** a member order is unlinked
- **When** the panel reloads
- **Then** totals drop and the unlink is audited as `projects.membership.removed`

### WOM-62-AC5: Site scope and isolation

- **Given** a user limited to Site A on a two-site project, and organization B
- **When** each loads roll-ups
- **Then** Site A totals exclude Site B orders with a partial-view notice, and the B user gets 404

## Run 5 acceptance

### WOM-62-R5-AC1: Parts cost included for known orders

- **Given** two member orders closed after Run 5, one with issued parts costing 120.5000 and 30.0000 USD (two lines) and one with a direct purchase of 42.5000 USD
- **When** a user with view_costs opens scr-prj-detail
- **Then** the parts line of the roll-up shows 193.00 USD (rounded to cents half away from zero per line), the "Parts not included" note is gone for those orders, and the as-of time is shown

### WOM-62-R5-AC2: Returned part lowers the total

- **Given** an issued line of 10 units at 3.0000 USD of which 4 were returned before close
- **When** the roll-up is read
- **Then** the parts cost for the line is 18.00 USD (6 x 3.0000) and not 30.00

### WOM-62-R5-AC3: Orders closed before Run 5 stay not available

- **Given** a member order closed in Run 4 with part lines and a null parts cost
- **When** the roll-up is read
- **Then** that order's parts cost is "Not available" and is not counted as 0, the panel states "Parts cost is not available for 1 order", the sealed order is not altered, and the total is labelled as partial for parts

### WOM-62-R5-AC4: Unknown line cost keeps the order at not available

- **Given** an order closed after Run 5 with one used part line that has no unit cost
- **When** the roll-up is read
- **Then** that order's parts cost is "Not available", the known orders are still summed, and the note with the excluded count remains visible

### WOM-62-R5-AC5: Parts cost hidden without view_costs (negative)

- **Given** a user with projects.view but without work_orders.view_costs
- **When** they open the project or call the roll-up API
- **Then** no parts cost, unit cost or parts total appears in the screen or the response, and part counts and states still show

### WOM-62-R5-AC6: Site scope and isolation on parts (negative)

- **Given** a user limited to Site A on a two-site project with parts issued at Site B, and a user of organization B
- **When** each reads the roll-up
- **Then** Site A totals exclude Site B parts cost with the partial-view notice and without counting hidden orders, and the B user gets 404 with the missing-record body

### WOM-62-R5-AC7: Read-time only

- **Given** a stock issue posted after the project panel was loaded
- **When** the panel reloads
- **Then** the new cost appears, and no stored total column was written or needed

## Out of scope here

Budget line behavior (RPT-27, S5); Gantt; kitting for projects (Later); FIFO costing and variance posting (INV-14, Run 16); cost of parts on orders closed in Runs 3 and 4 (stay Not available).

## Open questions

- None carried from Run 4; Run 5: whether the partial-parts count should name the orders (lean: count only, to avoid disclosing hidden orders).

## Test notes

backend: aggregate with site filter. api: field omission and 404. built only if WOM-61 is built. Run 5: unit for parts cost rounding and return netting; integration for the known, unknown and pre-Run-5 cases, view_costs omission, site scope; amend Run3/R6aQa.cs:55 (cost partsCost null, partsText "Not available") only for orders closed after this run, with a register entry (CO-2). e2e (desktop): project with an issued part and a direct purchase, see the total. frontend unit: parts note states (prj-r8.spec extended).

## Resolution (Run 4)

- Evidence: Run 4 round R8 (backend, frontend, demo and docs; the R8 commit) on branch feature/20261104-wrenchwell-run4. Read-time roll-ups, no stored totals: other cost, labour hours and cost (rate missing flagged), part lines reported but outside the total ('Parts not included', parts are Run 5), downtime merged per asset, over the orders the caller can see; money (including the planned budget) omitted without work_orders.view_costs; unlinking changes the totals; a partial view says so without counting hidden orders (K154). AC2 capital cost classification is DEFERRED by the Projects spec itself (ruling R-J6 and section 2: cost_class needs a change to the Run 3 cost tables and has no registry audit event; budget needs reporting RPT-27, slice S5) - stated here, not silent. Tests: ProjectRollupTests (WOM62_*); vitest prj-r8; E2E run4-r8.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).

## Gate 4 hardening (Run 4)

- Evidence: Gate 4 commits 43bcc15 (Compliance/Security fixes, M057) and 5d72177 (self-close review fixes) on branch feature/20261104-wrenchwell-run4. G4-C8: one rule (CostsVisible) hides the planned budget in list, detail and edit. Tests: Gate4Stream3Tests.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the Gate 4 head); not yet live-verified in an orchestrator walk (Gate 5).

## Closure

Resolved in Run 5 R3: the project roll-up carries parts cost per order under the cutover rule inventory.costing parts_cost_cutover (K219): parts count for orders closed at or after it when every used, issued or returned line has a cost; otherwise the note says "Parts not available for n orders" and the total leaves parts out.

Evidence: Run 5 round R3 on branch feature/20261107-wrenchwell-run5 (R3 commit; red against e00159b, green R3 integration 173/173, structural 88/88, E2E run5-r3 on the Developer stack). Disposition: resolved, verified by automated tests; not yet live-verified in an orchestrator walk (Gate 5).
