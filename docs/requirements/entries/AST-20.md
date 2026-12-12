---
id: AST-20
title: "Bill of materials on an asset (Run 5: lines link to parts)"
module: "Assets and Locations (AST)"
priority: Should
phase: run5
slice: S4
status: Closed
resolved: 2026-11-07
reopened: "Run 5, round R2 (the asset parts list links to catalogue parts; INV-06 owns the bill of materials). The Run 1 closure below is kept as history."
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1) (Run 1 closure, kept)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md. Run 5: Architecture Addendum Run 5 D7, D18; Runs/Run5/work/grounding_A.md section 1.2 and finding 3"
decisions: ["A15", "Run 5 Addendum D7", "Run 5 Addendum D18"]
owner-overlap: "INV-06 owns the bill of materials; AST-20 references it (panel review 1 section 3). INV-07 (part criticality derived from the BOM), WOM-21 (BOM suggestions on the order), INV-17 (link from the review queue)"
screens: ["scr-ast-asset-detail"]
components: ["asset-parts-list", "link-to-part-dialog"]
---

# AST-20 - Bill of materials on an asset

## Requirement

**Bill of materials** linking an asset or model to spare parts, shown on the work order

Priority and source tags in the BR file: Should; CMP 2/4 (Fiix, Limble). Open-question column: Needs Module D.

Run 5 (this re-opening): the third of the three part placeholders converges here [V grounding_A finding 3]. REUSE: `app.asset_bom_line` (`M008_AssetCore.generated.sql:282-297`: `part_id uuid` with NO foreign key, `part_description` 1-300, `quantity` numeric(12,3), `note`), `BE/Wrenchwell.Modules.Assets/BillOfMaterials.cs:12-14` ("part_id stays empty and is not a reference yet"), the asset parts list `FE/features/asset-records/parts-list.ts`, strings `FE/core/strings/asset-records.ts:43-50` ("the parts catalog arrives in a later release, and each line will then link to a part"). NET-NEW: a REAL composite FK `(org_id, part_id)` to `part` by a NEW migration (M060 in the plan; D7; existing rows with null `part_id` keep their description text), a "Link to part" action on the parts list, part number and stock columns, and display of the linked part on the work order as a suggestion (INV-06, WOM-21-R5-AC11). Asset criticality feeding part criticality (INV-07) is recomputed with an audit event when a BOM line is linked or unlinked (owned by INV-07). Permission area: assets (edit to link) plus inventory.view to pick a part; stock figures need inventory.view.

Audit events: existing BOM line events keep their names; link and unlink are updates of the line (old and new part id). Part criticality recompute events belong to INV-07.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

Run 1 (kept):
- Anil Raman [SME]: prefer deferring the part link; arch brief amendment ships lines with part_id nullable and no foreign key until S4 (Consult_Anil_Raman s1; arch_decisions_brief) [V]

Run 5 additions:
- Anil Raman [SME]: now that parts exist, the link is what turns a parts list into failure and spares data; keep free-text lines possible for things not in the catalogue [INF].
- Gwendolyn Hebert [SME]: a BOM line must show the part number, on hand and the storeroom so a planner can see at once whether the spare is on the shelf [INF].
- Quantity per is a decimal and a unit conversion applies when the part's base unit differs from the line note [V PEN-08 exact decimals; INF].
- Model-level BOM (a class or model rather than a single asset) stays out of scope [V Run 1 out of scope].

## Acceptance

**Scenario 1: Add a free-text line** [Run 1, kept]
- Given an asset
- When a user adds a BOM line with a part description and quantity
- Then the line is saved and shown read-only on the Parts list tab

**Scenario 2: No part link yet (edge)** [Run 1, kept; amended in Run 5]
- Given the S1 build
- When a user views the tab
- Then lines show 'none yet' for part links, not a broken reference

Run 5 note: 'none yet' still applies to an old free-text line, now with a "Link to part" action; the "arrives in a later release" copy is replaced.

**Scenario 3: Invalid quantity refused (negative)** [Run 1, kept]
- Given Add part line
- When a quantity of 0 or less is entered
- Then save is refused with a field error

**Scenario 4: Shown on the work order is deferred** [Run 1, kept as history; delivered in Run 5 as a suggestion, see R5-AC4]
- Given the S1 build without work orders
- When a user looks for the list on a work order
- Then display on the work order arrives with S2/S4 and is not part of S1 acceptance

