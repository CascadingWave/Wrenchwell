---
id: CO-R6-2
title: "Reorder and readiness cluster: C2 direct lines, C8 closed bins, C9 N+1, D2 duplicate in-transit query (carry-over)"
module: "Parts, inventory and purchasing (INV) - reservations, availability, reorder"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R1, commit 1be2139 (K273, K278): C2, C8, C9 (constant 14 commands), RF-D2; R1CarryOverTests red then green. Disposition: resolved, integration verified."
source: "Runs/Run6/work/grounding_C.md sections 2.2, 2.3, 2.4, 2.6; Run 5 review verifiers verify_fd24899.md and verify_92c35e7.md; scope.md 'MUST CARRY IN'; code Inventory/ReservationService.cs:229-236 and :266-272, Inventory/ReorderService.cs:58-84, Inventory/TransferService.cs:103-111, Work/WorkOrderPartLinesR2.cs:299"
parent: "Run 5 carry-overs C2, C8, C9, D2. Round R1, one change set (they share the on-hand, reserved and in-transit queries). Feeds the Run 6 'stock below min' and parts-readiness KPIs (RPT-09, RPT-12)."
decisions: ["Addendum D24", "Addendum D6", "Addendum D7", "RS: none (no change to roles, audit, retention, export or disclosure; no new event, permission or endpoint)"]
owner-overlap: "Run 5 availability, reorder and direct-purchase rows (INV-18 is direct purchase per the INV-24 entry), PLN-06 (parts readiness), RPT-12 (inventory KPIs), CO-R6-1 (ledger)"
screens: []
components: ["ReservationService.ReadinessAsync", "AvailabilityService.InTransitAsync", "ReorderService.SuggestAsync", "TransferService.InTransitAsync", "PartLineService.StockInfoAsync"]
---

# CO-R6-2 - Reorder and readiness cluster (C2, C8, C9, D2)

## Requirement

Four open Low findings from Run 5 that share three queries (on hand per part and storeroom, reserved, in transit). They are planned as one change set so the readiness and reorder figures read one definition before Run 6 builds KPIs on them. All four are OPEN on main 04482a9 (re-read 2026-11-09).

**C2 - readiness counts direct-purchase lines (grounded).**
- `Wrenchwell.Modules.Inventory/ReservationService.cs:231` `ReadinessAsync` selects `WorkOrderPartLine` rows with `l.State != "not_used"`; the loop then calls `reservations.NeedAsync(l, ...)` and `if (need <= 0) continue; reservedAll = false; ... shortLines++`.
- A direct purchase (`Wrenchwell.Modules.Work/DirectPurchaseCost.cs:36`) creates a line with `State = PartLineStates.Used, Source = "direct"`, PartId set, IssuedQuantity 0. `NeedAsync` is the full quantity, so a catalogue part that was bought and never stocked shows as an unmet need ("Parts short: N lines") on the order panel and in every roll-up. `PartLineService.StockInfoAsync` (`Wrenchwell.Modules.Work/WorkOrderPartLinesR2.cs:299`) renders a short or available state for the same line.
- Fix: exclude source direct from the readiness query (constant, not a literal; a constant `PartSourceDirect = "direct"` exists at `Wrenchwell.Data/HandWritten/Run5Inventory.cs:417`, confirm it is the part-line source before using it) and treat a direct line in `StockInfoAsync` like an issued line (no availability).

**C8 - reorder on hand counts closed bins (grounded).**
- `Wrenchwell.Modules.Inventory/ReorderService.cs:78-81` sums `StockBalance.OnHand` joined to `StockLocation` with `l.ParentId == s.StoreroomId` and no status filter, while `ReservationService.AvailableAsync` filters `l.Status == LocationStates.Active`. Stock sitting in a closed bin suppresses a needed reorder and the reorder screen disagrees with part availability.
- Fix: one status filter; better loaded once, see C9.

**C9 - reorder N+1 (grounded).**
- `ReorderService.cs:62-63` runs one in-transit query per storeroom; `:78-82` runs an on-hand `SumAsync` and a `reservations.ReservedAsync` per suggestion row inside a loop of up to 2000 rows (about 4000 queries plus one per storeroom), hourly per organization.
- Fix: two grouped queries before the loop (on hand by (part, storeroom) over ACTIVE bins; reserved by (part, storeroom)) and one in-transit query keyed by (part, destination storeroom) that already exists in `TransferService.InTransitAsync` (see D2). The number of SQL commands must not grow with the number of rows.

**D2 - duplicate in-transit query (grounded).**
- `ReservationService.cs:266-272` (`AvailabilityService.InTransitAsync`, keyed by part) and `Wrenchwell.Modules.Inventory/TransferService.cs:103-111` (internal, keyed by (part, storeroom)) are two copies of one rule (`RemovedAt == null`, shipped minus received, state in transit). Both are correct today after the C3 fix; two copies can drift.
- Fix: `AvailabilityService` delegates to the one `TransferService` query (or both call one static helper). Callers: `Wrenchwell.Modules.Inventory/PartService.cs:468`, `ReservationService.cs:218` (`ForPartsAsync`), `ReorderService.cs:63`.

**Behaviour that must not change.** The reorder formula, thresholds, the draft requisition path (`CreateDraftsAsync`), the hourly reorder job and urgent ordering. Reserved quantity is untouched by the closed-bin rule. More drafts will appear where closed bins hold stock: that is the intended effect and is stated in the change note.

