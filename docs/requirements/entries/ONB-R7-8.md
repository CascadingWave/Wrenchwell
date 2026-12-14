---
id: ONB-R7-8
title: "Queued report exports above queue_rows (replaces 422 export_queue_required)"
module: "Reporting (exports); Platform jobs"
priority: Should
phase: run7
slice: S6
status: Resolved
source: "PLT-31-AC6 (queued report_export job, never built); Runs/Run6 Gate 5 report (RPT-23: exports above the queue threshold answer 422 export_queue_required); grounding_B.md ONB-R7-8; code Modules.Reporting/ReportBuilder.cs:538-562, Modules.Reporting/RecordPacketService.cs:54-226, Hosting/OrganizationJobs.cs:119-142, Modules.Reporting/ReportScheduleService.cs:374, Data/Migrations/Sql/M007...sql:110"
parent: "PLT-31 and RPT-23 (Run 6, partial). Round R3. Old ONB-R7-9 queue half; the error-body half is ONB-R7-7; planning truncation is CO-R7-17."
decisions: ["RB-16", "D13", "D26", "RS12 (queue threshold)"]
owner-overlap: "CO-R7-2 (single-statement export, shared pager: use it), CO-R7-7 (report export disclosure rules: cost gate at every site), RPT-17 packet job (pattern), RPT-03 (scheduled delivery keeps failing rather than truncating)"
screens: ["scr-rpt-viewer", "scr-rpt-saved", "scr-rpt-catalog"]
components: ["ReportExportRequestService (new, Modules.Reporting)", "app.report_export_request (M076)", "OrganizationJobs dispatch (REUSE, one branch)", "ReportBuilder.EnsureCapAsync (REUSE, queue instead of refuse)", "RecordPacketService (REUSE pattern)", "retention record type report_export"]
---

# ONB-R7-8 - Queued report exports

## Requirement

Today a report export larger than `queue_rows` (rule set `reporting.export`) answers 422 `export_queue_required` with the text "...need a queued export, which is not available yet" (`ReportBuilder.cs:553-562`); the code comment says "no queued job in R3a: conservative, listed for Owner". PLT-31-AC6 asked for the queued job. This entry builds it. Between `queue_rows` and `max_rows` the export is queued; above `max_rows` it stays 422 `export_too_large` (BR-32).

REUSE: `ReportBuilder` compile, count, scope and cost flags; `BackgroundJobRecord` (`job_kind` has no CHECK, `M007...sql:110`), the worker dispatch (`OrganizationJobs.cs:119-142`), the packet pattern (`RecordPacketService`: queued job, requester only, rights recomputed at run, `files.StoreAsync`, retention days, 410 expired, download audit), concurrency `limit.concurrent_jobs`, `ClientOperations` idempotency, the retention stamper.
NET-NEW (not found by report_export job kind): `app.report_export_request` (M076, spec 3.5), `ReportExportRequestService` (request, run, cancel, list, view, file), routes E-12 to E-14, one job branch, retention record type `report_export` (30 days, `export_retention_days`), events `reporting.export.queued`, `.failed`, `.cancelled`, `.downloaded`, `.expired`, UI states in the viewer.

Flow (state table 4.4): request validates access and re-counts, writes the row `queued` and ONE `reporting.export.queued` event (report, filter, row count, cost flag; never rows) and returns 202. The job re-evaluates the REQUESTER's rights at every site in scope (and cost verb when cost or price columns are in the report), streams rows with `CsvStreamWriter` and `CsvText` neutralisation into a stored file, stamps retention, sets `ready`. Download is requester-only, re-checks rights, audits `reporting.export.downloaded`. Cap changes between request and run: the job re-counts and fails with `failure_code` if now over `max_rows`. Scheduled delivery is unchanged (it still fails a run that is over the cap, `ReportScheduleService.cs:374`).

## SME lens notes

AI persona lenses, not experts. Tags: [V] [SME] [INF] [U].
- Marcus Delacroix [SME]: a year of work orders is not a filter anyone can narrow; "come back in a minute" is acceptable, "cannot" is not [INF].
- Priya Nair [SME]: the queued path must not become a way around site scope or cost gates [INF].
- The 30-day retention and the threshold are orchestrator defaults, to confirm (RS12) [U].

## Acceptance

