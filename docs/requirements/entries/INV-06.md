---
id: INV-06
title: "Parts linked to assets through the bill of materials"
module: "Parts, inventory and purchasing (INV)"
priority: Should
phase: run5
slice: S4
status: Closed
resolved: 2026-11-07
source: "Runs/Run5/work/grounding_B.md section 1 row INV-06 and cross-reference AST-20; grounding_A.md section 1.2 and finding 3; docs/requirements/modules/cmms-business-requirements-D-parts-inventory-purchasing.md (INV-06); Addendum Run 5 D7, D12, D18, D26"
parent: "INV-06 (Module D). Round R1 (FK, link, used-on, suggestions endpoint); the suggestion rows inside the work order parts panel are completed in R2 with WOM-21. Evidence CMP 2/4, AST-20, SME:AR."
decisions: ["Addendum D7", "Addendum D12", "Addendum D18", "Addendum D26", "A2", "RS (site scope)"]
owner-overlap: "AST-20 asset parts list (re-opened in R2: its parts list links to parts), INV-07 criticality derived from this bill of materials, INV-01 part, WOM-21 work order parts panel, INV-16 availability, INV-03 suitability"
screens: ["scr-prt-detail", "scr-wo-parts-panel"]
components: ["asset parts list: link to part action", "part detail used-on assets tab", "work order bill of materials suggestions (read-only list)", "bill of materials link service"]
---

# INV-06 - Parts linked to assets through the bill of materials

## Requirement

Full source text: "Parts link to the equipment model or asset through a **bill of materials**; the work order shows the parts."

