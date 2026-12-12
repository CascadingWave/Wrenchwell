---
id: INV-15
title: "Reserve at planning, issue at execution, return if unused, release on cancel, skip and retire"
module: "Parts, inventory and purchasing (INV)"
priority: Must
phase: run5
slice: S4
status: Closed
resolved: 2026-11-08
source: "Business_Requirements/cmms-business-requirements-D-parts-inventory-purchasing.md row INV-15; Runs/Run5/work/grounding_B.md row INV-15, A11-A13; Architecture Addendum Run 5 D10, D11, D18, D29; PR03 5.4"
parent: "INV-15 (Module D, Must, 1a). Evidence CMP 4/4; SME:GH, RT; WOM-21; PR03 5.4. Round R2."
decisions: ["Addendum D10", "Addendum D11", "Addendum D18", "Addendum D29", "DD1/PD5", "RS1", "RS8"]
owner-overlap: "WOM-21 (the structured line and parts panel), INV-11 and INV-12 (ledger, negative stock; R1), INV-16 (availability), INV-17 (unreviewed part), PMS-09, PMS-12, PMS-14 (PM generation, skip, suspend), PLN-02 (reschedule), AST retire (Run 1)"
screens: ["scr-wo-parts-panel", "scr-stk-availability", "scr-stk-adjust"]
components: ["parts-panel", "issue-dialog", "reservation-aging-job", "inventory-pm-parts-events"]
---

# INV-15 - Reserve at planning, issue at execution, return if unused

## Requirement

Full source text (Module D, controlling): "Parts are **reserved at planning**, issued at execution by scan, returned if unused. Reservations are **released** when the work order is cancelled, the PM is skipped or suspended, the work order is rescheduled out of its window, or the asset is retired. **Reservation aging:** a reservation older than an admin-set number of days is flagged for review or released (PR03 5.4)."

Source: CMP 4/4; SME:GH, RT; WOM-21; PR03 5.4. Open: none. Priority Must (phase 1a), slice S4, round R2.

Screens: scr-wo-parts-panel (reserve, issue by typed number or scan, return, shortfall and backorder flag), scr-stk-availability (the same availability panel, one mockup), scr-stk-adjust (compensating entries are made here, never by edit). Permission areas: work_orders.execute or work_orders.edit for reserve and issue through the parts panel (a Technician needs no inventory.issue on this path, D23), inventory.issue for a direct stock issue, inventory.override for the negative-stock override only.

Design:
- Reservation (D10): `stock_reservation` (part, storeroom, quantity, `work_order_part_line_id` or a PM reference, state Active > Fulfilled | Released | Flagged-aged, created_at). Reserved is NOT a ledger quantity; available = on hand minus Active and Flagged-aged reservations, per storeroom and across the site. A reservation never drives available below zero: if short, the available part is reserved (partial, first come first served) and the line is stored as a backorder-flagged request with the shortfall shown (A13) [INF on the partial split; to confirm].
- Issue (D11): at execution from the parts panel, by typed part number or scan, from a chosen bin (default: the storeroom of the site; FEFO and oldest first are NOT built), against an open order the caller can execute. An issue fulfils the reservation, writes an `issue` ledger row (D5), writes `unit_cost_usd` on the line from the current moving average (D6), and takes the balance row lock (D29). Refused on cancelled or closed orders (409 use_addendum as today; use the sealed check, not a status list, lesson RV-a). Issue of a retired part is refused. Return of an unused issue writes a `return` row linked to the issue; scrap is its own kind with reason (D11).
- Negative stock (D11, RS1): refused by default; allowed only when tenant rule `inventory.allow_negative_stock` is true AND the user holds `inventory.override` AND gives a reason; each such issue writes a row visible on the `negative_stock_override` report. Default false.
- Release (D10, D18): on work order cancel (the existing hook), on work order close with reservations left, on PM suspend, retire, reschedule out of window and skipped cycle through `InventoryPmPartsEvents : IPmPartsEvents` (replacing `NoPmPartsEvents`, one registration), and on asset retire. Aging (A12): a worker sweep flags an Active reservation older than the rule-data days (default 30) as Flagged-aged with an in-app notice to storeroom users; flag only, auto-release off by default.
- Idempotency (D29): every stock-changing endpoint takes `X-Client-Operation-Id`; a retry returns the first result and writes no second row.

