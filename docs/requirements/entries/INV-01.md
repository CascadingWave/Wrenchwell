---
id: INV-01
title: "Parts master"
module: "Parts, inventory and purchasing (INV)"
priority: Must
phase: run5
slice: S4
status: Closed
resolved: 2026-11-08
source: "Runs/Run5/work/grounding_B.md section 1 row INV-01 and ambiguities A3, A4; grounding_A.md sections 1.3, 2.7, 2.8, 2.16; docs/requirements/modules/cmms-business-requirements-D-parts-inventory-purchasing.md (INV-01); Addendum Run 5 D2, D3, D9"
parent: "INV-01 (Module D). Round R1. Evidence CMP 4/4, SME:GH, PR03 2.4 and 5.3."
decisions: ["Addendum D1", "Addendum D2", "Addendum D3", "Addendum D6", "Addendum D26", "PEN-08", "CG-05", "RS8"]
owner-overlap: "INV-09 per-storeroom attributes, INV-02/03/04 alternates, suitability and SDS (R2, same part record), INV-07 derived criticality, INV-22 supplier numbers and vendors (R3), INV-33 import and export (R4), PMS-22 expiry reminders, AST-20 bill of materials"
screens: ["scr-prt-list", "scr-prt-form", "scr-prt-detail"]
components: ["part list with search and filters", "part form with units and conversions fieldsets", "part detail tabs (stock by bin, history, used on, vendors, labels)", "unit and conversion editor"]
---

# INV-01 - Parts master

## Requirement

Full source text: "A **parts master**: part number, description, manufacturer, supplier part numbers, category, unit of measure with conversions, cost, photo, documents, shelf life or expiry (reminders through the expiry service owned by PMS-22), custom fields. **Multi-site scope (PR03 5.3):** the part number, description, manufacturer, category and unit of measure are held once per tenant; cost, min and max, lead time and preferred vendor are held per storeroom (INV-09). The **unit of measure is frozen once any transaction exists** for the part; a change needs a new part or a recorded conversion."

Screens: scr-prt-list (parts list and search with stock, criticality, hazard icon), scr-prt-form (add or edit a part: units and conversions, supplier numbers, shelf life, category, photo and documents; the min/max section is read-only here and edited per storeroom under INV-09), scr-prt-detail (stock by bin, ledger history, used-on assets, vendors and prices, labels). Permission area: inventory (view, create, edit; retire and reactivate use edit; cost shown only to holders of work_orders.view_costs, D6). Parts are organisation-wide objects: create and edit need the grant at all sites, not one site (grounding_C lesson S1) [INF].

REUSE (confirmed paths, grounding_A): `IFileService` and the `work_order_attachment` link-table pattern for photo and documents (`backend/src/Wrenchwell.Modules.Files.Contracts/FilesContracts.cs`, `Files/FileService.cs`); `app.config_list` kind `category` (CHECK list in M006, `Modules.Config/Seed/baseline-config.json`) for the part category list; rule data `RuleLookup` for upload allow-lists and the rounding rule (`backend/src/Wrenchwell.Data/RuleLookup.cs`); `ListQuery` and `SortRequest` and the tsvector search idiom of `app.location_node` for the list; the soft-delete idiom `retired_at` + `retired_by` with a CHECK pair and a partial unique index among live rows (`M049` `pm_part_line`); `IAuditWriter`; list-screen layout conventions (`frontend/src/app/features/projects/prj-list.ts` as the shape). NET-NEW: tables part, part_supplier_number, part_uom_conversion, part_attachment, unit_of_measure (logical names; the Developer chooses SQL names), migration M059 (and M061 for the attachment table if placed there), the Inventory module pair `Wrenchwell.Modules.Inventory` + `.Contracts` (D1, built under CO-1), the part category seed list, the three screens. The existing `unit_of_measure` config list belongs to meters (`Meters/MeterService.cs:24`) and is NOT reused: parts use their own table with conversions (grounding_A 2.16, finding 10).

State table, part (Active > Retired): Active to Retired (inventory.edit; guard: on hand is zero in every bin the caller can see and in every bin overall, no open reservation); Retired to Active (inventory.edit). No other states. Events: `inventory.part.created`, `inventory.part.updated`, `inventory.part.retired`, `inventory.part.reactivated`, `inventory.unit.created`, `inventory.unit.updated`, `inventory.conversion.added`, `inventory.attachment.added`, `inventory.attachment.removed`.

