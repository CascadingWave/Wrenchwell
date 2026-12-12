---
id: INV-10
title: "Stock quantities: on hand, reserved, available, on order, in transit"
module: "Parts, inventory and purchasing (INV)"
priority: Must
phase: run5
slice: S4
status: Closed
resolved: 2026-11-08
source: "Runs/Run5/work/grounding_B.md section 1 row INV-10 and elicitation T3; grounding_A.md sections 2.2, 2.9, 2.16; docs/requirements/modules/cmms-business-requirements-D-parts-inventory-purchasing.md (INV-10); Addendum Run 5 D5, D10, D13, D17, D29"
parent: "INV-10 (Module D). Round R1. Evidence CMP (UpKeep), SME:GH."
decisions: ["Addendum D3", "Addendum D5", "Addendum D10", "Addendum D13", "Addendum D17", "Addendum D26", "A13 (backorder flag, no negative availability by reservation)"]
owner-overlap: "INV-11 ledger (source of on hand), INV-15 reservations (R2, source of reserved), INV-13 transfers (R2, source of in transit), INV-24 purchase orders (R3, source of on order), INV-16 availability check (R2, consumes these figures), INV-20 reorder (R3), PLN-06 readiness"
screens: ["scr-prt-list", "scr-prt-detail"]
components: ["quantity strip (On hand, Reserved, Available, On order, In transit)", "stock by bin table", "quantity query service", "stock consistency check job"]
---

# INV-10 - Stock quantities

## Requirement

Full source text: "Quantities: **on hand, reserved, available, on order, in transit**."

Definitions (elicitation T3, Addendum D10): On hand is the sum of the part's ledger transactions in a bin (INV-11), kept in `stock_balance`. Reserved is the sum of Active reservations (INV-15) and is NOT a ledger quantity. Available = On hand - Reserved, per storeroom and across a site. On order is the open quantity of purchase order lines not yet received, in base units (INV-24). In transit is the quantity of shipped, not yet received transfers (INV-13). On order and In transit are NOT available.

Screens: scr-prt-list (On hand and Available columns), scr-prt-detail (the five figures, stock by bin, per storeroom). Permission area: inventory (view). Quantities appear only for storerooms at sites the caller can see (INV-09). Cost and stock value appear only with work_orders.view_costs.

REUSE (confirmed paths, grounding_A): `INotifier.NotifyAdministratorsAsync` (`backend/src/Wrenchwell.Modules.Notifications.Contracts/NotificationContracts.cs`) for a consistency alert; the Worker job pattern with heartbeat (`Hosting/ReminderJobs.cs`, `PermitExpiryJobs.cs`); the numbering and decimal conventions in CO-1. NET-NEW: `stock_balance` projection table (part, bin, on_hand) maintained by a database trigger from ledger inserts in the same transaction (D5), the quantity query service (contract in `Wrenchwell.Modules.Inventory.Contracts`; `IPartsAvailability` for work orders and planning is built in R2, D18), the `StockConsistencyJob` nightly check, the quantity strip and stock-by-bin UI. Until their rounds exist, Reserved, On order and In transit read zero from empty sources; the formulas are tested with fixture rows in R1.

Decision (D5, D10): on hand is always the sum of the ledger; a nightly Worker job (per organisation, advisory lock, heartbeat, no outside calls) compares `stock_balance` with the ledger sum and raises an in-app notice to administrators on any difference (never self-corrects, never writes a ledger row). Reservation never drives Available below zero: if a reservation would exceed Available, the line is stored as a backorder-flagged request and the availability check shows the shortfall (A13, built in R2). Available may show below zero only when on hand was reduced after a reservation was made (an adjustment or scrap); it then carries a "Short" marker [INF]. Figures are `numeric(18,4)` in the base unit; a per-storeroom figure and a per-site figure are both offered.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Storeroom defaults are "orchestrator default, to confirm with a practitioner". Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Gwendolyn Hebert [SME]: available is on hand minus reserved; on order and in transit are not available; a figure nobody can explain from transactions is a defect [V grounding_B1 definitions and persona "where did it go?"].
- Gwendolyn Hebert [SME]: reconcile on-hand to the transaction log is the Gate 5 question; the nightly check and a consistency test answer it [V persona Gate 4 lens].
- Failure modes [V grounding_B1]: drift between derived and cached figure; On order double counted after a partial receipt or a cancelled PO line; In transit counted at source and destination.
- Rosalie Thibodeaux [SME]: the technician wants one number that means "can I get it", so the list leads with Available [INF].
- Whether a per-site Available aggregates all storerooms of the site or only the default storeroom [U]: lean aggregate the site's active storerooms and show the per-storeroom split on detail.
- Trigger-maintained balance rather than a computed sum is the Addendum's performance and locking choice (ledger up to 2 million rows per tenant per year) [V Addendum section 6].