Reuse status:
- REUSE: `WorkOrderPartRelease.cs` (cancel hook, `workorders.partline.released` per line) and `IWorkOrderParts.ReleaseAsync` seam (`Work.Contracts/PartLineContracts.cs:91-100`); `PartLineService` (`Modules.Work/WorkOrderPartLines.cs`); `IPmPartsEvents` (`Scheduling.Contracts/PmR4Contracts.cs:35-41`) and its consumers (`PmGenerator.cs:30`, `PmScheduleService.cs:28`, `PlanningService.cs:31,188`, `PmCompletionListener.cs:26`); event `wo.parts_planned`; `ClientOperations.cs` and `app.idempotency_key`; `INotifier` (`Notifications.Contracts/NotificationContracts.cs:8-39`); worker jobs pattern `Hosting/ReminderJobs.cs`; `RuleLookup` for the aging days and the negative-stock setting (`Data/RuleLookup.cs`); `IAuditWriter` [V grounding_A sections 1.1, 1.2, 2.4, 2.7, 2.9].
- NET-NEW: `stock_reservation`, `IStockService` (Inventory.Contracts) called by `PartLineService` (D18), `InventoryPmPartsEvents`, the reservation-aging worker sweep, the issue, return and release service logic, the `negative_stock_override` report view. Carry-over: O3 (`Modules.Work/DeadlineClocks.cs:323`) is fixed if the same close and cancel helper is touched (D30); CSE-25 (`WorkOrderPartLines.cs:123`) is fixed where the file is rewritten.

Audit events (registry): `inventory.reservation.created`, `inventory.reservation.fulfilled`, `inventory.reservation.released`, `inventory.reservation.flagged_aged`; `inventory.stock.issued`, `inventory.stock.returned`, `inventory.stock.scrapped`, `inventory.stock.override`; `workorders.partline.reserved`, `workorders.partline.issued`, `workorders.partline.returned`, existing `workorders.partline.released`. Actor kind on system releases is rule or system; human otherwise. Payloads carry ids and quantities, never contact data.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified. Storeroom defaults are "orchestrator default, to confirm with a practitioner".

- Gwendolyn Hebert [SME]: "where did it go?" Every quantity change is a transaction; a cancelled job returns reserved parts automatically in the same transaction, not a later job [V persona, grounding_B INV-15 and WOM-05].
- Gwendolyn Hebert [SME]: reservation leak is the failure to design against: cancelled orders, skipped PMs, a class-wide PM holding 200 reservations that never release (PMS-09, PMS-12) [V grounding_B failure modes].
- Gwendolyn Hebert [SME]: two technicians, same last unit: the second must fail cleanly, not drive stock negative or double-issue [V grounding_B global constraints; D5, D29].
- Rosalie Thibodeaux [SME]: scan or type the part, confirm, done; if the shelf has it but the system says zero, a supervisor override with a reason beats a trip back to the truck; the report keeps it honest [V PD5 accepted 2026-10-31; RS1].
- Marcus Delacroix [SME]: reserve at planning, so the schedule sees real availability; nothing is reserved before generation for class PMs [V PMS-17 note].
- Issue more than reserved, and return condition (restock or scrap) are [U]; lean (orchestrator default, to confirm): issue above the reservation takes the extra from available stock and is refused if it exceeds available; a return is restocked unless the user marks it scrap.
- Reservation aging default 30 days, flag only, is an orchestrator default (A12), to confirm.

## Acceptance

### INV-15-AC1: Reserve at planning (happy path)

- **Given** a planned work order with a catalogue part line (qty 2) and 5 available in the site's storeroom
- **When** the planner reserves the line (or the order is planned with the part)
- **Then** an Active reservation of 2 exists, available falls to 3 and on hand stays 5, the line state is Reserved, and `inventory.reservation.created` and `workorders.partline.reserved` are audited

### INV-15-AC2: Reservation is idempotent per line (double reservation)

- **Given** the same line and a retry of the reserve with the same X-Client-Operation-Id, then a second reserve request without a key for the same line
- **When** both are processed
- **Then** the retry returns the first result, the second request is refused with 409 (one Active reservation per line), and available changes only once

### INV-15-AC3: Two orders reserve the last unit (concurrency)

- **Given** 1 unit available and two orders reserving 1 each in parallel requests
- **When** both run at the same time
- **Then** exactly one reservation is created; the other line is stored as a backorder-flagged request with a shortfall of 1; available never goes below zero

### INV-15-AC4: Backorder when short

- **Given** 3 available and a line for 5
- **When** the line is reserved
- **Then** 3 are reserved, the line shows "Short 2" with the backorder flag, availability (INV-16) shows the shortfall, and the order is not blocked from being saved

### INV-15-AC5: Issue by typed number or scan fulfils the reservation

- **Given** a Reserved line (qty 2) on an In progress order and a technician with work_orders.execute, at 320 px
- **When** they type the part number (or scan the label) and confirm the issue from the default bin
- **Then** an `issue` ledger row is written for -2 with the line, the order and the asset, the reservation is Fulfilled, the line is Issued with `unit_cost_usd` from the current average (visible only with view_costs), on hand falls by 2, and `inventory.stock.issued`, `inventory.reservation.fulfilled` and `workorders.partline.issued` are audited

### INV-15-AC6: Issue the last unit twice (concurrency, negative)

- **Given** 1 on hand and two technicians issuing it at the same time to two orders
- **When** both requests run in parallel
- **Then** the first succeeds, the second fails with 409 and a clear message, on hand is 0, and the ledger has one issue row

### INV-15-AC7: Idempotent retry of a timed-out issue

- **Given** an issue whose response was lost
- **When** the client retries with the same X-Client-Operation-Id
- **Then** the first result is returned and no second ledger row exists

