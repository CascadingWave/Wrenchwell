import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import {
  API, ACCESS_ADMIN, ACCESS_SUPERVISOR, ACCESS_TECH, ACCESS_URL, ADMIN_PERMS, Access, Blank, Opened, SITE, SITE2, SUPERVISOR_PERMS, TECH_PERMS, pump, settle, signInAs, text,
} from './reports-spec-kit';

/**
 * Test-only support of the Run 6 R3b reporting specs (QA; imported by *.spec.ts files only, never by a component; extends reports-spec-kit.ts
 * and reports-spec-kit-r2.ts). Fixtures follow the BUILT shapes, which win over the contract (backend Wrenchwell.Modules.Reporting.Contracts/
 * ReportingR3CatalogContracts.cs, ReportingR3DashContracts.cs, ReportingR2Contracts.cs ReportRunResult; routes Api/Endpoints/
 * ReportingEndpointsR3Catalog.cs and ReportingEndpointsR3Dash.cs; camelCase JSON) and the entries' numbers (RPT-01, 02, 19, 22, 20, 04, 23,
 * PLT-31). Server texts are copied from Modules.Reporting (DashboardService NotForRole / NoAccess / ReportRetired / NotSetUp / NoData,
 * ReportBuilder HiddenNotice). All data is synthetic.
 */

// ------------------------------------------------------------------------------------------------ routes (built)

export const DASHBOARDS_URL = `${API}/dashboards`;
export const HOME_URL = `${API}/dashboards/home`;
export const DASHBOARD_URL = (id: string) => `${API}/dashboards/${id}`;
export const DASHBOARD_ACTION_URL = (id: string, a: 'copy' | 'share' | 'retire') => `${API}/dashboards/${id}/${a}`;
export const OPS_URL = `${API}/operations`;
export const CATALOG_URL = `${API}/catalog`;
export const RUN_URL = (code: string) => `${API}/catalog/${code}/run`;
export const EXPORT_URL = (code: string) => `${API}/catalog/${code}/export`;
export const DATASETS_URL = `${API}/datasets`;
export const BUILDER_RUN_URL = `${API}/builder/run`;
export const SAVED_URL = `${API}/saved`;
export const SAVED_ONE_URL = (id: string) => `${API}/saved/${id}`;
export const SAVED_ACTION_URL = (id: string, a: 'share' | 'retire' | 'run' | 'export') => `${API}/saved/${id}/${a}`;
export const ALERTS_URL = `${API}/alerts`;
export const ALERT_URL = (id: string) => `${API}/alerts/${id}`;
export const ALERT_ACTION_URL = (id: string, a: 'pause' | 'resume' | 'retire') => `${API}/alerts/${id}/${a}`;
export const IMPEXP_URL = `${API}/imports-exports`;
export const KPIS_URL_R3 = `${API}/kpis`;
export const USERS_URL = '/api/v1/users';
export const ROLES_URL = '/api/v1/roles';
/** Run 6 K321 (spec correction, disclosed): the built pickers of K320 (ReportingEndpointsR3Dash.cs: GET /reports/people, GET /reports/audiences). */
export const PEOPLE_URL = `${API}/people`;
export const AUDIENCES_URL = `${API}/audiences`;

/** data-ww-form keys (binding UI decisions; spec digest (d)). */
export const FORM_KEYS_R3 = {
  dashEdit: 'rpt-dash-edit-form', dashShare: 'rpt-dash-share-form', builder: 'rpt-builder-form', share: 'rpt-share-form', alert: 'kpi-alert-form',
} as const;

/** Exact server texts the screens show verbatim (never re-derived). */
export const NOT_FOR_ROLE = 'Not available for your role';
export const NO_ACCESS_TILE = 'You do not have access to this tile';
export const REPORT_RETIRED = 'This report was retired';
export const NOT_SET_UP = 'Not set up';
export const NO_DATA = 'No data this period';
export const COST_HIDDEN = 'Cost columns hidden for your role';
export const EMPTY_RUN = 'No rows match this report for your sites and filters';

