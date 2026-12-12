---
id: CO-R6-6
title: "K244 streaming for all exports and CSV neutralisation widening (CSE-R5-48)"
module: "Carry-over (Run 5 security findings) - Exports and shared CSV writer"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R3, commits ee20b36 (backend) and the R3b commit (K311-K322): built and verified red then green (unit, structural, R3 integration, vitest, E2E run6-r3 4/4 with 0 failed requests per page; affected chains run6-r1, run6-r2 and Run 5 green). Partial items as written in the change set section 6 and the register (no PDF: print view and CSV; report exports above the queue threshold answer 422 export_queue_required). Disposition: resolved, integration and E2E verified."
source: "Runs/Run6/work/grounding_C.md sections 3.1 (K244, CSE-R5-20) and 3.2 (CSE-R5-48); grounding_A.md section 6; Architecture Addendum Run 6 D13, D24; Run 6 scope.md MUST CARRY IN"
parent: "Carry-over CO-R6-6. Round R3. Run 5 K244 (streaming) and CSE-R5-48 (neutralisation widening, dead LowStockAsync)."
decisions: ["Addendum D13", "Addendum D24", "Addendum D21", "Addendum D26", "RS5", "RS12"]
owner-overlap: "PLT-31 (the export pipeline contract), RPT-23 (all report exports use the writer), CO-R6-5 (calibration list ordering, D4, feeds the calibration export), Run 5 import framework (Csv.Neutralise and Csv.Restore delegate to CsvText)"
screens: []
components: ["CsvStreamWriter (new, SharedKernel)", "CsvText.Neutralise and Restore (widened)", "InventoryExports", "PurchasingExports", "CountService.ExportCsvAsync", "CalibrationService.ExportCsvAsync", "StockService.OverrideReportCsvAsync", "WorkExports", "PurchasingNotices (dead code removed)"]
---

# CO-R6-6 - K244 streaming for ALL exports and CSE-R5-48 neutralisation widening

## Requirement

All paths and lines below were re-read in `C:\REPOS\Wrenchwell_run6` (main 04482a9); line numbers are from grounding_C.md and grounding_A.md section 6 and were verified against the files before writing.

**Stale register note (grounding_A section 6).** K244 in the Run 5 register (`docs/requirements/run5-decision-register.md:134`, "exports have no row cap yet ... built in memory") is STALE for the cap: K253 added the 50 000 cap (rows counted first). What remains true is the in-memory build, and that three exports check the cap AFTER materialising or have none.

**Materialisation points (every place the whole result is held in memory).**

