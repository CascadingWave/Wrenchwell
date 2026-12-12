---
id: INV-20
title: "Minimum and maximum, reorder point, low-stock alert and automatic draft requisition"
module: "Parts, inventory and purchasing (INV) - Reorder"
priority: Must
phase: run5
slice: S4
status: Closed
resolved: 2026-11-08
source: "Business_Requirements/cmms-business-requirements-D-parts-inventory-purchasing.md INV-20; Runs/Run5/work/grounding_B.md section 1 INV-20, A7, RC2; grounding_A.md sections 2.9, 3; Addendum Run 5 D15, D29"
parent: "INV-20 (Module D). Round R3."
decisions: ["Addendum D15", "Addendum D10", "Addendum D18", "Addendum D29", "Addendum D30", "RC2", "A7 (grounding_B)"]
owner-overlap: "INV-09 (per-storeroom min and max), INV-22 (lead time, preferred vendor), INV-23 (the draft goes to the requisition), INV-24 (on order), PMS-17 (owns the parts forecast, stock-aware), PLT-30 (stock.low event is OUT this run), RPT-04 and RPT-12 (Run 6)"
screens: ["scr-stk-reorder", "scr-req-list", "scr-stk-availability"]
components: ["ReorderCalculator", "InventoryReorderJob (Worker)", "IPartsAvailability", "StockLowNotice"]
---

# INV-20 - Min/max, reorder point, low-stock alert and draft requisition

## Requirement

Full source text (Module D, controlling): "**Minimum and maximum** (per storeroom, INV-09), reorder point from lead time and usage, low-stock alert, and an automatic **draft purchase request**. **On-order quantity is counted** in the reorder test, so open orders do not trigger a second draft (PR03 5.5). The draft goes to the requisition (INV-23). AI never changes a min, max or stock figure (PR03 7.9); writes record the actor type."

Screens: scr-stk-reorder (computed suggestions per storeroom with the working shown: on hand, reserved, available, on order, open requisition lines, reorder point, suggested quantity, preferred vendor; button "Create requisition draft"), scr-req-list (draft shows source "reorder"), scr-stk-availability (shared panel). Permission areas: inventory.view and inventory.edit for min and max; purchasing.create to create the draft; the job runs as the system actor with actor kind rule.

REUSE (confirmed paths): Worker job pattern `backend/src/Wrenchwell.Hosting/ReminderJobs.cs` and `PermitExpiryJobs` (advisory lock per organisation, heartbeat); `INotifier` and `app.outbox_message` for in-app notices (`backend/src/Wrenchwell.Modules.Notifications.Contracts/NotificationContracts.cs`); rule data via `RuleLookup` (`backend/src/Wrenchwell.Data/RuleLookup.cs`); `PartsForecastAsync` in `backend/src/Wrenchwell.Modules.Scheduling/PmGeneratorR4.cs:265-290` (extended inside PMS-17, not recomputed here); idempotency table `app.idempotency_key`. NET-NEW: `ReorderCalculator` in Inventory, `InventoryReorderJob`, per-part-per-storeroom min, max and lead-time override fields, the draft-requisition creation call from Inventory to Purchasing through Contracts, the low-stock notification type in `system-seed.json` `notification_types`. Grounded by search: reorder, min/max, lead time (no hits beyond criticality-level wording).

Decisions (Addendum D15): the suggested quantity is COMPUTED, never stored. Reorder point = lead-time demand (rolling average daily issues over a rule-data window, default 90 days, orchestrator default to confirm) x lead time + safety stock (rule data, default 0), never below the stored min. Suggested order = max - (available + on order + open requisition lines). Only a Draft requisition record is stored. At most ONE open auto draft per preferred vendor, lines merged by part. Open requisition lines and approved-but-unordered lines count as on order (A7). The job never approves or orders. The PLT-56 AC2 link: an automation event `stock.low` is OUT of Run 5 (D30); the in-app notice is the alert.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified. All storeroom defaults are "orchestrator default, to confirm with a practitioner".

- Gwendolyn Hebert [SME]: a reorder point that ignores lead time is wrong; on order must be counted or the buyer gets a second draft for the same shortage [V grounding_B INV-20].
- Gwendolyn Hebert [SME]: min and max set by a person; the system suggests, never writes them [V PR03 7.9].
- Marcus Delacroix [SME]: PM demand over future cycles is the PMS-17 forecast; the reorder test may read it but does not own a second forecast [V PR03 2.4].
- Edge cases [INF]: a part with no usage history uses min only; max lower than min is refused at save; a missing preferred vendor produces a draft with no vendor and a visible gap; lead time zero is shown as a gap.
- The 90-day window, safety stock default 0 and sweep cadence (hourly per organisation) are orchestrator defaults, to confirm [SME].
- Roles, audit, retention: RS. A requisition is retained, never purged; the draft carries actor kind rule.

## Acceptance

### INV-20-AC1: Reorder point is computed, not stored

