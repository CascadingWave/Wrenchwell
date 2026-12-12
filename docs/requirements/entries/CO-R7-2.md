---
id: CO-R7-2
title: "Export snapshot consistency: one ordered statement per export with LIMIT and statement_timeout, one shared pager helper (R4-2/CSE-R6-47, CSE-R6-23, R4-9) (carry-over)"
module: "Exports (shared export plan); Work (work-order and request exports); Automation (run log export)"
priority: Must
phase: run7
slice: S6
status: Resolved
source: "Runs/Run6/Gate5_Report_Run6.md s2 (R4-2, CSE-R6-23), s4 (R4_02 skipped); Runs/Run6/work/dev_status.md 'Not fixed' (R4-2, R4-9, CSE-R6-23); K340, K345; Runs/Run6 decision register (protected tenant-scope file, stack-rules s5); Runs/Run7/work/carryover_candidates.md A1 (R4-2), A2 (R4-9), A3 (CSE-R6-23); code Wrenchwell.Data/ExportPlan.cs:57-66 (StreamAsync), :69-77 (Rows); Work/WorkOrderListQuery.cs:36-52; Work/RequestService.cs:78-102; Automation/AutomationRunLog.cs:177-219; Wrenchwell.Data/AppDbContext.cs:38-68; Reporting/ReportBuilder.cs:703-735; SharedKernel/CsvStreamWriter.cs:34; test Structural/Run6G4CseTests.cs:60-64"
parent: "Run 6 carry-overs R4-2 (CSE-R6-47), CSE-R6-23, R4-9. Round R1 (Mediums; tenant-scope-adjacent)."
decisions: ["K313 (export cap)", "K314", "K340", "K345 (owed)", "Orchestrator ruling Run 7 item list: option (b)", "RS (export)"]
owner-overlap: "CO-R6-6 (streaming exports, built), RPT-23 (scheduled export), PLT-31, Run 3/4 list exports, CO-R7-11 (scheduled delivery commit seam, CSE-R6-44)"
screens: []
components: ["ExportPlan.StreamAsync", "ExportPlan.OneStatement (new shared pager helper)", "WorkOrderListQuery.Batches", "RequestService.Batches", "AutomationService.RunCsvRowsAsync", "CsvStreamWriter", "RuleLookup (exports max_rows, reporting.query timeout_seconds)"]
---

# CO-R7-2 - Export snapshot consistency

## Requirement

Re-read on main aa4bbb2 (2026-11-11). The defect stands: three exports page with `Skip`/`Take` OFFSET across separate READ COMMITTED statements while the response streams, so a concurrent edit between two 500-row batches can duplicate or skip a row and the CSV can differ from the audited `row_count`.

### R4-2 / CSE-R6-47 - OFFSET paging across statements (OPEN, Medium)

- `Wrenchwell.Data/ExportPlan.cs:57-66` `StreamAsync`: when `db.ScopeOrgId` is set it commits the request transaction (`CommitTenantScopeAsync`) and re-opens `BeginTenantScopeAsync` (`AppDbContext.cs:38-51`: `Database.BeginTransactionAsync(ct)`, default isolation, so READ COMMITTED). No isolation level is set anywhere in `ExportPlan.cs` (grep: none).
- The three paged sources, each re-querying with a growing offset: `Work/WorkOrderListQuery.cs:46-51` (`Batches`: `sorted.Skip(skip).Take(CsvStreamWriter.BatchRows)`), `Work/RequestService.cs:94-101` (`Batches`: `ordered.Skip(skip).Take(...)`), `Automation/AutomationRunLog.cs:202-217` (`RunCsvRowsAsync`: `ordered.Skip(skip).Take(...)`). `BatchRows = 500` (`CsvStreamWriter.cs:34`). The other 17 `StreamAsync` callers pass `ExportPlan.Rows(...)`, which is ONE `AsAsyncEnumerable` statement (`ExportPlan.cs:69-77`) and is already consistent per statement.
- The structural test `Run6G4CseTests.R4_02` (`Structural/Run6G4CseTests.cs:60-64`) is `[Fact(Skip = "R4-2 CARRIED (K340) ...")]` on main and asserts a REPEATABLE READ marker in `ExportPlan.cs`.

**Ruling (orchestrator, Run 7 item list): option (b), not the protected-file option (a).** No change to `AppDbContext.cs` (protected shared-core tenant-scope file, stack-rules s5) and no isolation overload. Each export is read as ONE ordered statement.

### The one-statement design and its constraint

