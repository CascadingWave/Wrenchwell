---
id: RPT-07
title: "Live operational lists, snapshot-backed analytics with an 'as of' label"
module: "Reporting and KPIs (RPT) - snapshots and freshness"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R1 (1bb6b03, 113cd34) and R3 (ee20b36, R3b commit): the remaining ACs (dashboards, saved and shared reports, exports and their caps, as-of on dashboards) built and green. Disposition: resolved, integration and E2E verified."
progress: "Run 6 R1 built (commits 1bb6b03 and the R1b commit): R1 scope green; the acceptance items that depend on later rounds (dashboards, R2 calculators, exports) stay open and are listed in dev_status.md R1 section."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md RPT-07 (G:17), cmms-phase-assignment.md:243; Runs/Run6/work/grounding_B.md RPT-07, RPT-08 gap 'snapshot grain', section 6 item 6; grounding_A.md sections 3.5, 4.5; Addendum Run 6 D5, D6, D21, D22, D26"
parent: "RPT-07 (Module G, DG7). Round R1. Provides the snapshot store used by RPT-08, RPT-14, RPT-19, RPT-20, RPT-21."
decisions: ["Addendum D5", "Addendum D6", "Addendum D21", "Addendum D22", "Addendum D26", "RS1", "RS9"]
owner-overlap: "RPT-08 (version carried on each snapshot), RPT-14 (trend reads snapshots), RPT-05 (access applies to snapshots), RPT-18 (data-quality trend), RPT-19/20/21 (as-of labelled tiles), PLT-10 (isolation suite)"
screens: ["scr-kpi-library"]
components: ["kpi_snapshot", "KpiSnapshotJob (Worker)", "KpiSnapshotService", "KpiComputeRegistry (live or snapshot per KPI)", "AsOfLabel (.ww-asof)", "reporting read views (D6)"]
---

# RPT-07 - Live lists, cached analytics with "as of"

## Requirement

Source text (Module G, Must, DG7): operational lists are live; heavy analytics may be cached and then show an "as of" time; caches are tenant-isolated and covered by the isolation tests (PLT-10).

**Rule (Addendum D5).** No KPI value is a source of truth. Two evaluation modes, declared per KPI in the compute registry:
1. LIVE: computed on request from the `reporting` read views and services (D6), labelled "Live, <time in site zone>". Operational lists (work orders, requests, stock, purchase orders, PM cycles, calibration) are NEVER cached: a record created a second ago is on the list. There is no in-memory or output cache layer and none is added (not found by IMemoryCache, MemoryCache, OutputCache, materialized view in `backend/src`, grounding_A 3.5).
2. SNAPSHOT: trend and heavy analytics are read from `kpi_snapshot` and ALWAYS labelled "as of <computed_at>" using the shared `.ww-asof` class (`frontend/src/styles/ww.css:312`; used by `asset-records/cost.ts:55` and `audit.ts:57`). A table or tile that mixes the two says which cells are which.

**Table `kpi_snapshot` (D5, D22; migration M069 or later, Developer numbers it).** Columns: org_id, id, kpi_definition_id, definition_version (the number in force at the period end, RPT-08), site_id (null = whole tenant roll-up), period_grain (day | month), period_start, period_end (site-local dates), numerator, denominator, value, excluded_count, unknown_count, computed_at, computed_by_kind (job | recompute), recompute_reason (null for the job), supersedes_id (null for a first row). D22: composite key (org_id, id) with UUIDv7, FORCE row-level security `ww_tenant_isolation`, grants SELECT and INSERT only (no UPDATE, no DELETE), `SchemaCatalogExtras` entry, data dictionary regenerated, migration lock hash, Isolation class with `NC1_` and `NC2_`, cost-bearing KPIs flagged in the registry.

Spec-accuracy note: D5 says "append-only with `superseded_by`" and D22 says snapshots get no UPDATE grant. Setting `superseded_by` on the old row needs an UPDATE. This entry resolves it without an UPDATE: the NEW row points back with `supersedes_id`; the current row for a (KPI, version, site, period) is the one no other row supersedes. Flagged for the Developer and the next addendum.