// ------------------------------------------------------------------------------------------------ people

export const PLANNER_PERMS = ['reports.view', 'reports.create', 'work_orders.view', 'scheduling.view'];
export const REQUESTER_PERMS = ['requests.view', 'requests.create'];
export const ALERT_EDITOR_PERMS = [...ADMIN_PERMS, 'users.view', 'roles.view', 'scheduling.view', 'assets.view', 'inventory.view'];
export const ACCESS_PLANNER: Access = { ...ACCESS_SUPERVISOR, export: false };
export { ACCESS_ADMIN, ACCESS_SUPERVISOR, ACCESS_TECH, ADMIN_PERMS, SUPERVISOR_PERMS, TECH_PERMS };

// ------------------------------------------------------------------------------------------------ dashboards (DashboardView, DashboardTileView)

const actions = (o: Partial<Record<'canEdit' | 'canCopy' | 'canShare' | 'canRetire', boolean>> = {}) => ({ canEdit: false, canCopy: true, canShare: false, canRetire: false, ...o });

export function tile(o: Record<string, unknown> = {}) {
  return {
    id: 'tl-1', kind: 'kpi', ref: 'wo.overdue_count', title: 'Overdue work orders', position: 0, settings: {}, value: 23, unit: 'count',
    asOf: '2026-11-09T08:00:00Z', asOfText: 'As of 2026-11-09 02:00 (America/Chicago)', live: false, rag: 'off', ragText: 'Off target', reasonCode: null, notice: null,
    restricted: false, link: '/reports/kpi/wo.overdue_count/trend', versionNo: 1,
    trend: [
      { periodStart: '2026-11-06', periodEnd: '2026-11-06', value: 27, reasonCode: null },
      { periodStart: '2026-11-07', periodEnd: '2026-11-07', reasonCode: 'no_data' },
      { periodStart: '2026-11-08', periodEnd: '2026-11-08', value: 23, reasonCode: null },
    ],
    scopeLabel: 'Northgate Plant', definitionLink: '/reports/kpi/wo.overdue_count', ...o,
  };
}

/** The tiles of the Supervisor role default: a figure, a restricted cost tile, a no-data ratio, a deferred KPI, a live list, a retired report. */
export function supervisorTiles() {
  return [
    tile(),
    tile({ id: 'tl-2', ref: 'cost.downtime', title: 'Downtime cost (month to date)', position: 1, value: undefined, unit: 'usd', asOf: null, asOfText: null, rag: null, ragText: null,
      restricted: true, notice: NOT_FOR_ROLE, trend: undefined, versionNo: null }),
    tile({ id: 'tl-3', ref: 'wo.schedule_compliance', title: 'Schedule compliance', position: 2, value: undefined, unit: 'percent', rag: null, ragText: null, reasonCode: 'no_data',
      notice: NO_DATA, trend: undefined }),
    tile({ id: 'tl-4', ref: 'qual.expiring', title: 'Certificates expiring', position: 3, value: undefined, unit: 'count', asOf: null, asOfText: null, rag: null, ragText: null,
      reasonCode: 'not_set_up', notice: NOT_SET_UP, trend: undefined, versionNo: null }),
    tile({ id: 'tl-5', kind: 'list', ref: 'approvals_waiting', title: 'Approvals waiting', position: 4, value: 4, unit: 'count', asOf: null, asOfText: null, live: true, rag: null,
      ragText: null, link: '/work-orders/approvals', trend: undefined, versionNo: null, definitionLink: null }),
    tile({ id: 'tl-6', kind: 'report', ref: 'sr-old', title: 'Weekly PM review', position: 5, value: undefined, unit: null, asOf: null, asOfText: null, rag: null, ragText: null,
      notice: REPORT_RETIRED, restricted: false, link: null, trend: undefined, versionNo: null, definitionLink: null }),
  ];
}

