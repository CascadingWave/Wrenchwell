# Wrenchwell 1.0: performance budgets and measured numbers (Run 17 R4, workstream E)

**Date:** 2026-12-07 (Run 17 R4). **Who:** the Developer, or the IT person who checks a release for speed.
This extends `docs/runbooks/performance-baseline.md` (Run 7, REL-R7-1), which still describes the harness, how to get a session
and how the Run 7 generated set was built. Nothing here ships in the product.

## Budgets (release 1.0)

| What | Budget | Where it is checked |
|---|---|---|
| List and screen API calls | p95 at most 500 ms | `scripts/perf/perf.ps1` with `scripts/perf/calls-r17.json` (exit 1 when over) |
| Report runs and live KPI figures | p95 at most 1,000 ms | the same harness (`RW-PT-01`, `RW-WO-01`, `inv.stock_value`) |
| Page load of a main screen ("ready") | p95 at most 2,500 ms (3,000 ms for the report and KPI screens) | `scripts/perf/pageload-r17.mjs` (exit 1 when over, or on any failed request or redirect) |
| Initial web bundle | at most 600 kB | the `angular.json` budget; never raised |
| Streamed CSV exports | p95 at most 2 s | unchanged from Run 7; not re-measured in Run 17 |

These are the REL-R7-1 orchestrator defaults, extended in Run 17. They are still to be confirmed by a practitioner. They are
single-user numbers on one machine: no concurrency or load test was run, and none is claimed.

## Machine and stack

- Intel Core Ultra 9 275HX, 31.5 GB RAM, Windows 11 Home 10.0.26300.
- PostgreSQL 18 in the Docker container `wrenchwell-pg18` (port 5435), database `wrenchwell_20261206_run17_dev_r9`.
- The Developer's stack at commit 10ad8987:
  - web 4471: the production build served by `scripts/serve-static.mjs`, with `/api` proxied;
  - API 5472 and Worker 5473.
- **The API is a Debug build** (`dotnet run --no-build`), so the numbers are an upper bound for this machine.
- One signed-in user: the generated organization's administrator. Every request went through the web server's proxy, the path a browser takes.

## Data volume

The volume is the generated performance organization **perf8**. It was built through the product services by
`Wrenchwell.Tools seed-perf --work-orders 2000 --assets 5000 --parts 25000 --devices 100`. Its limits are 2,000 work orders and 9,999 assets.
`scripts/perf/run8-scale.ps1 -VerifyOnly` checked it and then ran ANALYZE.

| Table (perf8 organization context) | Rows |
|---|---|
| app.asset | 5,000 |
| app.part | 25,000 |
| app.work_order | 2,000 (each with one asset line and two part lines) |
| registered devices | 100 |

Estimated live rows for the whole database (`pg_stat_user_tables`, all organizations):

| Table | Rows |
|---|---|
| import_row_result | 50,027 |
| stock_transaction | 26,440 |
| part | 25,025 |
| stock_balance | 25,024 |
| part_cost | 25,023 |
| asset | 5,340 |
| work_order_part_line | 4,000 |
| work_order | 2,150 |

Isolation control from the same verification: in another organization's context, perf8's generated assets, parts, work orders and devices count 0.

## API timings (20 runs each, nearest-rank percentiles, 2026-12-07 08:0x America/Chicago)

| Call | Path | Budget | p50 ms | p95 ms |
|---|---|---|---|---|
| Work orders list | `/api/v1/work-orders?page=1&pageSize=25` | 500 | 20.5 | 26.3 |
| Work orders list filtered | `...&q=pump` | 500 | 28.7 | 31.1 |
| Parts list | `/api/v1/parts?page=1&pageSize=25` | 500 | 33.5 | 41.3 |
| Parts list searched | `...&q=seal` | 500 | 32.6 | 37.0 |
| Stock valuation report (RW-PT-01) | `/api/v1/reports/catalog/RW-PT-01/run?page=1&pageSize=50` | 1,000 | 100.4 | 117.2 |
| Stock value KPI (live) | `/api/v1/reports/kpis/inv.stock_value/live` | 1,000 | 222.2 | 247.8 |
| Stock transactions (ledger) | `/api/v1/inventory/transactions?page=1&pageSize=25` | 500 | 20.8 | 48.2 |
| Work order report (RW-WO-01) | `/api/v1/reports/catalog/RW-WO-01/run?page=1&pageSize=50` | 1,000 | 31.5 | 40.1 |
| Report catalog | `/api/v1/reports/catalog` | 500 | 15.3 | 16.2 |
| Home dashboard | `/api/v1/reports/dashboards/home` | 500 | 53.6 | 57.3 |
| Assets list | `/api/v1/assets?page=1&pageSize=25` | 500 | 22.5 | 24.7 |