| # | Point | file:line | What it does today |
|---|---|---|---|
| 1 | `InventoryExports.PartsAsync` | `backend/src/Wrenchwell.Modules.Inventory/InventoryExports.cs:35` cap count, `:41` `ToListAsync`, `:63` `.ToList()` of cell lists, `:65` `CsvText.Write` | count then cap, then whole set into a list, then every row projected into another list, then one `byte[]` |
| 2 | `InventoryExports.StockAsync` | same file `:82` cap, `:83` `ToListAsync`, `:99` `.ToList()`, `:101` `CsvText.Write` | same pattern |
| 3 | `InventoryExports.LedgerAsync` | same file `:128` cap, `:129` `ToListAsync`, `:142` `.ToList()`, `:144` `CsvText.Write` | same pattern; audit at `:146-148` |
| 4 | `PurchasingExports` vendors, orders, requisitions, receipts | `backend/src/Wrenchwell.Modules.Purchasing/PurchasingExports.cs` `ToListAsync` at `:32, :72, :111, :163`; cell lists `.ToList()` at `:51, :94, :133, :181`; `CsvText.Write` at `:53, :96, :135, :183`; cap `CapAsync` `:~205-212` | same pattern |
| 5 | **`CsvText.Write`** | `backend/src/Wrenchwell.SharedKernel/CsvText.cs:57` (`Write`), `:62` `sb.ToString()` / `GetBytes`, `:63` `new byte[Bom.Length + body.Length]` | one `StringBuilder`, then a `byte[]`, then another `byte[]` with the BOM: about 3 copies of the file |
| 6 | Endpoints returning the byte array | `backend/src/Wrenchwell.Api/Endpoints/InventoryImportExportEndpoints.cs:23` (and `:28,34,41,46,51,56`) `Results.File(f.Content, Csv, f.FileName)`; `InventoryR4Endpoints.cs:22` (count sheets) and `:53` (calibration); `InventoryEndpoints.cs:92` (negative overrides); the purchasing list exports are routed at `InventoryImportExportEndpoints.cs:38-56`; `PurchasingEndpoints.cs:157` is the single-PO CSV (small, exempt, stays buffered) | the HTTP layer receives a finished array |
| 7 | **`CountService.cs:457`** | `backend/src/Wrenchwell.Modules.Inventory/CountService.cs:456` `var rows = await ListAsync(storeroomId, state, ct, Actions.Export);` then `:457` `await InventoryExportCap.EnsureAsync(new RuleLookup(db, clock), rows.Count, ct);` | **cap checked AFTER the whole list is in memory**: the cap protects nothing |
| 8 | **`CalibrationService.cs:135`** | `backend/src/Wrenchwell.Modules.Inventory/CalibrationService.cs:134` `var rows = await ListAsync(siteId, status, assetId, classId, ct, Actions.Export);` then `:135` `await InventoryExportCap.EnsureAsync(..., rows.Count, ct);` | same defect; `ListAsync` (`:91-129`) also loads ALL instruments and ALL records before filtering |
| 9 | **Negative-override export** | `backend/src/Wrenchwell.Modules.Inventory/StockService.cs:152` `OverrideReportCsvAsync`, `:154` reads `OverrideReportAsync`, which ends `.Take(5000).ToListAsync` at `:121`; `:156` `ToListAsync` of ids; `:158` `CsvText.Write` | **no cap rule at all, and a silent 5 000-row truncation** (rows beyond 5 000 are dropped without a message) |
| 10 | Work order and request exports | `backend/src/Wrenchwell.Modules.Work/WorkExports.cs:46` and `:77` `CsvText.Write`; `.ToList()` of rows before it | not found by Take, max_rows or Cap in the file: **no cap** |
| 11 | Other `CsvText.Write` callers | `Scheduling/InspectionService.cs:86`, `PlanningFreeze.cs:101`, `PlanningPrint.cs:85`, `PmScheduleImport.cs:77`, `Automation/AutomationRunLog.cs:194` | buffered; planning print TRUNCATES at `csv_max_rows` (`PlanningPrint.cs:17`, seed 10 000) with `X-Export-Notice` and `PlanningEndpoints.cs:94-95` writes the finished array with `Results.Stream` (not true streaming) |