## Acceptance

### INV-10-AC1: Five figures on a part

- **Given** a part with ledger receipts totalling 20, an Active reservation of 6, an open PO line with 10 not yet received, and a shipped transfer of 4 (fixture rows in R1)
- **When** a user with inventory.view opens scr-prt-detail
- **Then** it shows On hand 20, Reserved 6, Available 14, On order 10, In transit 4, each in the base unit, with the per-storeroom split

### INV-10-AC2: On hand is the ledger sum

- **Given** a sequence of receive, issue, return, scrap and adjust transactions in a bin
- **When** the balance is read after each
- **Then** `stock_balance.on_hand` equals the ledger sum after every insert, in the same transaction, and a consistency test fails if any row differs

### INV-10-AC3: Exact decimals

- **Given** ten receipts of 0.1 lb for one part
- **When** On hand is read
- **Then** it is exactly 1.0000 lb (no floating-point drift)

### INV-10-AC4: Available excludes reserved, order and transit

- **Given** On hand 10, Reserved 10, On order 50
- **When** Available is computed
- **Then** Available is 0; On order does not raise it; a new reservation request over Available is not stored as reserved stock (the shortfall rule lands with INV-15 in R2; in R1 the formula and fixture are tested)

### INV-10-AC5: On order after partial receipt and cancelled line (negative)

- **Given** a PO line of 10 with 4 received, and a second line of 5 that is cancelled (fixtures)
- **When** On order is computed
- **Then** it is 6 for the first line and 0 for the cancelled line, never 10 or 11

### INV-10-AC6: In transit counted once (negative)

- **Given** a transfer of 4 shipped from bin X to bin Y and not yet received
- **When** On hand and In transit are read for the part
- **Then** On hand has dropped by 4 at X, nothing is added at Y, and In transit is 4 once; after receipt On hand is up by 4 at Y and In transit is 0

### INV-10-AC7: Drift is detected, not hidden

- **Given** a test that updates `stock_balance` directly as the owner
- **When** the nightly `StockConsistencyJob` runs
- **Then** it reports the part and bin with both figures, notifies administrators in app (no address logged), writes no ledger row and does not alter the balance; with no drift it writes only its heartbeat

### INV-10-AC8: Site scope and cross-tenant (negative)

- **Given** stock at sites S1 and S2 and a user with inventory.view at S1 only
- **When** the user reads the quantity strip, the list columns or requests an S2 balance by id; and a user of another organisation requests an A part's quantities
- **Then** only S1 is summed, the S2 request is 404, the cross-tenant request is 404 with the same body as a missing record

### INV-10-AC9: Permission denied (negative)

- **Given** a user without inventory.view
- **When** they request quantities
- **Then** 403, and the list screen is not offered in the menu

### INV-10-AC10: Idempotent reads and no cost leak

- **Given** a user without work_orders.view_costs
- **When** they read any quantity payload
- **Then** no unit cost or stock value is present; reading twice returns the same figures

### INV-10-AC11: Phone

- **Given** a 320 px viewport
- **When** a technician opens a part from a scan (INV-08) or from the list
- **Then** the five figures stack in a two-column grid with Available first, and stock by bin is a card list

## Out of scope here

Reservations, availability check and backorder flag behaviour (INV-15, INV-16, R2); transfers (INV-13, R2); purchase orders and on-order sources (INV-24, R3); reorder computation (INV-20, R3); cost and valuation reports (RPT, Run 6); lots and expiry.

## Open questions

- Per-site Available as the sum of the site's storerooms: lean yes.
- "Short" marker wording is a UI copy decision.

## Test notes

unit: quantity formulas with fixtures (on order partial and cancelled, in transit once, available). structural: balance trigger exists, no application code writes `stock_balance`, balance table carries FORCE RLS and no DELETE grant, no double. integration (`Run5/`): balance equals ledger after random sequences, consistency job detects owner-made drift, site-scoped sums, 403 and 404, no cost leak. isolation: part of the ledger isolation class. frontend vitest: quantity strip. E2E `run5-r1.spec.ts` desktop, `@phone` at 320 px.

## Closure

Resolved in Run 5 (R1-R4): on hand, reserved, available, in transit, on order with its expected date (R3, R4), below-min flag, site-filtered; nightly InventoryBalanceCheckJob and GET /inventory/consistency compare the balance with the ledger and notify administrators on a mismatch without ever rewriting a balance (K235).

Evidence: Run 5 round R4 on branch feature/20261107-wrenchwell-run5 (R4 commit; red against fbbc1eb, green R4 integration 85/85 and structural 57/57, E2E run5-r1..r4 on the Developer stack, full backend regression). Disposition: resolved, verified by automated tests; not yet live-verified in an orchestrator walk (Gate 5).