Screens: scr-prt-detail (tab "Used on": assets whose bill of materials lists the part, with quantity per), the existing asset parts list (edit: a "Link to part" action on each line and a part picker on new lines; existing accessible names are not renamed), scr-wo-parts-panel (existing, edit: a read-only "On the bill of materials" list of parts for the order's assets; reserving and issuing from it is WOM-21, R2). Permission area: inventory (view to see used-on and suggestions) and assets (edit to link a line, as the parts list is edited today).

REUSE (confirmed paths, grounding_A 1.2): table `app.asset_bom_line` (`M008_AssetCore.generated.sql:282-297`: org_id, id, asset id, `part_id uuid` with NO foreign key, `part_description` 1-300, `quantity` numeric(12,3), `note`), service `backend/src/Wrenchwell.Modules.Assets/BillOfMaterials.cs` (comment: "part_id stays empty and is not a reference yet"), frontend `frontend/src/app/features/asset-records/parts-list.ts` and strings `core/strings/asset-records.ts:43-50` (the copy that promises each line will link to a part), work order assets `work_order_asset`, the Assets contracts for asset reads. NET-NEW: a REAL composite foreign key `(org_id, part_id)` to part (new migration M060; the existing null rows stay with their description text), a link-to-part action and endpoint, the used-on query, the work order suggestions endpoint, copy updates for the parts list. Note (finding 3): three part placeholders exist (work order lines, PM lines, BOM); this entry converges the third; the first two are WOM-21 and PMS-17/PMS-18 (R2).

Decision (D7): the bill of materials stays asset-level (the existing table). Linking a line sets `part_id` to a catalogue part of the same organisation; the line keeps its description text and quantity per (the column is widened to `numeric(18,4)` in the new migration so quantities are exact decimals like the ledger, [INF]); one part may appear at most once per asset among linked lines (409 `duplicate_bom_part`); a line can be unlinked by clearing the part (audited). Used-on lists assets in the caller's sites only. The work order shows, as suggestions, the linked parts of the assets on the order (retired parts and parts of retired assets excluded), each with quantity per and Available (INV-10); picking a suggestion creates a part line only in R2.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Storeroom defaults are "orchestrator default, to confirm with a practitioner". Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Anil Raman [SME] (SME:AR): the bill of materials is what fits the asset, distinct from a kit (a consumption list on a PM template); do not conflate them [V grounding_B persona vocabulary].
- Gwendolyn Hebert [SME]: the technician should see the parts that fit the asset on the work order without typing a number [INF].
- Model versus asset level [U]: Module D says "equipment model or asset"; the table is asset-level and no model-level bill exists on disk (grounded by search: asset_bom_line, BillOfMaterials). Lean: asset-level only in Run 5, model inheritance not built, recorded as a partial.
- Failure modes [V grounding_B1]: retired asset or retired part in a bill of materials (kept for history, never suggested); quantity per as an exact decimal.
- Spec-accuracy [V grounding_A finding 3]: the asset parts list copy promises a later link to the catalogue; the strings change with this entry and the structural or frontend tests that read that copy are amended with a register entry.
- Cross-site disclosure [INF]: used-on omits assets at sites the caller cannot see, so an out-of-site asset is not revealed through a part.
- Roles and tenant isolation: RS (cross-tenant part id answers 404).

## Acceptance

### INV-06-AC1: Link a bill of materials line to a part

- **Given** an asset parts-list line with description text and quantity 2, and a catalogue part
- **When** a user who can edit the asset's parts list chooses "Link to part" and picks the part
- **Then** the line keeps its text and quantity and now references the part, the parts list shows the part number as a link to scr-prt-detail, and the change is audited as an asset parts-list update

### INV-06-AC2: Add a new line from the catalogue

- **Given** the parts list
- **When** the user adds a line by picking a part and quantity 0.5
- **Then** the line stores part id, the part description as the line text and quantity 0.5000 exactly

### INV-06-AC3: Real foreign key (structural)

- **Given** migration M060
- **When** a structural test reads it and the live schema
- **Then** `asset_bom_line` has a composite foreign key `(org_id, part_id)` to the part table, existing rows with null part id remain valid, and a part cannot be removed while a line references it (no DELETE exists anyway; retire only)

### INV-06-AC4: Used-on view

- **Given** a part listed on the bill of materials of three assets, one at a site the viewer cannot see
- **When** the viewer opens the "Used on" tab on scr-prt-detail
- **Then** two assets are listed with site, class and quantity per, each linking to the asset, the third is absent and not counted, and retired assets are shown greyed with the status

### INV-06-AC5: Work order shows the parts

- **Given** a work order whose assets list parts on their bills of materials, one part Retired and one on a retired asset
- **When** the user opens the order's parts panel
- **Then** it lists the other parts as "On the bill of materials" with quantity per and Available, excludes the retired part and the retired asset's parts, and shows nothing for assets with an empty bill; in R1 the list is read-only (reserve and issue arrive with WOM-21)

### INV-06-AC6: Duplicate link refused (negative)

- **Given** an asset whose bill already links part P
- **When** a user links another line of the same asset to P
- **Then** 409 `duplicate_bom_part`, and the line stays unlinked

### INV-06-AC7: Cross-tenant and out-of-site (negative)

- **Given** a part of organisation B, and an asset at a site the user cannot see
- **When** an A user links a line to the B part id, or requests the bill or suggestions for the out-of-site asset
- **Then** both answer 404 with the same body as a missing record and nothing changes

### INV-06-AC8: Retired part and retired asset

- **Given** a linked part that is later retired, and an asset that is retired
- **When** the lines are listed
- **Then** the retired part's line stays visible with a "Retired part" marker and cannot be newly linked; the retired asset's lines remain for history and do not feed suggestions or criticality (INV-07)

### INV-06-AC9: Permission denied (negative)

- **Given** a user with assets.view but without the right to edit the parts list, and a user without inventory.view
- **When** the first links a line, and the second requests suggestions or used-on
- **Then** both answer 403 and nothing changes

### INV-06-AC10: Idempotent link retry

- **Given** a link request with `X-Client-Operation-Id` K
- **When** it is retried
- **Then** one change and one audit event exist

### INV-06-AC11: Phone

- **Given** a 320 px viewport
- **When** a technician opens a work order and its "On the bill of materials" list
- **Then** each suggestion is a card with part number, quantity per and Available, with no horizontal scroll (the WO detail horizontal scroll defect D1 of Run 4 is fixed where this panel is touched)

## Out of scope here

Model-level bill of materials and inheritance; reserving or issuing from a suggestion (WOM-21, INV-15, R2); the re-opened AST-20 entry's acceptance for the parts list (R2); kits on PM templates (INV-19, R3); suitability checks (INV-03, R2); import of bills of materials.

## Open questions

- Model-level bill of materials: not built; confirm with Owner.
- Widening the BOM quantity to `numeric(18,4)`: lean yes in M060 (additive; applied files frozen).

## Test notes

unit: duplicate-link rule, quantity exactness. structural: composite FK in M060 and lock-file entry, asset parts-list copy no longer promises a later release. integration (`Run5/`): link, add from catalogue, used-on site scope, work order suggestions, duplicate, 403 and 404, idempotent retry. isolation: FK and RLS covered by the migration isolation class with negative control. frontend vitest: link action, used-on tab. E2E `run5-r1.spec.ts` desktop and `@phone` (work order list).

## Closure

Resolved in Run 5 R2: the asset parts list links lines to catalogue parts (Link to part, real FK since M060, the linked part number shown), part criticality recomputed on link, Used on tab, and "Parts for this asset" suggestions on the work order parts panel. NOT built: a model-level bill of materials (asset-level lines only). Evidence: R1BomCriticalityTests, run5-r2 E2E AST-20-R5-AC1. Disposition: resolved, live-verified.
