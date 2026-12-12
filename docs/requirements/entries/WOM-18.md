---
id: WOM-18
title: "Cost computed per work order from labor, parts and other costs, in USD"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R6 (R6a red 26ceb49, code 7caca55, E2E fix fd23497; R6b red 26f5bef, code and R6 close commit); full suite 3811/3811 (unit 1432, structural 187, integration incl. Run3 1270), frontend 738/738, E2E 154/154 on a fresh database (run3-r6a, run3-r6b green; MOB-24 3 taps measured by the Playwright harness at 320 x 640, not practitioner-validated), 0 failed requests on 36 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3 s2_rows.md WOM-18; cmms-business-requirements.md line 75; Architecture Addendum v1 D15; round R6"
parent: "Row: 'Cost is computed per work order from labor (rate times time), parts and other costs, in USD. Rates are admin-defined.'"
decisions: ["D15", "Q7", "INV-14", "DEC USD"]
owner-overlap: "WOM-18 owns the roll-up and the rate table; WOM-17 supplies time; WOM-21 supplies part lines (placeholder in Run 3); asset cost of ownership consumes the result"
screens: ["scr-wom-detail", "scr-wom-closeout"]
components: []
---

# WOM-18 - Cost roll-up per work order

## Requirement

Source row text (grounding_B1.md, WOM-18): "Cost is computed per work order from labor (rate times time), parts and other costs, in USD. Rates are admin-defined." Priority Must, phase 1a, evidence CMP 4/4; DEC USD. Decisions: Q7 (USD only; part cost comes from the parts master and costing rule, work orders do not set price); INV-14 (cost on a closed order never altered).

Scope in Run 3: labor = hours on `time_entry` (WOM-17) times a rate snapshot. Decision (D15, ruling for the open question in grounding_B1 section 3 item 21): rate is defined per role with an effective date, and the rate in force at the entry's occurred-at is copied onto the entry. Parts cost is PARTIAL by design: the parts list is the placeholder of WOM-21, so the parts line reads 'not available' and never 0 until Run 5. Other costs are manual cost lines (description, amount in USD) on the order. Currency is USD only.

Reuse status: EXTEND `Modules.Assets/CostOfOwnership.cs:28-35, 71-73` (lines `work_order_labor`, `work_order_parts`, `work_order_other` currently state `provided_with_work_orders`, never shown as 0; frontend `features/asset-records/cost.ts:15,33`): supply real labor and other values, keep parts as not available. REUSE audit and the closed-order freeze pattern (`app.tg_custody_returned_freeze` in `M028_Custody.sql`). NET-NEW: `labor_rate` table (role, rate, effective_from, retired) and `work_order_cost_line`.

Screens: cost panel on scr-wom-detail and a summary on scr-wom-closeout. Permission area: work_orders with a cost-view verb (work_orders.view_costs) and administer for rates. Decision (RS, roles): technicians and the Operator role do not see rates or cost; planners, supervisors, Administrators and auditors do.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Raymond Guidry [SME]: he needs one trusted number with a path to why; a rate change must not rewrite last month [V grounding_B1 WOM-18].
- Gwendolyn Hebert [SME]: a part return reduces cost by the issue cost, not today's cost (applies from Run 5) [V grounding_B1].
- Rosalie Thibodeaux [SME]: technicians never see rates (MOB-26 seed 3) [V grounding_B2 MOB-26].
- Walter Fontaine [INF]: a reopen cannot undo cost already posted on a closed order (INV-14) [V grounding_B1 WOM-31].
- Whether rates are per person or per role is [U] in the source; the role-with-effective-date lean is recorded as a Decision.

## Acceptance

### WOM-18-AC1: Labor from rate times time

- **Given** a role rate of 40 USD per hour effective before the entry and 2 hours logged by a technician of that role
- **When** a planner opens the cost panel on scr-wom-detail
- **Then** labor shows 80.00 USD with a path to the time entries and the rate snapshot used

### WOM-18-AC2: Rate change does not rewrite history (SME edge)

- **Given** the order is Closed with labor 80.00 USD
- **When** an administrator changes the role rate and creates a new effective date
- **Then** the closed order still shows 80.00 USD, the new rate applies only to entries with later occurred-at, and the rate change is audited as workorders.laborrate.changed

### WOM-18-AC3: Parts shown as not available

- **Given** an order with placeholder part lines
- **When** the cost panel is shown
- **Then** the parts line reads 'not available' (not 0), the total states that parts are excluded, and no price is invented

### WOM-18-AC4: Who sees cost (negative)

- **Given** a technician, an Operator, a Requester and a user of organization B
- **When** each requests the order cost
- **Then** the first three get 403 on cost fields (the rest of the order they may view stays visible), organization B gets 404, and the cost columns are absent from their exports

### WOM-18-AC5: Phone, 320 px

- **Given** a supervisor on a 320 px screen with a slow link
- **When** they open the cost panel
- **Then** cost lines stack without sideways scroll, amounts are right-aligned with the USD sign, and a failed load shows Retry and not a zero total

## Out of scope here

Parts costing and returns (Run 5), project cost roll-up (WOM-62), multi-currency, overhead allocation.

## Open questions

- Per-user rate overrides (lean: not in Run 3).

## Test notes

backend: rate lookup by effective date, snapshot, frozen on close. api: 403 on cost fields, 404. isolation: `labor_rate` and `work_order_cost_line` isolation classes with negative controls. Existing cost-of-ownership tests updated (asset-records.spec.ts:250-266).
