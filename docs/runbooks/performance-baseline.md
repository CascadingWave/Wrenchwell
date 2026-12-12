# Runbook: performance baseline (REL-R7-1)

**Date:** 2026-11-11 (Run 7 R4, REL-R7-1). **Who:** the Developer or the IT person who checks a release for speed.
Code: `scripts/perf/perf.ps1` (the harness), `scripts/perf/perf.selftest.ps1` (its self-test, AC1), `scripts/perf/calls.json`
(the measured calls), `scripts/perf/scale-up.ps1` + `scale-up.sql` (the larger generated set),
`frontend/e2e/perf-session.spec.ts` (writes a signed-in session cookie for the harness). Nothing here ships in the product.

## Targets

- List and screen calls: p95 at most 500 ms at demo volume, at most 2 s at the larger generated set.
- Streamed CSV exports: p95 at most 2 s (they are not list screens; the export row cap and statement timeout stay as built).
- Report run: 5 s (not measured by this GET-only harness; see "Not measured").
- Initial frontend bundle: at most 600 kB. The `angular.json` budgets are never raised.

The targets are the orchestrator defaults of REL-R7-1 (still to confirm with a practitioner).

## Machine and stack

- Intel Core Ultra 9 275HX (24 cores, 24 logical processors), 31.5 GB RAM, Windows 11 Home 10.0.26200, Docker 29.7.2.
- PostgreSQL 18 in the Docker container `wrenchwell-pg18` (host port 5435), database `wrenchwell_20261111_run7_dev_r1`.
- The Developer's dev stack: web 4410 (production frontend build served by `scripts/serve-static.mjs`, `/api` proxied),
  API 5410, Worker 5411. **The API runs a Debug build** (`dotnet run --no-build` of the Debug output); a Release API would be
  the same or faster, so these numbers are an upper bound for this machine.
- One user, one request at a time, through the web server's proxy (the path a browser takes). Timings are wall-clock
  `Stopwatch` times of the full response read, 20 runs per call, p50 and p95 by nearest rank. A build lock kept builds
  from running beside the timings.

## Generated set size

The demo volume is the development seed after the demo dry run. The larger set was generated once with
`scale-up.ps1` (assets x10, work orders x20, stock ledger x50) for the organization **acme** only.

| Table | Demo volume (acme) | Large set (acme) | Generated | Other organization (birch) |
|---|---|---|---|---|
| app.asset | 16 | 160 | 144 | 0 before, 0 after |
| app.asset_closure | 20 | 200 | 180 (144 self rows, 36 ancestor rows) | 0 |
| app.work_order | 0 | 3,000 | 3,000 | 0 |
| app.work_order_asset | 0 | 3,000 | 3,000 | 0 |
| app.stock_transaction | 24 | 1,200 | 1,176 | 0 |
| app.stock_balance | 24 | 24 | 0 (projection; on hand x50, equals the ledger sum on every row) | 0 |

How the set is built (`scale-up.sql`, one transaction, run as the database superuser through the container socket):