export function dashboard(o: Record<string, unknown> = {}) {
  return {
    id: 'd-sup', kind: 'role_default', name: 'Supervisor role dashboard', description: 'The default for your role.', ownerUserId: null, ownerName: null, roleId: 'r-sup',
    roleName: 'Supervisor/Approver', copiedFromId: null, visibility: 'shared', state: 'active', retiredAt: null, retiredReason: null, rowVersion: 3, layout: { columns: 3 },
    tiles: supervisorTiles(), audience: { roles: [], siteIds: [] }, actions: actions(), isHome: true, link: '/reports/dashboards/d-sup', ...o,
  };
}

export const personalCopy = (o: Record<string, unknown> = {}) => dashboard({
  id: 'd-copy', kind: 'personal_copy', name: 'My supervisor dashboard', ownerUserId: 'u-me', ownerName: 'Avery Admin', roleId: null, roleName: null, copiedFromId: 'd-sup',
  visibility: 'private', rowVersion: 1, actions: actions({ canEdit: true, canCopy: true, canShare: false, canRetire: true }), link: '/reports/dashboards/d-copy', ...o,
});

export const customDashboard = (o: Record<string, unknown> = {}) => dashboard({
  id: 'd-weekly', kind: 'custom', name: 'Weekly review', ownerUserId: 'u-me', ownerName: 'Avery Admin', roleId: null, roleName: null, visibility: 'private', rowVersion: 2,
  tiles: [tile(), tile({ id: 'tw-2', kind: 'report', ref: 'RW-WO-01', title: 'Open work orders by status and age', position: 1, value: 40, unit: 'rows', asOf: null, asOfText: null,
    live: true, rag: null, ragText: null, link: '/reports/viewer/RW-WO-01', trend: undefined, versionNo: null, definitionLink: null })],
  actions: actions({ canEdit: true, canCopy: true, canShare: true, canRetire: true }), isHome: false, link: '/reports/dashboards/d-weekly', ...o,
});

/** The Technician default (own work only; no cost tile). */
export const technicianHome = () => dashboard({
  id: 'd-tech', name: 'Technician role dashboard', roleId: 'r-tech', roleName: 'Technician', actions: actions({ canCopy: false }),
  tiles: [tile({ id: 'tt-1', kind: 'list', ref: 'my_work_today', title: 'My work orders today', value: 3, live: true, asOf: null, asOfText: null, rag: null, ragText: null,
    link: '/work/my', trend: undefined, definitionLink: null }),
  tile({ id: 'tt-2', kind: 'list', ref: 'my_overdue', title: 'My overdue orders', position: 1, value: 1, live: true, asOf: null, asOfText: null, rag: null, ragText: null,
    link: '/work/my?overdue=true', trend: undefined, definitionLink: null })],
});

/** DashboardListItem[] (GET /reports/dashboards). */
export function dashboardList() {
  const item = (o: Record<string, unknown>) => ({ id: 'd-sup', kind: 'role_default', name: 'Supervisor role dashboard', description: null, ownerUserId: null, ownerName: null,
    roleId: 'r-sup', roleName: 'Supervisor/Approver', visibility: 'shared', state: 'active', tileCount: 6, mine: false, sharedWithMe: false, rowVersion: 3,
    link: '/reports/dashboards/d-sup', ...o });
  return [
    item({}),
    item({ id: 'd-copy', kind: 'personal_copy', name: 'My supervisor dashboard', ownerUserId: 'u-me', ownerName: 'Avery Admin', roleId: null, roleName: null, visibility: 'private',
      tileCount: 6, mine: true, rowVersion: 1, link: '/reports/dashboards/d-copy' }),
    item({ id: 'd-weekly', kind: 'custom', name: 'Weekly review', ownerUserId: 'u-me', ownerName: 'Avery Admin', roleId: null, roleName: null, visibility: 'private', tileCount: 2,
      mine: true, rowVersion: 2, link: '/reports/dashboards/d-weekly' }),
    item({ id: 'd-shared', kind: 'custom', name: 'Storeroom stock watch', ownerUserId: 'u-dana', ownerName: 'Dana Whitfield', roleId: null, roleName: null, tileCount: 4,
      mine: false, sharedWithMe: true, rowVersion: 5, link: '/reports/dashboards/d-shared' }),
    item({ id: 'd-ops', kind: 'operations_leader', name: 'Operations overview', roleId: null, roleName: null, tileCount: 9, link: '/reports/operations' }),
  ];
}