### INV-15-AC8: Issue against a cancelled or closed order is refused (negative)

- **Given** a Cancelled order and a Closed (sealed) order with a Reserved line
- **When** an issue is attempted on each
- **Then** each is refused with 409 (use_addendum for a closed order), no ledger row is written, and no reservation changes

### INV-15-AC9: Negative stock is refused by default; override needs permission, reason and report (negative then positive)

- **Given** 0 on hand, a line for 1, the tenant rule `inventory.allow_negative_stock` false
- **When** a technician issues, then the rule is set to true and a Supervisor without a reason tries, then with a reason
- **Then** the first is refused; with the rule true and no inventory.override or no reason it is still refused; with the rule true, inventory.override and a reason it succeeds, on hand is -1, `inventory.stock.override` is audited, and the row appears on the `negative_stock_override` report and export

### INV-15-AC10: Return of an unused issue

- **Given** an Issued line of 2 with 1 used
- **When** the technician returns 1 as restock, and later tries to return 2
- **Then** a linked `return` row is written for +1 into the bin, the line shows used 1, `inventory.stock.returned` is audited; the second return is refused because it exceeds the net issued quantity; a return marked scrap posts a `scrap` row instead

### INV-15-AC11: Cancel releases reservations in the same transaction (leak)

- **Given** an order with two Reserved lines
- **When** it is cancelled with a reason
- **Then** both reservations are Released and lines are Not used in the same transaction, available is restored, and one `inventory.reservation.released` and one `workorders.partline.released` are audited per line

### INV-15-AC12: PM skip, suspend, retire and reschedule release reservations (leak)

- **Given** a generated PM order with a reservation, and a class PM that generated orders for 200 assets
- **When** a cycle is skipped, the PM is suspended or retired, or the order is rescheduled out of its window
- **Then** the matching reservations are Released through `InventoryPmPartsEvents` with actor kind rule, none remain Active for the cancelled cycles, and the parts events still fire once each (Run 4 event shapes pinned)

### INV-15-AC13: Asset retire and close with leftovers release

- **Given** an asset with open orders holding reservations, and an order closed with a Reserved line never issued
- **When** the asset is retired, and the order is closed
- **Then** the reservations are Released, the line is Not used, and nothing stays reserved against a sealed order

### INV-15-AC14: Reservation aging flag

- **Given** an Active reservation older than the rule-data days (default 30)
- **When** the aging sweep runs, twice
- **Then** it is flagged once (`inventory.reservation.flagged_aged`), storeroom users get one in-app notice, the quantity still counts as reserved, nothing is auto-released, and the second run writes nothing new

### INV-15-AC15: Retired part, unit and scope (negative)

- **Given** a retired part, a user at Site A only, and a user of organization B
- **When** an issue of the retired part is tried, the site-limited user issues from a Site B storeroom, and B requests an A reservation by id
- **Then** the retired part is refused, the Site B storeroom answers 404, and B gets 404 with the body of a missing record

## Out of scope here

Offline issue and accept-at-sync (Run 8; fields for the flag are reserved); FEFO and oldest-first picking; consumable bulk-issue rule (A17); reservation of kits (INV-19); automation event `stock.low` (D30); auto-release of aged reservations (setting exists, default off); cost reversal on a closed order (never altered, RS11).

## Open questions

- Partial reservation when short versus none: lean partial.
- Issue above the reserved quantity: lean allowed from available, refused beyond.
- Return condition restock versus scrap: lean restock unless marked scrap.

## Test notes

unit: available arithmetic in decimal (0.1 x 10 = 1), reserve split when short, aging window. structural: `IPmPartsEvents` has exactly one registration that is NOT the no-op (Run4RoundR4Tests.cs:182-193 and 317-320 amended on purpose, CO-2); audit names in the registry; rule-governed literals (aging days, negative-stock flag in rule data). integration: parallel double reservation and double issue of the last unit, idempotent retry, cancel and PM-event release, aging idempotent, cross-tenant 404, isolation class for `stock_reservation` with owner-context negative control; clock injectable, no weekday dependence. E2E: issue at 320 px on scr-wo-parts-panel (`@phone`), typed entry fallback, short-line display on desktop.

## Closure

Resolved in Run 5 (R2, R4): reserve (short as backorder), unreserve, issue fulfils, return, release on cancel, close, PM skip, suspend and retire; the daily sweep flags aged reservations without releasing them and sends the digest (K236); fulfilled and released reservations are retention-stamped (purge after 400 days, K239). Deferred with reason: automatic top-up of a backordered reservation on receipt is not built; a receipt raises availability and the backorder is filled at the next issue.

Evidence: Run 5 round R4 on branch feature/20261107-wrenchwell-run5 (R4 commit; red against fbbc1eb, green R4 integration 85/85 and structural 57/57, E2E run5-r1..r4 on the Developer stack, full backend regression). Disposition: resolved, verified by automated tests; not yet live-verified in an orchestrator walk (Gate 5).
