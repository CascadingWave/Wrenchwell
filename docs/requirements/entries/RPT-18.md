---
id: RPT-18
title: "Data-quality dashboard and report"
module: "Reporting and KPIs (RPT) - Data quality"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R2, commits 2d5e314 and the R2b commit (K299-K310): built and verified red then green (R2 integration, vitest, E2E run6-r2 5/5 with 0 failed requests per page). Partial items stay as the change set section 6 states (Not set up tiles and reports for unbuilt sources). Disposition: resolved, integration and E2E verified."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md:38 (RPT-18); cmms-phase-assignment.md:254; Runs/Run6/work/grounding_B.md section 3 RPT-18; grounding_A.md section 2.1 (data quality); Architecture Addendum Run 6 D5, D6, D15, D22, D23"
parent: "RPT-18 (Module G). Round R2. Surfaces the existing Run 2 data-quality items; depends on RPT-07 (as-of), RPT-05 (access), RPT-08 and the snapshot job (R1)."
decisions: ["Addendum D3", "Addendum D5", "Addendum D6", "Addendum D15", "Addendum D23", "RS1"]
owner-overlap: "AST-06, AST-07, AST-18 (the items), RPT-10 (the failure-code and failure-time counts reuse its exclusion predicates), RPT-09, WOM-46 (placeholder guardrails, slice '-', not built), RPT-19 and RPT-20 (tiles), RPT-23 (export)"
screens: ["scr-rpt-dq", "scr-rpt-viewer", "scr-rpt-home"]
components: ["DataQualityDashboard (counts by kind, site, age; trend)", "KPI codes dq_open_count (snapshot) and live counts dq_breakdown_no_code, dq_breakdown_no_time", "reporting.v_data_quality_open (EXISTS, M011)", "reporting.v_data_quality_facts (M071, adds site and age columns)", "DataQualityReport (catalog report, CSV)"]
---

# RPT-18 - Data-quality dashboard and report

## Requirement

Source text (G:38, Must): closed work orders with placeholder notes; unplanned jobs with no failure code; catch-all assets; duplicate-asset warnings; missing times; parts not issued; percent of closed work orders meeting their level's required fields (adoption measure). Limited to computable fields; placeholder text does not count as complete, matched against an admin-editable placeholder list. It depends on WOM-46 (Should, slice "-") and AST-07; where a source is missing, the measure says so rather than reporting full marks. Addendum D15 (size S): surface the EXISTING `reporting.v_data_quality_open` and the existing kinds as a dashboard (counts by kind, site and age, trend from snapshots) plus the report, with links to the fixing screens; NO new data-quality kinds.

**REUSE (confirmed on disk).** Table `app.data_quality_item` (kind, subject_type, subject_id, detected_at, detected_by_kind, detail jsonb, status open | acknowledged | resolved, status_reason, resolved_at); view `reporting.v_data_quality_open` (M011, `security_invoker`, status = open only: columns org_id, id, kind, subject_type, subject_id, detected_at, detected_by_kind, detail, status); `DataQualityService` (`backend/src/Wrenchwell.Modules.Assets/DataQuality.cs:68`, list, acknowledge, resolve); API `GET /data-quality` (`Api/Endpoints/AssetEndpoints.cs:85-90`, area `data_quality` view, edit); screen `/assets/data-quality` (`frontend/src/app/features/assets/assets.routes.ts:20`, guard `data_quality.view`). The dashboard is READ-ONLY; acknowledge and resolve stay on the existing screen with `data_quality.edit`. NET-NEW: dashboard, catalog report, view `reporting.v_data_quality_facts` (site and age columns), the snapshot KPI `dq_open_count`.

**Kinds.** The database CHECK (`data_quality_item_kind_check`, re-added by M051) allows ten kinds: duplicate_serial, similar_name, catch_all_asset, tag_reuse, missing_field, import_warning, meter_decrease, naming_convention, date_order, meter_outlier. `DataQualityKinds.All` (`DataQuality.cs:25`) lists nine and omits meter_outlier (the writer constant is `Run4Inspections.cs:245`; `DataQualityKinds.All` has no other reader found by search). The dashboard takes the kinds from the data and the CHECK, labels the known ones in plain words and shows an unknown future kind by its code, so no item is dropped.

