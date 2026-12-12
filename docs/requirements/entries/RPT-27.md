---
id: RPT-27
title: "Budgets (per site, period and category) and budget vs actual"
module: "Reporting and KPIs (RPT) - KPI sets"
priority: Should
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R2, commits 2d5e314 and the R2b commit (K299-K310): built and verified red then green (R2 integration, vitest, E2E run6-r2 5/5 with 0 failed requests per page). Partial items stay as the change set section 6 states (Not set up tiles and reports for unbuilt sources). Disposition: resolved, integration and E2E verified."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md:52 (RPT-27); cmms-phase-assignment.md:263; Runs/Run6/work/grounding_B.md section 3 RPT-27 and section 8; Architecture Addendum Run 6 D2, D3, D7, D18, D21, D22 (section 3 R4 Report budget)"
parent: "RPT-27 (Module G). Round R2. Feeds RPT-11 (budget vs actual) and RPT-20 and RPT-19 (cost vs budget tile). Depends on RPT-05, RPT-08."
decisions: ["Addendum D2", "Addendum D3", "Addendum D7", "Addendum D18", "Addendum D21", "Addendum D22", "RS1", "RS9", "RS12"]
owner-overlap: "RPT-11 (actual cost), RPT-14 (targets are separate: a target is a KPI value goal, a budget is money), RPT-20 and RPT-19 (tile), PLT-31 (budget CSV import template), RPT-23 (export)"
screens: ["scr-rpt-budgets", "scr-rpt-viewer", "scr-rpt-ops-leader", "scr-imp-catalog"]
components: ["ReportBudget entity and table (M069)", "BudgetService (reports.administer to enter)", "BudgetVsActual (KPI code cost_budget_variance, [RuleGoverned])", "BudgetImportTemplate (target_kind widened, D18)"]
---

# RPT-27 - Budgets

## Requirement