**Required behaviour.**
1. **`CsvStreamWriter`** (SharedKernel, next to `CsvText`): `WriteAsync(Stream, header, IAsyncEnumerable<IReadOnlyList<object?>> rows, ct)` writes the BOM once, then CRLF lines in batches (default 500 rows, flushed per batch), through the SAME `Cell`, `Quote` and `Neutralise` code (single-sourced; no second implementation of the rule). `CsvText.Write` stays for small callers (templates, single-PO CSV `PurchaseOrderDocuments.cs:55`) and is re-implemented over the same line code. Output bytes are identical to `Write` for the same rows (golden test).
2. **Every export streams** (points 1 to 4, 6 to 9, 10, and the Scheduling and Automation exports in point 11): enumerate with `AsAsyncEnumerable()` in the existing deterministic order, never `ToListAsync` of the whole set and never a whole-file `StringBuilder`. Lookups that join in memory (units, reasons, balances) use bounded batches of ids.
3. **Cap BEFORE the first byte, everywhere.** Count first (a count-only query), compare with rule data `max_rows`, answer 422 `export_too_large` with `rowCount` and `maxRows` before anything is read into memory and before the response starts. This is NEW for the count export (point 7), the calibration export (point 8), the negative-override export (point 9: the cap replaces the silent `Take(5000)` for the EXPORT; the on-screen report keeps its own limit and says so) and the work and request exports (point 10, new rule set `work.export` `max_rows` default 50 000, to confirm, seeded in `system-seed.json`). The calibration list orders by status computed in memory (`CalibrationService.cs:91-129`): its export runs the count-only query first (cap before materialising), then streams the ordered output; whole-list materialisation is bounded by the cap until CO-R6-5 moves the ordering into SQL (documented, listed for the Developer; a fork to log if the cap-bounded form is kept).
4. **One audit event per export, before the first byte** (D13): `AuditAsync(report, filter, rowCount)` as today (`InventoryExports.cs:146-148`, `PurchasingExports.cs:218-219`) with rowCount = the count, never rows. Stack rule: the audit write is in the request's tenant transaction. Because a streamed response commits at the end of the handler, the Developer uses ONE of: (a) keep the request transaction open until the stream completes with the audit row written first, or (b) a commit-then-read seam (audit committed, then the stream reads in its own tenant scope). Either must pass the abort test (AC5). A server error mid-stream aborts the connection (no complete-looking truncated file) and logs org id and error type only.
5. **Above 10 000 rows a report export is a queued job** (D13) through the PLT-31 pipeline; the migrated Run 5 list exports stay synchronous (streaming removes the memory risk).
6. **Dead code (CSE-R5-48, second half):** delete `Purchasing/PurchasingNotices.cs` `LowStockAsync` (`:62-79`; grounding_C: no caller; `grep LowStock` finds the definition at `:62`, its use of the type at `:77`, the constant `PurchasingNotificationTypes.LowStock` at `Purchasing.Contracts/PurchasingContracts.cs:105`, and the live reorder job using its own `ReorderService.LowStockNotice` at `ReorderService.cs:34,153`). Delete the constant only if the build shows it unreferenced; keep the seeded notification type `inventory.low_stock` (the reorder job uses it, `R3ReorderTests.cs:140-153`).

**CSV neutralisation widening (CSE-R5-48; `backend/src/Wrenchwell.SharedKernel/CsvText.cs:23-26` `Neutralise`/`Restore`, `:29-33` `Quote`, `:80-85` `StartsWithQuotesThenTrigger`).** Today the trigger set is `= + - @ \t \r` after leading apostrophes (`:84`). A value starting with a line feed, whitespace followed by a trigger (a leading space is quoted by `Quote` at `:31` but not neutralised), or the full-width forms is quoted but NOT neutralised; spreadsheets that trim may evaluate it. Rule after this entry, over the text after any leading apostrophes (`q` of them): the value is a trigger when (a) its first character is `\t`, `\r` or `\n`, or (b) after skipping any run of whitespace (`char.IsWhiteSpace`: space, tab, CR, LF, NBSP U+00A0, U+3000) the next character is `=`, `+`, `-`, `@` or the full-width `<U+FF1D>` U+FF1D, `<U+FF0B>` U+FF0B, `<U+FF0D>` U+FF0D, `<U+FF20>` U+FF20. `Neutralise` adds one leading apostrophe to a trigger (as today, including "quotes then trigger" so `Restore` removes exactly one: D88 rule). `Restore` removes one apostrophe when `q >= 1` and the rest is a trigger by the same predicate. Numbers and dates written from typed values stay un-neutralised (`CsvText.Cell` numeric cases). Header cells are neutralised too. The import side (`Modules.Imports` `Csv.Neutralise` and `Csv.Restore`) delegates to the same functions, so a re-imported exported file restores EXACTLY.

**Existing test that must be amended (red first).** `backend/tests/Wrenchwell.Tests.Unit/Run3/CsvNeutraliseTests.cs:48` pins `[InlineData(" =x")] // a leading space is not a trigger` as "unchanged"; the widening flips it to `"' =x"` (after `Quote` the cell is `"' =x"` with the edge-space quotes). The test is changed first, shown failing against main, then the code is changed.