**Job `KpiSnapshotJob` (D5, D26).** One more line in the Worker cycle (`Wrenchwell.Hosting/OrganizationJobs.cs` `RunCycleAsync`, the same shape as the Run 5 jobs, each org in its own unit of work and its own catch, failure logged as org id and error type only). Once per business day per organization (`BusinessDate.TodayAsync`), holds a per-org advisory lock, writes a heartbeat (the `reorder_heartbeat` pattern) and is idempotent: a unique key on (org, KPI, definition_version, site, period grain, period_start, period_end) where no newer row supersedes it, so a second run, a restart or a second worker writes nothing twice. It snapshots every computed KPI per site and for the tenant roll-up: grain day for operational KPIs, month for executive KPIs (BR default), the closed period only (a day or month that has ended in the site zone; the open month is live). It reads the definition version in force at the period end. Compute is read-only against source tables and never rewrites them. A KPI with no compute code yet writes no row.

**Recompute.** A snapshot can be recomputed (source data corrected, a bug fixed) only by a person with `reports.administer` giving a reason of 3 to 500 characters (`POST` recompute for a KPI, site and period range, `X-Client-Operation-Id`); it INSERTS new rows with `supersedes_id`, `computed_by_kind = recompute` and the reason; old rows stay and remain readable through "show earlier values". A recompute never changes the definition version of the period. Proposed audit event `reporting.snapshot.recomputed` (three segments): it is NOT in the D21 list; flagged as an addition for the register, written with the KPI, site, period range, row count and reason. The nightly job writes no per-row audit (volume); its heartbeat and a count in the job log suffice.

**Disclosure (Addendum D3, RS1).** A snapshot never widens access. The service returns a tenant-wide row only to a caller who holds the KPI's source verb on ALL sites; otherwise it adds up the per-site rows of the sites the caller may see (numerator and denominator are additive, so the ratio is recomputed from the sums) and labels it "your sites". A cost-bearing KPI row is omitted (absent, never zero) without `work_orders.view_costs` at that site. The same rule serves tiles, trend, the API and the schedule job (RPT-05 owns the gate; this entry applies it to snapshots).

**Freshness.** A tile or table backed by snapshots shows computed_at; if the newest snapshot is older than the staleness limit (rule data, default 36 hours) it shows "Stale: last computed <time>" in text. No snapshot yet shows "Not computed yet" (never 0). The job status (last heartbeat) is visible to `reports.administer`.

**REUSE (confirmed paths):** `OrganizationJobs.RunCycleAsync` (`Hosting/OrganizationJobs.cs:31`), `IUnitOfWork.RunAsync`, `BusinessDate`, `RuleLookup` (as-of lookup of rule values by date, `Data/RuleLookup.cs`), the reminder claim and heartbeat patterns, `SiteDateMath`, `.ww-asof`. **NET-NEW (grounded: no snapshot store or point-in-time store found by snapshot, as_of, stock_valuation, MATERIALIZED VIEW):** the table, job, service, registry, the as-of label component, `reporting.v_*` read views from D6 where a KPI needs one (M071 in the addendum numbering).

**Audit and retention (D21, RS9).** Record type `kpi_snapshot` retained; superseded rows kept; no DELETE grant. As-of stock value exists only from snapshots (the average cost is overwritten in place; grounding_A 3.4): the first snapshot starts the history, nothing is back-filled and the screen says "History starts <date>".

## SME lens notes

AI persona lenses, not experts; no certification claims. Tags: [V] read, [SME], [INF], [U].
- Priya Nair [SME]: a cache is a tenancy risk; snapshots live in an isolated, RLS-forced table and join the isolation suite with negative controls [V grounding_B RPT-07].
- Anil Raman [SME]: he reads trends and wants to know when the number was computed and under which definition [INF].
- Raymond Guidry [SME]: a month with no closed work orders must say so, not show 100 percent; "as of" prevents arguing about a stale tile [V persona via grounding_B].
- Gwendolyn Hebert [SME]: an operational list that is a minute old is a wrong list; lists stay live [INF].
- The 36-hour staleness limit, the day and month grains, and "no back-fill" are orchestrator defaults to confirm [U].

## Acceptance

### RPT-07-AC1: Nightly job writes once, idempotently
- **Given** an organization with two sites and the overdue KPI computed, and yesterday closed in both site zones
- **When** `KpiSnapshotJob` runs, then runs again, then a second worker runs concurrently
- **Then** exactly one row exists per (KPI, version, site, day) plus one tenant roll-up row, each with numerator, denominator, value, computed_at and the version in force, and the second and concurrent runs write nothing

