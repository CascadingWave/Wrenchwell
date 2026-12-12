---
id: INV-19
title: "Parts kits attached to PM templates"
module: "Parts, inventory and purchasing (INV) - Kits"
priority: Should
phase: run5
slice: S4
status: Closed
resolved: 2026-11-08
source: "Business_Requirements/cmms-business-requirements-D-parts-inventory-purchasing.md INV-19; Runs/Run5/work/grounding_B.md section 1 INV-19; grounding_A.md section 1.2; Addendum Run 5 D18, D10"
parent: "INV-19 (Module D). Round R3."
decisions: ["Addendum D18", "Addendum D10", "Addendum D12", "RS8"]
owner-overlap: "PMS-01 and PMS-17 (PM parts and the forecast; PMS-17 owns the forecast and is re-opened in R2), INV-15 (generated order reserves the kit), PMS-09, PMS-12 and PMS-14 (release of reservations), PLN-06 (readiness), WOM-62 (kitting for projects, Later)"
screens: ["scr-prt-detail", "scr-stk-availability"]
components: ["PmPartLine.part_id (edit of pm-form Parts fieldset)", "InventoryPmPartsEvents", "KitView (read model over pm_part_line)"]
---

# INV-19 - Parts kits attached to PM templates

## Requirement

Full source text (Module D, controlling): "**Parts kits** attached to PM templates. The parts forecast for upcoming PMs is owned by PMS-17; this row refers to it and does not compute its own (PR03 2.4)."

Run 5 scope add (grounding_B): PM schedules reference parts lists that Run 4 left as text. A kit is the consumption list on a PM template (what one PM cycle uses); a bill of materials (INV-06) is what fits the asset. They are different things and stay separate.

Screens: edits to the PM form Parts fieldset (pick from the catalogue, text stays valid) and the PM look-ahead forecast (stock-aware, owned by PMS-17), plus scr-prt-detail ("used in PM kits" list) and scr-stk-availability. Permission areas: scheduling.edit to change a kit; inventory.view to see stock; no new area.

REUSE (confirmed paths): table `app.pm_part_line` (`backend/src/Wrenchwell.Data/Migrations/Sql/M049_PmMetersEventsPartsImport.sql:338-387`, structured lines with line_no, item_code, description, quantity, unit, soft retire); `PmGenerator.cs` and `WorkOrderGeneration.cs` (lines copied to the order with source pm); port `IPmPartsEvents` in `backend/src/Wrenchwell.Modules.Scheduling.Contracts/PmR4Contracts.cs:35-41` replaced by `InventoryPmPartsEvents` (D18; single registration, the no-op `NoPmPartsEvents` in `backend/src/Wrenchwell.Hosting/NoPmPartsEvents.cs` is removed); the form `frontend/src/app/features/scheduling/pm-form.ts:459-483`; the forecast `PartsForecastAsync` (`PmGeneratorR4.cs:265-290`). NET-NEW: nullable `part_id` on `pm_part_line` with composite FK (M060), the catalogue picker, a kit view, reservation of the kit when a PM order is generated. The kit is the existing PM part lines, not a new table.

Decisions (Addendum D18, D10): the generated order reserves the kit at planning (`wo.parts_planned` event); a short reservation is stored as a backorder-flagged request and never drives available below zero; skip, suspend, retire and reschedule release reservations through the adapter; a line without a `part_id` stays valid text and is flagged for the Parts to review queue only when it reaches a work order as non-catalogue. The forecast stays in PMS-17; this entry adds no second computation.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified. Storeroom defaults are "orchestrator default, to confirm with a practitioner".

- Gwendolyn Hebert [SME]: a class-wide PM must not hold 200 reservations that never release; release on skip and suspend is part of the kit rule [V grounding_B INV-15].
- Marcus Delacroix [SME]: the kit follows the PM, so changing the kit changes future cycles only; orders already generated keep their lines [INF].
- A kit with a retired part, or one unsuitable for the asset class (INV-03), is flagged at save and at generation [INF].
- Whether kit quantity should vary by asset class is [U]; lean: one quantity per PM line, class-wide variants out of scope.
- Roles, audit, retention: RS. PM part-line changes are audited with the PM's existing events; `pm_part_line` stays retained with the PM.

