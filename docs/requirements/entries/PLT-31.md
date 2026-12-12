---
id: PLT-31
title: "One export and import service"
module: "Platform (H) - Export and import service"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R3, commits ee20b36 (backend) and the R3b commit (K311-K322): built and verified red then green (unit, structural, R3 integration, vitest, E2E run6-r3 4/4 with 0 failed requests per page; affected chains run6-r1, run6-r2 and Run 5 green). Partial items as written in the change set section 6 and the register (no PDF: print view and CSV; report exports above the queue threshold answer 422 export_queue_required). Disposition: resolved, integration and E2E verified."
source: "Business_Requirements/cmms-business-requirements-H-platform.md:75 (PLT-31); cmms-phase-assignment.md:180; Runs/Run6/work/grounding_B.md section 3 PLT-31, section 6 gaps 7 and 14; grounding_A.md sections 2.2, 2.8, 6"
parent: "PLT-31 (Module H). Round R3. Owner of PR03 2.3. Users import is NOT built (D20, RS); PM schedule import stays its own path (seam)."
decisions: ["Addendum D18", "Addendum D13", "Addendum D2", "Addendum D3", "Addendum D21", "Addendum D26", "RS1", "RS5", "RS12"]
owner-overlap: "RPT-23 (list scope client), RPT-17 (packet scope client, R4), PLT-24 and PLT-41 (record and tenant scopes, S1, reused as is), PLT-54 (multi-kind wizard, R4), RPT-27 and RPT-14 (budgets and targets imported here), CO-R6-6 (streaming migration), PLT-22 (imported flag and audit)"
screens: ["scr-imp-catalog"]
components: ["Export pipeline contract (access, count and cap, audit, stream)", "CsvStreamWriter (CO-R6-6)", "IImportTemplate (existing)", "ImportService (existing)", "import templates kpi_targets and report_budgets", "catalog page"]
---

# PLT-31 - One export and import service

## Requirement

Source text (H:75): the owner of PR03 2.3. Export scopes: list (RPT-23), record with audit (PLT-24), packet (RPT-17), tenant (PLT-41, PLT-46). Others reference it and do not build their own. Every export respects the caller's permissions, is sanitised (spreadsheet formulas neutralised), runs in the background when large, and is audited. Import: CSV for assets, locations, parts, vendors, PMs, work orders, users, with validation, a dry run before commit, an error report, and imported records flagged (PLT-22). The BR gives no column templates or key matching; the existing framework's rules stand (grounding_B gap).

**What "one service" means here (D18).** It is the EXISTING import framework plus the new `CsvStreamWriter` (CO-R6-6), made visible and enforced in one place. Nothing is rebuilt. The pieces:

