---
id: PMS-17
title: "Parts forecast: demand side (Run 4), PM parts reference and stock-aware (Run 5)"
module: "Preventive maintenance (PMS)"
priority: Should
phase: run5
slice: S4
status: Closed
resolved: 2026-11-08
reopened: "Run 5, round R2 (PM part lines reference catalogue parts; reservation events by a real adapter; forecast compared with stock). The Run 4 resolution below is kept as history."
source: "Runs/Run4/work/grounding_B1.md row PMS-17 and Q7; Addendum v1 D12, D22. Run 5: Architecture Addendum Run 5 D10, D15, D18; Runs/Run5/work/grounding_A.md section 1.2 and findings 1, 3, 4"
parent: "PMS-17 (Module B). INV-19 and INV-20 refer here. Round R4 (Run 4); R2 for the PM parts reference, R3 for the on-order side (Run 5)."
decisions: ["Addendum D12", "Addendum D22", "DI4", "Run 5 Addendum D10", "Run 5 Addendum D15", "Run 5 Addendum D18"]
owner-overlap: "PMS-01 (part lines), PMS-10 (look-ahead), PMS-04 (meter forecast demand), PMS-09, PMS-12, PMS-14 (class expansion, skip, suspend), INV-15 (reservation), INV-16 (availability), INV-19 and INV-20 (kits, reorder; refer here, do not recompute)"
screens: ["scr-pm-lookahead", "scr-pm-form", "scr-stk-availability"]
components: ["pm-parts-fieldset", "forecast-stock-column", "inventory-pm-parts-events"]
---

# PMS-17 - Parts forecast

## Requirement

Full source text: "Parts forecast (owner): parts needed by upcoming PMs over 30, 60 and 90 days against stock. This row owns the forecast; INV-19 and the reorder logic (INV-20) refer to it and do not recompute it (PR03 2.4). The forecast is labeled as a forecast and AI never edits a stock figure (PR03 7.9)."

Screens: scr-pm-lookahead (parts forecast section), scr-pm-form (the Parts fieldset). Permission area: scheduling.view (forecast), scheduling.edit (PM form); inventory.view for stock figures.

Run 4 (history, kept): REUSE the part lines already on work orders as placeholder text lines and the look-ahead computation of PMS-10. NET-NEW then: `pm_part_line` on the job plan (text or placeholder item and quantity), the demand query over future cycles including class expansion, and the stock-side port that returns unknown. The Run 4 text said "app.part_line"; the disk table is `app.pm_part_line` (M049:338-387, structured lines with item_code, description, quantity, unit, line_no, soft retire), not a text column [V grounding_A finding 1].

Run 4 decision (D22, kept): S3 builds the demand side only. The query is computed, not stored; no reservations, no stock. Part lines copy to the order's placeholder lines at generation (event `wo.parts_planned` with a no-op adapter). The forecast excludes suspended and retired instances, respects seasonal windows, and meter PM demand is labeled forecast. Stock comparison shows "not checked" until Run 5.

Run 5 (this re-opening), REUSE and NET-NEW:
- REUSE: `pm_part_line` and `PmScheduleR4.cs`, `PmGenerator.cs`, `PmGeneratorR4.cs:265-290` (`PartsForecastAsync`, today stock label `not_tracked`), `GET /scheduling/pm/parts-forecast?days=` (`Api/Endpoints/PmEndpoints.cs:83`), contracts `Scheduling.Contracts/PmR4Contracts.cs:35-76`, UI `FE/features/scheduling/pm-form.ts:459-483` (Parts fieldset, `partLines`), `pm-models.ts`, `pm-lookahead.ts:87,164,237` [V grounding_A section 1.2].
- NET-NEW: nullable `part_id` on `pm_part_line` (new migration, D18; text lines stay valid); the PM form picks from the catalogue; `InventoryPmPartsEvents : IPmPartsEvents` replaces the no-op `NoPmPartsEvents` (single registration), so `wo.parts_planned` makes the generated order reserve (INV-15) and suspend, retire, reschedule and skipped-cycle events release; the stock-aware forecast joins demand to `IPartsAvailability` (Inventory.Contracts): available now plus on order against cumulative demand per part per horizon, showing shortage. The on-order side is real only when purchasing lands (round R3, D15); until then on order is 0 and the forecast says so. Round: PM parts reference R2, on-order forecast column completes in R3.
- The forecast stays the single owner (D15): the reorder job reads it, it does not recompute demand.

