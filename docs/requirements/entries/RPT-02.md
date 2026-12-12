---
id: RPT-02
title: "Basic report builder"
module: "Reporting and KPIs (G) - Report builder"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R3, commits ee20b36 (backend) and the R3b commit (K311-K322): built and verified red then green (unit, structural, R3 integration, vitest, E2E run6-r3 4/4 with 0 failed requests per page; affected chains run6-r1, run6-r2 and Run 5 green). Partial items as written in the change set section 6 and the register (no PDF: print view and CSV; report exports above the queue threshold answer 422 export_queue_required). Disposition: resolved, integration and E2E verified."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md:12 (RPT-02); cmms-phase-assignment.md:238; Runs/Run6/work/grounding_B.md section 3 RPT-02; DR:86 (DG1)"
parent: "RPT-02 (Module G). Round R3."
decisions: ["Addendum D10", "Addendum D3", "Addendum D11", "Addendum D13", "Addendum D21", "Addendum D22", "RS1", "RS5"]
owner-overlap: "RPT-01 (the builder reads the catalog's datasets), RPT-05 (access), RPT-22 (a saved report is a dashboard tile), RPT-23 (export), RPT-26 (natural-language builder, Later, not built)"
screens: ["scr-rpt-builder", "scr-rpt-viewer", "scr-rpt-saved"]
components: ["ReportQueryBuilder", "ReportSpec validator", "saved_report (M070)", "ReportAccess gate", "SVG chart set (bar, line, table)"]
---

# RPT-02 - Basic report builder

## Requirement

Source text (G:12): choose a record type, fields, filters, grouping, chart; save; share by role or site; drill from any chart to the records. DG1 (DR:86): curated reports plus a basic builder; advanced and natural-language builders are later (RPT-26, not built here). The row names no record types or chart types; defaults (grounding_B): work orders, requests, assets, PM schedules, parts, stock transactions, purchase orders, downtime; chart types bar, line, table; no joins, no formulas.