1. **Export pipeline (contract, shared by all CSV exports).** Every CSV export takes the same four steps in the same order: (a) access: the area's export verb (or `reports.export` plus the source verb for report exports, D13), site scope intersected with the caller's export sites; (b) count and cap BEFORE the first byte (rule data `max_rows`, default 50 000, 422 `export_too_large`); (c) one audit event written before the first byte (module event name: `inventory.export.created`, `purchasing.export.created`, `scheduling.export.created`, `reporting.export.created`, ...; report, filter, sites, cost flag, row count, never rows); (d) `CsvStreamWriter` streams with `CsvText` neutralisation per cell. Above 10 000 rows a report export is queued as a `report_export` job, file delivered to the requester only (D13). Cost columns follow D3 (omitted without the verb; API keys never). Structural test: no endpoint under `/api/v1` returns a CSV `Results.File(byte[])` (the current pattern, `InventoryImportExportEndpoints.cs:23` and the other CSV routes in Api/Endpoints) and `CsvText.Write` is used only by the listed small callers (single-PO CSV `PurchaseOrderDocuments.cs:55`, import templates).
2. **Import framework (existing, extended with two kinds).** `Modules.Imports` (`ImportService.cs`, `ImportPlan.cs`, `Csv.cs`, `ImportKeyMap.cs`), contract `IImportTemplate` (`Imports.Contracts/ImportContracts.cs:5-45`), dry run and commit through the same `ApplyRowAsync` in one transaction (dry run rolls back), undo, error file, source file, endpoints `ImportEndpoints.cs:20-57`. New templates: **`kpi_targets`** (columns kpi_code, site_code or blank for all sites, target_value, effective_from, effective_to; needs `imports.create` and `reports.edit`; each applied row writes `reporting.kpi.target_set` like a manual edit; undo refused when a later edit exists for the same key) and **`report_budgets`** (site_code, period yyyy-MM, category labor|parts|external, amount_usd; needs `imports.create` and `reports.administer`, because budgets are entered by an administrator, D7; never imported from a GL; RS). The CHECK `platform.import_template.target_kind` is widened in M069 (last widened M066, `M066_InventoryWidenings.sql:19-22`); both templates are registered in `system-seed.json` import_templates (`:264`).
3. **The catalog page (scr-imp-catalog).** One page lists every import template and every export in one place with what each needs. Columns: kind (import, export), name, area, verbs required, effective row limit (read from rule data, never hard-coded: `limit.import_rows` 50 000 and `import.max_rows` 50 000, `inventory.import max_rows` 5000, export `max_rows` per rule set), template download link, notes. The page shows only entries the caller may run (conservative, RS; no greyed rows that leak what exists). Exports listed include the existing routes (work orders and requests `WorkExports.cs:26,58`, `/inventory/parts|stock|ledger/export.csv`, counts, calibration, negative overrides, `/purchasing/vendors|orders|requisitions|receipts/export.csv`, `/scheduling/inspections/export`, `/scheduling/pm/export`, `/scheduling/print.csv`, automation runs, audit security export) plus the report exports of RPT-23 and the tenant record scopes (`/exports`: single record, audit packet, complete export queued as `tenant_full_export`, `Exports/ExportService.cs:218-246`; REUSED as is, PLT-24 and PLT-41 stay S1).
4. **Seams, stated not rebuilt.** The PM schedule import is its own path (`Scheduling/PmScheduleImport.cs`, routes `PmEndpoints.cs:85-115`; not an `IImportTemplate`) and is listed on the catalog page as a seam with its own permission (scheduling). Users import is NOT built (D20: invitations stay manual; conservative, RS); the BR lists users, so this is PARTIAL by ruling. The audit packet is RPT-17 (R4) and the tenant export is unchanged.

**Permissions and disclosure (RS1, RS5).** The catalog page needs `imports.view` or any export verb; running an export or import needs its own area verb at the site. Reports exports additionally need `reports.export`. Row-level site scope applies on export and on import (an import row for a site the user cannot create in is a row error). Every export is sanitised and audited; the audit entry never carries rows. Imported records stay flagged (PLT-22 `imported`; `kpi_excluded` honoured by KPIs, RPT-08).

**Idempotency (D26).** Queued exports and import commits take `X-Client-Operation-Id` (existing `ClientOperations`); a retried request returns the first result and writes one audit event.

REUSE (confirmed): import framework and ten registered templates (asset_classes, locations, assets, asset_hierarchy, meters, meter_readings, work_orders, parts, stock_levels, vendors; grounding_A 2.8), `CsvText` (`SharedKernel/CsvText.cs`), cap helpers (`InventoryExportCap`, `PurchasingExports.CapAsync`), `ExportService` tenant scopes, `ClientOperations.cs`. NET-NEW: catalog page and its read model, pipeline contract and structural test, two templates, M069 CHECK widening.

## SME lens notes

AI persona lenses, not experts. Tags: [V] read, [SME], [INF], [U].

- Priya Nair [SME]: one list of what leaves and enters the tenant is the thing an administrator shows an auditor; each line names its permission and its cap [V grounding_B PLT-31].
- Marcus Delacroix [SME]: planners import targets and budgets from a spreadsheet they already keep; a dry run with row errors beats a failed upload [INF].
- Raymond Guidry [SME]: budgets by site, month and category from a file save hand entry; no GL feed is promised [V grounding_B RPT-27].
- Gwendolyn Hebert [SME]: a ledger export is the audit view of stock; cost columns follow the same verb as on screen [V grounding_A 4.2].
- Row limits and the 10 000-row queue threshold are orchestrator defaults, to confirm (RS12).

## Acceptance

### PLT-31-AC1: Catalog shows exactly what the caller may run

- **Given** a Storeroom user with inventory.export and imports.create but no purchasing area, and an Administrator
- **When** each opens scr-imp-catalog
- **Then** the Storeroom user sees the inventory exports and the parts and stock_levels templates and no purchasing, work-order or tenant entry, the Administrator sees all, each row shows its verbs and its effective row limit from rule data, and the PM import appears as a seam with its own path

