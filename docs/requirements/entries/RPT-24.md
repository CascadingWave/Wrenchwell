---
id: RPT-24
title: "API and reporting views for Excel and BI (API Must; read-only views Should, installed mode only)"
module: "Reporting and KPIs (RPT) - BI access"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R4, commits 6baaf00 (backend) and the R4b commit (K323-K334): built and verified red then green (R4 integration, structural, vitest, E2E run6-r4 4/4 with 0 failed requests on 16 page checks; affected chains run6-r1/r2/r3 and Run 5 green). Partial items as written in the change set section 6 and the register (no PDF; webhook push disabled by design (RS6); BI views installed mode only and organization-wide (RS8); sandbox created by the operator only (RS7); people not imported (invitations manual)). Disposition: resolved, integration and E2E verified; owed manual check: the webhook create in a real browser (K334)."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md:49 (RPT-24); Runs/Run6/work/grounding_B.md section 3 RPT-24; grounding_A.md 1.2, 2.4, 4.3, 4.5; Addendum Run 6 D6, D16, D22, D27 (section 8), RS8"
parent: "RPT-24 (Module G). Round R4. API half Must (1a). Reporting views Should (1a-S), installed mode only. Hosted mode: views not offered, PARTIAL by ruling RS8. Connectors: later (L)."
decisions: ["D16", "D27", "D6", "D3", "D13", "D22", "RS1", "RS5", "RS8"]
owner-overlap: "PLT-29 (the versioned API and its OpenAPI document; this entry adds the report and KPI read endpoints), PLT-20 and PLT-22 (keys, audit), RPT-23 and PLT-31 (CSV), RPT-05 (one ReportAccess gate), PLT-10 (isolation suite), PLT-43 (operator boundary), PLT-40 (data dictionary)"
screens: ["scr-api-docs"]
components: ["ReportsApiEndpoints (api.MapReporting)", "ReportAccess", "CsvStreamWriter", "M071 reporting.bi_* views", "ww_reporting role", "reporting.current_bi_org()", "docs/runbooks/bi-readonly.md", "ServiceAccountService (REUSE)"]
---

# RPT-24 - API and reporting views for Excel and BI

## Requirement

Source text (Module G, controlling): "**The API gives licensees access for Excel or a BI tool (the Must):** the documented, versioned API (PLT-29, PLT-40) with scoped keys (PLT-20) that enforce the same tenant, site and role checks as the application; API key use is audited. **Direct read-only reporting views are a Should, in installed mode only, with row-level security per tenant and site** so a view can never show another tenant's or an unpermitted site's rows (PD7). BI connectors are later."

Two parts with two priorities. (A) API read endpoints for reports and KPIs: Must. (B) Read-only reporting views and the `ww_reporting` role: Should, installed mode only (D27). Reports for Excel are also met by the CSV export (RPT-23) and the API; no connector is built. **PARTIAL by ruling (RS8):** hosted mode does not offer the views at all; in installed mode the views are organization-wide and cannot enforce site scope (see the Spec-accuracy note); the requirement text "row-level security per tenant AND site" is therefore met for the tenant and NOT for the site in the views. Both limits are listed for Scott (Gate 5 package).

Screen: scr-api-docs (API reference page: version policy link (PLT-29), the report and KPI endpoints with sample Excel Power Query and curl lines, scopes, keys link, rate limits, and a "BI views" panel that says "Installed mode only. Ask your administrator" and shows the runbook path; no secrets). Route under the one lazy parent `reports` (child path a proposal). Permission: `reports.view` to read the page; creating keys stays at the existing service-account screens (`IdentityAccessEndpoints.cs:20-50`).

### Part A: API read endpoints (Must)

REUSE (confirmed paths): `/api/v1` group (`Api/Program.cs:37`), `ApiKeyMiddleware` with header `X-Api-Key` only and a key-like query parameter refused 400 (`Api/Infrastructure/Pipeline.cs:159-205`), `ServiceAccountService` (`Modules.Identity/ServiceAccounts.cs`: `MachineActions = [view, create, edit, export]` :43, `HumanOnlyAreas` :49, scopes limited to what the creator holds on ALL sites :70-81), per-organization and per-client limits (`RequestLimits.cs:26-53`), `PageRequest` (`SharedKernel/Paging.cs`), `.Requires(area, action)` markers and `EndpointMetadataTests.cs:15-24`. NET-NEW: `api.MapReporting()` (D1), the endpoints below, scopes `reports.view` and `reports.export` (the area `reports` is not human-only, D2), key-use audit rows tagged with the report (existing key audit, PLT-22).