## Acceptance

### INV-19-AC1: Pick kit lines from the catalogue

- **Given** a Planner with scheduling.edit and Active parts in the catalogue
- **When** they add a part line to a PM through the picker with quantity 2 and unit each
- **Then** the line stores `part_id`, the unit comes from the part, text lines still save as before, and the PM edit is audited with the existing PM event

### INV-19-AC2: Retired or unsuitable part in a kit (negative)

- **Given** a Retired part and a part whose suitability excludes the PM's asset class
- **When** a user adds either to a PM kit
- **Then** the retired part is refused with an inline error, the unsuitable part is refused with the reason, and nothing is stored

### INV-19-AC3: Generated order reserves the kit

- **Given** a PM with a two-line kit and stock available for both lines
- **When** the PM generator creates the work order
- **Then** the order carries the lines with source pm, one reservation per line exists in state Active, the on-hand figure is unchanged, available drops by the reserved quantity, and `inventory.reservation.created` is audited with actor kind rule

### INV-19-AC4: Short kit becomes a backorder-flagged request

- **Given** a kit line needing 5 with 3 available
- **When** the order is generated
- **Then** the reservation holds 3, the line shows a shortfall of 2 flagged as backorder, available never goes below zero, and the availability panel shows the shortfall

### INV-19-AC5: Kit appears in the stock-aware forecast

- **Given** two PM cycles in the next 60 days using 4 of a part with 3 available and 2 on order
- **When** the PM look-ahead forecast loads
- **Then** it shows demand 4, available 3, on order 2 with the date and a shortage state computed by PMS-17, this entry computes nothing of its own, and a PM line without a `part_id` shows as "stock unknown"

### INV-19-AC6: Skip, suspend and retire release the kit

- **Given** generated orders holding reservations from a class-wide PM
- **When** one cycle is skipped, the PM is suspended, and another order is cancelled
- **Then** the matching reservations move to Released, `inventory.reservation.released` is audited for each, the adapter is registered once and is not the no-op, and no reservation outlives its order

### INV-19-AC7: Two generated orders compete for the last unit

- **Given** two PM orders generated at the same moment for a part with available 1
- **When** both reserve
- **Then** the first holds the unit, the second holds none and is flagged backorder, and no reserved total exceeds on hand

### INV-19-AC8: Isolation and permission (negative)

- **Given** a user of organization B and a Technician without scheduling.edit
- **When** B requests organization A's PM kit and the Technician edits a kit
- **Then** B gets 404 with the missing-record body and the Technician gets 403

### INV-19-AC9: Idempotent generation

- **Given** the generator runs twice for the same cycle
- **When** the second run executes
- **Then** one order and one set of reservations exist (reservations idempotent per order line)

## Out of scope here

The forecast screen and its calculation (PMS-17); kitting for projects (WOM-62 Later); kit quantity by asset class; bulk-issue of consumables as a rule (A17); the readiness meaning of "ready" (PLN-06).

## Open questions

- Whether a part with a one-way approved alternate may fill a kit shortfall automatically (lean: no, a person substitutes at issue, INV-02).

## Test notes

unit: reservation arithmetic with exact decimals, short reservation rule. structural: `IPmPartsEvents` has exactly one registration and it is not `NoPmPartsEvents` (Run4RoundR4Tests.cs:182-193 and 317-320 amended with a register entry, see CO-2); Run4 PmPartsAndImportTests forecast label amended. integration: generation reserves, skip and suspend release, parallel generation, retired and unsuitable refusal, cross-tenant 404, idempotent run, isolation class with negative control for the new FK. e2e (desktop): edit a PM kit, generate an order, see the reservation. frontend unit: picker and line validation.

## Closure

Resolved in Run 5 R3: PM template part lines pick catalogue parts (kits), and the PMS-17 forecast keys catalogue lines by part and shows available, on order, shortage and the state enough, covered by order or short per part over the sites of its cycles.

Evidence: Run 5 round R3 on branch feature/20261107-wrenchwell-run5 (R3 commit; red against e00159b, green R3 integration 173/173, structural 88/88, E2E run5-r3 on the Developer stack). Disposition: resolved, verified by automated tests; not yet live-verified in an orchestrator walk (Gate 5).