**Dashboard (scr-rpt-dq).** Tiles and tables: open items by kind; by site; by age bucket (0-7, 8-30, 31-90, 91+ days; edges are version parameters of KPI `dq_open_count`); acknowledged count shown separately ("acknowledged, not fixed"); trend of open items per kind and site from nightly snapshots (D5, `KpiSnapshotJob`, default 12 periods) with the as-of label; each count links to the existing list filtered by kind (`GET /data-quality?kind=`) and each row to its subject (asset detail). Counts and lists are LIVE (operational lists are never cached, D5); only the trend is a snapshot and is labelled "as of <computed_at>".
- Site and age use the time zone of the SITE: an item's site is its subject asset's site (asset location to site); age = site-local date today minus the site-local date of `detected_at`.
- Access (D3, RS1, stricter-wins): `reports.view` AND `data_quality.view`, with the SAME scope as the service: items whose subject asset is inside the caller's `assets.view` sites; items with a non-asset subject only for a caller with assets.view on every site (`DataQuality.cs:122-130`). Items outside scope are absent from counts and lists, and an item id outside scope answers 404.
- Detail JSON is NOT shown in the report or CSV (it can hold tags and ids); only kind, subject label, site, detected-at, age, detected-by kind and status.

**Computable measures that need no new kind.** Two live counts reuse RPT-10 predicates (no stored item, no new kind): `dq_breakdown_no_code` = closed or completed orders with `planned_work` false and no non-removed `work_order_asset` line carrying `observed_failure_id`, `mechanism_id` or `cause_id`; `dq_breakdown_no_time` = breakdown orders whose lines have `failure_time_unknown` true or no `failure_occurred_at`. Source verb: `work_orders.view` at the site; both count `kpi_excluded` orders separately ("excluded, counted"). A closed order is never changed by this report.

**PARTIAL by D15 (not built).** Closed orders with placeholder notes, the placeholder list, "parts not issued" and the percent of closed orders meeting required fields are NOT built: they would need a new kind or the WOM-46 guardrails (not found by "placeholder_list", "PlaceholderText" or "placeholder note" in `backend/src`). The tiles read "Not set up: needs placeholder guardrails (WOM-46)" instead of a blank or 0, as G:38 requires ("the measure says so rather than reporting full marks").

**Report and export.** Catalog report "Open data-quality items" (RPT-01) with the columns above; CSV through `CsvStreamWriter` (D13): needs `reports.export` AND `data_quality.view` plus the site scope (the area has no export verb, so view is the source verb, conservative, RS), neutralised, capped before the first byte, one `reporting.export.created` with filter and row count and no rows.

## SME lens notes

AI persona lenses, not experts; no certification claims. Tags: [V] read, [SME], [INF], [U].
- Anil Raman [SME]: can a reliability engineer trust the bad-actor list? Missing failure codes and failure times are the first reason it is wrong, so those two counts sit on this page [V persona file].
- Marcus Delacroix [SME]: a measure that cannot be computed must say "Not set up", not show full marks [V G:38].
- Raymond Guidry [SME]: no 30-tile page; counts by kind, site and age with a trend, each one tap from the fixing list [V grounding_B].
- Acknowledged is not fixed; the dashboard keeps acknowledged items visible as their own count [INF].
- The age buckets and the choice to hide detail JSON are orchestrator defaults, to confirm. Roles and disclosure: RS.

## Acceptance

### RPT-18-AC1: Counts by kind, site and age in the site zone
- **Given** Site A (America/Chicago, today 2026-11-09) with open items: duplicate_serial detected 2026-11-08 03:00 UTC (site-local 2026-11-07 21:00), 10 and 45 days old; catch_all_asset 5 and 100 days old; meter_outlier 1 day old; Site B with 4 open missing_field items; 2 acknowledged items at Site A
- **When** a user with reports.view, data_quality.view and assets.view at Site A reads the dashboard
- **Then** by kind: duplicate_serial 3, catch_all_asset 2, meter_outlier 1; by age: 0-7: 3, 8-30: 1, 31-90: 1, 91+: 1 (the 03:00 UTC item is 2 days old, not 1); acknowledged 2 shown separately; Site B items are absent; the counts carry no as-of label (live) and the trend carries one