Endpoints (read-only, GET only; no write verb on this surface):
- `GET /api/v1/reports` list of catalog reports the caller may read (code, title, dataset, columns, filters).
- `GET /api/v1/reports/{code}/rows?...` JSON page (`PageRequest`, row cap per page and a total cap from rule data); filters typed and validated against the catalog (D10); 422 for an unknown column or filter, 404 for an out-of-site filter.
- `GET /api/v1/reports/{code}/export.csv` streamed through `CsvStreamWriter` (cap before the first byte, 422 `export_too_large`, formula-neutral, UTF-8 BOM, one `reporting.export.created` event with filter and row count, D13); needs `reports.export`.
- `GET /api/v1/kpis` and `GET /api/v1/kpis/{code}/values?site&from&to` (snapshot values with `definition_version`, `computed_at` as the as-of label, target when one exists) and `GET /api/v1/kpis/{code}/definition` (the displayed formula text).

Access (D3, D16, RS1): every call evaluates the key's service account through the one `ReportAccess` gate: tenant scope, the source area's verb at the site, `reports.view`/`reports.export`. **An API key never holds `view_costs`** (not a machine verb, `ServiceAccounts.cs:43,62-64`): every cost column and every cost KPI value is ABSENT for keys, never zero, and `GET /kpis` marks a cost KPI `available: false, reason: "not available to API keys"`. A key's rows are limited to the sites the service account's grants cover. Rate limits stay per organization and client. The response carries the as-of time for cached analytics and no operator or cross-tenant field.

### Part B: Read-only reporting views and the `ww_reporting` role (Should, installed mode, D27)

M071 creates views `reporting.bi_*` over the D6 read models and a NOLOGIN role `ww_reporting` with SELECT on those views only. Views carry NO cost column (no unit price, line cost, total, stock value, labour, parts or other cost; a KPI snapshot view includes only KPI definitions flagged as needing no cost), NO personal-data column (no user id, name, email; no free text such as titles, notes, comments or descriptions), and NO audit column (`v_audit_chain_health` and all `audit.*` are not granted). Allowed: codes, status, ids of sites, assets, classes, dates and counts. Initial set: work-order facts, PM cycle facts, asset downtime intervals, stock quantities (no value), purchasing status (no price), data quality, non-cost KPI snapshots.

Installed procedure (`docs/runbooks/bi-readonly.md`, NET-NEW; docs/runbooks exists with README.md): an administrator with database access creates a LOGIN role that is a member of `ww_reporting`, one role per organization, and registers it to the organization with the shipped function `reporting.register_bi_login(role, org_id)` (owner-only). The runbook also states the drop and rotation steps, that the login can read ALL SITES of its one organization, and that nothing in the application audits a BI login's queries (the database log does; PARTIAL, listed).

**Spec-accuracy note (finding, deviation from D27 text).** D27 says an administrator runs `ALTER ROLE ... SET app.org_id`. Two facts on disk break that: (1) every tenant table's policy is `ww_tenant_isolation ... TO ww_app` only (for example `M065:112`, `M033:85`), so a security_invoker view read by `ww_reporting` returns ZERO rows (no policy applies, FORCE RLS) unless a policy for the new role exists; (2) a role default is only a default: any session can run `SET app.org_id = '<another org>'`, so one BI login could read another organization's rows on a shared database. Conservative design adopted here and tagged RS: add, for each base table a view reads, a `FOR SELECT TO ww_reporting` policy keyed to `reporting.current_bi_org()` (a STABLE SECURITY DEFINER function returning the organization registered to `current_user`, NULL when unregistered so the role fails closed), and column-level `GRANT SELECT (<non-cost, non-personal columns>)` on those base tables to `ww_reporting` so a cost or personal column cannot be read even by a direct query. Orchestrator to confirm or amend D27.

## SME lens notes

AI persona lenses, not experts; no certification claim. Tags: [V] [SME] [INF] [U].

- Priya Nair [SME]: the first question from a BI team is "can I point Excel at it"; a keyed CSV URL and a read-only role answer it, and each must fail closed [V Module G RPT-24].
- Priya Nair [SME]: a database login that can read one tenant's rows is a different trust level from the app; hosted mode never gets it [INF].
- Raymond Guidry [SME]: BI users want the KPI values with the definition and as-of beside them, not recomputed numbers; a second derivation in a BI tool is the trust risk [INF].
- Walter Fontaine [SME]: no audit, personal or cost columns in the views is the safe floor; anyone needing more uses the permissioned API [INF].
- Roles, tenant, export, cost disclosure: RS; the stricter option is taken (RS1, RS5, RS8).

## Acceptance

### RPT-24-AC1: Report rows through a scoped key

- **Given** a service account with scopes reports.view and work_orders.view at Site A, and report `wo-open-by-site`
- **When** a client calls `GET /api/v1/reports/wo-open-by-site/rows?page=1` with `X-Api-Key`
- **Then** 200 with Site A rows only, a page envelope, the report's as-of label where cached, and an audited key use; the same call with the key as a query parameter is refused 400 before anything is read