**Scenario 5: Another organization gets 404** [Run 1, kept; still applies]
- Given A BOM line exists in organization A and a user signed in to organization B
- When the user requests /assets/:id with that id (a read, and a write attempt)
- Then the answer is 404 not found with no hint that the record exists, no write happens, and list, search and export of organization B never include it

## Run 5 acceptance

### AST-20-R5-AC1: Link a free-text line to a part

- **Given** an asset with an old free-text BOM line (null part_id) and a user with assets.edit and inventory.view
- **When** they choose Link to part and pick a catalogue part
- **Then** the line stores the part id (a real composite foreign key), shows part number, description and unit, the original description text is kept as the line note, and the change is audited with old and new values

### AST-20-R5-AC2: Add a line directly from the catalogue

- **Given** an asset
- **When** a user adds a BOM line by picking a part and entering quantity 0.5
- **Then** the line is saved with the part id and an exact decimal quantity (not rounded), and a quantity of 0 or less is refused with a field error (Scenario 3 still applies)

### AST-20-R5-AC3: Parts list shows stock and used-on

- **Given** a linked line and a user with inventory.view
- **When** the Parts list tab opens
- **Then** it shows part number, quantity per, on hand and available at the asset's site, a hazard icon for a hazardous part, and a link to the part detail ("used on" there lists this asset); a user without inventory.view sees the description and part number only

### AST-20-R5-AC4: Shown on the work order

- **Given** a work order for an asset with linked BOM lines
- **When** the user opens Add part
- **Then** the BOM parts are listed as suggestions (WOM-21-R5-AC11), none is reserved until chosen

### AST-20-R5-AC5: Retired and invalid links (negative)

- **Given** a part that is retired after it was linked, and an attempt to link a part id of another organization
- **When** the list is shown and the link is attempted
- **Then** the line shows "Part retired" (history kept, not offered for new orders), and the cross-tenant link answers 404 with the body of a missing record (never a 500 from the foreign key) and nothing is written

### AST-20-R5-AC6: Existing lines are not broken

- **Given** the upgrade from Run 4
- **When** the migration runs
- **Then** every existing line keeps its text, quantity and note, with null part_id; no row is deleted or rewritten except the new constraint

### AST-20-R5-AC7: Criticality recompute is triggered

- **Given** a part whose criticality is derived from its BOM (INV-07)
- **When** a line is linked or unlinked, or the asset's criticality changes
- **Then** the part's derived criticality is recomputed with an audit event (owned by INV-07), and a recorded manual override is left alone

### AST-20-R5-AC8: Permission and isolation (negative)

- **Given** a user with assets.view only, a Site B asset for a Site A user, and organization B
- **When** each tries to link a part, link on the Site B asset, and read an A BOM line by id
- **Then** 403, 404 and 404 respectively, with no hint the record exists

## Out of scope here

- Part master, stock and display on work orders were out of scope in Run 1 (S2, S4); now delivered by INV-01 and INV-06 (R1) and WOM-21 (R2)
- Model-level BOM
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- Asset or model: S1 builds asset-level lines only [INF]; unchanged.
- Whether quantity-per carries its own unit: lean it uses the part's base unit.

## Test notes

backend: BOM table. api: line CRUD. e2e: add a line.

Run 5: backend: migration adds the composite FK without breaking existing rows; link, unlink and cross-tenant 404. isolation: the BOM table keeps its isolation class and gains a check for the new FK. structural: the asset-records copy test is amended on purpose (the "arrives in a later release" string is removed); ModuleReferenceTests (Assets references Inventory.Contracts only). vitest: parts-list link dialog. E2E: link a line and see stock.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence AssetSectionTests.AST20_S1_S2_GivenAsset_WhenFreeTextLineAdded_ThenListedWithNoPartLink
- S2: evidence AssetSectionTests.AST20_S1_S2_GivenAsset_WhenFreeTextLineAdded_ThenListedWithNoPartLink
- S3: evidence AssetSectionTests.AST20_S3_GivenAddPartLine_WhenQuantityZeroOrLess_ThenRefusedWithFieldError; asset-records.spec.ts: 'AST-21 S3 and AST-20 S3: end before start and a quantity of 0 or less are field errors'
- S4: deviation (D77) - deferred by the scenario's own text: display of the parts list on the work order arrives with S2/S4, not part of S1 acceptance; follow-on: S2/S4 work orders; decision D77
- S5: evidence AssetRecordIsolationTests.PLT09_AC1_GivenOrgBAssetRecords_WhenOrgAReadsOrWritesByIdThroughApi_Then404IdenticalAndNothingWritten

Re-opened for Run 5 round R2; the Developer adds a Run 5 closure at resolution.