/** OpsLeaderView (GET /reports/operations). */
export function opsLeader(o: Record<string, unknown> = {}) {
  return {
    siteId: null, scopeLabel: 'All my sites (2)', asOf: '2026-11-09T08:00:00Z',
    tiles: [
      tile({ id: null, ref: 'wo.backlog_open', title: 'Open work order backlog', value: 142, rag: 'off', ragText: 'Off target', link: '/reports/kpi/wo.backlog_open/trend',
        definitionLink: '/reports/kpi/wo.backlog_open', scopeLabel: 'All my sites (2)' }),
      tile({ id: null, ref: 'pm.compliance', title: 'PM compliance', position: 1, value: 91.4, unit: 'percent', rag: 'on', ragText: 'On target', link: '/reports/kpi/pm.compliance/trend',
        definitionLink: '/reports/kpi/pm.compliance' }),
      tile({ id: null, ref: 'cost.downtime', title: 'Downtime cost', position: 2, value: undefined, unit: 'usd', asOf: null, asOfText: null, rag: null, ragText: null,
        restricted: true, notice: NOT_FOR_ROLE, trend: undefined, versionNo: null }),
      tile({ id: null, ref: 'cost.vs_budget', title: 'Cost versus budget', position: 3, value: undefined, unit: 'usd', rag: null, ragText: null, reasonCode: 'no_budget',
        notice: 'No budget set up', trend: undefined }),
      tile({ id: null, kind: 'list', ref: 'bad_actors', title: 'Top five bad actors', position: 4, value: 5, live: true, asOf: null, asOfText: null, rag: null, ragText: null,
        link: '/reports/catalog/RW-AS-02', trend: undefined, definitionLink: null }),
    ],
    sites: [{ id: SITE.id, name: SITE.name }, { id: SITE2.id, name: SITE2.name }], ...o,
  };
}

// ------------------------------------------------------------------------------------------------ catalog, viewer and builder

const item = (code: string, title: string, family: string, o: Record<string, unknown> = {}) => ({
  code, title, family, description: `${title}: synthetic description.`, dataset: 'ds_work_orders', available: true, reason: null, sourceArea: 'work_orders',
  sourceVerb: 'view', exportVerb: 'export', canExport: true, kpiCode: null, definitionLink: `/reports/definitions/${code}`, live: true, ...o,
});

/** ReportCatalogView (GET /reports/catalog): families with the items the caller may open (absent otherwise, never greyed). */
export function catalog(o: { costs?: boolean } = {}) {
  const families = [
    { family: 'work', title: 'Work orders', items: [
      item('RW-WO-01', 'Open work orders by status and age', 'work', { kpiCode: 'wo.backlog_open', definitionLink: '/reports/kpis/wo.backlog_open' }),
      item('RW-WO-02', 'Overdue work orders', 'work', { kpiCode: 'wo.overdue_count', definitionLink: '/reports/kpis/wo.overdue_count' }),
    ] },
    { family: 'pm', title: 'PM and compliance', items: [item('RW-PM-01', 'PM compliance by site and asset class', 'pm', { dataset: 'ds_pm_cycles', sourceArea: 'scheduling' })] },
    { family: 'compliance', title: 'Compliance', items: [item('RW-CM-06', 'Permit log', 'compliance', { dataset: null, available: false, reason: 'Not set up: Safety pack (Module K)',
      canExport: false })] },
    ...(o.costs === false ? [] : [{ family: 'cost', title: 'Cost', items: [item('RW-CO-01', 'Cost by order and type', 'cost', { dataset: 'ds_work_order_costs' })] }]),
    { family: 'kpi', title: 'KPI values', items: [item('RW-KP-01', 'KPI values and history', 'kpi', { dataset: 'ds_kpi_snapshots', live: false, sourceArea: 'reports' })] },
  ];
  return { families, count: families.reduce((n, f) => n + f.items.length, 0) };
}