Audit events: the forecast is a read (none). Reservation and release events are INV-15's (`inventory.reservation.created`, `.released`) with actor kind rule or system; PM part line edits keep existing PM audit events.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

Run 4 (kept):
- Gwendolyn Hebert [SME]: a class PM must not reserve 200 sets of parts that never release, so nothing is reserved before generation [V PMS-09].
- Marcus Delacroix [SME]: a 90-day demand list by item and week is enough to order against [INF].
- Colette Landry [SME]: label it a forecast; stock figures are never edited by the system [V].
- Units and substitutions on part lines are [U]; lean text item, quantity, optional note.

Run 5 additions:
- Gwendolyn Hebert [SME]: demand against available plus on order, per site; one number per part across all sites hides a shortage at the site that needs it [INF].
- Marcus Delacroix [SME]: shortage must show with the week it starts, so the planner can pull a purchase forward [INF].
- A text line (no part id) cannot be compared with stock: it stays "not checked", never "enough" [INF].
- Units: a PM line in a purchase or issue unit converts to the base unit through the part's conversion data, exact decimals [V D3].

## Acceptance

### PMS-17-AC1: 90 day demand [Run 4, kept]

- **Given** 40 upcoming cycles with part lines
- **When** a user with scheduling.view opens the 90 day view
- **Then** demand is summed by item and week, labeled "Forecast", and the stock column reads "not checked"

Run 5 note: the stock column reads "not checked" only for text lines; catalogue lines show stock (R5-AC3).

### PMS-17-AC2: Exclusions [Run 4, kept]

- **Given** a suspended instance, a retired instance and a cycle outside its seasonal window
- **When** the forecast is computed
- **Then** none contributes demand

### PMS-17-AC3: Class expansion without reservation [Run 4, kept]

- **Given** a class PM with 200 assets
- **When** the forecast is computed
- **Then** demand reflects 200 future cycles in the window but no reservation or stock row is written

### PMS-17-AC4: Copy at generation (negative for early copy) [Run 4, kept]

- **Given** a cycle beyond its lead window
- **When** the forecast and the sweep run
- **Then** no order and no placeholder part lines exist for it; at generation the lines are copied and `wo.parts_planned` fires once

### PMS-17-AC5: Scope and isolation [Run 4, kept]

- **Given** instances at Sites A and B and organization B
- **When** a Site A-only user requests the forecast and an out-of-site instance
- **Then** only Site A demand is returned and the out-of-site id answers 404

## Run 5 acceptance

### PMS-17-R5-AC1: PM part line picks from the catalogue

- **Given** a PM schedule and a user with scheduling.edit
- **When** they add a Parts line by picking a catalogue part (number or description search) with quantity and unit
- **Then** the line stores `part_id` and a unit convertible to the part's base unit; a free-text line is still accepted and is shown "Text, not stock"; a retired part is not offered; the Parts fieldset keeps its existing accessible names

### PMS-17-R5-AC2: Generation reserves through the real adapter

- **Given** a PM with a catalogue line (qty 2) and stock available, and a cycle entering its lead window
- **When** the order is generated
- **Then** the order's part line copies `part_id`, `wo.parts_planned` fires once, `InventoryPmPartsEvents` reserves 2 for the order's line, and `inventory.reservation.created` is audited with actor kind rule; short stock stores a backorder-flagged line

### PMS-17-R5-AC3: Stock-aware forecast

- **Given** demand of 6 in the 30 day horizon and 14 in 90 days for a part with 5 available and 4 on order
- **When** a user with scheduling.view and inventory.view opens the forecast
- **Then** the row shows demand, available 5, on order 4, and shortage 1 for 30 days and 5 for 90 days with the week the shortage starts, labeled "Forecast"; a text line shows "not checked"; a user without inventory.view sees demand only

