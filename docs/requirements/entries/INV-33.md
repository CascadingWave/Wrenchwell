---
id: INV-33
title: "CSV import and export of parts, stock levels and vendors"
module: "Parts, inventory and purchasing (INV) - Import and export"
priority: Must
phase: run5
slice: S4
status: Closed
resolved: 2026-11-08
source: "Business_Requirements/cmms-business-requirements-D-parts-inventory-purchasing.md INV-33; Runs/Run5/work/grounding_B.md section 1 INV-33, A20; grounding_A.md section 2.10; Addendum Run 5 D22, D5, D26"
parent: "INV-33 (Module D). Round R4."
decisions: ["Addendum D22", "Addendum D5", "Addendum D23", "Addendum D24", "Addendum D26", "RS9", "A20 (grounding_B)"]
owner-overlap: "PLT-31 (single import and export service), INV-11 (opening transactions), INV-01 (parts master and frozen units), INV-22 (vendors), WOM exports (cost columns rule), O1 and O2 carry-over (export-site compare set)"
screens: ["scr-imp-parts-vendors-stock"]
components: ["PartImportTemplate", "VendorImportTemplate", "StockLevelImportTemplate", "InventoryExports (CsvText)", "PurchasingExports"]
---

# INV-33 - CSV import and export

## Requirement

Full source text (Module D, controlling): "CSV import and export of parts, stock levels and vendors with validation. **Every import has a dry run** before it is applied. Stock-level imports are not direct quantity edits: each row becomes an **opening or adjust transaction** with a reason and an import batch ID (INV-11). An AI-suggested unit-of-measure mapping needs **per-row confirmation** by a person before it is applied (PR03 5.2)."

Screens: scr-imp-parts-vendors-stock (the existing import wizard with three new templates; one mockup file, edits only) and export buttons on the Parts, Vendors, Stock and Purchase orders lists. Permission: inventory.import and inventory.export, purchasing.import and purchasing.export are their OWN verbs (RS9).

REUSE (confirmed paths): `IImportTemplate` (`backend/src/Wrenchwell.Modules.Imports.Contracts/ImportContracts.cs:13-45`), `Csv.cs` reader and writer with formula neutralisation (`backend/src/Wrenchwell.Modules.Imports/Csv.cs:152`), `import_batch` and `import_row_result`, templates to copy `Assets/AssetImportTemplates.cs`, `Work/WorkOrderImport.cs`, registration `backend/src/Wrenchwell.Hosting/ImportsRegistration.cs`, `Api/Endpoints/ImportEndpoints.cs`; the export idiom `backend/src/Wrenchwell.Modules.Work/WorkExports.cs` (CsvText, UTF-8 BOM, site filter, cost columns only with `view_costs`, one audit event with filter and row count); `platform.import_template.target_kind` CHECK widened in M065 (last at M043:203-205). NET-NEW: three templates (parts, vendors, stock_levels), the exports, the `opening` ledger transaction kind posting (D5), audit events `inventory.import.committed`, `purchasing.import.committed`, `inventory.export.created`, `purchasing.export.created`. The AI unit-of-measure mapping is a hook only (per-row confirmation field, no AI code; AI-W1 is 1.1).

Decisions (Addendum D22): a stock_levels import posts one `opening` transaction per bin and part and never edits a balance; a second import of the same row is a delta compare and the dry run shows it; a part whose unit conversion is frozen refuses a changed unit; exports are formula-neutral, UTF-8 with BOM, filtered to the caller's export sites, cost columns only with `view_costs`, one audit event with filter and row count and no rows; the compare set for site-scoped imports uses the caller's usable export sites (carry-over O1 and O2, CO-2).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified. Storeroom defaults are "orchestrator default, to confirm with a practitioner".

- Gwendolyn Hebert [SME]: a wrong unit conversion multiplies stock; the opening balance must be a transaction with a batch id, and importing it twice must not double it [V grounding_B INV-33 failure modes].
- Walter Fontaine [SME]: an export is a disclosure; it follows the caller's sites and permissions and leaves one audit record [INF].
- AI never changes a stock figure (PR03 7.9); the AI mapping stays a hook [V].
- Atomic or row-level apply follows the existing framework (dry run, then commit in one transaction) [V grounding_A 2.10].
- Roles, audit, retention, export: RS (own export verbs, RS9). Import batches follow existing retention.

## Acceptance

### INV-33-AC1: Dry run before apply

- **Given** a parts CSV with 5 good rows and 2 bad rows (duplicate part number, unknown unit)
- **When** a user with inventory.import runs the dry run
- **Then** nothing is stored, the result lists per-row errors with an error file download, the commit action stays disabled until a clean dry run for the same file hash, and the commit is refused without a dry run

### INV-33-AC2: Parts and vendors import apply