### PLT-31-AC2: Targets import with dry run, commit and audit

- **Given** a CSV of 6 rows for kpi_targets (PM compliance Site A 85 from 2027-01-01 and others) with one row naming an unknown KPI code, and a Planner with imports.create and reports.edit
- **When** the Planner runs the dry run, fixes the file and commits
- **Then** the dry run lists the row error with line and column and writes nothing, the commit creates 6 targets in one transaction, each row audits `reporting.kpi.target_set` with the batch id as source, and an undo is refused if a later edit exists for the same key

### PLT-31-AC3: Budgets import is administrator only (negative)

- **Given** a report_budgets CSV (Site A, 2027-01, parts, 12 500.00 USD) and a Planner with imports.create but not reports.administer
- **When** the Planner uploads it
- **Then** the upload is refused 403 before any row is read, nothing is stored, and an Administrator can import it, with amounts as exact decimals and a negative amount or an unknown category a row error

### PLT-31-AC4: Every export takes the same four steps (sibling and structure)

- **Given** the inventory ledger export, the purchase order export and a RPT-23 report export, each with a seeded 2 000-row result and the cap rule set to 1 000
- **When** each is requested
- **Then** each answers 422 `export_too_large` with the count and the cap before any byte, nothing is written and no audit event is recorded for the refusal, and with the cap at 50 000 each streams, writes exactly one audit event before the first byte, and a structural test fails if a CSV route returns a buffered byte array

### PLT-31-AC5: Cost columns and sanitising

- **Given** a user with inventory.export but not work_orders.view_costs and a part named `=HYPERLINK("http://x")`
- **When** the ledger export is run
- **Then** unit_cost_usd is absent, the part cell is neutralised with a leading single quote, UTF-8 BOM and CRLF are present, and the audit entry carries `costs: false`, the filter and the row count only

### PLT-31-AC6: Large report export is queued to the requester only

- **Given** a report export of 12 000 rows with `X-Client-Operation-Id` K1 and tenant limit ConcurrentJobs reached by another job
- **When** the request is sent, retried with K1, and later the job completes
- **Then** one `report_export` job exists, the retry returns the first answer, the job waits for a free slot, the stored file is downloadable only by the requester with the requester's access re-checked, and one `reporting.export.created` event records the row count

### PLT-31-AC7: Isolation, site and tenant (negative)

- **Given** a user of organization B, a Site A exporter asking for a Site B filter, and an import row for Site B by a Site A user
- **When** each requests, exports or imports
- **Then** B gets 404 for organization A batches and files, the Site B filter answers 404, the import row is a row error naming the site, and cross-org export and import tests carry a failing negative control

### PLT-31-AC8: Users import is not offered

- **Given** the catalog and the import template list
- **When** an Administrator looks for a users template
- **Then** none is offered, the catalog notes "Users are invited one by one (no import)", and the API has no users import kind

### PLT-31-AC9: Existing imports keep working

- **Given** the ten registered templates and the PM import
- **When** the CHECK is widened in M069 and the new templates are registered
- **Then** an existing parts import (dry run and commit) and a PM schedule import give the same results as before, the error file and source file downloads work, and the structural test lists exactly twelve `IImportTemplate` kinds

## Out of scope here

Users import and invitations by CSV (D20, RS), a new PM import path, a GL or ERP connector (PLT-33), an audit packet (RPT-17, R4), the multi-kind onboarding wizard (PLT-54, R4), PDF output (PARTIAL by ruling, print view only).

## Open questions

- Whether the 10 000-row queue threshold should be rule data (lean: yes, `reporting.export queue_over_rows`).
- Whether import "replace" semantics are ever allowed (lean: no; the existing create-only with dry run stays).

## Test notes

unit: cap arithmetic, template column validation for kpi_targets and report_budgets (exact decimals, date order). structural: every CSV GET route uses the pipeline, template kinds equal the CHECK list, M069 hash in migrations.lock.json, import_templates seeded. integration: every AC above, cross-org and cross-site import and export with failing negative controls, idempotent retry of a queued export. e2e: import targets with a row error, fix, commit; export a ledger as a storeroom user.
