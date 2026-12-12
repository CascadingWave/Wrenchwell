---
id: RPT-01
title: "Standard report catalog"
module: "Reporting and KPIs (G) - Report catalog"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R3, commits ee20b36 (backend) and the R3b commit (K311-K322): built and verified red then green (unit, structural, R3 integration, vitest, E2E run6-r3 4/4 with 0 failed requests per page; affected chains run6-r1, run6-r2 and Run 5 green). Partial items as written in the change set section 6 and the register (no PDF: print view and CSV; report exports above the queue threshold answer 422 export_queue_required). Disposition: resolved, integration and E2E verified."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md:11 (RPT-01); cmms-phase-assignment.md:237; Runs/Run6/work/grounding_B.md section 3 RPT-01, section 5, section 6 gap 1"
parent: "RPT-01 (Module G). Round R3."
decisions: ["Addendum D10", "Addendum D3", "Addendum D2", "Addendum D6", "Addendum D13", "Addendum D14", "Addendum D15", "RS1", "RS5", "RS12"]
owner-overlap: "RPT-02 (builder reads the same datasets), RPT-05 (access), RPT-07 (as-of), RPT-08 (definitions), RPT-23 (export), RPT-15 and RPT-18 (compliance and data-quality reports), RPT-11 and RPT-12 (cost and inventory KPIs)"
screens: ["scr-rpt-catalog", "scr-rpt-viewer", "scr-rpt-saved"]
components: ["ReportDefinition catalog (code)", "ReportAccess gate", "ReportQueryBuilder", "report print template", "reporting.v_* read views", "CsvStreamWriter"]
---

# RPT-01 - Standard report catalog

## Requirement

Source text (G:11): a catalog of standard reports by area (work, PM, assets, parts, purchasing, cost, compliance, data quality), each documented. The Fiix figure of "over 100 templated reports" is a benchmark, not a target. The row gives no count; the default (grounding_B gap 1) is 2 to 4 reports per area. This entry fixes the first catalog at **34 working reports in 9 families plus 2 not-set-up stubs** (list below). Each report has a one-paragraph description and a definition link (RPT-08 for KPI-derived columns). A report page states its dataset, filters, time basis, exclusions with counts, and an as-of label.

**Catalog is code, not data (D10).** A typed `ReportDefinition`: code, title, family, dataset, columns (name, type, cost flag), filters (typed operators), default sort, source area and verb, export verb, print template. NET-NEW (Reporting module does not exist: not found by Reporting, Kpi, Dashboard in backend/src, grounding_A 1.1). REUSE (confirmed): `reporting` schema and security_invoker views (`M011_ReportingViews.sql`, `reporting.v_data_quality_open`); `pm_cycle` fact table; `CostOfOwnershipCalculator` (`Wrenchwell.Modules.Assets/CostOfOwnership.cs`); per-list column and filter patterns of the existing exports (`InventoryExports.cs`, `PurchasingExports.cs`, `WorkExports.cs`); `.ww-asof` (`frontend/src/styles/ww.css:312`). New read views for work order facts, downtime intervals, stock value and purchasing facts arrive with M071 (D6).

**Access (D3, RS1).** A catalog report is visible to a person holding `reports.view` AND the dataset's source-area verb at the site. Rows outside the caller's sites are absent (404 for a direct record link). Cost columns are OMITTED (absent, never zero) unless `work_orders.view_costs` at the site; purchasing prices only with purchasing.order or purchasing.approve at the site (K250). No pack or plan flag hides a report (RPT-06). Reports whose source is not set up (Safety-pack permit log, legal hold) are listed as "not set up" (PARTIAL by ruling, G:44 pattern), never blank or zero.

**Catalog (34 reports).** Cost columns are flagged **$** (omitted without the verb). Datasets use the read-model names from D6; all source columns are grounded in grounding_A section 3.