Decision (D2, D3): a part holds part_number (unique among live rows, compared after trimming and ignoring case), description, manufacturer, category, base unit, hazardous flag (the SDS link is INV-04, R2), shelf-life days, status. Supplier part numbers live in `part_supplier_number` (vendor reference is nullable until INV-22 in R3, so a supplier number may be stored as free text with a vendor name now and linked later) [INF]. Quantities are `numeric(18,4)`, conversion factors `numeric(18,6)`, all arithmetic in `decimal`, never double. A conversion maps a purchase unit or issue unit to the base unit by an exact decimal factor held as data. The base unit and every existing conversion are frozen after the first stock transaction on the part (D3): a new unit is a NEW conversion row, never an edit; changing the base unit needs a new part. The part number is also immutable after the first transaction (D2). Rounding of a converted quantity follows rule data (half away from zero at the unit's scale). Cost is not typed on the part: the moving-average unit cost is derived from receipts (D6, INV-11) and is visible only with work_orders.view_costs.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Storeroom defaults are "orchestrator default, to confirm with a practitioner". Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Gwendolyn Hebert [SME]: parts must be a master list, not a free-text note; the shelf says 4 and the system says 10 when parts are text [V persona sample voice].
- Gwendolyn Hebert [SME]: unit of measure is where stock goes wrong silently: a case of 12 received as 12 cases, then issued as each. Frozen base unit plus conversions as data is the control [V grounding_B1 failure modes].
- Gwendolyn Hebert [SME]: duplicate part numbers differing in case or a trailing space are the commonest master-data defect; compare normalised [V grounding_B1].
- Spec-accuracy [V grounding_B A3, Addendum D6]: Module D says cost is held per storeroom; the Addendum (binding) keeps ONE moving average per part for the organisation and per-storeroom min, max, lead time and preferred vendor. Follow the Addendum; the difference is listed for Owner (RS5 covers the transfer cost rule).
- Shelf life [U]: the Addendum stores shelf-life days but has no lot or expiry-date record in the ledger (D5), so an expiry reminder through PMS-22 has no date to count from. Lean: store the field now; the expiry-date capture (optional date on a receipt line) and the PMS-22 reminder hook come with receiving in R3; recorded as a partial.
- Custom fields (PLT-36) [U, grounded by search: custom_field in `HandWritten/SchemaCatalogExtras.cs` M034 and `ConfigEndpoints.cs`, work-order scoped]: whether parts can join the existing custom-field mechanism is not confirmed. Lean: not built in R1 unless object kinds widen by a config change only; recorded as a partial with a written reason in the status file.
- Marcus Delacroix [SME]: PM part lines and the forecast need real part numbers to join stock [INF; R2 and R3 consume this].
- Retiring a part with stock on hand [U]: the Addendum is silent; lean refuse (a retired part cannot be issued, so stock would be stranded as phantom stock).
- Roles, audit, retention and export are conservative; RS8 (parts and vendors are retained, no user delete).

## Acceptance

### INV-01-AC1: Create a part

- **Given** a user with inventory.create at all sites and the category list seeded
- **When** they save a part with part number "BRG-6204", a description, manufacturer, category, base unit "each" and optional shelf-life days
- **Then** the part is Active with a UUIDv7 id in their organisation, it appears in scr-prt-list, and `inventory.part.created` is audited with the actor and the new values

### INV-01-AC2: Duplicate part number refused (negative)

- **Given** a live part "BRG-6204"
- **When** a user saves another part as " brg-6204 " (case and spaces differ)
- **Then** the save is refused with an inline error on the part number field and a link to the existing part, and nothing is created; a retired part's number may be used again [INF, D2 "unique among live rows"]

### INV-01-AC3: Supplier part numbers

- **Given** a part
- **When** the user adds two supplier part numbers (vendor name, number) and removes one
- **Then** both changes show on scr-prt-detail, a duplicate number for the same vendor is refused, and `inventory.part.updated` records the change

### INV-01-AC4: Base unit frozen after the first transaction

- **Given** a part with at least one stock transaction (INV-11)
- **When** a user tries to change its base unit or its part number
- **Then** the server answers 409 with code `part_frozen`, the form shows the field read-only with the reason "A transaction exists; add a conversion or create a new part", and nothing changes; before any transaction the same edit succeeds and is audited

### INV-01-AC5: Conversions are exact data and freeze

- **Given** a part with base unit "each" and a conversion "case" = 12.000000 each
- **When** a receipt of 2 case is converted, and later a user tries to edit the factor after a transaction exists
- **Then** 2 case converts to exactly 24 each, the edit of the existing conversion is refused (409 `conversion_frozen`), a NEW conversion row "case-of-24" can be added (`inventory.conversion.added` audited), and the converted quantity is rounded by the rule-data rule (half away from zero at the unit's scale) when a factor such as 0.083333 produces more decimals than the unit's scale

### INV-01-AC6: Exact decimals (0.1 x 10)

- **Given** a part with base unit "lb" (scale 4) and a conversion factor of 0.100000 lb per "scoop"
- **When** ten scoops are converted and summed, and ten receipts of 0.1 lb are posted (through INV-11)
- **Then** the result is exactly 1.0000 lb (unit test with `decimal`; integration test through the ledger), no floating-point type is used for a quantity or factor in the Inventory module or its SQL (structural test), and a quantity with more decimals than the unit's scale is refused with 422, not silently rounded

### INV-01-AC7: Retire and reactivate

- **Given** an Active part with zero stock everywhere and no open reservation
- **When** a user with inventory.edit retires it, and later reactivates it
- **Then** the part is hidden from pickers and cannot be issued or received while Retired, its history and ledger rows stay visible, `inventory.part.retired` and `inventory.part.reactivated` are audited, and no DELETE exists in the API or the database grants

### INV-01-AC8: Retire with stock refused (negative)

- **Given** a part with 3 on hand in some bin
- **When** a user retires it
- **Then** the server answers 409 `part_has_stock` with the bins and quantities, and the part stays Active

### INV-01-AC9: List, search and filters

- **Given** parts with several categories, a hazardous part and a part below minimum
- **When** the user searches "6204" or "bearing" or a supplier part number, and filters by category, status, hazardous and below-minimum
- **Then** matches come from number, description, manufacturer and supplier numbers, the list shows On hand and Available (INV-10), the criticality (INV-07) and a hazard icon, sorting and paging follow `ListQuery`, and On hand counts only the storerooms at sites the caller can see

### INV-01-AC10: Photo and documents

- **Given** a part
- **When** the user attaches a photo, a data sheet PDF and a file whose type is not on the allow-list
- **Then** the first two are stored through `IFileService` (magic-byte check, size and type limits from rule data, scan status recorded) and listed with `inventory.attachment.added`, the third is refused with the standard upload error, and removing an attachment is audited (`inventory.attachment.removed`) and keeps the file record per retention

### INV-01-AC11: Permission and site scope (negative)

- **Given** a user with inventory.view only, and a user with inventory.create at one site only
- **When** the first posts or edits a part, and the second creates a part
- **Then** both get 403 with no change; a user with no inventory.view does not see the Parts menu items and gets 403 from the endpoints

### INV-01-AC12: Cross-tenant isolation (negative)

- **Given** a part in organisation A and a user of organisation B
- **When** B requests the A part by id, searches for its number, or posts a supplier number or conversion against its id
- **Then** every answer is 404 with the same body as a missing record, B's list never contains it, and an owner-context negative control proves the isolation test is not blind

### INV-01-AC13: Idempotent create

- **Given** a create request with `X-Client-Operation-Id` K
- **When** the same request is retried after a timeout
- **Then** the first result is returned and exactly one part and one audit event exist

### INV-01-AC14: Cost visibility

- **Given** a part with a computed average cost and two users, one with work_orders.view_costs and one without
- **When** each opens scr-prt-detail and the list
- **Then** only the first sees unit cost and stock value; the second sees quantities only and no cost column in the list or any API payload

### INV-01-AC15: Phone list at 320 px

- **Given** a 320 px viewport
- **When** a technician or storeroom user opens scr-prt-list and scr-prt-detail
- **Then** rows stack as cards without horizontal scroll, search stays at the top, and the stock by bin block is readable

## Out of scope here

Min, max, lead time and preferred vendor per storeroom (INV-09); alternates, suitability and SDS (INV-02, INV-03, INV-04, R2); vendors and price history (INV-22, R3); CSV import and export (INV-33, R4); lots and serial tracking and expiry-date capture (not in Run 5; shelf-life reminder wiring comes with receiving); FIFO or FEFO issue; food-grade flags (INV-05, 1.1); AI unit mapping (hook only, INV-33).

## Open questions

- Retiring a part with stock: lean refuse.
- Reuse of a retired part number: lean allowed (Addendum D2).
- Shelf-life reminders and custom fields: partial as described; confirm at Gate 5.
- Whether the unit scale (decimal places) is held per unit_of_measure row (lean: yes, seeded: each 0, others 4).

## Test notes

unit: decimal arithmetic, 0.1 x 10, case-of-12, rounding rule, part number normalisation. structural: no double or float or real in Inventory quantity code and SQL; part tables carry org_id, FORCE RLS, no DELETE grant; event names three segments and registered; frozen-column triggers. integration (`backend/tests/Wrenchwell.Tests.Integration/Run5/`): create, duplicate, frozen unit, conversion add, retire guard, attachments, idempotent retry, 403 and 404 cases, cost visibility, site-sum of On hand. isolation: a class whose name contains "Isolation" with owner-context negative control (NC1, NC2). frontend vitest (`prt-r1.spec.ts`): list, form dirty guard, strings lazy. E2E `frontend/e2e/run5-r1.spec.ts` desktop (create, search, retire guard) and `@phone` at 320 px (list and detail).

## Closure

Resolved in Run 5 (R1, R2, R4): parts master, units with exact conversions, supplier numbers, stocking levels, retire and reactivate, attachments and SDS; shelf-life reminders through the PMS-22 job (stock_lot source, R4). Deferred with reason: custom fields stay partial because the custom-field mechanism is work-order scoped (no part-scoped definitions exist yet).

Evidence: Run 5 round R4 on branch feature/20261107-wrenchwell-run5 (R4 commit; red against fbbc1eb, green R4 integration 85/85 and structural 57/57, E2E run5-r1..r4 on the Developer stack, full backend regression). Disposition: resolved, verified by automated tests; not yet live-verified in an orchestrator walk (Gate 5).

## Run 9 wording amendment (AM-17)

Amended text (AM-17, Run 9; docs/requirements/run9-amendment-log.md): "Quantities are exact decimals with a declared scale, never binary floating point; unit conversions use exact factors held as data (PEN-08)."

Amended by AM-17 (Run 9); built by PEN-18 (R2) and PEN-08 (R1).