- **Assets:** 9 copies of every asset except catch-all assets (acme has none), new `uuidv7()` ids, `short_code`, `tag` and serial
  suffixed `-PFnn`, `external_key` and `import_batch_id` cleared; each copy keeps its original parent, and gets its
  closure rows (self row plus the parent's ancestors one deeper) so the deferred closure check holds.
- **Work orders:** the demo data has none, so a base of one order per in-service (not retired or disposed) asset of the scaled set (150 orders, number
  `WO-PF-nnnnnn-PF00`) is synthesised first: the asset's site, a non-regulated type with its closeout level, a priority,
  statuses cycled over draft, pending approval, approved, planned, scheduled, in progress, completed and cancelled
  (never closed: a work order closes through closeout only), created over the last 180 days, one asset line each.
  Then 19 copies of every order (numbers suffixed `-PFnn`, a fresh 12-character QR code) with their asset lines.
- **Stock ledger:** 49 rounds copying the plain rows (no reversal or return) of active bins whose rows net to zero or
  more, positives first in each round, so the balance projection trigger never goes below zero; idempotency keys
  suffixed `:pfnn`. The balance trigger runs in the acme tenant context (`app.org_id`).
- Rows are never deleted (`tg_reject_delete`), so the set is permanent in that database. The script refuses a second
  run on the same database and only accepts a run-scoped dev database name, repeated with `-ConfirmName`.

**AC5, generated data in the harness organization only:** the per-organization count above (birch 0 on every table).
Database floor negative control on the large set, as the application role `ww_app`: with birch's tenant context it
sees 0 of the generated assets, work orders and ledger rows; with acme's context it sees 144, 3,000 and 1,176; with
no context it sees 0 work orders.

## Numbers

Run on 2026-11-11 (demo volume 20:08, large set 20:11, America/Chicago). Times in ms. BEFORE is the only measurement:
no call exceeded its target, so no fix was made and there is no AFTER run (see "Fixes").

| Call | Path | Target | Demo p50 | Demo p95 | Large p50 | Large p95 |
|---|---|---|---|---|---|---|
| Home dashboard | `/api/v1/reports/dashboards/home` | 500 ms | 78.4 | 241.8 | 46.4 | 69.5 |
| Work orders list | `/api/v1/work-orders?page=1&pageSize=25` | 500 ms | 16.0 | 17.5 | 22.8 | 25.9 |
| Work order approvals | `/api/v1/work-orders/approvals` | 500 ms | 17.4 | 19.7 | 17.2 | 19.9 |
| Requests list | `/api/v1/requests?page=1&pageSize=25` | 500 ms | 20.6 | 23.3 | 20.6 | 24.3 |
| Assets list | `/api/v1/assets?page=1&pageSize=25` | 500 ms | 20.9 | 24.3 | 20.5 | 24.0 |
| Locations tree | `/api/v1/locations/tree` | 500 ms | 16.4 | 23.8 | 15.7 | 18.5 |
| PM list | `/api/v1/scheduling/pm?page=1&pageSize=25` | 500 ms | 17.2 | 20.2 | 17.3 | 18.8 |
| PM lookahead | `/api/v1/scheduling/pm/lookahead?days=90` | 500 ms | 18.7 | 21.4 | 17.8 | 20.9 |
| Scheduling board | `/api/v1/scheduling/board?view=week&siteId={siteId}` | 500 ms | 101.8 | 134.8 | 104.0 | 143.0 |
| Parts list | `/api/v1/parts?page=1&pageSize=25` | 500 ms | 21.9 | 24.0 | 23.1 | 27.4 |
| Stock transactions | `/api/v1/inventory/transactions?page=1&pageSize=25` | 500 ms | 17.8 | 20.0 | 21.6 | 26.5 |
| Purchase orders | `/api/v1/purchasing/orders?page=1&pageSize=25` | 500 ms | 15.9 | 17.0 | 15.9 | 18.0 |
| Report catalog | `/api/v1/reports/catalog` | 500 ms | 15.5 | 16.9 | 14.2 | 15.8 |
| KPI library | `/api/v1/reports/kpis` | 500 ms | 92.7 | 119.8 | 77.1 | 98.4 |
| Audit events | `/api/v1/audit/events?page=1&pageSize=25` | 500 ms | 16.5 | 18.7 | 14.9 | 16.9 |
| Retention stamps | `/api/v1/records/stamps?page=1&pageSize=25` | 500 ms | 16.0 | 20.1 | 13.5 | 14.7 |
| First steps (ONB-R7-4) | `/api/v1/onboarding/first-steps` | 500 ms | 21.3 | 22.8 | 19.2 | 21.2 |
| Assets list filtered | `/api/v1/assets?page=1&pageSize=25&search=pump&status=in_service&sort=name&dir=asc` | 500 ms | 25.1 | 34.5 | 20.2 | 28.9 |
| Assets export (CSV) | `/api/v1/assets/export.csv` | 2000 ms | 31.6 | 37.1 | 32.1 | 44.9 |
| Work orders export (CSV) | `/api/v1/work-orders/export.csv` | 2000 ms | 29.1 | 38.7 | 75.8 | 90.6 |
| Stock ledger export (CSV) | `/api/v1/inventory/ledger/export.csv` | 2000 ms | 30.6 | 77.3 | 40.4 | 46.2 |
| Stock on hand export (CSV) | `/api/v1/inventory/stock/export.csv` | 2000 ms | 28.1 | 33.1 | 27.5 | 39.5 |

Checks that the large set was really read: the work orders list answered `total` 3,000; the work orders export had
3,000 data rows (492 kB); the ledger export 1,200 rows (243 kB). The stock transactions call ignores `page` and
`pageSize`: it reads `take` (default cap 200 rows), so it is bounded.

Readings: the slowest calls at both volumes are the scheduling board (p95 143 ms), the KPI library (98 ms) and the home
dashboard (242 ms at demo volume, a first-hit outlier: 81 ms in an earlier run of the same data and 70 ms at the large
set). The work orders export is the only call that grew with volume (39 to 91 ms p95 for 0 to 3,000 orders), linearly
with the rows streamed; it is 22 times under its target.

## Fixes

**None.** The fix rule takes the worst three by p95 that exceed the target (500 ms list at demo volume, 2 s at the
large set). No call exceeded its target at either volume (the worst p95 is 242 ms at demo volume and 143 ms at the
large set), so no index, query or cap change is justified by these numbers, no migration was added, and there is no
AFTER-fix measurement. Measure again before tuning when the data grows: the scale-up factors are parameters.

## Frontend bundle

Production build through the Run 7 gate (`bundle_gate.ps1`, 2026-11-11): **initial total 595.06 kB** (at or under
600 kB, no budget warning; `angular.json` budgets unchanged; Run 6 closed at 593.80 kB). The Run 7 screens sit in
lazy chunks (none is referenced from `index.html`):

| Run 7 UI | Component | Lazy chunk (raw) |
|---|---|---|
| Column mapping step (ONB-R7-5), in the import wizard | `ww-import-wizard` | 28.5 kB |
| Starter class library panel (ONB-R7-2), in the locations area | `ww-class-list` | 41.5 kB |
| First-steps card (ONB-R7-4), on Home | `ww-first-steps` (in the Home switch chunk) | 8.7 kB |

Largest lazy chunks for reference: jsQR 130.5 kB, asset detail 121.6 kB, work order detail 118.3 kB, planning board
86.9 kB, PM form 85.0 kB, locations 52.2 kB.

## How to rerun

Windows PowerShell 5.1, from the repository root, with a stack running (the examples use the Run 7 dev stack ports).

1. Self-test of the harness (AC1: a slow fixture must fail, a fast one pass):
   `powershell -File scripts\perf\perf.selftest.ps1`
2. A signed-in session cookie (written to a file outside the repository, never printed):
   `$env:WW_PERF_COOKIE_OUT = '<scratch>\cookie.txt'`, then run the Playwright spec `e2e/perf-session.spec.ts`
   (project `desktop`) against the web address (`WW_E2E_BASE_URL`, for example `http://localhost:4410`).
   The cookie must go through `perf.ps1` (`HttpWebRequest`): Windows PowerShell's `Invoke-WebRequest -Headers @{Cookie=...}`
   drops the header and every call answers 401.
3. The measurement (the site id is the database's site for the board; any acme site):
   `powershell -File scripts\perf\perf.ps1 -CallsFile scripts\perf\calls.json -Runs 20 -Out <scratch>\result.json -BaseUrl http://localhost:4410 -SessionCookieFile <scratch>\cookie.txt -SiteId <site id>`
   Exit 1 when any p95 is over its target or any call errors (an error is any non-2xx answer).
4. The larger set (once per database; permanent; acme only). Rehearse first with `-DryRun` (rolls back):
   `powershell -File scripts\perf\scale-up.ps1 -Database <run-scoped dev db> -ConfirmName <same> -Log <scratch>\scale-up.log [-AssetFactor 10 -WorkOrderFactor 20 -LedgerFactor 50] [-DryRun]`
   Then repeat step 3 for the large-set column.
5. The bundle: `npx ng build` in `frontend/` and read "Initial total" (never two frontend builds at once).

## Not measured

- Report builder runs, saved report runs and queued exports (POST calls; the harness times GETs only), the import dry
  run of 5,000 rows (covered for correctness by `ImportVolumeAndSeedTests`), and PM generation (a Worker job): their
  targets (report run 5 s) are not evidenced here.
- Exports at `max_rows`: the large set holds 3,000 work orders, below the export row cap, so the cap path itself was not
  timed.
- Load beyond one user, caching and infrastructure changes are out of scope (REL-R7-1).
