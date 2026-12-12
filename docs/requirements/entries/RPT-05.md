---
id: RPT-05
title: "Reports respect site and role permissions (reports area, one ReportAccess gate, cost omitted, API keys never see costs)"
module: "Reporting and KPIs (RPT) - access and disclosure"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R1 (1bb6b03, 113cd34) and R3 (ee20b36, R3b commit): the remaining ACs (dashboards, saved and shared reports, exports and their caps, as-of on dashboards) built and green. Disposition: resolved, integration and E2E verified."
progress: "Run 6 R1 built (commits 1bb6b03 and the R1b commit): R1 scope green; the acceptance items that depend on later rounds (dashboards, R2 calculators, exports) stay open and are listed in dev_status.md R1 section."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md RPT-05 (G:15), cmms-phase-assignment.md:241; Runs/Run6/work/grounding_B.md RPT-05; grounding_A.md sections 2.4, 4.1 to 4.5; Addendum Run 6 D2, D3, D16, D22, RS1"
parent: "RPT-05 (Module G; PLT-16 roles, PLT-43 operator boundary). Round R1. Every later report, dashboard, export, schedule and API entry depends on this gate."
decisions: ["Addendum D2", "Addendum D3", "Addendum D16", "Addendum D22", "Addendum D23", "RS1", "RS3", "RS5"]
owner-overlap: "RPT-06 (no tier gating, same area), RPT-01/02/19/22/23/03/24 (all use the gate), PLT-16 (permission model), PLT-20 (API keys), PLT-43 (operator boundary), PLT-10 (isolation suite), K250 (purchasing price rule), Run 5 cost rule (work_orders.view_costs)"
screens: ["scr-rpt-home"]
components: ["Areas.Reports and AreaActions (AccessContracts.cs)", "system-seed.json permission_areas, area_actions, sensitive_actions", "TenantProvisioning Definitions, AllAreas, UpgradeAreas", "frontend permission keys (reports.*)", "ReportAccess (one gate)", "ReportDataset (declares source area and verb)", "OperatorBoundaryTests (extended)"]
---

# RPT-05 - Reports respect site and role permissions

## Requirement

Source text (Module G, Must): reports respect site and role permissions; a hosted operator never sees tenant report data (PLT-43). Derived acceptance (grounding_B): a user without site access gets no rows, a cross-tenant read fails, cost fields are hidden, and the isolation suite covers report caches.

### 1. The `reports` permission area (Addendum D2)

New area `reports` with EXISTING verbs only (view, create, edit, approve, export, administer): NO verb CHECK widening, so no CHECK migration (`platform.permission` action check last widened in `M059_InventoryCore.sql:73-78`). It is added in all four places stated by `backend/tests/Wrenchwell.Tests.Structural/Run3RoundR1Tests.cs:14-16` and the frontend:
1. `Areas.Reports` constant and `AreaActions` entry in `Wrenchwell.Modules.Access.Contracts/AccessContracts.cs` (Areas at `:51-111`).
2. `Wrenchwell.Data/Seed/system-seed.json`: `permission_areas`, `area_actions`, and `sensitive_actions` (the existing list already contains export; add approve and administer of `reports` if the list is per area).
3. `Wrenchwell.Modules.Tenancy/TenantProvisioning.cs`: role `Definitions` grants and `AllAreas()` (Read-only/Auditor gets view on every area through `AllAreas()`, so its export is an explicit extra grant).
4. `TenantProvisioning.UpgradeAreas` so existing organizations receive the area through `TenantBaselineUpgrades` at Worker start.
5. Frontend permission keys (`needs('reports.view')` guards, `Session.can`), and the menu group `reports` (D23, the closed `MenuGroup.id` union widened deliberately; this entry owns only the permission side, menu amendment is a register entry).

