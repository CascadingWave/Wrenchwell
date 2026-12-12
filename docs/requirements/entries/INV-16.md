---
id: INV-16
title: "Availability check on the work order and the schedule"
module: "Parts, inventory and purchasing (INV)"
priority: Should
phase: run5
slice: S4
status: Closed
resolved: 2026-11-08
source: "Business_Requirements/cmms-business-requirements-D-parts-inventory-purchasing.md row INV-16; Runs/Run5/work/grounding_B.md row INV-16; Architecture Addendum Run 5 D10, D18; PR03 2.4"
parent: "INV-16 (Module D, Should, 1a-S). Evidence CMP 1/4 (MaintainX); SME:GH, MD; PR03 2.4. Round R2."
decisions: ["Addendum D10", "Addendum D18", "Addendum D17 (on-order date from R3)"]
owner-overlap: "PLN-06 (owns 'ready'; this row supplies availability only), PLN-05, WOM-16, INV-10 (available), INV-24 (on-order date, R3), PMS-17 (forecast shortfall)"
screens: ["scr-stk-availability", "scr-wo-parts-panel", "scr-pln-readiness"]
components: ["parts-availability-panel", "availability-chip"]
---

# INV-16 - Availability check on the work order and the schedule

## Requirement

Full source text (Module D, controlling): "**Availability check** on the work order and on the schedule: parts available now, on order with date, or missing. It feeds the readiness flag, and PLN-06 owns the definition of \"ready\"; this row supplies availability only (PR03 2.4)."

Source: CMP 1/4 (MaintainX); SME:GH, MD; PR03 2.4. Open: none. Priority Should (phase 1a-S), slice S4, round R2.