| Code | Title | Dataset | Columns (main) | Filters | Source area.verb | $ |
|---|---|---|---|---|---|---|
| WRK-01 | Open work orders | work_order | number, title, site, status, priority, type, due_date, age_days, assignee | site, status, priority, type, due range | work_orders.view | none |
| WRK-02 | Overdue work orders | work_order | number, site, due_date, days_overdue (site time zone, rule per RPT-13), priority | site, priority, days | work_orders.view | none |
| WRK-03 | Work orders completed in period | work_order + closeout | number, closed date, cycle_time_hours, closeout_level, reopen_count | site, date range, type | work_orders.view | none |
| WRK-04 | Backlog by priority and age | work_order (aggregate) | priority, age bucket, count, estimated_hours | site, status | work_orders.view | none |
| WRK-05 | Work requests by status and category | work_request | number, site, category, status, submitted_at, safety_flag, converted order | site, status, category, date | requests.view | none |
| WRK-06 | Planned versus reactive work | work_order | planned_work, broke_into_schedule, source, count, hours | site, period | work_orders.view | none |
| PM-01 | PM compliance cycles | pm_cycle | schedule, asset, due_local_date, completed_local_date, outcome, late_days, grace_days_applied, kpi_definition_version | site, outcome, date range, asset class | scheduling.view | none |
| PM-02 | PM due in next 30 days | pm_instance | schedule, asset, effective_due_local_date, open_order_count | site, days ahead | scheduling.view | none |
| PM-03 | PM exclusions | pm_cycle | cycle, skip_state, cancel_cause, consolidated, counted-excluded totals | site, period, cause | scheduling.view | none |
| PM-04 | PM overdue and hard-max breaches | pm_cycle | schedule, due, hard_max_local_date, hard_max_breached_at, regulated | site, regulated | scheduling.view | none |
| AST-01 | Asset register | asset | tag, name, class, site, location, status, criticality, install_date | site, class, status, criticality | assets.view | purchase_cost, replacement_value $ |
| AST-02 | Downtime by asset | asset_downtime (asset_status_event intervals) | asset, start, end, hours, source, work order | site, asset, date range | assets.view | none |
| AST-03 | Failures by mode and cause | work_order_asset | asset, mechanism, cause, failure_occurred_at, failure_time_unknown | site, class, date | work_orders.view | none |
| AST-04 | Bad actors (top assets) | asset_downtime + work_order | asset, failures, downtime_hours, order count; top N by choice | site, period, N | assets.view | total_cost $ (optional rank by cost) |
| AST-05 | Assets out of service now | asset | asset, since, work order, expected return | site, class | assets.view | none |
| INV-01 | Stock on hand by bin | stock_balance + part_cost | part, storeroom, bin, on_hand, reserved, available | storeroom, part, status | inventory.view | average_unit_cost, stock_value $ |
| INV-02 | Stock ledger | stock_transaction | recorded_at, kind, part, bin, quantity_base, reason, work order | part, storeroom, kind, date | inventory.view | unit_cost_usd $ |
| INV-03 | Parts below reorder point | part_storeroom_setting + stock | part, storeroom, on_hand, min, on order, suggested qty | storeroom, criticality | inventory.view | none |
| INV-04 | Slow movers | stock_transaction | part, last_issue_on, days_since, on_hand (N from settings, RPT-12) | storeroom, days | inventory.view | stock_value $ |
| INV-05 | Count variance | count_sheet_line | sheet, part, counted, variance, reason | storeroom, tier, date | inventory.view | variance_value $ |
| INV-06 | Negative-stock overrides | stock_transaction (negative_override) | recorded_at, part, balance_after, reason, user | storeroom, date | inventory.view | none |
| PUR-01 | Open purchase orders | purchase_order | number, vendor, state, expected_date, sent_at, lines open | site, vendor, state | purchasing.view | total_usd, line prices (purchasing.order or approve) $ |
| PUR-02 | Receipts and held lines | po_receipt_line | receipt, order, state, over_receipt, price_variance_pct, received_at | site, vendor, state, date | purchasing.view | variance value $ (purchasing.order or approve) |
| PUR-03 | Requisitions by state | requisition | number, state, submitted_at, approved_at, ordered_at | site, state | purchasing.view | total_usd $ |
| PUR-04 | Vendor lead time | purchase_order + po_receipt | vendor, order, sent_at, first receipt, days, on time | vendor, date | purchasing.view | none |
| CST-01 | Cost by work order | work_order (frozen) | number, labor_cost, parts_cost, other_cost, total_cost, incomplete_cost, cost_frozen_at | site, date, type | work_orders.view_costs | all cost columns $ |
| CST-02 | Cost per asset | work_order + asset | asset, orders, cost per category | site, class, period | work_orders.view_costs | all $ |
| CST-03 | Budget versus actual | report_budget + cost | site, period, category, budget, actual, variance | site, period | work_orders.view_costs | all $ |
| CST-04 | Downtime cost | asset_downtime + downtime_cost_rate | asset, hours, rate, cost | site, period | work_orders.view_costs | rate, cost $ |
| CMP-01 | Calibration due and overdue | calibration status per instrument | instrument, last, next due, status | site, status | inventory.view | none |
| CMP-02 | Regulated inspections due and overdue | inspection_instance | inspection, asset, due, state, regulated | site, state | scheduling.view | none |
| CMP-03 | Deadline clock breaches | work_order_clock | order, rule_type, deadline_status, breached_at, extension | site, status | work_orders.view | none |
| AUD-01 | Audit trail for a record | audit entries | time, actor, action, entity, old/new (redacted as today) | entity, actor, date | audit.view (all sites) | none |
| DQ-01 | Open data-quality items | reporting.v_data_quality_open | kind (9 kinds), record, site, age_days | site, kind | data_quality.view | none |