### RPT-24-AC2: Cost columns absent for keys (negative)

- **Given** the same key and a report with a cost column, and a human with view_costs
- **When** the key calls the rows and the CSV export
- **Then** the cost column is absent from both (not zero, not null), a cost KPI answers `available: false`, the human sees the cost column, and a request to create a key scope `work_orders.view_costs` is refused as before

### RPT-24-AC3: CSV for Excel, capped and audited

- **Given** a key with reports.export and a report over 50 001 rows, and one over 120 rows
- **When** each CSV is requested
- **Then** the first is 422 `export_too_large` before the first byte with nothing stored, the second streams with a UTF-8 BOM and neutralised cells (a title `=1+1` is written as `'=1+1`), and exactly one `reporting.export.created` event records the report, filter and row count for the second

### RPT-24-AC4: Scope, site and tenant isolation (negative)

- **Given** a key of organization B, a key with scope reports.view only calling the CSV export, and a Site A key asking for a Site B filter
- **When** each calls the endpoints of organization A
- **Then** B gets 404 or 401 with no data, the view-only key gets 403 on export, the Site A key gets 404 for the Site B filter, and the cross-org API test has a failing negative control

### RPT-24-AC5: KPI values carry version and as-of

- **Given** snapshot rows for PM compliance with definition versions 1 and 2
- **When** the key reads `/kpis/pm-compliance/values?site=A&from=2026-08&to=2026-10`
- **Then** each value carries its own `definition_version` and `computed_at`, the definition endpoint returns the formula text built from the saved parameters, and an unknown KPI code is 404

### RPT-24-AC6: BI views contain no cost, personal or audit columns

- **Given** the installed-mode database with M071 applied
- **When** the structural test lists every column of `reporting.bi_*` and of the base-table grants to `ww_reporting`
- **Then** none matches the cost list (unit price, line cost, total, amount, rate, value), the personal list (user, name, email, notes, title, comment) or `audit.*`, and a deliberately added `unit_cost_usd` column in a test copy fails the scan

### RPT-24-AC7: A BI login sees its own organization only (installed mode)

- **Given** login role L1 registered to organization A and login L2 registered to organization B on one database, plus a login L3 in `ww_reporting` that is not registered
- **When** each selects from `reporting.bi_work_orders`, and L1 runs `SET app.org_id = '<B>'` and selects again
- **Then** L1 sees only A's rows before and after the SET, L2 sees only B's, L3 sees zero rows (fail closed), and an isolation class with NC1_ (read) and NC2_ (write) methods fails against an unscoped copy

### RPT-24-AC8: The role is read-only and cannot reach base columns (negative)

- **Given** login L1 in `ww_reporting`
- **When** L1 runs INSERT, UPDATE or DELETE on a view, SELECT of `app.work_order.total_cost` or of `audit.audit_event`, and CREATE TABLE
- **Then** every statement fails with 42501, and no cost or audit data is returned

### RPT-24-AC9: Hosted mode offers no views (PARTIAL)

- **Given** an organization with deployment_mode hosted
- **When** an administrator opens scr-api-docs and the structural check lists members of `ww_reporting`
- **Then** the page states "Installed mode only", the runbook procedure is not offered, and a hosted database has no login member (a member found fails the ops check); the API half works in both modes

### RPT-24-AC10: Sibling regression, existing views and keys

- **Given** `reporting.v_data_quality_open`, `v_audit_chain_health` and the existing service-account screens
- **When** M071 and the reports API are added
- **Then** the three existing views still read as `ww_app` (security_invoker unchanged), existing keys keep working, and `ww_reporting` has no grant on `v_audit_chain_health`

## Out of scope here

BI connectors (later); site-scoped database logins (PARTIAL RS8, needs a decision to add a site list per login); write endpoints; PDF; per-key rate limits (grounding_A 2.4: not found by PerKey, per organization and client stay); an OAuth flow for BI tools.

## Open questions

- Whether to offer site-limited BI logins (a `reporting.bi_login_site` list) in a later run (lean: later, only on request).
- Whether stock quantities may be shown without value (lean: yes, as listed).

## Test notes

unit: filter validation, cost-column stripping for keys. structural: every `/api/v1/reports/*` route carries a Requires marker and GET only; BI view column scan (cost, personal, audit); `ww_reporting` has no grant outside `reporting.bi_*` and the listed base columns; no HttpClient added. integration: every AC above with a real second login role for AC7 and AC8 (installed-mode fixture), cross-org API negative control, export cap and audit. docs check: `docs/runbooks/bi-readonly.md` exists and names the register function.