**REUSE (confirmed paths):** the four files above, `LocationStates.Active`, `PartLineStates`, the existing R3 reorder tests. **NET-NEW:** none (no migration, no endpoint, no permission). Not found by `reorder` + `closed bin` tests of the filter beyond the ones named.

**Blast radius.** Work order panel parts chip, backlog readiness and planning use `ReadinessAsync` (only orders with direct lines change); reorder screen, requisition drafts and the hourly job use `SuggestAsync`; part view uses the in-transit figure. Run 6 KPIs ("orders ready", "stock below min") read these services, so the change lands before RPT-09 and RPT-12. No audit event names change. Risk Low (C2, C8, D2), Low-Medium (C9 refactor of the position math).

**Permissions and audit.** No change. Site scope on the reorder suggestions and readiness is unchanged and is part of the regression set (AC8).

## SME lens notes

AI persona lenses, not experts. Tags: [V] read, [SME], [INF], [U].
- Gwendolyn Hebert [SME]: a part in a closed bin is not usable stock; counting it hides a stockout until the work order needs it [V code, INF from persona].
- Marcus Delacroix [SME]: a planner trusts the readiness chip only if a part bought outside the storeroom does not make the order look short [INF].
- Priya Nair [SME]: an hourly job that issues thousands of queries per organization is a platform cost that multiplies by tenants [INF].
- Whether a closed bin should surface a separate "stock in closed bins" hint is a product call, not decided here [U].

## Acceptance

### CO-R6-2-AC1: C2 red test, direct purchase does not make an order short
- **Given** an open work order and a catalogue part with zero stock, and a direct purchase of 3 of that part recorded on the order (line source direct, state used)
- **When** the readiness of the order and the line view are read
- **Then** parts readiness is not_applicable or ok (never not_ok "Parts short"), shortLines is 0, and the line view availability is not short (`R2ReadinessTests` or `R3DirectPurchaseTests`, fixtures R5R3Support and R5R2Support)

### CO-R6-2-AC2: C2 sibling, a real shortage still shows
- **Given** the same order with a second, planned catalogue line of 5 units and 2 available
- **When** readiness is read
- **Then** the order is not ready with "Parts short: 1 line", the direct line is not counted, and the count equals the number of non-direct short lines

### CO-R6-2-AC3: C8 red test, a closed bin does not count
- **Given** 50 units in a bin that is Closed, 0 units in active bins, a part with min 10 and reorder enabled with max 40
- **When** the reorder suggestions are read
- **Then** the part is triggered with onHand 0 (not 50), and reserved quantities are unaffected; reopening the bin removes the suggestion (`R3ReorderTests`)

### CO-R6-2-AC4: C8 consistency with availability
- **Given** the same part with 20 in an active bin and 30 in a closed bin
- **When** part availability and the reorder suggestion are read
- **Then** both state 20 on hand for the storeroom (one definition)

### CO-R6-2-AC5: C9 query count is constant
- **Given** an EF command counter or interceptor in the test fixture, a storeroom setup with 10 suggestion rows and the same with 100 rows (two storerooms)
- **When** `SuggestAsync` runs for each
- **Then** the number of SQL commands is the same for 10 and 100 rows (at most 12 in total), and the existing assertions on onHand, reserved, on order and in transit values pass unchanged

### CO-R6-2-AC6: D2 one in-transit definition
- **Given** a transfer in transit with one received line (partial), one line of 4 shipped and one draft line removed before shipping
- **When** the part availability in-transit figure and `TransferService.InTransitAsync` for the same part and storeroom are read
- **Then** the two figures are equal (4 outstanding), the removed line contributes 0, and a structural or unit check shows a single query implementation

### CO-R6-2-AC7: Reorder job and drafts regression
- **Given** a suggestion that was already drafted on a previous hour
- **When** the hourly reorder job and `CreateDraftsAsync` run twice
- **Then** exactly one draft requisition line exists (dedupe unchanged), the draft carries the same quantity formula as before, and the job heartbeat is written once per run

### CO-R6-2-AC8: Site and tenant scope (negative)
- **Given** a user who holds the reorder verb at Site A only and a user of organization B
- **When** each reads suggestions that include a Site B storeroom
- **Then** Site B rows are absent for the Site A user (404 for a direct Site B suggestion id), organization B sees nothing of organization A, and nothing is stored

### CO-R6-2-AC9: Empty case
- **Given** a storeroom with no balances, no reservations and no transfers
- **When** suggestions and readiness are read
- **Then** both return empty or not_applicable results without error and with the same constant query count as AC5

## Out of scope here

Any new reorder policy, a "stock in closed bins" report, and moving the on-order queries (already single). A "stock below min" KPI belongs to RPT-12.

## Open questions

- Whether `StockInfoAsync` should show "bought directly" as a state label for a direct line (lean: yes, no availability, text only; confirm with the string owner).

## Test notes

integration (T-I Run5): R2ReadinessTests or R3DirectPurchaseTests (C2), R3ReorderTests (C8, C9, D2 equality), R2TransferTests (D2). Add a command counter to the integration fixture if none exists (an EF interceptor, test project only). unit: none. structural: one in-transit implementation (a source grep for the query shape is enough). Run the whole Run 5 R2/R3 integration classes as the regression net.
