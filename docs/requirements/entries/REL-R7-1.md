---
id: REL-R7-1
title: "Performance pass: measure the heaviest screens and queries on demo volume and a larger generated set, fix the worst"
module: "Release hardening (all modules)"
priority: Must
phase: run7
slice: S6
status: Resolved
source: "scope.md 1C and section 6 lean 5; item_list.md REL-R7-1; grounding_B.md section 2; code frontend/angular.json:39-44 (initial budget 600kB warning), Tools/DevSeed*.cs, backend/tests/Wrenchwell.Tests.Integration/Imports/ImportVolumeAndSeedTests.cs, Modules.Reporting/ReportBuilder.cs (timeout wrapper), ONB-R7-4 first-steps reads"
parent: "Workstream C, round R4 (release candidate). Runs after workstream A and B so the new code is measured."
decisions: ["scope lean 5", "bundle budget 600 kB never raised", "no new library"]
owner-overlap: "CO-R7-2 (export streaming), ONB-R7-4 (nine count queries), ONB-R7-8 (queued export), every list screen"
screens: []
components: ["perf harness (script, not shipped)", "docs/runbooks/performance-baseline.md (new, numbers)", "the fixes the numbers justify"]
---

# REL-R7-1 - Performance pass

## Requirement

No benchmark harness exists (not found by benchmark, perf in `backend/tests` and `scripts`). Build a small, repeatable measurement (a script under `scripts/perf`, not shipped in the product, no new library: `Stopwatch` and the existing HTTP client of the integration host) that times a named list of the heaviest screens' API calls and queries on (a) the demo data volume and (b) a larger generated set (`Tools/DevSeed*` scaled by a factor, for example 10x assets, 20x work orders, 50x ledger rows). Record BEFORE and AFTER numbers (p50 and p95 of 20 runs) in `docs/runbooks/performance-baseline.md` with the machine description. Candidate list (to confirm by measuring, not assume): work order list and board, asset list with filters, location tree, stock ledger and balances, KPI snapshot and report builder runs, Home dashboard tiles and the ONB-R7-4 first-steps read, audit viewer, import dry run of 5000 rows, exports at `max_rows`, PM generation.

Fix rule: take the worst three by p95 that exceed a stated target (list 500 ms p95 at demo volume, 2 s at the large set; report run 5 s), smallest change first (missing index through a NEW migration M077 or later, N+1 removal, projection narrowing, a cap), never remove a check or a tenant filter, never raise the bundle budget. Frontend: measure the initial bundle (must stay at or under 600 kB; Run 6 closed at 593.80 kB) and the lazy chunk sizes; any route added by Run 7 is lazy.

## SME lens notes

AI persona lenses, not experts. Tags: [V] [SME] [INF] [U].
- Priya Nair [SME]: a slow list is a rejected product in week two; measure before tuning [INF].
- The targets are orchestrator defaults, to confirm [U].

## Acceptance

### REL-R7-1-AC1: Red test, the harness measures and fails over a threshold
- **Given** the harness with a deliberately slow fixture query
- **When** it runs
- **Then** it reports p50 and p95, exits non-zero over the stated threshold, and a negative-control fixture proves a regression is detected

### REL-R7-1-AC2: Numbers recorded before and after
- **Given** the demo volume and the larger generated set on the review stack
- **When** the harness runs before and after the fixes
- **Then** `docs/runbooks/performance-baseline.md` lists each measured call with both numbers, the generated set size, the machine and the run date, and the worst three fixed items show an improvement

### REL-R7-1-AC3: Fixes keep behaviour
- **Given** each fix
- **When** the affected integration suites run
- **Then** they are green, tenant filters and permission checks are unchanged (isolation suite green), and any new index is in a new migration with a lock hash

### REL-R7-1-AC4: Bundle budget
- **Given** the production build
- **When** the build budget runs
- **Then** the initial total is at or under 600 kB, `angular.json` budgets are unchanged, and the mapping, class library and first-steps UI sit in lazy or already-loaded chunks

### REL-R7-1-AC5: Large data does not break correctness
- **Given** the larger generated set
- **When** the tenant isolation negative control and the export cap tests run on it
- **Then** both pass and the generated data exists in the harness organization only

## Permissions

None. The harness uses a dedicated test organization.

## Blast radius

Any query touched; migrations from M077 only if an index is justified. Risk Medium (behaviour near hot paths).

## Screens

None added.

## Out of scope here

Load testing beyond one user, caching layers, new infrastructure, raising the budget.

## Open questions

- Targets to confirm with a practitioner (lean: as stated).

## Test notes

script (harness) plus integration regression; structural bundle budget check; the numbers are a deliverable, not a pass or fail test of the demo machine.

## Resolution (Run 7 Developer)

- Evidence: commit 225a2dd (harness, scale-up, baseline doc), with af16efb..0af6ee4 and d218a13 for the REL tests. Harness scripts/perf/perf.ps1 with its self-test (QA qa17: red 0/9 without the harness, green 9/9; a 600 ms fixture fails a 500 ms target, a 10 ms one passes). 22 calls measured 20 times at demo volume and on a generated set for one organization (160 assets, 3000 work orders, 1200 ledger rows): no p95 over its target (worst 143 ms), so no fix was due and no product code or index changed; numbers, machine and date in docs/runbooks/performance-baseline.md. Bundle 595.06 kB, Run 7 UI in lazy chunks. AC5: the generated rows belong to one organization only (counted per organization and read as ww_app in the other organization's context).
- Disposition: resolved; full regression at the Gate 4 head owed; the measured stack ran a Debug API (stated in the doc)