**Restore-exact test (property test).** Over the product of: 0 to 3 leading apostrophes x leader in {empty, space, tab, LF, CRLF, NBSP, U+3000, space+tab} x character in {`= + - @ <U+FF1D> <U+FF0B> <U+FF0D> <U+FF20>`, letters, digits, apostrophe, empty} x tail in {empty, `x`, `1+1`, `|cmd`}: assert `Restore(Neutralise(v)) == v`; assert `Neutralise(v)` starts with exactly one more apostrophe than `v` iff the trigger predicate holds and equals `v` otherwise; assert `Cell` for numbers (-5, 1234.5) is unchanged. Named cases: `"\n=1+1"`, `" =cmd"`, `"\t =x"`, `"<U+FF1D>1"`, `"<U+FF0B>1"`, `"<U+FF0D>1"`, `"<U+FF20>SUM"`, `"'=A1"` (stays `"''=A1"`), `" hello"` (unchanged), `"a=b"` (unchanged).

**Owed human check (carried, grounding_C section 6).** Open the exported file in Excel and LibreOffice for the edge characters, and the export memory below the cap with a live 50 000-row run: both stay on the Gate 5 owed list; neither is claimed by tests.

REUSE (confirmed): `CsvText` Neutralise/Restore/Quote/Cell/Write (`SharedKernel/CsvText.cs`), `InventoryExportCap` (`InventoryExports.cs:164-175`), purchasing `CapAsync`, audit entries `InventoryEvents.ExportCreated`, `PurchasingEvents.ExportCreated`, rule lookups, `Csv.cs` delegates. NET-NEW: `CsvStreamWriter`, `work.export` rule set, the pipeline conformance structural test (PLT-31).

## SME lens notes

AI persona lenses, not experts. Tags: [V] read, [SME], [INF], [U].

- Priya Nair [SME]: the cap that checks after loading protects nothing; the check must come first, the audit must exist even if the client walks away [V grounding_C 3.1].
- Priya Nair [SME]: a formula trigger a spreadsheet trims is still a formula; the rule must be on the first meaningful character, and must reverse exactly [V grounding_C 3.2].
- Gwendolyn Hebert [SME]: the ledger export is the audit view of stock; silent truncation at 5 000 override rows is the wrong failure [V StockService.cs:121].
- Marcus Delacroix [SME]: planners open exports in Excel, so a visible leading quote on a trimmed cell is the accepted cost [INF].
- Rule defaults (50 000 cap, 500-row batch, `work.export`) are orchestrator defaults, to confirm.

## Acceptance

### CO-R6-6-AC1: Streaming writer equals the buffered writer

- **Given** 2 000 seeded rows in the ledger and the same rows passed to `CsvText.Write`
- **When** `CsvStreamWriter.WriteAsync` writes them to a stream
- **Then** the bytes are identical (BOM once, CRLF, quoting, neutralisation, header neutralised), the response has no Content-Length, and the first batch reaches the client before the last row is enumerated (a counting enumerable shows fewer than all rows pulled when the first chunk is read)

### CO-R6-6-AC2: Cap before the first byte for every export (red first for 7, 8, 9, 10)

- **Given** the cap rule set to 1 and 2 rows in each of: count sheets (`CountService.cs:457`), calibration (`CalibrationService.cs:135`), negative overrides, work orders, requests, ledger, vendors
- **When** each export is requested
- **Then** each answers 422 `export_too_large` with `rowCount 2` and `maxRows 1`, the count query ran before rows were read (an interceptor or test double shows no row read for the count sheet, calibration, override and work exports), nothing was written, and no export event is recorded for a refusal

### CO-R6-6-AC3: Negative-override export is no longer silently truncated