- New shared helper `ExportPlan.OneStatement<T>(IQueryable<T> ordered, int maxRows, CancellationToken ct)` in `ExportPlan.cs` (beside `Rows`): applies `.Take(maxRows)` (the LIMIT) to the query's own deterministic order (each caller's order already ends in a unique key: work orders `Sorted(...)`, requests `Ordered` ends in `Id`, runs `OrderByDescending(r => r.Id)`) and executes it as a single statement. It replaces the three copied Skip/Take pagers (R4-9, fold).
- CONSTRAINT found on disk: the three pagers call a per-batch lookup after each page (`ItemsAsync(batch, ...)` in each) on the same connection. Npgsql allows one active command per connection, so a lookup cannot run while the one statement's reader is open. Therefore the helper MATERIALISES the one statement (a single `ToListAsync` of the already-narrow row type, bounded by `maxRows`, 50000 by default via rule `exports max_rows`, orchestrator default K253), releases the reader, then hands the rows to the existing per-slice `ItemsAsync` lookups 500 at a time and yields cells while `CsvStreamWriter` writes. That keeps the CSV a single snapshot of one statement and keeps the bounded lookups. Cost: up to `max_rows` narrow rows held in memory (not the "never the whole set in memory" promise of K244 for the three affected exports; it IS bounded by the cap checked before the first byte). The developer measures the peak on 50000 work orders; REL-R7-1 (performance pass) owns any further work. If a caller can move its lookups into the statement as joins, it may use `Rows` directly instead (no buffer).
- The audited `row_count` stays the count query's value (as today: "from the count query, never rows"). Rows committed between the count and the one statement can make the file differ from that count by the rows that arrived; the LIMIT guarantees the file never exceeds `max_rows`, and the test pins that every row in the file existed at the statement's snapshot. Making count and rows one snapshot would need option (a) and is out of scope (Open questions).

### CSE-R6-23 - exports stream without the statement timeout and without LIMIT (OPEN, Low)