- **Given** a part issued 90 units in the last 90 days, lead time 10 days, safety stock 5, min 8
- **When** scr-stk-reorder loads
- **Then** the reorder point shows 15 (1 x 10 + 5), the working is visible, no reorder point or suggested quantity column exists in the schema, and changing the lead time changes the figure on the next load with no migration or recalculation job

### INV-20-AC2: Reorder never below min

- **Given** a part with no usage history and min 8
- **When** the calculation runs
- **Then** the reorder point is 8, the screen says "No usage history", and a save with max lower than min is refused with an inline error

### INV-20-AC3: Suggested quantity subtracts on order and open requisition lines

- **Given** max 40, available 6, on order 10 on an approved PO, and 12 on an open requisition line
- **When** the suggestion is computed
- **Then** the suggested quantity is 12 (40 - 6 - 10 - 12), and when available plus on order plus open lines is at or above the reorder point no suggestion appears

### INV-20-AC4: Automatic draft requisition

- **Given** three parts below their reorder point, two with preferred vendor V1 and one with V2
- **When** the InventoryReorderJob sweep runs
- **Then** one Draft requisition per vendor is created (two drafts), lines merged by part, each marked source reorder with actor kind rule, `inventory.reorder.drafted` and `purchasing.requisition.created` are audited, and storeroom users receive one in-app low-stock notice per draft

### INV-20-AC5: One open auto draft per vendor (idempotent sweep)

- **Given** the drafts from AC4 still open
- **When** the sweep runs again, and when two sweeps run at the same moment
- **Then** no second draft appears, new shortages merge into the existing draft per vendor, and the per-organisation advisory lock makes the second sweep a no-op

### INV-20-AC6: On order counted stops a duplicate draft

- **Given** a part whose shortage is fully covered by an open requisition line or an approved PO line
- **When** the sweep runs
- **Then** no draft is created for it, and after the PO is cancelled the part reappears at the next sweep

### INV-20-AC7: Drafts are never approved or ordered by the job (negative)

- **Given** an auto draft
- **When** the sweep, a retry or a restart of the Worker runs
- **Then** the requisition stays Draft, no approval, no PO and no vendor contact is produced, and an API call with actor kind ai that tries to set a min, max or on-hand figure is refused and audited

### INV-20-AC8: Availability and site scope

- **Given** a user limited to Site A and a part stocked at Sites A and B
- **When** they open scr-stk-reorder and call the availability endpoint
- **Then** only Site A storerooms are shown, and a storeroom of Site B requested by id answers 404

### INV-20-AC9: Isolation and permission (negative)

- **Given** a user of organization B and a Planner with inventory.view only
- **When** B requests organization A's suggestions and the Planner presses "Create requisition draft"
- **Then** B gets 404 with the missing-record body, the Planner gets 403, and nothing is stored

### INV-20-AC10: Idempotent manual draft

- **Given** "Create requisition draft" sent twice with the same X-Client-Operation-Id
- **When** the second request arrives
- **Then** one draft exists and the first result is returned

### INV-20-AC11: Phone layout of the suggestion list

- **Given** scr-stk-reorder at 320 px
- **When** a storeroom user opens it
- **Then** each row shows part, available, suggested quantity and vendor without horizontal scroll and the one main action stays in the same place

## Out of scope here

The automation event `stock.low` and webhooks (PLT-56 AC2 stays Open, D30); vendor email; reorder reports (RPT-04, Run 6); AI changing any min, max or stock figure; ABC-class safety stock tuning; the PMS-17 forecast screen itself (re-opened separately).

## Open questions

- Demand window (90 days), safety stock default (0) and sweep cadence (hourly) are orchestrator defaults, to confirm with a practitioner.
- Whether an event-driven check after each stock-reducing transaction should also run (lean: sweep plus event is allowed; the one-open-draft rule makes both safe).

## Test notes

unit: ReorderCalculator with exact decimals (fixtures for on order, since the PO table arrives in the same round), min floor, max below min. structural: no stored reorder column, rule-data window not a code literal (RuleGovernedLiteralTests), no outside call in the job (no-egress test), event names registered. integration: sweep twice and concurrent sweeps, draft per vendor merge, on-order and open-line counting, cancel of PO re-triggers, site filter, cross-tenant 404, idempotent retry, isolation with negative control. e2e (desktop and 320 px phone): open scr-stk-reorder and create a draft. frontend unit: suggestion table and working panel.

## Closure

Resolved in Run 5 R3: min, max and computed reorder point from rule data (inventory.reorder: demand window, lead time, safety stock, sweep minutes); the hourly Worker sweep holds a per-organization advisory lock, creates or grows one open auto draft requisition per site and preferred vendor, sends the low-stock notice to users, never submits, approves or orders and makes no outside call; the Reorder page creates a draft by hand (K221).

Evidence: Run 5 round R3 on branch feature/20261107-wrenchwell-run5 (R3 commit; red against e00159b, green R3 integration 173/173, structural 88/88, E2E run5-r3 on the Developer stack). Disposition: resolved, verified by automated tests; not yet live-verified in an orchestrator walk (Gate 5).
