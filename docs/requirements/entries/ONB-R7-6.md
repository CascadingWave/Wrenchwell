---
id: ONB-R7-6
title: "CSV export of assets, locations and asset classes on the export pipeline (neutralisation and limits already exist)"
module: "Platform (H) - Export; Assets; Locations"
priority: Should
phase: run7
slice: S6
status: Resolved
source: "scope.md 1B ('CSV import and export polish across assets, locations ...'); PLT-31 ('Every export respects permissions, is sanitised, is audited'); grounding_B.md ONB-R7-6; code Data/ExportPlan.cs, SharedKernel/CsvText.cs:24, CsvStreamWriter.cs, Api/Infrastructure/CsvStreamResult.cs, Modules.Reporting/ImportExportCatalog.cs:33-59, Modules.Assets/AssetImportTemplates.cs, Modules.Locations/LocationImportTemplate.cs, Modules.Catalog/AssetClassImportTemplate.cs"
parent: "PLT-31 (Run 6). Round R3. RESHAPED after grounding: old ONB-R7-6 (assets and locations polish) found neutralisation and limits done and the exports missing."
decisions: ["RB-12", "RB-11", "D18", "D13", "D3"]
owner-overlap: "PLT-31 catalog, CO-R7-2 (single-statement export and shared pager: use its helper if merged first), CO-R7-12 (neutraliser format characters), ONB-R7-5 (mapping makes the round trip easy)"
screens: ["scr-ast-asset-list", "scr-ast-location-list", "scr-ast-class-list", "scr-imp-catalog"]
components: ["AssetExport, LocationExport, ClassExport (new, in their modules)", "ExportPlan (REUSE)", "CsvStreamResult (REUSE)", "ImportExportCatalog.Exports (REUSE, three rows)", "rule set exports max_rows (REUSE)"]
---

# ONB-R7-6 - CSV export of assets, locations and asset classes

## Requirement

Grounded. Already done and not repeated: formula neutralisation (`CsvText.Neutralise`, every text cell and header, the import error file neutralised too), BOM and CRLF, file, row and storage limits on import (`ImportService.cs:95-118`), per-row messages with column names, template limits for parts, stock and vendors. Format-character widening belongs to CO-R7-12.

Missing (not found by export, csv in `Modules.Assets`, `Modules.Locations`, `Modules.Catalog`, `Api/Endpoints`; not in `ImportExportCatalog.Exports` :33-59): a person who imported assets, locations or classes cannot take them back out as a CSV in the import template's own columns. Only the whole-tenant export covers them.

NET-NEW: `GET /assets/export.csv`, `GET /locations/export.csv`, `GET /asset-classes/export.csv`, each on the ExportPlan steps (spec BR-26): (0) a site filter outside the caller's view answers 404; (1) count; (2) cap `max_rows` of rule set `exports` before the first byte (422 `export_too_large` with `rowCount`, `maxRows`; no event); (3) one audit event written and committed before the first byte (`assets.export.created`, `locations.export.created`, `catalog.assetclass.export_created` in catalog naming; filter, row count, never rows); (4) rows streamed through `CsvStreamWriter` with neutralisation. Columns equal the import template (`external_key`, ...) so the file re-imports in create mode (BR-28; an `external_key` is the asset's or location's own key, blank when none). Site scope: only rows at the caller's EXPORT sites (RB-12). No cost, price, custom-field values or API keys. `includeRetired` default false. Three catalog rows added to `ImportExportCatalog.Exports` so the catalog page lists them with verbs and cap. Export buttons on the three list screens.

REUSE: everything named above; `AssetService`, `LocationService`, `AssetClassService` queries (add `AsNoTracking` ordered streams), the list filters.

## SME lens notes

AI persona lenses, not experts. Tags: [V] [SME] [INF] [U].
- Priya Nair [SME]: an auditor asks for "all assets by site"; today the only answer is the whole-tenant export [INF].
- Anil Raman [SME]: an export in the import's own columns lets a plant fix 300 assets in a spreadsheet and update them [INF].
- Roles holding the new verbs are to be read from the role baseline before build (unverified here) [U].

## Acceptance