- **Given** 5 400 negative-override rows at the caller's export sites and cap 50 000
- **When** the override CSV is exported
- **Then** the file has 5 400 rows (not 5 000), the audit rowCount is 5 400, and with the cap at 5 000 the export answers 422 instead of dropping rows

### CO-R6-6-AC4: One audit event, no rows, cost flag

- **Given** a ledger export by a caller without view_costs and one with
- **When** each completes
- **Then** exactly one `inventory.export.created` event exists per export with report, filter, sites, `costs`, and rowCount, no cell value appears in the payload, and the cost column is absent for the first caller

### CO-R6-6-AC5: Abort and mid-stream error

- **Given** a client that disconnects after the first chunk, and a forced error at row 500 of a streamed export
- **When** each runs
- **Then** exactly one audit event exists (written before the first byte), the transaction is not left open, the error case aborts the connection rather than finishing a short file normally, and the log carries the org id and error type only

### CO-R6-6-AC6: Widened neutralisation with Restore exact (red first)

- **Given** the cases `"\n=1+1"`, `" =cmd"`, `"\t =x"`, `"<U+FF1D>1"`, `"<U+FF0B>1"`, `"<U+FF0D>1"`, `"<U+FF20>SUM"`, `"'=A1"`, `" hello"`, `"a=b"` and the full property product
- **When** each is neutralised then restored
- **Then** the first seven are prefixed with one apostrophe, `"'=A1"` becomes `"''=A1"`, the last two are unchanged, `Restore(Neutralise(v)) == v` for every generated value, `CsvText.Cell(-5m)` is `-5`, and the amended test at `CsvNeutraliseTests.cs:48` now expects `"' =x"`

### CO-R6-6-AC7: Round trip through export and import

- **Given** a part whose description is `"\n=1+1"` and another `" =cmd"`
- **When** the parts are exported, then the file is re-imported through the parts template (dry run and commit)
- **Then** the re-imported descriptions equal the originals exactly (Csv.Restore delegates to the widened function), the header cells are neutralised, and `WOM38_GivenImportCsvHelpers_WhenCompared_ThenSameAnswersAsSharedWriter` still passes

### CO-R6-6-AC8: Permission, site and tenant unchanged (negative)

- **Given** a user of organization B, a user without the area's export verb, and a Site A user requesting a Site B filter
- **When** each exports through the migrated routes
- **Then** B gets 404, the second gets 403, the Site B filter answers 404, nothing is written, and the cross-org export tests keep a failing negative control

### CO-R6-6-AC9: Dead code removed, siblings green

- **Given** `LowStockAsync` (`PurchasingNotices.cs:62`) with no caller
- **When** it is deleted and the exports are migrated
- **Then** the build and structural tests pass, the reorder job still raises `inventory.low_stock` notices (`R3ReorderTests`), and the Run 5 export tests (`R4ExportTests`, `G4ImportExportTests`) pass with the same columns, order and BOM

## Out of scope here

Moving the calibration list ordering into SQL (CO-R6-5, D4 edge cases), XLSX or PDF output (PARTIAL by ruling), changing export columns, raising or lowering the 50 000 cap (rule data, to confirm), the live Excel and LibreOffice check and the live 50 000-row memory run (owed human checks).

## Open questions

- Option (a) hold the request transaction versus (b) commit-then-read for the audit row (Developer picks; log a fork if both are unsafe).
- Whether the planning print CSV (truncate with a notice) should move to refuse-above-cap like the others (lean: yes, one behaviour; Scott to confirm because it changes a Run 4 behaviour).

## Test notes

unit: `CsvText` property test and named cases (`Run3/CsvNeutraliseTests.cs` amended first), `WriteAsync` equals `Write`. structural: no CSV `Results.File(byte[])` route and no whole-set `ToListAsync` in an export method (PLT-31 conformance test), `LowStockAsync` absent. integration: AC2 to AC5 and AC7 with a counting enumerable and a query interceptor, cross-org with failing negative control. e2e: download a ledger export at desktop. Owed: Excel and LibreOffice open check, live 50 000-row memory run.