All 11 calls are within budget, with no request errors. The harness counts any answer that is not a success as an error and fails the run.

## Page load (5 fresh browser contexts per screen, Playwright Chromium, production build)

"Ready" means the page's first-level heading is visible **and** the network is idle. Network idle is Playwright's rule: no request for 500 ms. So every
"ready" figure includes that 500 ms quiet window. The script fails a screen in three cases: any API answer of 400 or more, a
redirect to a different path than the one asked for (sign-in, a guard, an unknown route), or a p95 over budget. The heading column shows that
each screen measured is the one named.

| Screen | Heading shown | Budget ms | ready p50 | ready p95 | DOMContentLoaded p50 | failed requests |
|---|---|---|---|---|---|---|
| `/` | PF8 Performance (generated, MR8-27) | 2,500 | 684 | 690 | 39 | 0 |
| `/work-orders` | Work orders | 2,500 | 636 | 649 | 38 | 0 |
| `/assets` | Assets | 2,500 | 648 | 652 | 40 | 0 |
| `/parts` | Parts | 2,500 | 650 | 654 | 40 | 0 |
| `/parts/stock/ledger` | Stock movements | 2,500 | 711 | 726 | 39 | 0 |
| `/purchasing/orders` | Purchase orders | 2,500 | 634 | 644 | 37 | 0 |
| `/reports/catalog/RW-PT-01` | Stock on hand and value | 3,000 | 716 | 730 | 38 | 0 |
| `/reports/kpi` | KPI library | 3,000 | 695 | 711 | 37 | 0 |
| `/scheduling/pm` | PM schedules | 2,500 | 632 | 637 | 38 | 0 |
| `/requests` | Requests | 2,500 | 624 | 639 | 39 | 0 |

The initial web bundle is 580.21 kB raw (151.5 kB transferred), within the 600 kB budget. That is the Run 17 production build log
(`ng build`, "Initial total").

The script's first two runs had flaws, and both were fixed before these numbers were taken:
- The first run waited only for a heading, so a rejected session would have looked fast. The script now also requires network idle and fails on redirects.
- Two routes were wrong: `/planning/pm` and `/pm` land on Home, and `/reports` is the KPI library. They were replaced by `/scheduling/pm` and the stock valuation report screen.

## Slowest query (EXPLAIN ANALYZE)

`pg_stat_statements` is not installed in the container, and installing it means a server restart, which is not allowed. So the slowest
call was explained by hand: the live stock value KPI (`StockFacts.PartsAsync` in `InventoryKpis.cs`). It ran for the busiest perf8
site (6 bins, 12,500 parts):

- Execution 104.8 ms, planning 1.9 ms, all buffers in memory.
- The balances are joined by hash. The valuation view reads `part_cost` by its unique index (12,500 index scans) and the cut-over by
  `ix_costing_cutover_latest`. The FIFO layer branch is never executed (the parts are on the average method).
- The last-issue subquery runs once per part through an index on `(org_id, part_id, ...)`: 0.002 ms per loop.

**No index was added.** Every access path is an index path or a small hash, and the call is at a quarter of its budget. A
covering index for the last-issue subquery would be speculative at this volume. The other calls are all under 120 ms p95, so
none was explained further. No N+1 pattern was seen: every measured call is a single round trip of statements, with no per-row calls from the API.
No migration was added in R4-E; M293 is still the run's only migration.

## How to repeat

1. A run-scoped dev database with the stack up (see `performance-baseline.md`). Then
   `Wrenchwell.Tools seed-perf --password-file <dev users password file> --work-orders 2000 --assets 5000 --parts 25000 --devices 100`.
2. A signed-in session of the perf8 administrator, written outside the repository (never printed). Set `WW_PERF_COOKIE_OUT=<scratch>\cookie.txt`,
   `WW_PERF_ORG=perf8`, `WW_PERF_EMAIL=perf.admin@perf8.test` and `WW_PERF_NAME=PF8 Admin`, then run `e2e/perf-session.spec.ts`
   (desktop project). With `WW_E2E_STATE_DIR` set, the same run also writes the stored browser session the page-load script reads.
3. `powershell -File scripts\perf\perf.ps1 -CallsFile scripts\perf\calls-r17.json -Runs 20 -Out <scratch>\api.json -BaseUrl http://127.0.0.1:<web port> -SessionCookieFile <scratch>\cookie.txt`
4. `node scripts/perf/pageload-r17.mjs --base http://127.0.0.1:<web port> --state <WW_E2E_STATE_DIR>\storage_perf8_perf_admin_perf8_test.json --runs 5 --out <scratch>\pageload.json`

Both scripts exit 1 when a budget is broken, so a release check can use them as a gate.