Screens: scr-stk-availability (one mockup: the availability panel and chip used on the work order, the PM look-ahead and the board), scr-wo-parts-panel (per-line status), scr-pln-readiness (consumes the result; PLN-06 owns the flag). Permission areas: work_orders.view (the order's own lines), scheduling.view (board and PM), inventory.view for stock detail; out-of-site answers 404.

Design (D10, D18): `IPartsAvailability` in Inventory.Contracts answers, per part and per site (the storerooms at the job's site): available now (on hand minus Active reservations, counting the line's own reservation as available to that line), on order with the expected date (from open PO lines; zero and no date until the purchasing round R3 lands, formula tested with fixtures), or missing with the shortfall. Per-line status: Available, Partial, On order (date), Missing, Not checked (non-catalogue or unlinked text line). Computed on read, never stored, so a stock change shows on the next read (no stale flag).

Reuse status:
- REUSE: the existing readiness evaluator `Modules.Scheduling/PlanningReadiness.cs:178-179` (parts component hard-coded unknown with copy `RV.PartsNotChecked`) is replaced by a call to `IPartsAvailability`; the forecast stock label `not_tracked` in `PmGeneratorR4.cs:265-290` (`PartsForecastAsync`); `HasForSite` site scoping (`EffectiveAccess`) [V grounding_A sections 1.1, 1.2, 2.14].
- NET-NEW: `IPartsAvailability` and its implementation, the availability endpoint(s) and the chip component. Grounded by search for available, on_hand, availability: none on disk [V grounding_A section 1.3].
- Scheduling and Work reference Inventory.Contracts only (ModuleReferenceTests holds).

Audit events: none (a read; computed, not stored). A refused read is a 404/403 response only.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Gwendolyn Hebert [SME]: available means on hand minus reserved; on order and in transit are NOT available [V elicitation T3 as digested in grounding_B].
- Marcus Delacroix [SME]: the planner needs "available now, on order with a date, or missing" per line, and partial availability per line, not one blob [V grounding_B failure modes].
- Gwendolyn Hebert [SME]: availability must be for the job's site, not another storeroom elsewhere; a part at another site is not available here until transferred (INV-13) [INF; to confirm].
- A missing on-order date must read "On order, no date", never a guess [V grounding_B failure modes].
- Before the purchasing round, "on order" is zero by design; the answer must never claim a date it does not have [INF].

## Acceptance

### INV-16-AC1: Available now (happy path)

- **Given** an order with two catalogue lines and enough available stock in the site's storeroom
- **When** the parts panel, the availability chip and the planning view render
- **Then** each line shows Available, the chip reads "Parts available", and the figures match on hand minus reserved

### INV-16-AC2: Own reservation counts for the line

- **Given** a line with its own Active reservation of 2 and 2 on hand (reserved by this line only)
- **When** availability is read for this order
- **Then** the line is Available (reserved for it), while another order reading the same part sees 0 available

### INV-16-AC3: Missing and partial

- **Given** a line for 5 with 2 available and nothing on order, and a line for 1 with 0 available
- **When** availability is read
- **Then** the first is Partial (2 of 5, short 3), the second is Missing, and each shortfall quantity is returned

### INV-16-AC4: On order with date, and without

- **Given** purchasing is built and an open PO line (qty 10, expected 2026-12-01) for a part with 0 available, and another part on an approved requisition with no PO line
- **When** availability is read
- **Then** the first shows "On order, due 2026-12-01", the second shows "On order, no date" (open requisition lines count as on order, D15), and neither is counted as available

### INV-16-AC5: Not checked for a text line (negative)

- **Given** a line that is non-catalogue or an old text line from Run 3 or 4
- **When** availability is read
- **Then** that line shows "Not checked" and never "Available"; the order-level result is "unknown" if any line is not checked and no line is missing

### INV-16-AC6: Wrong storeroom and other site

- **Given** stock only at a storeroom of another site, and a job at this site
- **When** availability is read
- **Then** the part is Missing for this job; a note offers "available at another site" only to a caller who holds inventory.view there (no figures from sites the caller cannot see)

### INV-16-AC7: Recompute after a stock change

- **Given** a line showing Missing
- **When** a receive (or a release of another reservation) makes stock available and the page reads again
- **Then** the line shows Available with no cache delay, and readiness (PLN-06) changes with it

### INV-16-AC8: Scope and isolation (negative)

- **Given** a Site A-only user, a user of organization B, and an order at Site B
- **When** each requests availability for the Site B order or for a part id of organization A
- **Then** 404 with the same body as a missing record, and no stock figure from a site outside the caller's scope is returned

### INV-16-AC9: Cost and detail hidden

- **Given** a user without inventory.view and one without view_costs
- **When** availability is read on an order they may view
- **Then** the status words show but bin detail and unit costs are not returned

## Out of scope here

The definition of "ready" and the overall flag (PLN-06 owns it); reservations (INV-15); reorder suggestions (INV-20); cross-site stock proposals; projected stock at the scheduled date (availability means now; time-phased projection is not built).

## Open questions

- Whether on-order stock due before the scheduled date should read as ready: lean no, availability is now only (conservative, orchestrator default).

## Test notes

unit: availability function (own reservation, partial, short, on order fixtures with and without date). integration: scope, 404, recompute after receive, no N+1 on board chips (batch endpoint), tenant isolation. structural: ModuleReferenceTests (Scheduling references Inventory.Contracts only). E2E: panel on scr-wo-parts-panel and chip on the board.

## Closure

Resolved in Run 5 (R2-R4): availability per part and site, the availability pill on work order lines, the readiness parts component, on-order quantity from open purchase order lines (R3) and its earliest expected date on the work order parts pill (R4, K237).

Evidence: Run 5 round R4 on branch feature/20261107-wrenchwell-run5 (R4 commit; red against fbbc1eb, green R4 integration 85/85 and structural 57/57, E2E run5-r1..r4 on the Developer stack, full backend regression). Disposition: resolved, verified by automated tests; not yet live-verified in an orchestrator walk (Gate 5).