export const WO_COLUMNS = [
  { key: 'number', label: 'Number', type: 'text', cost: false, price: false },
  { key: 'site', label: 'Site', type: 'ref', cost: false, price: false },
  { key: 'status', label: 'Status', type: 'enum', cost: false, price: false },
  { key: 'due_date', label: 'Due', type: 'date', cost: false, price: false },
  { key: 'age_days', label: 'Age (days)', type: 'int', cost: false, price: false },
];

/** ReportRunResult (GET /reports/catalog/{code}/run, POST /reports/builder/run, GET /reports/saved/{id}/run). */
export function runResult(o: Record<string, unknown> = {}) {
  return {
    code: 'RW-WO-01', title: 'Open work orders by status and age', available: true, live: true, siteId: null, columns: WO_COLUMNS,
    rows: [
      { number: 'WO-1042', site: 'Northgate Plant', status: 'approved', due_date: '2026-11-02', age_days: 12 },
      { number: 'WO-1043', site: 'Northgate Plant', status: 'scheduled', due_date: '2026-11-05', age_days: 9 },
      { number: 'WO-2001', site: 'Riverside Depot', status: 'on_hold', due_date: null, age_days: 4 },
    ],
    total: 3, truncated: false, page: 1, pageSize: 50, maxRows: 2000, summary: null, emptyText: null, notice: null, ...o,
  };
}

/** ReportDatasetView[] (GET /reports/datasets): the server allow-list (cost columns absent without the right; hiddenColumns counts them). */
export function datasets(o: { costs?: boolean } = {}) {
  const col = (code: string, label: string, type: string, ops: string[], extra: Record<string, unknown> = {}) =>
    ({ code, label, type, operators: ops, values: null, cost: false, price: false, ...extra });
  const assetsCols = [
    col('asset_number', 'Asset', 'text', ['eq', 'ne', 'contains', 'starts_with', 'in']),
    col('name', 'Name', 'text', ['eq', 'ne', 'contains', 'starts_with', 'in']),
    col('site', 'Site', 'ref', ['eq', 'in']),
    col('status', 'Status', 'enum', ['eq', 'in'], { values: ['active', 'inactive', 'retired'] }),
    ...(o.costs === false ? [] : [col('purchase_cost', 'Purchase cost (USD)', 'usd', ['eq', 'ne', 'lt', 'lte', 'gt', 'gte', 'between'], { cost: true })]),
  ];
  return [
    { code: 'ds_work_orders', title: 'Work orders', sourceArea: 'work_orders', sourceVerb: 'view', hiddenColumns: 0, columns: [
      col('number', 'Number', 'text', ['eq', 'ne', 'contains', 'starts_with', 'in']),
      col('status', 'Status', 'enum', ['eq', 'in'], { values: ['approved', 'scheduled', 'in_progress', 'on_hold'] }),
      col('priority', 'Priority', 'ref', ['eq', 'in']),
      col('due_date', 'Due', 'date', ['eq', 'before', 'after', 'between', 'last_n_days']),
      col('estimated_hours', 'Estimated hours', 'num', ['eq', 'ne', 'lt', 'lte', 'gt', 'gte', 'between']),
    ] },
    { code: 'ds_assets', title: 'Assets', sourceArea: 'assets', sourceVerb: 'view', hiddenColumns: o.costs === false ? 2 : 0, columns: assetsCols },
  ];
}