34 reports (count table rows: WRK 6, PM 4, AST 5, INV 6, PUR 4, CST 4, CMP 3, AUD 1, DQ 1). Permit log and legal-hold list (RPT-15) appear in the catalog as two "not set up" stubs (CMP-04, CMP-05, not counted in the 34) so the family is complete; they return the not-set-up notice only. Certificate and qualification expiry (RPT-15, qualifications.view) is delivered by RPT-15, not here. Schedules and the executive summary are R4.

Rules for every report: default sort stated; paging 100 rows, screen cap 2000 rows with "refine the filter" notice (a refused or capped list is said, never silent); a refresh button; filters saved per person through the existing saved-filter store (`frontend/src/app/shell/table/saved-filters.ts`). Time basis: dates in the SITE time zone; a multi-site rollup with different overdue rules is labelled "mixed rules" (RPT-09). Operational lists (WRK-01, WRK-02, INV-03, AST-05) are LIVE; heavy aggregates (WRK-04, AST-04, CST-03, PM-01 percentages) read snapshots and show "As of <time>" (RPT-07, D5).

Export: from the viewer through RPT-23 (reports.export plus the source export verb); the catalog page shows only reports the caller can run.

Events (ReportingEvents, D21): `reporting.report.saved`, `.shared`, `.retired` (for saved copies of a catalog report), `reporting.export.created`. Opening a report writes no audit row (reads are not audited, as today). Permissions: area `reports` view to open the catalog; source verb per row.

## SME lens notes

AI persona lenses, not experts; no certification claims. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: planners want 2 to 4 reports per area they can name and trust; WRK-02, PM-01 and WRK-06 are the ones they open weekly [INF].
- Gwendolyn Hebert [SME]: every inventory report ties to the ledger; INV-02 is the audit view and must show cost only with the verb [V grounding_A 4.2].
- Walter Fontaine [SME]: compliance reports are record-keeping aids, not compliance claims; "not set up" must read as not set up [V grounding_B RPT-15].
- Raymond Guidry [SME]: "what decision does this chart change?" The catalog holds lists and counts; charts live on dashboards (RPT-19/20) [V persona file].
- The list of 34 reports, their columns and defaults are orchestrator defaults, to confirm with a practitioner (RS12). Fiix 100+ is not a target [V G:11].

## Acceptance

### RPT-01-AC1: Catalog lists what the caller may run