- **Given** a clean parts file and a clean vendors file
- **When** each is committed
- **Then** parts and vendors are created with actor kind import and the batch id, `inventory.import.committed` and `purchasing.import.committed` are audited with counts only, duplicates are detected by part number (case and whitespace normalised) and vendor name, and the batch can be undone where no later record depends on it

### INV-33-AC3: Stock import posts opening transactions

- **Given** a stock_levels file with part P1 in bin B1 quantity 12.5000
- **When** it is committed
- **Then** one `opening` ledger transaction of 12.5000 is posted for P1 in B1 with the batch id and a reason, the balance equals the ledger sum, `inventory.stock.opened` is audited, and no balance column is edited directly

### INV-33-AC4: Second import of the same row is a delta, not a doubling

- **Given** P1 in B1 already has an opening of 12.5000 from the batch
- **When** the same file is imported again, and a file with quantity 15.0000 is imported
- **Then** the dry run shows delta 0 and delta +2.5000, the first posts nothing, the second posts one `opening`-linked adjust of +2.5000 with the batch id, and the result is never 25.0000

### INV-33-AC5: Wrong unit and frozen conversion refused (negative)

- **Given** a part with transactions and a stock row giving a different unit, and a row in cases for a part with no case conversion
- **When** the dry run and the commit run
- **Then** both rows are rejected naming the unit, no conversion is guessed, and an AI-suggested mapping, if the hook is used, applies only after per-row person confirmation

### INV-33-AC6: Formula neutralisation

- **Given** an import cell starting with =, +, - or @ and an exported part whose description starts with =
- **When** the import is validated and the export is generated
- **Then** the imported cell is stored as text and flagged, the exported cell is prefixed so a spreadsheet does not evaluate it, and the file is UTF-8 with BOM

### INV-33-AC7: Export audited with filter and row count

- **Given** a user with inventory.export applying filters site and category
- **When** they export parts, stock, vendors or POs
- **Then** the CSV follows the same filter and the caller's export sites, one `inventory.export.created` or `purchasing.export.created` event stores the filter and the row count and no rows, and a user without the export verb gets 403 even with view

### INV-33-AC8: Cost columns only with view_costs

- **Given** a user with export but without work_orders.view_costs, and one with both
- **When** each exports stock and POs
- **Then** the first CSV has no unit cost, price or total columns and the second has them

### INV-33-AC9: Site-scoped compare set uses export sites (carry-over)

- **Given** a user with import at Site A and export only at Site A on a two-site tenant
- **When** they import stock levels with a Site B storeroom row
- **Then** the row is rejected as unknown (not revealed), the compare set is built from the caller's usable export sites, and the cross-site existence of the Site B storeroom is not disclosed

### INV-33-AC10: Cross-tenant and permission (negative)

- **Given** a user of organization B, a user with view only, and an import batch of organization A
- **When** B requests the batch or the error file, and the view-only user opens the template download or commits
- **Then** B gets 404 with the missing-record body, the view-only user gets 403, and nothing is stored

### INV-33-AC11: Idempotent commit and retry

- **Given** a commit sent twice with the same X-Client-Operation-Id and a timed-out commit retried
- **When** the second request arrives
- **Then** one batch and one set of opening transactions exist and the first result is returned

## Out of scope here

AI unit-of-measure mapping (hook only; AI-W1, 1.1); import of purchase orders or requisitions; export of the ledger to an ERP (PLT-33); FIFO opening layers (INV-14); image and document import.

## Open questions

- Whether a stock import may carry a unit cost for the opening average (lean: yes, optional, with view_costs to see it; it seeds the moving average).

## Test notes

unit: delta computation and exact decimals, CSV neutralisation cases, unit mapping refusal. structural: new target_kind values in the SQL CHECK and the templates, export verbs separate from view, event names registered, no outside call. integration: dry run then commit, opening posting and delta, undo where possible, export site filter and cost columns, export audit shape, cross-tenant 404, idempotent commit, isolation class for the new staging usage. e2e (desktop): run the three templates through the wizard (dry run, error file, commit, export). frontend unit: wizard template selection and error listing.

## Closure

Resolved in Run 5 R4: import templates parts, stock_levels and vendors through the existing import wizard with dry run, row errors, undo rules, formula-neutral files, a 5000-row rule plus the tenant limit, storeroom outside the caller's import sites reported as not found (K233), vendor tax id redacted in staged rows, the error file and (K243) the source file to anyone but the uploader; exports with their own verbs and one audit event each (K234). Carried: export row cap or streaming (K244).

Evidence: Run 5 round R4 on branch feature/20261107-wrenchwell-run5 (R4 commit; red against fbbc1eb, green R4 integration 85/85 and structural 57/57, E2E run5-r1..r4 on the Developer stack, full backend regression). Disposition: resolved, verified by automated tests; not yet live-verified in an orchestrator walk (Gate 5).
