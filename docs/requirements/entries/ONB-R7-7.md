---
id: ONB-R7-7
title: "One refusal shape for import and export size limits; PM import limits and error file (merges old ONB-R7-7 and ONB-R7-8)"
module: "Platform (H) - Import and export; Scheduling (PM import)"
priority: Should
phase: run7
slice: S6
status: Resolved
source: "scope.md 1B ('limits, clear error messages'); grounding_B.md ONB-R7-7; code Modules.Imports/ImportService.cs:96, :115, Scheduling/PmScheduleImport.cs:197-230, Api/Endpoints/PmEndpoints.cs:85-115, Api/Infrastructure/Pipeline.cs:358-361, SharedKernel/Errors.cs:18-25, Data/ExportPlan.cs:35-39, frontend features/scheduling/pm-import.ts"
parent: "PLT-31 (Run 6). Round R3. MERGED after grounding: parts, vendors and work-order imports have no defect left; the real remaining polish is the error shape and the PM path."
decisions: ["RB-17", "RB-18", "RB-11"]
owner-overlap: "PLT-31, PMS import (Run 4), ONB-R7-5 (mapping; PM path excluded), CO-R7-17 (planning CSV truncation: NOT here)"
screens: ["scr-pm-import", "scr-ast-import-wizard"]
components: ["ImportLimitProblems (new shared helper, SharedKernel or Imports.Contracts)", "ImportService upload (REUSE, helper)", "PmScheduleService.PreviewAsync (REUSE, helper and limits)", "PM import error file (new)", "ExportPlan.EnsureCapAsync (REUSE, same helper)", "Pipeline Problems.WriteAsync (REUSE)"]
---

# ONB-R7-7 - One refusal shape, PM import limits and error file

## Requirement

Grounded. Parts and vendors: limit 5000 (`inventory.import`), tax id redacted, exports on the pipeline; work orders: framework template with aliases; assets, locations, classes: tenant limit 50 000; neutralisation everywhere. Nothing material is left per entity (RB-11: limits are NOT lowered), so the old per-entity entries merge here. What remains is real:

