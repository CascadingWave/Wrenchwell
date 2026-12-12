---
id: PMS-09
title: "Multi-asset and class PMs"
module: "Preventive maintenance (PMS)"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B1.md section 2 row PMS-09 and Q1, Q2; grounding_A.md section 3; Addendum Run 4 D1, D3, D6, D22"
parent: "PMS-09 (Module B). Round R2. The data model supports it from PMS-01 (D1)."
decisions: ["Addendum D1", "Addendum D3", "Addendum D6", "Addendum D22"]
owner-overlap: "PMS-01 model, PMS-13 class-wide edits, PMS-10 generation (R3), PMS-14 suspend per asset, INV-15 reservations (Run 5)"
screens: ["scr-pm-form", "scr-pm-detail"]
components: []
---

# PMS-09 - Multi-asset and class PMs

## Requirement

Full source text: "A PM can apply to several assets or to every asset in a class, each generating its own work order. A class-wide edit to a regulated PM goes through the PMS-13 approval (PR03 3.5). Parts reservations made for each work order follow PMS-12 and INV-15 release rules (a class-wide PM must not hold 200 reservations that never release)."

Screens: scr-pm-form (targets: assets, class, location node), scr-pm-detail (instances table with per-asset next due and state). Permission area: scheduling (scheduling.create, scheduling.edit, scheduling.suspend per instance).

REUSE (confirmed): assets, asset classes with parent classes and the equipment tree (`backend/src/Wrenchwell.Modules.Assets/EquipmentTree.cs`); location tree under site; site scope. There is no asset group entity (grounded by search: asset_group, AssetGroup, asset_set, fleet, equipment_group not found), so targets are an asset, an asset class, a location node or a site. NET-NEW: pm_instance rows (one per target asset, own last completion, next due, state, cycle counter), class expansion at generation, the instances table, the idempotency scope per instance (D3, `pm_cycle` unique per org, instance, cycle key).

Decision (D1, D22): per-asset schedule state is mandatory, so the PM is a definition plus targets plus one instance per asset from day one. A new asset in the class joins at the next sweep; an asset moved out or retired leaves; per-asset interval overrides are not allowed (avoid). Parts are copied to the order at generation only, never for future un-generated cycles, and released through the pm.suspended and pm.retired events (no-op adapter until Run 5).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: 200 assets must be 200 independent orders that complete independently, not one huge order [V grounding_B1 PMS-09].
- Anil Raman [SME]: retiring one asset stops only its schedule [V].
- Raymond Guidry [SME]: a class-wide regulated edit is the riskiest bulk change; it must go through approval [V].
- An asset belonging to two PMs with overlapping triggers is allowed; consolidation is PMS-08 (R3) [INF].
- Roles/audit: RS. Class expansion is performed by the system actor and audited per instance created.

## Acceptance

### PMS-09-AC1: Class of 200 assets gives 200 independent instances

- **Given** a PM targeting a class with 200 assets
- **When** generation runs for the lead window
- **Then** 200 instances exist and each generates its own order, each completes independently, and one pm_cycle row exists per instance per cycle with no duplicate on a second sweep

### PMS-09-AC2: Non-regulated class edit applies to future orders only

- **Given** a non-regulated class PM with open orders
- **When** a user with scheduling.edit changes its priority
- **Then** only future orders use it, open orders keep theirs with a change notice, and `scheduling.pmschedule.edited` is audited once for the PM

### PMS-09-AC3: Regulated class edit needs approval

- **Given** a regulated class PM
- **When** an editor changes the hard maximum for the class
- **Then** one PMS-13 proposal is created, nothing applies until approved, and no per-instance edit is possible

### PMS-09-AC4: Asset joins and leaves

- **Given** an asset added to the class next week and another asset retired
- **When** the next sweep runs
- **Then** the new asset gets its own instance (`scheduling.pminstance.created`), the retired asset's instance is suspended with cause, the others are untouched, and the PM definition shows no edit

### PMS-09-AC5: No reservations for future cycles

- **Given** a class PM with 200 instances and parts lines
- **When** generation creates orders for the lead window
- **Then** part lines are copied only onto generated orders, the event wo.parts_planned fires per order, and no reservations exist for cycles not yet generated

### PMS-09-AC6: Targets outside the caller's sites (negative)

- **Given** a Planner with scheduling.create at Site A only
- **When** they save a PM whose class includes assets at Site B, or a user of organization B requests the PM
- **Then** the save is refused naming the out-of-scope assets or the instances are limited to in-scope assets as the form states, the B user gets 404, and nothing is stored for refused targets

## Out of scope here

Consolidated multi-PM visits (PMS-08, R3); the CSV import path (PMS-18, R4); stock reservations.

## Open questions

- Whether a class PM spanning sites is allowed or a PM is per site (lean: a PM belongs to one site; a multi-site class needs one PM per site).

## Test notes

integration: 200-instance generation with duplicate sweep, isolation. frontend unit: instances table paging. e2e: class PM creates instances.

## Progress note (Run 4 R2)

- Built in R2 (commits 49fcf81, 2106713 and the R2b commit): AC1 (instances per class member at activation, 5-asset test), AC2, AC3, AC6 built and tested.
- Remaining: AC1 at 200 assets with orders, AC4 (asset joins/leaves at the sweep) and AC5 (no reservations for future cycles) need the R3 generator. The entry stays Open until then (fork K31).

## Progress note (Run 4 R3)

- R3 adds AC4 (asset joins and leaves at the sweep; PmGenerationTests PMS09_AC4). Remaining: AC1 at 200 assets with orders not yet demonstrated at that scale; AC5 parts lines and wo.parts_planned need the parts contract (Run 5). Stays Open.

## Resolution (Run 4)

- Evidence: Run 4 round R4 (R4a backend, R4c gaps, R4b frontend; the R4 commit) on branch feature/20261104-wrenchwell-run4. R2/R3 built AC1 (instances), AC2-AC4, AC6; R4 adds AC1 at scale (200 class assets: one sweep 200 orders, second sweep none, independent completion; fork K56) and AC5 (part lines copied only onto generated orders, PartsPlanned fires per order, no reservation for future cycles). Tests: PmLeftoverTests K56, K51; PmPartsAndImportTests PMS17_AC4.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