### ONB-R7-8-AC1: Red test, over the queue threshold the export is queued
- **Given** a report with 12 000 rows, `queue_rows` 10 000, `max_rows` 50 000, a requester with `reports.export` and the source verb at every site in scope, and header `X-Client-Operation-Id` K1
- **When** the export is requested, retried with K1, and the job later runs
- **Then** the first answer is 202 with an id (not 422), the retry returns the same id with `Idempotent-Replayed`, exactly one `report_export_request` and one `reporting.export.queued` event exist, the job ends `ready` with a stored file of 12 000 rows plus header (BOM, CRLF, neutralised), and the row count in the event equals the file (`R7QueuedExportTests`)

### ONB-R7-8-AC2: The cap still refuses (negative)
- **Given** the same report with 60 000 rows
- **When** the export is requested
- **Then** the answer is 422 `export_too_large` with rowCount and maxRows before anything is queued, and no row or event is written

### ONB-R7-8-AC3: Rights are re-checked when the job runs (negative)
- **Given** a queued export whose requester's site right is removed before the job starts
- **When** the job runs
- **Then** the request becomes `failed` with `failure_code` `access_changed`, no file is stored, `reporting.export.failed` is written, and the requester sees the plain-words reason

### ONB-R7-8-AC4: Requester only, cost gate, site scope
- **Given** another user with `reports.export`, an Administrator, and a report with cost columns requested by a user who holds the cost verb at only one of two sites in scope
- **When** the other user and the Administrator try to read or download the export, and the cost report is requested
- **Then** the others get 404 for view, file and cancel, the cost report is refused 403 at request time exactly as the streamed path refuses it, and rows from sites outside the requester's export sites never appear in any file

### ONB-R7-8-AC5: Expiry and retention
- **Given** a ready export older than `export_retention_days`
- **When** the retention job runs and the requester downloads
- **Then** the file is purged through the retention engine only, the download answers 410 `export_expired`, the request row and all events remain, and a ready export within retention downloads and audits `reporting.export.downloaded`

### ONB-R7-8-AC6: Cancel and concurrency
- **Given** a queued export and the organization at `limit.concurrent_jobs`
- **When** the requester cancels one, and another waits for a slot
- **Then** cancel works only in `queued` (409 `export_not_cancellable` otherwise), the waiting job starts when a slot frees, and a cancelled job never produces a file

### ONB-R7-8-AC7: Isolation (negative)
- **Given** organization A's export and a user of organization B
- **When** B lists, views, downloads and cancels A's id
- **Then** 404 on each, `app.report_export_request` appears in the isolation coverage with a failing negative control, and no A row count reaches B

### ONB-R7-8-AC8: Siblings unchanged
- **Given** the streamed export at or under `queue_rows`, the scheduled delivery and the packet job
- **When** each runs
- **Then** the streamed export behaves as in Run 6 (one event before the first byte), scheduled delivery still fails (never truncates) over the cap, and the packet job is unaffected

## Permissions

Request: `reports.export` plus the dataset's source export verb at every site in scope (and the cost verb for cost columns). View, download, cancel: requester only. No new verb.

## Blast radius

`ReportBuilder.EnsureCapAsync` (queue instead of refuse; callers: catalog export, saved export, scheduled delivery which must keep refusing), job dispatcher, retention registry, M076 (table, RLS, no DELETE grant, lock hash), viewer screens, audit catalog (five names). Risk Medium. If CO-R7-2 lands first, the job streams through its shared pager.

## Screens

`scr-rpt-viewer`, `scr-rpt-saved`, `scr-rpt-catalog` (queue button, status row, download, cancel, expires-on text), using existing tokens (`ww-banner--info`, `ww-status` chips).

## Out of scope here

Emailing the file (the delivery path does that), PDF, a queue for non-report exports, changing thresholds, a global exports page (the viewer lists the requester's own).

## Open questions

- Should the queue threshold itself be rule data editable per organization? It already is (`queue_rows`); no change.

## Test notes

integration: AC1 to AC8 (worker run in-process with the packet test harness). structural: retention record type registered, M076 lock hash, table in isolation coverage. frontend: viewer states (queued, running, ready, failed, expired). e2e: not required (covered by integration); one smoke in chain `run7-b1`.

## Resolution (Run 7 Developer)

- Evidence: commit e8d2e3a (backend) and c84c183 (frontend). Run7 R3QueuedExportTests and R3ReportExportRequestIsolationTests (NC1_/NC2_) red first then green (M080 table, requester only, access rechecked at run and download, 410 after retention, one export event when the file is made); vitest exports spec; Playwright run7-r3 queued export reached ready and downloaded. The cost-gate half of AC4 has no test (FND-R7-12).
- Disposition: resolved, verified by targeted integration, structural, unit and E2E runs on the developer stack (Gate 4 full regression owed)