### RPT-07-AC2: As-of label on snapshot-backed cells
- **Given** a trend tile read at 2026-12-02 09:00 whose newest snapshot was computed at 2026-12-02 01:05
- **When** the user opens scr-kpi-library and a tile
- **Then** the tile shows "as of 2026-12-02 01:05" (site time zone, exact time in the title attribute), a live cell on the same page shows "Live", and a response from the API for the same KPI carries `asOf` and `evaluation: snapshot`

### RPT-07-AC3: Operational lists are live (regression)
- **Given** a work order list open and a new work order created a second ago
- **When** the list is read
- **Then** the new order is on it with no delay, the list and its export are not served from a snapshot, and no cache layer is introduced (a structural test finds no use of a memory or output cache in the Reporting module)

### RPT-07-AC4: Recompute with a reason keeps history
- **Given** a snapshot value 80.0000 for a closed day and corrected source data
- **When** an administrator recomputes that day with reason "Late closeout entered"
- **Then** a new row is inserted with the new value, `supersedes_id` pointing at the old row, the reason and `computed_by_kind` recompute, the old row is unchanged and readable under "earlier values", `reporting.snapshot.recomputed` is audited, and a recompute without a reason or by a user without reports.administer is refused (422 or 403)

### RPT-07-AC5: A new definition version never rewrites history
- **Given** snapshots written under version 1 and version 2 taking effect on 2026-12-01
- **When** periods before and after that date are read
- **Then** the earlier rows still carry version 1 and their values, no earlier row is recomputed by the version change, and the job writes later periods under version 2

### RPT-07-AC6: Site-limited caller sees only the sum of their sites (negative)
- **Given** a user who holds the source verb at Site A only, with snapshot rows for A (7 of 10), B (3 of 10) and the tenant (10 of 20)
- **When** the user reads the KPI
- **Then** the value is built from Site A rows only (7 of 10, labelled "your sites"), the tenant row and Site B rows are never returned, and a direct request for a Site B snapshot id answers 404

### RPT-07-AC7: Cost-bearing snapshots follow the cost gate (negative)
- **Given** a cost-per-asset snapshot and a user without work_orders.view_costs
- **When** the user and an API key read the KPI
- **Then** the value fields are absent (not zero) for both, the tile says "Not available for your role", and a user with view_costs at the site sees the value

### RPT-07-AC8: Isolation and job resilience
- **Given** organizations A and B, a failure injected into A's compute, and the isolation suite
- **When** the job runs
- **Then** B's snapshots are written, A's failure is logged as org id and error type only, a user of B cannot read A's rows (404, `NC1_`), cannot insert a copy (policy violation, `NC2_`), UPDATE changes 0 rows and DELETE is refused

### RPT-07-AC9: Empty and stale states
- **Given** a KPI with no snapshot yet, a site with no work orders in a closed month, and a newest snapshot 40 hours old
- **When** each is displayed
- **Then** they show "Not computed yet", "No data in this period" and "Stale: last computed <time>" respectively, never 0 or 100 percent, and the as-of label is present on each

## Out of scope here

The KPI compute code (R2 entries); the trend chart and targets (RPT-14); alert evaluation on snapshots (RPT-04); an in-memory cache with a TTL (the BR default of 15 minutes is not built: snapshots are the cache, see below).

## Open questions

- Spec-accuracy note: the requirement digest suggests a 15-minute cache keyed by org, site, role and version; Addendum D5 chose nightly snapshots plus live computation, which is stricter on isolation (no shared in-process cache). This entry follows D5. A heavy KPI that is too slow live and too coarse nightly is a decision for the Developer to raise.
- Whether the open month should also be snapshotted hourly for executive tiles (lean: no, live with a row cap).

## Test notes

unit: period boundary arithmetic per site zone, additive roll-up of numerator and denominator, staleness rule. integration: every AC; job idempotency with two concurrent scopes; per-org catch. structural: Isolation class names `kpi_snapshot` with `NC1_` and `NC2_`, no DELETE or UPDATE grant, no memory or output cache in the Reporting project, event names registered. frontend: as-of label on every snapshot-backed table and tile, 320 px layout.