1. **Two shapes for one refusal.** The framework answers a too-many-rows file with `CodedException(422, import_too_large)` (`ImportService.cs:115`) but a too-big file with `ValidationException("file", ...)` (`:96`); the PM import answers both with `ValidationException("file", ...)` (`PmScheduleImport.cs:207, :213`); exports answer `CodedException export_too_large` with `rowCount` and `maxRows` extensions (`ExportPlan.cs:35-39`). `Pipeline.cs:358-361` writes `errors` only for validation errors and `code` only for coded ones (`Errors.cs:18-25`), so a client cannot treat them alike. Fix (RB-17): one helper producing HTTP 422, `code` (`import_file_too_large`, `import_too_large`, `export_too_large`), plain `detail` with numbers, extensions (`bytes` and `maxBytes`, or `rowCount` and `maxRows`) AND an `errors.file` entry (additive, so existing readers keep working). Existing code names stay.
2. **PM import limits.** `PreviewAsync` checks `file.max_bytes` and `import_max_rows` only; it does not apply `limit.import_rows` or the file-storage limit that the framework applies (`ImportService.cs:108-119`). Apply both, through the helper.
3. **PM import error file (NET-NEW; not found by error file in `PmScheduleImport.cs`, `PmEndpoints.cs:85-115`).** The preview already lists row errors on screen (`pm-import.ts:71-86`); add `GET /scheduling/pm/import/{batchId}/error-file` returning the failed rows as the same CSV (the file's own headers) plus `row_number` and `error`, neutralised, available while the batch exists (kept with the `pm_import_batch`, RB-18), and a "Download error file" button.

REUSE: `Csv.Write`, `CsvText`, `ImportService.ErrorFile` shape, `pm_import_batch`, the PM preview report. No migration. No new limit value (RB-11).

## SME lens notes

AI persona lenses, not experts. Tags: [V] [SME] [INF] [U].
- Marcus Delacroix [SME]: a planner fixing 400 PM rows wants the bad rows in a file, not 400 lines on a screen [INF].
- Priya Nair [SME]: an integrator and the browser should read every size refusal the same way [INF].

## Acceptance

### ONB-R7-7-AC1: Red test, the same refusal has one shape on every path
- **Given** a 6 MB file over `file.max_bytes`, a framework file over `limit.import_rows`, a parts file over 5000 rows, a PM file over `import_max_rows`, and a report export over `max_rows`
- **When** each is sent
- **Then** each answers 422 with `code`, a plain `detail` naming the numbers, `bytes`/`maxBytes` or `rowCount`/`maxRows` extensions, and `errors.file`; the codes are `import_file_too_large`, `import_too_large` (three times) and `export_too_large`; nothing is stored or audited (`R7LimitShapeTests`)

### ONB-R7-7-AC2: Readers that exist keep working
- **Given** the import wizard, the PM import page and the API clients that read `errors.file` or `code`
- **When** each triggers a size refusal
- **Then** the wizard and PM page show the same text as before (from `errors.file` or `detail`), the existing tests `ImportTests`, `ImportVolumeAndSeedTests`, `PmPartsAndImportTests` and `R3ImportExportCatalogTests` stay green, and the frontend error mapper shows `detail` when `errors` is absent

### ONB-R7-7-AC3: PM import takes the tenant limits (negative)
- **Given** `limit.import_rows` set to 100 and a PM file of 150 rows, and a tenant whose file storage is full
- **When** the PM file is previewed
- **Then** the first answers 422 `import_too_large` (rowCount 150, maxRows 100) and the second the existing storage-limit refusal, with no `pm_import_batch` row stored in either case

### ONB-R7-7-AC4: PM error file
- **Given** a PM file of 6 rows with 2 bad rows (one with a name starting `=`)
- **When** the preview is done and the error file is downloaded
- **Then** the file holds the original headers, exactly the 2 failed rows, `row_number` and `error` columns, BOM and CRLF, every cell neutralised, no row of another upload, and a second download returns the same bytes

### ONB-R7-7-AC5: PM error file access (negative)
- **Given** another user with `scheduling.create`, a user with `scheduling.view` only, and a user of organization B
- **When** each requests the batch's error file
- **Then** another creator sees only a batch they or their sites can see by the existing batch rule, the viewer gets 403, B gets 404, and a committed batch's error file stays downloadable until the batch retention ends

### ONB-R7-7-AC6: Every kind covered by one structural test
- **Given** the thirteen framework kinds and the PM path
- **When** the structural test enumerates every `IImportTemplate` and the PM service
- **Then** each refusal for bytes and rows goes through the helper (no `ValidationException("file", ...)` size text remains), with a failing negative control fixture

### ONB-R7-7-AC7: Existing PM and framework behaviour unchanged
- **Given** a valid PM file and a valid parts file
- **When** both are previewed and committed
- **Then** results, audit events and error handling are identical to Run 6

## Permissions

None new. PM error file: `scheduling.create` (same as preview).

## Blast radius

Two import paths and the error mapping in the frontend (`problemErrors`, `refusalOf`). Risk Low-Medium (error text consumers: search tests for `The file is` and `takes at most`).

## Screens

`scr-pm-import` (Download error file), `scr-ast-import-wizard` (no visible change).

## Out of scope here

Lowering any limit (RB-11), PM mapping, planning CSV truncation (CO-R7-17), export streaming consistency (CO-R7-2), queued exports (ONB-R7-8).

## Open questions

- Should PM import move onto the framework as an `IImportTemplate` (PLT-31 D18 says no; unchanged).

## Test notes

integration: AC1 to AC5, AC7. structural: AC6. frontend: error mapper reads `detail` and `errors.file`. Search for string assertions of the old texts before editing.

## Resolution (Run 7 Developer)

- Evidence: commit e8d2e3a (backend) and c84c183 (frontend). Run7 R3LimitShapeTests red first then green (one 422 shape with code, numbers and errors.file; tenant import_rows 422 K368; PM import limits and error file); vitest pm-import spec; AST08 amended (disclosed).
- Disposition: resolved, verified by targeted integration, structural, unit and E2E runs on the developer stack (Gate 4 full regression owed)