**Builder model (D10).** A restricted composer over ALLOW-LISTED datasets and columns, which are exactly the datasets of the RPT-01 catalog (`work_order`, `work_request`, `asset`, `pm_cycle`, `asset_downtime`, `part` and `stock_transaction`, `purchase_order`, `requisition`, `po_receipt_line`; the allow-list is the catalog's, not a second list). The user chooses a dataset, columns (at most 20), filters (at most 10, typed operators), sort (at most 3 keys), ONE group-by column, and at most 5 aggregates (`count`, `sum`, `avg`, `min`, `max`; sum and avg only on numeric columns), and a chart (table, bar, line). Saved as `saved_report.spec` jsonb.

**No SQL from the client.** The request carries only identifiers from the catalog and typed values. `ReportQueryBuilder` is the one translator: each column name maps to a fixed SQL expression held in the catalog; each value is a bound parameter; the operator set is fixed by column type (text: eq, ne, in, contains, starts_with, is_null; number and money: eq, ne, lt, lte, gt, gte, between, is_null; date: eq, before, after, between, relative days; enum: eq, in; boolean: eq). `contains` escapes `%`, `_` and `\`. A body that carries a property named sql, query, expression, where or order_by is refused. Structural test: no string concatenation of client text into a query in the Reporting module; the builder has no `FromSqlRaw` call with client text.

**Validation errors (422, coded, field-level).** `unknown_dataset`; `unknown_column` (also answers for a COST column the caller may not see, so existence is not disclosed, RS); `operator_not_allowed` (names the column type); `value_invalid` (type mismatch, e.g. text in a date); `too_many_columns`, `too_many_filters`, `group_by_required` (aggregates without a group-by are allowed only as a single total row; a non-aggregated column with a group-by is refused); `aggregate_not_allowed`; `spec_forbidden_property`. A filter on a site the caller may not see answers 404 (as for any out-of-view record). All errors list every failing field, not only the first.

**Row cap and timeout (rule data, D10).** New rule set `reporting.builder` with `max_rows_screen` (default 2000), `max_rows_export` (reuses the 50 000 export cap of D13), and `statement_timeout_seconds` (default 15), all "orchestrator default, to confirm" (RS12). The screen result is counted first; above the screen cap the page says "Showing 2000 of N; narrow the filter or export" (never silently truncated). A query that exceeds the timeout is cancelled and answers 422 `report_timeout` with advice to narrow the filter; no partial result.

**Access (D3, RS1).** Builder needs `reports.create` (design and save) and `reports.view` (run); the data of every run is evaluated with the CALLER's source verb, site scope and cost rule: columns the caller may not see are not offered in the picker, are refused if posted, and are skipped when a saved report is run by a person without the verb (the report shows a notice naming the omitted column count, not the column). Aggregates over cost columns need the cost verb. Saved by one person and run by another: the runner's access applies, never the author's.

**Saved and shared (D11).** `saved_report` (owner, name 1 to 80 characters unique per owner ignoring case, dataset, spec, visibility private or shared with roles, `retired_at`). Sharing is by role (D11) with an optional site audience narrowing (the BR says "role or site", G:12; the site list only narrows who sees the report, it never widens data). Sharing never widens data: a viewer sees only what the viewer's own access allows; if nothing remains the viewer gets the notice "You do not have access to this report's data". No DELETE route: retire. A saved report is re-validated against the catalog at each run; a removed or renamed column makes the report "needs attention" with the error list instead of failing. Saved reports store a definition, never data. Events: `reporting.report.saved` (old and new spec hash and visibility), `reporting.report.shared` (role ids, sites), `reporting.report.retired`. Unlimited saved reports (RPT-06): no count cap.

**Drill (G:12).** Clicking a bar or point opens scr-rpt-viewer on the same dataset with the group value added as a filter (a normal validated spec, not a record id list); the table links each row to its record where the caller may open it.

**Charts.** Hand-written lazy SVG (D23): bar, line, and table. Pie is NOT built (PARTIAL against the BR default "pie/table": no pie in the D23 component set; listed in the spec-accuracy note). No chart library; the initial bundle stays within budget.

REUSE (confirmed): `ReportAccess` and the catalog from RPT-01 (net-new in this run); person saved filters pattern `frontend/src/app/shell/table/saved-filters.ts` (naming rules 1 to 60 characters, unique ignoring case, `PersonPreferences.cs:56,238-253`; the report name rule is the same shape); wizard-free single form screen. NET-NEW: `ReportQueryBuilder`, `saved_report` (M070, composite PK (org_id,id), FORCE RLS, no DELETE grant, row-version trigger, `SchemaCatalogExtras` entry, record type with `retire`), scr-rpt-builder, scr-rpt-saved, rule set `reporting.builder`.

## SME lens notes

AI persona lenses, not experts. Tags: [V] read, [SME], [INF], [U].

- Marcus Delacroix [SME]: planners ask "show me X grouped by Y"; one group-by and a few aggregates cover the weekly questions; joins would be a different product [INF].
- Priya Nair [SME]: the builder is the place a data leak or injection would start; the allow-list, bound parameters and the same-gate-for-everyone rule are the controls, and each has a negative test [V grounding_B RPT-05].
- Anil Raman [SME]: drill from a failure chart to the orders behind it is the point of the tool [V G:12].
- Raymond Guidry [SME]: a saved report with no definition link is a number nobody trusts; every KPI-derived column links its definition [V persona file].
- Caps and timeout values are orchestrator defaults, to confirm.

## Acceptance

### RPT-02-AC1: Build, run and save a grouped report

- **Given** a Planner with reports.create and work_orders.view at Site A, and 60 open orders there
- **When** the Planner picks dataset work_order, group by priority, aggregate count and sum of estimated_hours, filter status in (approved, scheduled), chart bar, runs it and saves it as "Open by priority"
- **Then** the result shows one row per priority with counts summing to the filtered orders, the as-of label reads live, the saved report stores a spec (no rows), and `reporting.report.saved` is audited with the name and spec hash

### RPT-02-AC2: No SQL text accepted (negative)

- **Given** a request body with a property `sql` set to `select * from app.app_user`, and another with a column named `status; drop table x`
- **When** each is posted to run
- **Then** the first answers 422 `spec_forbidden_property`, the second 422 `unknown_column`, nothing is executed, and a structural test proves no client text reaches a query string

### RPT-02-AC3: Validation errors name every field

- **Given** a spec with an unknown column, the operator `contains` on a date column, and 11 filters
- **When** it is validated
- **Then** the 422 lists `unknown_column`, `operator_not_allowed` and `too_many_filters` together with the failing field paths, and no partial result is returned

### RPT-02-AC4: Cost column without the verb

- **Given** dataset work_order with column total_cost (cost flag), and a caller without work_orders.view_costs
- **When** the caller posts a spec that selects total_cost, and when a saved report authored by an Administrator who has the verb is run by this caller
- **Then** the first answers 422 `unknown_column` (the same code as a nonexistent column), the picker never lists the column, the second runs without the column and shows "1 column omitted for your role", and no zero value appears

### RPT-02-AC5: Out-of-site filter and sharing never widens

- **Given** a report shared with the Supervisor role, authored by an Administrator with all sites, and a Supervisor limited to Site A
- **When** the Supervisor runs it, and when the Supervisor filters it to Site B
- **Then** the first run returns only Site A rows, the Site B filter answers 404, and a role with no access to the dataset sees the notice instead of data

### RPT-02-AC6: Row cap and timeout

- **Given** `max_rows_screen` 2000, a dataset result of 5 400 rows, and `statement_timeout_seconds` 15 with a query forced to take longer
- **When** each is run
- **Then** the first shows 2000 rows with "Showing 2000 of 5400; narrow the filter or export", the second is cancelled and answers 422 `report_timeout` with no partial rows, and the cap values come from rule data (changing the rule changes the result, no literal in the code)

### RPT-02-AC7: Retire, not delete

- **Given** a saved report with a dashboard tile pointing to it
- **When** the owner retires it, and when a DELETE is sent to its route
- **Then** the report is hidden from lists with `retired_at` set and `reporting.report.retired` audited, the tile shows "This report was retired", and the DELETE answers 405 with the record-specific refusal and a `security.delete_denied` event, because the collection `saved-reports` is added to the DeleteGuard allow-list (`backend/src/Wrenchwell.Api/Infrastructure/DeleteGuard.cs`, `Governed` table; a collection missing from it falls through to a bare unmapped-route answer)

### RPT-02-AC8: Saved report meets a changed catalog

- **Given** a saved report using a column later removed from the catalog
- **When** it is opened
- **Then** it shows "Needs attention" with the invalid column list and can be edited, it does not answer 500, and other saved reports are unaffected

### RPT-02-AC9: Isolation and permission (negative)

- **Given** a user of organization B, and a user holding reports.view but not reports.create
- **When** B requests an organization A saved report id, and the second user posts a new spec
- **Then** B receives 404, the second user receives 403, nothing is stored, and the isolation test for `saved_report` carries NC1_ and NC2_ methods with a failing negative control

### RPT-02-AC10: Sibling and regression

- **Given** the catalog report WRK-01 and the builder spec that reproduces it
- **When** both are run for the same caller
- **Then** the row sets are identical, the person's saved filters on the existing lists still load, and the existing Run 5 export routes are unchanged

## Out of scope here

Joins, formulas, calculated columns, pie charts, natural-language building (RPT-26, Later), an advanced builder (DG1), scheduling a saved report (RPT-03, R4).

## Open questions

- Screen cap 2000 and timeout 15 s (lean: keep; tune after the Developer measures the largest dataset).
- Whether a pie chart is needed (lean: no; D23 lists the three SVG components).

## Test notes

unit: spec validator per rule (column type to operator set), parameter binding, LIKE escaping. structural: no client text concatenated into SQL, allow-list equals the catalog, saved_report in the record-type registry with retire, no DELETE grant. integration: every AC above, injection probes (quotes, semicolons, comment markers, unicode), cost and site matrix, timeout using a slow test double, isolation class for saved_report. frontend unit: picker hides cost columns, error list rendering. e2e: build, save, run as another role, drill, at desktop and 320 px.