Source text (G:52, Should): budgets per site, period and category (optionally per asset class) entered by the customer; budget vs actual (RPT-11). Sources: panel review 1, SME Raymond Guidry. No numbers or category list in the row. Addendum D7: `report_budget` per site and period, entered by an administrator, NEVER imported from a GL (no GL posting exists). USD only. A site with no budget shows "not set up" (Raymond's edge case).

**Data (NET-NEW, M069 per addendum section 4; table `app.report_budget`; Run 6 table, tenant-owned).** Columns (proposed, the Developer fixes names): org_id, id (UUIDv7, composite PK), site_id, period_start (date, the first day of a site-local month), category (labor | parts | other), asset_class_id (nullable; a class-level line is optional), amount_usd numeric(14,2) CHECK >= 0, note, retired_at, retired_by, retire_reason, created/updated audit columns, row_version. Unique among live rows on (org_id, site_id, period_start, category, asset_class_id with null treated as a value). Pattern from D22: FORCE RLS with `ww_tenant_isolation`, grants without DELETE (retire only), row-version trigger, `SchemaCatalogExtras` entry, data dictionary regenerated, `migrations.lock.json` hash, record type registered as retained (the D21 list omits `report_budget`; see Spec-accuracy notes), an Isolation class with NC1_ and NC2_ methods. Categories match the RPT-11 cost split (labor, parts, other); "total" is derived, never stored.

**Permissions (D2, D3, RS1, conservative).** Enter, edit and retire: `reports.administer` at the site AND `work_orders.view_costs` at the site (a budget is cost data); read and compare: `reports.view` AND `work_orders.view_costs` at the site. Without the cost verb the budget lines and the variance tile are absent ("Not available for your role"), never 0; API keys never see budgets (no `view_costs`, D16); a recipient of a scheduled report gets budget columns only if that recipient holds the verb (D12). Out-of-site rows: 404.

**Budget vs actual (KPI `cost_budget_variance`, unit USD and percent, direction down, grain site x month x category).** Actual = RPT-11 `cost_by_category` for the same site-local month (frozen order costs by `cost_frozen_at`; orders with `kpi_excluded` excluded and counted; parts null is "not available", never 0). Variance = actual minus budget (positive = over budget); variance percent = variance / budget, shown to 1 decimal, "Not available (zero budget)" when the budget is 0.00. The total line = sum of the categories that have a budget; an actual category with no budget line is shown as "no budget" and kept out of the total variance (counted). Parts actual that is partial (orders with parts not available) makes the parts and total variance lines say "partial: parts not available for N orders"; the variance is still computed on the known actuals and is NEVER computed by treating the null as 0 silently. Annual roll-up = sum of the twelve monthly lines of the calendar year; if only m of 12 months have a budget the roll-up says "budget covers m of 12 months" instead of a silent partial sum. Version 1 of the KPI is a RPT-08 library entry; a stored snapshot keeps the budget values and version at computation (a later budget edit does not restate it; the live card shows "budget changed on <date>").

**Audit.** Every create, change and retire writes one three-segment event with old and new value and a reason on change and retire. D21's ReportingEvents list has no budget events; this entry proposes `reporting.budget.set` and `reporting.budget.retired` (added to the registry and its structural test; flagged below). Budget CSV import/export: a template for the import framework (`target_kind` CHECK widened in M069, D18) with dry run; export through `CsvStreamWriter` (D13) with `reports.export` plus the source verb, one `reporting.export.created`.

**UI.** `scr-rpt-budgets`: a grid by site, month and category with inline entry, a "copy previous month" convenience (client side, saved by the same API), variance view with the as-of label and the definition link. Phone layout at 320 px for the read view.

## SME lens notes

AI persona lenses, not experts; no certification claims. Tags: [V] read, [SME], [INF], [U].
- Raymond Guidry [SME]: edge cases are a site with no budget ("not set up", not a zero), a budget of zero, a partial year; no number without its definition one tap away [V persona file, grounding_B section 2].
- Raymond [SME]: budget vs actual is the one cost view a leader will read; if parts are unavailable for some orders the card must say so rather than flatter the variance [INF].
- Marcus Delacroix [SME]: the budget period follows the site calendar month, not UTC, so late-night closes land in the right month [INF].
- Fiscal year equals the calendar year in version 1; categories, month grain and the equal treatment of classes are orchestrator defaults, to confirm [SME].
- Roles, cost disclosure and retention: RS; budgets are retained, retire only.

## Acceptance

### RPT-27-AC1: Enter a budget (permission and audit)
- **Given** an Administrator with reports.administer and work_orders.view_costs at Site A (America/Chicago)
- **When** they enter March 2026 labor 10000.00, parts 4000.00, other 1000.00
- **Then** three live `app.report_budget` rows exist with period_start 2026-03-01, `reporting.budget.set` is audited for each with the new values and no old value, the rows show created_by, and a Supervisor with only reports.view, create and export gets 403 on the same request and nothing is stored

### RPT-27-AC2: Budget vs actual with partial parts
- **Given** the March budgets above and Site A actuals from frozen orders: labor 9400.00, parts 4600.00 known on 16 of 18 orders (2 orders not available), other 700.00
- **When** a user with reports.view and view_costs reads the variance
- **Then** labor variance -600.00 (-6.0 percent), parts +600.00 (+15.0 percent) labelled "partial: parts not available for 2 orders", other -300.00 (-30.0 percent), total budget 15000.00, total actual 14700.00 labelled partial, total variance -300.00 (-2.0 percent); the definition link, Version 1 and the as-of label show

### RPT-27-AC3: No budget is "not set up"; zero budget is a value
- **Given** Site B with no budget rows for March, and Site A with parts budget 0.00 and a parts actual of 120.00
- **When** each is read
- **Then** Site B shows "Not set up" (not 0.00, not a variance), Site A shows the parts variance +120.00 with "Not available (zero budget)" as the percent, and an actual category with no budget line is labelled "no budget" and excluded from the total variance with a count

### RPT-27-AC4: Edit and retire with reasons
- **Given** a live labor budget 10000.00
- **When** an administrator changes it to 10500.00 with a reason, and later retires another line with a reason
- **Then** `reporting.budget.set` records old 10000.00 and new 10500.00 and the reason, the row version increments, a stale row version is refused with 412, retiring sets retired_at and keeps the row, no DELETE route is mapped (`Api/Infrastructure/DeleteGuard.cs`), and a missing reason is refused with 422

### RPT-27-AC5: Duplicate and invalid input (negative)
- **Given** an existing live row for Site A, March 2026, labor, no class
- **When** another administrator enters the same key, a negative amount, an amount with three decimals, or a period_start that is not the first of a month
- **Then** the duplicate answers 409, the negative amount 422, the three-decimal amount 422 (USD cents only), the bad period 422, nothing is stored, and a second row for a different asset class is accepted

### RPT-27-AC6: Annual roll-up never hides missing months
- **Given** budgets entered for 10 of the 12 months of 2026 at Site A
- **When** the annual view is read
- **Then** it shows the sum of the 10 months labelled "budget covers 10 of 12 months" and the actual for all 12; it never presents the 10-month sum as the annual budget silently

### RPT-27-AC7: Site, tenant and key scope (negative)
- **Given** an administrator with reports.administer at Site A only, a user of organization B, and a service-account key with reports.view
- **When** the first enters a Site B budget, B requests Site A's budget ids, and the key reads budgets
- **Then** the first gets 404 (out-of-view site), B gets 404 with the missing-record body, the key gets no budget or variance (absent, not zero); the isolation class names `report_budget` with NC1_ and NC2_ and a failing negative control

### RPT-27-AC8: Budget in a different month by site zone
- **Given** an order whose cost was frozen at 2026-04-01 03:30 UTC (2026-03-31 22:30 CDT at Site A)
- **When** the March variance is computed
- **Then** its cost counts in March actuals, not April, because attribution uses the site-local date; a later budget edit does not change a stored March snapshot

### RPT-27-AC9: CSV import and export sibling
- **Given** a CSV of budget rows with one invalid row, and an export request by a user with reports.export plus view_costs
- **When** the import dry run and the export run
- **Then** the dry run reports the invalid row and commits none; the commit writes audited rows; the export is formula-neutral, omits budget amounts when the caller lacks view_costs (absent column), is capped before the first byte, and writes one `reporting.export.created` with the row count and no rows; existing imports of parts, vendors and the like are unaffected

## Spec-accuracy notes
- D21's `ReportingEvents` list and retention list name no budget event or record type; this entry proposes `reporting.budget.set`, `reporting.budget.retired` and `report_budget` as retained (retire only). Needs an addendum amendment before build.
- D7 says "entered by an administrator": mapped to `reports.administer` (the area's top verb) plus `view_costs`; the baseline gives only Administrator `reports.administer` (D2).
- Class-level budget lines use the same equal-split allocation as cost per asset (RPT-11); if the practitioner rejects that, class lines are dropped and only site lines remain.

## Out of scope here
GL import or posting; multi-currency; forecast and approval workflow for budgets; fiscal calendars other than the calendar year; PDF.

## Test notes
unit: variance and percent rounding, zero budget, partial roll-up, allocation. integration: every AC, 412 stale version, 409 duplicate, import dry run, export audit, site/tenant/key. structural: new table in the schema extras, no DELETE grant, event registry includes the budget events, Isolation class coverage.