Baseline grants (D2): Administrator all verbs; Supervisor/Approver view, create, export; Planner/Scheduler view, create; Read-only/Auditor view, export; Storeroom and Technician view; Requester none; Operator and Driver none (the Addendum does not list them: conservative, flagged). `reports.approve` approves KPI definition versions (RPT-08, RS); `reports.administer` edits role dashboards and drafts definitions.

Interpretation of "Storeroom and Technician view (own dashboard only)" with existing verbs only (RS, stricter): `reports.view` alone opens the person's role dashboard and shared dashboards; the report catalog, report viewer, builder and saved reports need `reports.view` PLUS `reports.create` or `reports.export`; the KPI library page is readable with `reports.view`. Spec-accuracy note: the Addendum does not say how "own dashboard only" is enforced; this is the narrowest reading that needs no new verb and is a candidate for Scott's confirmation.

### 2. Necessary, not sufficient (Addendum D2, D3, RS1)

`reports.*` is NECESSARY and never SUFFICIENT. Every dataset (typed `ReportDefinition` in the catalog, the builder's allow-listed datasets, every dashboard tile, every KPI) DECLARES its source area and verb, and a row appears only where the caller holds that source verb at that site. Declared sources (area.verb): work orders `work_orders.view`; requests `requests.view`; assets `assets.view`; PM cycles and inspections `scheduling.view`; clocks `clocks.view`; parts, stock, calibration, counts `inventory.view`; purchasing `purchasing.view`; audit `audit.view`; data quality `data_quality.view`; records and legal-hold lists `records.view`. Exports additionally need `reports.export` PLUS the source area's export (or view where the source has no export verb) at the site (RS5, conservative; owned by RPT-23, enforced by the same gate).

### 3. One gate: `ReportAccess` (Addendum D3, RS)

One service used by catalog reports, the builder, dashboards, exports, schedules and the API; no report query may touch a source table except through it (a structural test scans the Reporting project). It provides:
- SITE SCOPE from the source area (`SitesAsync`: null means every site, as in `Inventory/InventoryAccess.cs`, `ImportLookups.UsableSitesAsync`, `SiteSet.Intersect`), applied inside the query, never after.
- 404 (the missing-record body) for a record id outside the caller's sites or organization; 403 for a missing verb on a visible area.
- COST COLUMNS OMITTED, absent and never zero, unless `work_orders.view_costs` at the row's site (the single cost gate: per-site as in `Work/WorkExports.cs:30`; the org-wide `InventoryAccess.CanSeeCostsAsync` is NOT used in reports, stricter). Purchasing prices appear only with `purchasing.order` or `purchasing.approve` at the site (K250, `docs/requirements/run5-decision-register.md:140`). KPI tiles that need cost show "Not available for your role".
- Role dashboards never show a tile whose data the viewer may not see; a shared tile the viewer cannot read is replaced by a notice (D11), evaluated with the VIEWER's access, never the sharer's.
- Scheduled delivery evaluates the RECIPIENT explicitly (`IAccessEvaluator.ForUserAsync(userId)`, `AccessContracts.cs:223-227`) because system jobs bypass per-user access (`InventoryAccess.IsSystem`); the gate takes an explicit principal parameter so the job cannot forget (RPT-03 builds the job in R4; the gate contract is fixed here).

### 4. API keys never see costs (Addendum D16, RS)

A key holds scopes drawn from `ServiceAccountService.MachineActions = [view, create, edit, export]` (`Wrenchwell.Modules.Identity/ServiceAccounts.cs:43`). `view_costs` is a `work_orders` verb outside that list, so a key can never hold it (`AvailableScopesAsync`). That rule stands and is pinned by a test; for the reports API the gate treats a service-account principal as having NO cost verb whatever its creator holds. Reports scopes offered to keys: `reports.view` and `reports.export` only; `reports.create`, `reports.edit` (saved reports are human artifacts) are not offered; approve and administer are already outside `MachineActions`. A creator may grant only scopes they hold on ALL sites (D84, `ServiceAccounts.cs:70-81`).

### 5. Hosted operator boundary (PLT-43, RS)

Reporting lives strictly inside the tenant scope (`BeginTenantScopeAsync`, `app.org_id` row-level security). A hosted operator never reads tenant report data: no operator endpoint, service or auth file may name the Reporting module or `AppDbContext` (`Wrenchwell.Tests.Structural/OperatorBoundaryTests.cs:11-17` is extended to name the Reporting module and carries a failing control). Operator fleet KPIs (`features/operator/tenants.ts:528`) stay platform metrics only. Operator access to tenant data continues to be by support grant only and never through a report path.

### 6. Isolation (Addendum D22)

Every new reporting table (RPT-07, RPT-08, RPT-14 and later) joins an Isolation class with `NC1_` and `NC2_`, and a structural coverage test (Run 5 R4 pattern, `Run5RoundR4Tests.cs:203-210`) is added for the Run 6 tables. Reports, exports and the API get cross-org tests, each with a failing negative control (`stack-rules.md:46`).

**REUSE (confirmed paths):** `AccessContracts.cs` (Areas, AreaActions, `IAccessEvaluator`), `TenantProvisioning.cs` (`AllAreas`, `Definitions`, `UpgradeAreas`), `TenantBaselineUpgrades`, `system-seed.json`, `ServiceAccounts.cs` (MachineActions, HumanOnlyAreas), `OperatorBoundaryTests`, `.RequiresOperationId()` and the `Requires(Areas.X, Actions.Y)` endpoint filters, the Run 5 R4 isolation pattern. **NET-NEW (not found by `Areas.Report*`, `"reports"`):** the area, `ReportAccess`, `ReportDataset` declarations, the structural scan, screen scr-rpt-home permission wiring (the dashboard itself is RPT-19).

**Audit and retention (D21).** Permission changes use the existing role audit. Refused reads write no audit row (existing request log only); exports are audited by RPT-23 (`reporting.export.created`: filter, row count, cost flag, never rows).

## SME lens notes

AI persona lenses, not experts; no legal sign-off. Tags: [V] read, [SME], [INF], [U].
- Priya Nair [SME]: one gate, one failing negative control per path; a report that bypasses the gate is a Tier 1 finding [V grounding_B RPT-05 and persona boundary].
- Raymond Guidry [SME]: he sees multi-site roll-ups; a site manager must not see another site's cost through a roll-up [INF].
- Gwendolyn Hebert [SME]: storeroom staff see their own stock tiles, not the maintenance budget [INF].
- Walter Fontaine [SME]: auditors read and export; they do not edit definitions [INF].
- Baseline grants, the Operator/Driver none, and the "own dashboard only" reading are orchestrator defaults and RS rulings to confirm [U].

## Acceptance

### RPT-05-AC1: Area exists in all places, baseline grants
- **Given** a new tenant and an existing tenant upgraded by `TenantBaselineUpgrades`
- **When** the role catalogs and the structural four-places test are read
- **Then** `reports` appears in `Areas`/`AreaActions`, `system-seed.json`, `TenantProvisioning` (`AllAreas`, `Definitions`, `UpgradeAreas`) and the frontend keys; Administrator holds all verbs, Supervisor view/create/export, Planner view/create, Read-only/Auditor view/export, Storeroom and Technician view, Requester and Operator/Driver none, and no verb CHECK migration is needed

### RPT-05-AC2: Necessary, not sufficient
- **Given** a user with `reports.view`, `reports.create` and `reports.export` but no `work_orders.view`, and a user with `work_orders.view` but no `reports.view`
- **When** each opens the catalog, calls a work order report by code, and exports it
- **Then** the first sees no work order report in the catalog and gets 403 on a direct call and export, the second gets 403 on the reports routes, and nothing is stored or exported

### RPT-05-AC3: Site scope inside the query (negative)
- **Given** work orders at Site A (12) and Site B (8) and a user whose source verb is held at Site A only
- **When** the user runs the report, filters by Site B, and requests a Site B record id through a drill-down
- **Then** the report returns 12 rows, the Site B filter returns zero rows (not an error that reveals rows), the drill-down answers 404 with the missing-record body, and totals never include Site B

### RPT-05-AC4: Cost columns omitted per site
- **Given** a user with view_costs at Site A only and work orders with cost at both sites
- **When** the cost report, its CSV and its API response are read
- **Then** Site A rows carry cost values, Site B rows have the cost fields absent (not zero, not blank text), a KPI tile that needs cost for Site B says "Not available for your role", and a user without view_costs anywhere has no cost column at all

### RPT-05-AC5: Purchasing price rule (K250)
- **Given** a purchasing report and users with purchasing.view only, with purchasing.order at Site A, and with work_orders.view_costs only
- **When** each reads the report
- **Then** only the purchasing.order (or approve) user sees prices at Site A, the others see none, and holding view_costs does not reveal a purchase price

### RPT-05-AC6: API keys never see costs
- **Given** a service account created by an administrator who holds view_costs, with scopes reports.view and reports.export, and a request to add `reports.approve` or a `view_costs` scope
- **When** the key reads a cost report and exports it
- **Then** the cost fields are absent in both, the extra scopes are refused (422 with the existing stable scope-not-available code of `AvailableScopesAsync`), a key-like query parameter is still refused with 400 before anything else (`Pipeline.cs:159-205`), and the use is audited as API key use

### RPT-05-AC7: Hosted operator boundary
- **Given** the operator realm and the structural boundary test extended to the Reporting module
- **When** an operator-realm caller requests any `/api/v1/reports` route, and a scan runs over operator services, endpoints and auth files
- **Then** the request is refused (401 or 404, never data), no operator file names the Reporting module or `AppDbContext`, and the test's failing control (a planted violation) makes the scan fail as designed

### RPT-05-AC8: Cross-org negative with failing control
- **Given** organizations A and B each with saved reports, snapshots and a work order report
- **When** a user of B requests A's report, snapshot, dashboard and export ids and the cross-org tests with negative controls run
- **Then** every answer is 404 with the missing-record body, no row of A appears in any B response, and the negative control (RLS removed on a test copy) leaks as designed, proving the check can fail

### RPT-05-AC9: Dashboards evaluate the viewer, not the sharer
- **Given** a dashboard shared by a Supervisor with a cost tile and a backlog tile, opened by a Technician with reports.view only
- **When** the Technician opens it
- **Then** the backlog tile shows data within the Technician's own source scope, the cost tile is replaced by the notice "Not available for your role", and the Technician cannot open the catalog or builder (needs create or export)

### RPT-05-AC10: Roll-ups and empty sites
- **Given** a user with access to Sites A and B in different time zones and a third site with no data
- **When** a multi-site roll-up is read
- **Then** it sums only Sites A and B, the third site is absent or "No data in this period", and no figure includes a site outside the caller's scope

## Out of scope here

The reports themselves and their columns (RPT-01, RPT-02, R2 KPI sets), dashboards (RPT-19, RPT-22), export audit and caps (RPT-23), the schedule job (RPT-03), API endpoints (PLT-29, RPT-24). Accessibility work (rescinded).

## Open questions

- For Scott (RS1): confirm the "own dashboard only" reading, Operator/Driver none, and that cost in reports uses the per-site `work_orders.view_costs` gate rather than the org-wide inventory gate.
- Whether a Supervisor should hold `reports.administer` for their own site's role dashboard (lean: no, administrator only).

## Test notes

unit: gate site-set intersection, cost omission, price rule. structural: four places, every `ReportDataset` declares area and verb, no Reporting query bypasses `ReportAccess`, `OperatorBoundaryTests` names Reporting with a failing control, Isolation classes for the Run 6 tables. integration: every AC with negative controls; API key scope refusal. frontend: guards by key, catalog hidden without create or export, 320 px dashboard shell.