### PMS-17-R5-AC4: On order is real only when purchasing exists

- **Given** the build before purchasing (round R3)
- **When** the forecast is read
- **Then** on order is 0 with the note "No orders recorded", never an estimate; after R3, open requisition and PO lines count (the formula is tested with fixtures in R2)

### PMS-17-R5-AC5: Stock figures per site

- **Given** the same part demanded at Sites A and B, stock only at Site A
- **When** the forecast is read by a user of both sites
- **Then** Site B shows the shortage, Site A does not, and a Site A-only user sees only Site A

### PMS-17-R5-AC6: Skip, suspend, retire and reschedule release reservations

- **Given** generated orders holding reservations
- **When** the cycle is skipped, the PM is suspended or retired, or the order is rescheduled out of its window
- **Then** the matching reservations are Released (actor kind rule), the Run 4 parts events each still fire once, and the exactly-one-registration structural test asserts the real adapter

### PMS-17-R5-AC7: Class PM hygiene

- **Given** a class PM generating 200 orders in a window with 10 units available
- **When** generation runs
- **Then** at most 10 units are reserved first come first served, the rest are backorder-flagged, nothing is reserved before generation, and no reservation remains for cancelled or skipped cycles

### PMS-17-R5-AC8: AI never edits a stock figure and the forecast is not stored

- **Given** the forecast read
- **When** it is computed
- **Then** no stock, min, max or reservation figure is written by the read, and the response is labeled "Forecast"

### PMS-17-R5-AC9: Isolation (negative)

- **Given** a user of organization B and an out-of-site user
- **When** they request the forecast for an A part id or an out-of-site instance
- **Then** 404 with the body of a missing record

## Out of scope here

Reorder logic and the draft requisition (INV-20, round R3, reads this forecast); kits (INV-19); stock comparison of text lines; the PM CSV part column (Developer decides; lean an optional part number column validated against the catalogue); reservation before generation.

## Open questions

- Part line fields (units, substitutes): unit now converts through part data; substitutes are not on PM lines.
- PM change control on regulated PMs: lean treat part lines as unprotected unless the spec says otherwise (carry-over A11), recorded as a fork.

## Test notes

Run 4 backend: window arithmetic, exclusions, event fires. api: 404.

Run 5: unit: forecast join and shortage week, unit conversion in decimals. structural: Run4RoundR4Tests.cs:182-193 and 317-320 amended on purpose (exactly one `IPmPartsEvents` registration and it is NOT the no-op, CO-2); `Run4/PmPartsAndImportTests.cs` stock label assertion amended; PM migration for `part_id` is new (M049 frozen). integration: generation reserves, release on skip, suspend, retire, class hygiene, per-site shortage, 404. E2E: add a catalogue line in scr-pm-form; forecast with stock on scr-pm-lookahead.

## Resolution (Run 4)

- Evidence: Run 4 round R4 (R4a backend, R4c gaps, R4b frontend; the R4 commit) on branch feature/20261104-wrenchwell-run4. Parts demand forecast over the 30/60/90 look-ahead (class expansion, suspended excluded, season respected), stock shown as Not tracked, no reservations, part lines copied only at generation with wo.parts_planned once, scope and isolation; Parts forecast tab on scr-pm-lookahead. Tests: PmPartsAndImportTests PMS17_*; vitest pm-r4b; E2E run4-r4.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
- Re-opened for Run 5 round R2; the Developer adds a Run 5 resolution at the end.

## Closure (Run 5)

Resolved in Run 5 R3: the parts forecast is stock-aware for catalogue lines (available, on order, shortage, state), text lines stay "not checked"; the label is tracked when any catalogue line exists.

Evidence: Run 5 round R3 on branch feature/20261107-wrenchwell-run5 (R3 commit; red against e00159b, green R3 integration 173/173, structural 88/88, E2E run5-r3 on the Developer stack). Disposition: resolved, verified by automated tests; not yet live-verified in an orchestrator walk (Gate 5).