- **Given** a Supervisor with reports.view, work_orders.view and scheduling.view at Site A, and no purchasing area
- **When** the person opens scr-rpt-catalog
- **Then** WRK, PM, AST (assets.view), DQ and CMP-03 reports show, PUR reports are absent (not greyed), each card shows title, family, one-paragraph description and a definition link, and the catalog holds 36 entries in code, 34 working and 2 stubs (structural count test)

### RPT-01-AC2: Rows follow site scope

- **Given** WRK-01 with 40 open orders at Site A and 25 at Site B, and a caller whose work_orders.view is limited to Site A
- **When** the caller runs WRK-01 with no filter and then with a Site B filter
- **Then** the first run returns 40 rows, the Site B filter returns 404 with the missing-record body, and a direct link to a Site B order from a row is 404

### RPT-01-AC3: Cost columns omitted without the verb

- **Given** INV-02 (stock ledger) and a caller with inventory.view but not work_orders.view_costs
- **When** the report is run and exported
- **Then** the unit_cost_usd column is absent from the screen, the CSV and the API (not zero, not blank), and a caller with the verb sees it; CST-01 is absent from that caller's catalog

### RPT-01-AC4: Purchasing prices use the purchasing rule

- **Given** PUR-01 and a user with purchasing.view and work_orders.view_costs but not purchasing.order or purchasing.approve
- **When** the user runs PUR-01
- **Then** total_usd and line prices are absent (K250), the state, vendor and expected_date columns show

### RPT-01-AC5: Empty result and as-of label

- **Given** WRK-03 for a month with no closed orders, and WRK-04 read from a snapshot computed at 02:10
- **When** each is run
- **Then** WRK-03 shows zero rows with "No work orders were completed in this period" and no chart, WRK-04 shows "As of <date> 02:10" in `.ww-asof`, and WRK-01 (live) shows no as-of label

### RPT-01-AC6: Not set up is stated

- **Given** a tenant with no permit log or legal-hold feature
- **When** CMP-04 and CMP-05 are opened
- **Then** each shows "Not set up" with the reason (Safety pack, Module K) and no zero or empty table

### RPT-01-AC7: Mixed rules label

- **Given** two sites where Site A counts overdue with 0 grace days and Site B with 2 grace days
- **When** WRK-02 is run for both sites
- **Then** the header reads "Mixed rules" with each site's rule one tap away, and the per-site counts use each site's own rule

### RPT-01-AC8: Tenant isolation and no tier gating (negative)

- **Given** a user of organization B and a tenant on any plan or pack
- **When** the user requests an organization A report by code, and when any report is requested on a tenant without a pack
- **Then** organization B gets the same answer as an unknown record (404), no report is hidden by a pack or plan flag, and a failing negative control exists in the isolation tests for the new views

### RPT-01-AC9: Sibling and regression

- **Given** the existing screens scr-pm-compliance and the data-quality list
- **When** the catalog is added
- **Then** both keep their routes and tables unchanged, the Run 5 CSV routes still answer (until migrated by CO-R6-6), and the initial bundle stays under its 600 kB budget because the catalog is a lazy route under the one `reports` parent

## Out of scope here

Pack reports (RPT-16, Pack phase), platform operator page (RPT-25, hosted), natural-language reporting (RPT-26, Later); scheduled delivery (RPT-03) and the executive summary (RPT-21), R4; KPI formulas (RPT-08 to RPT-12); a PDF engine (PARTIAL by ruling, print view only).

## Open questions

- Whether 34 reports is the right first set (lean: yes; a practitioner trims or adds, each addition is code plus a test).
- Whether AUD-01 should offer security events as a second audit report (lean: no; the Audit screens already own them).

## Test notes

unit: ReportDefinition validation (every column has a type and cost flag, every dataset has a source area and verb). structural: catalog count and codes unique, every report names a dataset in the allow-list, cost-flagged columns exist for each cost family, no literal threshold in rule-governed code. integration: every AC above, per-report golden column list for the caller with and without the cost verb, site 404, tenant 404 with failing negative control. frontend unit: catalog cards and the viewer header. e2e: open the catalog at desktop and 320 px, run WRK-01, export CSV.