### RPT-18-AC2: Trend from snapshots, labelled as of
- **Given** nightly snapshots of open counts for Site A of 5, 6 and 7 on three days and one item resolved today
- **When** the dashboard is read
- **Then** the live tile shows 6 open, the trend line shows 5, 6, 7 labelled "as of <computed_at of the last snapshot>", the difference is explained by the labels, and a site with only one snapshot shows "Trend starts <date>" instead of a line

### RPT-18-AC3: Empty, not set up and unknown kind
- **Given** a site with no open items, a placeholder-notes tile, and an item with a kind code not in the label table
- **When** the dashboard is read
- **Then** the empty site reads "No open data-quality items" (not "Not set up", not 0 percent); the placeholder, parts-not-issued and required-fields tiles read "Not set up: needs placeholder guardrails (WOM-46)"; the unknown kind appears under its raw code and is counted in the totals

### RPT-18-AC4: Failure-code and failure-time counts reuse RPT-10 predicates
- **Given** Site A with 5 closed unplanned orders: 2 with no failure code on any line, 1 with failure_time_unknown, 1 with a code and a time, 1 with kpi_excluded true and no code
- **When** `dq_breakdown_no_code` and `dq_breakdown_no_time` are read
- **Then** no-code is 2 with "excluded: 1 flagged kpi_excluded", no-time is 1; the same 1 order is excluded from MTBF and MTTR with the same reason, and the counts open a drill list of the orders (no order is modified)

### RPT-18-AC5: Scope follows the service (negative)
- **Given** a user with data_quality.view and assets.view at Site A only, a user with reports.view but no data_quality.view, and an item with a non-asset subject
- **When** each reads the dashboard and the first requests a Site B item id
- **Then** the first sees Site A items only and no non-asset items (those need all sites), gets 404 for the Site B item; the second sees no data-quality tile (absent); neither sees 0 in place of a hidden value

### RPT-18-AC6: Tenant isolation (negative)
- **Given** a user of organization B and organization A's snapshot and item ids
- **When** B reads the dashboard, the snapshot and the item
- **Then** B sees only organization B items, gets 404 for A's ids, nothing is stored; the view stays `security_invoker` so RLS applies, with an isolation test and a failing negative control

### RPT-18-AC7: Report and CSV export
- **Given** a user with reports.export and data_quality.view at Site A, and a second user with reports.export but no data_quality.view
- **When** both export "Open data-quality items", and a third request would exceed the row cap
- **Then** the first receives a UTF-8 BOM, formula-neutral CSV of Site A items without the detail column and one `reporting.export.created` records the filter and row count and no rows; the second gets 403; the oversize request answers 422 `export_too_large` before the first byte

### RPT-18-AC8: Sibling regression, the existing list and actions are unchanged
- **Given** the existing `/assets/data-quality` screen and `GET /data-quality`
- **When** the dashboard ships and a user acknowledges and resolves items there
- **Then** the list, filters and `data_quality.edit` actions behave as before, an acknowledged item leaves the open count and enters the acknowledged count live, a resolved item leaves both, and the dashboard performs no write

## Spec-accuracy notes
- D15 says nine kinds; the database CHECK allows ten (meter_outlier, M051) and `DataQualityKinds.All` omits it. Recommend the Developer add the constant to `All` in the same change (compile-only) and a structural test that the code list equals the CHECK list.
- G:38 items "closed work orders with placeholder notes", "parts not issued" and "percent meeting required fields" cannot be built under D15 (no new kinds) and WOM-46 is unbuilt: PARTIAL, shown as "Not set up".
- `reporting.v_data_quality_open` has no site column; a site must be derived from the subject asset, and non-asset subjects have no site (visible only org-wide), consistent with the service.

## Out of scope here
New data-quality kinds; automatic fixing; placeholder list administration (WOM-46); AI-suggested share (AIF-12, 1.1); PDF.

## Test notes
unit: age buckets in site zone, label fallback. integration: every AC, scope equals the service scope, snapshot idempotency, export cap and audit, tenant. structural: code kinds equal CHECK kinds, view `security_invoker`, no detail column in the export. e2e: dashboard links to the existing list.