/** SavedReportView. */
export function saved(o: Record<string, unknown> = {}) {
  return {
    id: 'sr-1', name: 'Assets by site', description: null, dataset: 'ds_assets', baseReportCode: null,
    spec: { dataset: 'ds_assets', columns: ['asset_number', 'name', 'site', 'purchase_cost'], filters: [], sort: [{ column: 'asset_number', dir: 'asc' }], groupBy: null, aggregates: [] },
    specVersion: 1, visibility: 'private', state: 'active', ownerUserId: 'u-me', ownerName: 'Avery Admin', mine: true, sharedWithMe: false, shares: [],
    createdAt: '2026-11-09T15:00:00Z', updatedAt: '2026-11-09T15:00:00Z', retiredAt: null, retiredReason: null, rowVersion: 1, actions: ['run', 'export', 'edit', 'share', 'retire'], ...o,
  };
}

export const savedList = () => [
  saved(),
  saved({ id: 'sr-2', name: 'Weekly PM compliance', dataset: 'ds_pm_cycles', ownerUserId: 'u-dana', ownerName: 'Dana Whitfield', mine: false, sharedWithMe: true,
    visibility: 'shared', shares: [{ kind: 'role', roleId: 'r-sup', roleName: 'Supervisor/Approver', siteId: null, siteName: null, sharedAt: '2026-11-08T10:00:00Z' }],
    actions: ['run', 'export'] }),
];

export const ROLES = [
  { id: 'r-admin', name: 'Administrator', description: null, baseline: true, status: 'active', permissionCount: 120, assignedUsers: 1 },
  { id: 'r-sup', name: 'Supervisor/Approver', description: null, baseline: true, status: 'active', permissionCount: 60, assignedUsers: 2 },
  { id: 'r-tech', name: 'Technician', description: null, baseline: true, status: 'active', permissionCount: 20, assignedUsers: 4 },
  { id: 'r-req', name: 'Requester', description: null, baseline: true, status: 'active', permissionCount: 3, assignedUsers: 9 },
];

export const USERS = {
  items: [
    { id: 'u-me', fullName: 'Avery Admin', email: 'admin@acme.test', employeeNumber: null, status: 'active', roles: ['Administrator'], lastSignInAt: null },
    { id: 'u-pat', fullName: 'Pat Planner', email: 'pat@acme.test', employeeNumber: null, status: 'active', roles: ['Planner/Scheduler'], lastSignInAt: null },
  ],
  total: 2, pageNumber: 1, pageSize: 100,
};

/** Run 6 K321: ReportPersonView[] (id and name only) and ReportAudienceView[] (the roles holding reports.view) of the built pickers. */
export const PEOPLE = USERS.items.map((u) => ({ id: u.id, name: u.fullName }));
export const AUDIENCES = ROLES.filter((r) => r.id !== 'r-req').map((r) => ({ id: r.id, name: r.name }));

// ------------------------------------------------------------------------------------------------ alerts and the import/export catalog

/** KpiAlertView. */
export function alertRule(o: Record<string, unknown> = {}) {
  return {
    id: 'al-1', name: 'PM compliance below target', kpiCode: 'pm.compliance', kpiName: 'PM compliance', siteId: SITE.id, siteName: SITE.name, comparison: 'below_target',
    thresholdSource: 'target', periodKind: 'day', cooldownHours: 24, state: 'active', pausedReason: null, ownerUserId: 'u-me', ownerName: 'Avery Admin',
    recipients: [{ userId: 'u-pat', name: 'Pat Planner' }], lastFiredAt: '2026-11-02T08:05:00Z', retiredAt: null, retiredReason: null, rowVersion: 1, history: null, ...o,
  };
}