- `ReportBuilder.cs:703-735` `WithTimeoutAsync` applies `set_config('statement_timeout', ..., true)` from rule `reporting.query timeout_seconds` for the on-screen/report path. `ExportPlan.StreamAsync` re-opens the scope with no timeout and the 17 `Rows` callers have no LIMIT.
- Fix: `StreamAsync` re-applies the statement timeout in the re-opened transaction (`set_config('statement_timeout', <ms>, true)`, transaction-local so it dies with the scope; value from rule set `reporting.query` key `timeout_seconds` through the `RuleLookup` the callers already hold; `ExportPlan.EnsureCapAsync` already takes a `RuleLookup`, so `StreamAsync` takes an optional `RuleLookup? rules` and a call without it keeps today's behaviour for the system actor path). `ExportPlan.Rows` takes an optional `maxRows` and applies `.Take(maxRows)`; the 17 callers pass the cap they already checked. A statement cancelled by the timeout aborts the response (the writer already propagates a source error; never a complete-looking short file) and does not write a second audit row.

### R4_02 un-skipped and rewritten

- Remove the `Skip` from `R4_02` and rewrite the assertion to the property now implemented (the old regex looks for REPEATABLE READ, which option (b) deliberately does not use): the three sources contain no `.Skip(` in export code (`WorkOrderListQuery.cs`, `RequestService.cs`, `AutomationRunLog.cs` export methods), and every export source reads through `ExportPlan.OneStatement` or `ExportPlan.Rows`. Comments are stripped before matching (the file's `Code()` helper).

**REUSE (confirmed paths):** `ExportPlan.StreamAsync`, `ExportPlan.Rows`, `ExportPlan.EnsureCapAsync`, `CsvStreamWriter`, `RuleLookup`, rule sets `exports` (`max_rows`) and `reporting.query` (`timeout_seconds`), the three `ItemsAsync` lookups, `Run6G4CseTests.Code()`. **NET-NEW:** `ExportPlan.OneStatement`, the timeout re-apply, the optional LIMIT parameter, the rewritten `R4_02`, a concurrency test. No migration, no permission, no new table, no change to `AppDbContext.cs`.

**Blast radius.** All 20 `ExportPlan.StreamAsync` callers (listed by grep: Automation run log; Inventory calibration, count sheets, parts, stock, ledger, overrides; Purchasing vendors, POs, requisitions, receipts, PO document; Reporting report builder and catalog; Scheduling inspections, break-ins, planning print, PM schedules; Work orders and requests) gain the timeout; the three paged ones change their read strategy. Scheduled delivery (`ReportScheduleService.cs:472`) uses `StreamAsync`: its commit-midway behaviour (CSE-R6-44) is CO-R7-11, not changed here. Risk Medium.

**Permissions.** No change: site scoping, `exports` cap, export audit event and 404-before-count rules (K314) stay exactly as they are.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: an export is an evidence file; a CSV that differs from its own audited row count is the finding an auditor writes [INF].
- Priya Nair [SME]: the protected tenant-scope file is a platform promise; solving this inside the export plan keeps that boundary [INF].

## Acceptance

### CO-R7-2-AC1: R4-2 red test, a concurrent edit between batches no longer duplicates or skips (work orders)
- **Given** 1,200 work orders in one organization (three 500-row slices) and a hook that, after the first slice of the CSV has been written, commits a change that moves one already-exported row past the end of the sort (and inserts one new row sorting first)
- **When** the work-order CSV is exported
- **Then** every id appears at most once, no id that existed at the statement's start is missing, the file has at most `max_rows` rows, and the test fails on main aa4bbb2 with a duplicate or a missing id

### CO-R7-2-AC2: the same property for requests and the automation run log
- **Given** the same shape (1,200 requests; 1,200 runs, newest first) and the same hook
- **When** each is exported
- **Then** the same three assertions hold for each (one test per export; red on main)

### CO-R7-2-AC3: R4-9 sibling, one pager helper
- **Given** the three export sources after the change
- **When** the structural check runs
- **Then** none of them contains `.Skip(` in the export path, all three call `ExportPlan.OneStatement`, and the rewritten `Run6G4CseTests.R4_02` is not skipped and passes

### CO-R7-2-AC4: CSE-R6-23 red test, LIMIT and timeout on a streamed export
- **Given** an export whose cap was passed at the count query and then more rows arrive than `max_rows` before the read (a hook inserts rows between the count and the read), and a rule `reporting.query timeout_seconds = 1` with a `pg_sleep` injected into the export query in the test
- **When** the export streams
- **Then** the file never has more than `max_rows` rows, and the sleeping statement is cancelled at the timeout and the response aborts with no complete-looking short file and no second export audit row; the timeout setting is gone after the scope ends (a following query on the connection sees the default)

### CO-R7-2-AC5: sibling paths and the audit
- **Given** the existing CO-R6-6 export tests (cap before first byte, audit before streaming, 404 for an out-of-view site, client disconnect still leaves the export event)
- **When** run after the change
- **Then** all stay green, the export audit event still carries the count-query `row_count`, and an export above the cap still answers 422 `export_too_large` before the first byte

### CO-R7-2-AC6: tenant isolation of the new reader
- **Given** organizations A and B each with exportable rows
- **When** A exports through the one-statement helper
- **Then** no row of B appears and the helper runs inside A's re-opened tenant scope (`app.org_id` set; a direct call outside a scope commits nothing and reads under the caller's own scope)

## Out of scope here

Option (a), the REPEATABLE READ isolation overload and the protected `AppDbContext.cs`; a queued export above `max_rows` (workstream B, ONB-R7-9); report-builder exports (`ReportBuilder.StreamRows`) beyond the timeout re-apply; CSE-R6-44 (scheduled delivery commits midway) which is CO-R7-11; changing `BatchRows`.

## Open questions

- Residual under option (b): the count query and the one statement are still two statements, so rows committed between them can make the file differ from the audited `row_count` (smaller window than before, not zero). Closing it fully needs one snapshot for both (option a, protected file) or counting from the materialised list and auditing that count after the read (changes "audit before streaming"). Default: accept the residual and say so in the change note; Scott to confirm.
- Memory for the three exports now holds up to `max_rows` narrow rows (default 50000) between the one statement and the writer; confirm acceptable or move their lookups into the statement as joins (developer measures; REL-R7-1).
- A slow client coupled to `statement_timeout` is avoided only because the statement is materialised before streaming; confirm the timeout rule value (`reporting.query timeout_seconds`) is also right for exports, or give exports their own key (default: reuse).
- Spec-accuracy notes: the candidate list names `ExportPlan.cs:60-64` (now `:57-66`), `ReportBuilder.cs:666` (the timeout helper is now `:703-735`) and `AutomationService.RunCsvRowsAsync` (the method is in `Automation/AutomationRunLog.cs:200-217`, not a file named AutomationService). The candidate's patch file `Runs\Run6\work\dev_scratch\g4_r4_02_exportplan_snapshot.patch` is for option (a) and is not used. The skip reason on `R4_02` says K340; the carry text says K345 (owed): both name the same item. The candidate says "three pagers"; a grep confirms exactly three `Skip/Take` export pagers.

## Test notes

integration (T-I): new Run7 `ExportSnapshotTests` (AC1, AC2, AC4, AC6) using a hook between the first and second slice (a test-only wrapper on the lookup call, or a `Task` that commits an UPDATE when the stream has produced 500 rows); Run6 CO-R6-6 export tests as the regression net. structural (T-S): `Run6G4CseTests.R4_02` un-skipped and rewritten (AC3). Run the Run 6 export group, the Run 3 request export and the automation run log tests whole.

## Resolution (Run 7 Developer)

- Evidence: commit f41d5fa. Run7 ExportSnapshotTests AC1, AC2, AC4, AC6 red first then green; Structural Run7RoundR1Tests AC3 and Run6G4CseTests.R4_02 un-skipped; export dependents green (Run5, Run6, Run4 export classes).
- Disposition: resolved, verified by the targeted integration suites (not yet live-verified on a running stack; the Gate 4 full regression is owed)