### ONB-R7-6-AC1: Red test, the assets export streams with the four steps
- **Given** 2 000 assets over two sites, an exporter with `assets.export` at Site A, and cap rule 1 000 then 50 000
- **When** the export is requested with the cap at 1 000 and again at 50 000
- **Then** the first answers 422 `export_too_large` with rowCount 1 000-plus and maxRows 1 000 before any byte and writes no event; the second streams only Site A rows, in the template's columns, with BOM and CRLF, writes exactly one `assets.export.created` event before the first byte (filter and count, no rows), and the event survives a client that walks away mid-stream (`R7ExportTests`)

### ONB-R7-6-AC2: Sanitising and no sensitive columns
- **Given** an asset named `=HYPERLINK("http://x")`, a location named `@cmd`, a class description starting with a tab
- **When** the three exports run
- **Then** each cell is neutralised with one leading single quote, no cost, price, purchase value or custom field column exists in any file, and the audit payload carries `costs: false`

### ONB-R7-6-AC3: Round trip
- **Given** an export of 20 assets and 10 locations
- **When** the file is uploaded unchanged to the matching import in create-only mode, and in update mode
- **Then** create-only reports every row as an existing key (unchanged or duplicate as the template defines, no error from format), update mode reports unchanged, and a neutralised cell is restored by the import (`Csv.Restore`) so values are not corrupted

### ONB-R7-6-AC4: Site and permission (negative)
- **Given** a Site A exporter asking for a Site B filter, a user with `assets.view` but not `assets.export`, a service account with a key
- **When** each calls the export
- **Then** the Site B filter is 404, the viewer is 403, the key is refused unless its scope grants the export verb (existing key rules), nothing is written or audited on a refusal

### ONB-R7-6-AC5: Catalog and screens
- **Given** an Administrator and a Storeroom user with no asset verbs
- **When** each opens `scr-imp-catalog` and the lists
- **Then** the Administrator sees three new export rows with verb and cap from rule data, the Storeroom user sees none of them and no Export button on the lists, and the catalog structural test lists the new routes

### ONB-R7-6-AC6: Structural, no buffered files
- **Given** the PLT-31 structural test "no CSV route returns a buffered byte array"
- **When** it runs over the three new routes
- **Then** it passes only because they return `CsvStreamResult`, with a failing negative control fixture

### ONB-R7-6-AC7: Isolation (negative)
- **Given** organization A's assets and a user of organization B holding `assets.export`
- **When** B exports and passes A's ids as a site filter
- **Then** B's file has only B rows, the site filter is 404, no A value appears, and the isolation tests carry a failing negative control

## Permissions

`assets.export`, `locations.export`, `asset_classes.export` (verbs exist in every classic area; baseline holders to be read before build). Site scope as above.

## Blast radius

Three lists, the catalog, rule set `exports`, audit catalog (three names). No migration. Risk Low; export is a sensitive verb (RB-12).

## Screens

`scr-ast-asset-list`, `scr-ast-location-list`, `scr-ast-class-list` (Export CSV action), `scr-imp-catalog` (rows).

## Out of scope here

Custom-field columns, queued exports (ONB-R7-8 is for reports), meters, hierarchy, PDF, changing the neutraliser (CO-R7-12), planning CSV (CO-R7-17).

## Open questions

- Include custom-field values for administrators (lean: no).

## Test notes

integration: AC1 to AC4, AC7. structural: AC5, AC6. frontend: Export buttons visibility. If CO-R7-2 lands first, the streams use its shared pager helper.

## Resolution (Run 7 Developer)

- Evidence: commit e8d2e3a (backend) and c84c183 (frontend). Run7 R3EntityExportTests red first then green (export sites only, no cost or price column K369, cap and audit before the first byte, neutralised); catalog rows added; Playwright run7-r3 assets CSV. The list filters other than site and retired are not applied by the server (FND-R7-11, Low).
- Disposition: resolved, verified by targeted integration, structural, unit and E2E runs on the developer stack (Gate 4 full regression owed)
- Review fix round 2 (item 30, confirmed by the review of 4232f8e, item 41): in the assets import in update mode a blank parent_external_key keeps the stored parent, so an exported file re-imports unchanged; a parent is cleared through the asset_hierarchy import (blank there makes the asset top level) or on the asset screen.