export const alertList = () => [
  alertRule(),
  alertRule({ id: 'al-2', name: 'Overdue above 25', kpiCode: 'wo.overdue_count', kpiName: 'Overdue work orders', siteId: null, siteName: null, comparison: 'above', threshold: 25,
    thresholdSource: 'fixed', state: 'paused', pausedReason: 'Shutdown week', lastFiredAt: null }),
];

/** ImportExportCatalogView (GET /reports/imports-exports). */
export function importsExports() {
  const e = (code: string, title: string, direction: string, area: string, verb: string, allowed: boolean, o: Record<string, unknown> = {}) => ({
    code, title, direction, area, verb, permission: `${area}.${verb}`, alsoRequires: [], allowed, limitRule: 'platform.operations_defaults/limit.import_rows', limit: 50000,
    scope: 'list', route: null, formats: 'csv', costColumns: false, seam: false, note: null, ...o,
  });
  return {
    imports: [
      e('parts', 'Parts', 'import', 'imports', 'create', true, { limit: 5000, limitRule: 'inventory.import/max_rows' }),
      e('kpi_targets', 'KPI targets', 'import', 'imports', 'create', true, { alsoRequires: ['reports.edit'] }),
      e('report_budgets', 'Budgets', 'import', 'imports', 'create', false, { alsoRequires: ['reports.administer', 'work_orders.view_costs'] }),
      e('pm_schedules', 'PM schedules', 'import', 'scheduling', 'import', true, { seam: true, route: '/scheduling/pm/import', limit: null, limitRule: null, note: 'Has its own import path' }),
    ],
    exports: [
      e('inventory_ledger', 'Stock ledger', 'export', 'inventory', 'export', true, { limitRule: 'inventory.export/max_rows', costColumns: true, route: '/api/v1/inventory/ledger.csv' }),
      e('report_csv', 'Any report', 'export', 'reports', 'export', true, { limitRule: 'reporting.export/max_rows', alsoRequires: ["the report's source export verb"] }),
    ],
    asOf: '2026-11-09T16:00:00Z',
  };
}

// ------------------------------------------------------------------------------------------------ harness for a route table other than REPORTS_ROUTES (Home)

/** Opens a URL of the given route table as a person (permissions + the server's reports access), answering the GETs of the table. */
export async function openRoutes(routes: Routes, url: string, table: Record<string, unknown>, permissions: string[], access: Access | null): Promise<Opened> {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([...routes, { path: '**', component: Blank }])] });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  const all = access ? { [ACCESS_URL]: access, ...table } : { ...table };
  const h = await RouterTestingHarness.create();
  for (const old of [...document.querySelectorAll('[data-rpt-kit]')]) old.remove();
  const app = document.createElement('div');
  app.className = 'ww-app';
  app.setAttribute('data-rpt-kit', '');
  const main = document.createElement('main');
  app.appendChild(main);
  document.body.appendChild(app);
  main.appendChild(h.fixture.nativeElement);
  const nav = h.navigateByUrl(url);
  await pump(http, all);
  await nav;
  await settle(h);
  await pump(http, all, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http, table: all };
}

// ------------------------------------------------------------------------------------------------ small helpers

/** The tile (article / card / section / li) whose heading reads the title (the smallest such box). */
export function tileOf(root: ParentNode, title: string): HTMLElement | undefined {
  return [...root.querySelectorAll('article, .ww-card, section, li, [role="listitem"]')]
    .filter((b) => [...b.querySelectorAll('h2, h3, h4, a, strong')].some((h) => text(h) === title) || (b.getAttribute('aria-label') ?? '') === title)
    .sort((a, b) => text(a).length - text(b).length)[0] as HTMLElement | undefined;
}

/** Every href inside the root. */
export const hrefs = (root: ParentNode) => [...root.querySelectorAll('a[href]')].map((a) => a.getAttribute('href') ?? '');
