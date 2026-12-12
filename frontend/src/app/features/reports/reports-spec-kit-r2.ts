import { API, Access, ACCESS_ADMIN, ACCESS_SUPERVISOR, ADMIN_PERMS, ME_ID, SUPERVISOR_PERMS, kpiList } from './reports-spec-kit';

/**
 * Test-only support of the Run 6 R2b reporting specs (QA; imported by *.spec.ts files only, never by a component; the pattern of
 * reports-spec-kit.ts, which it extends). Fixtures follow the BUILT shapes (backend Wrenchwell.Modules.Reporting.Contracts/
 * ReportingR2Contracts.cs and ReportingContracts.cs KpiLatestView / KpiTrendView / KpiLiveView, camelCase JSON; routes
 * Api/Endpoints/ReportingEndpointsR2.cs) and the entries' numbers (RPT-27-AC2/AC3, RPT-18-AC1..AC4, RPT-15-AC1/AC3/AC8, RPT-08-AC6).
 * All data is synthetic.
 */

export const BUDGETS_URL = `${API}/budgets`;
export const VS_ACTUAL_URL = `${API}/budgets/vs-actual`;
export const RETIRE_URL = (id: string) => `${API}/budgets/${id}/retire`;
export const DQ_URL = `${API}/data-quality`;
export const COMPLIANCE_URL = `${API}/compliance`;
export const REPORT_URL = (code: string) => `${API}/compliance/${code}`;
export const PM_LIVE_URL = `${API}/kpis/pm.compliance/live`;

/** Form keys of R2 (spec digest (d): rpt-budget-form; the retire reason form is the Developer's one constant, named here as QA expects it). */
export const FORM_KEYS_R2 = { budget: 'rpt-budget-form', retire: 'rpt-budget-retire' } as const;

/** Exact server strings the screens must show verbatim (never re-derived on the client). */
export const PARTIAL_2 = 'partial: parts not available for 2 orders';
export const ZERO_BUDGET = 'Not available (zero budget)';
export const WOM46 = 'Not set up: needs placeholder guardrails (WOM-46)';
export const NEXT_DUE_HINT = 'Leave empty when the calibration fails; the server decides from the points';

// ------------------------------------------------------------------------------------------------ people and access

/** A Supervisor (reports.view, create, export) WITH work_orders.view_costs but WITHOUT reports.administer (K304: no budgets). */
export const SUPERVISOR_COST_PERMS = [...SUPERVISOR_PERMS, 'work_orders.view_costs'];
export const ACCESS_SUPERVISOR_COSTS: Access = { ...ACCESS_SUPERVISOR, viewCosts: 'all' };
/** An administrator (reports.administer) WITHOUT cost access anywhere (K304: no budgets either). */
export const ADMIN_NO_COST_PERMS = ADMIN_PERMS.filter((p) => p !== 'work_orders.view_costs');
export const ACCESS_ADMIN_NO_COSTS: Access = { ...ACCESS_ADMIN, viewCosts: 'none' };
/** The data-quality dashboard's source verbs (RPT-18: data_quality.view and assets.view at the site). */
export const DQ_PERMS = [...ADMIN_PERMS, 'data_quality.view', 'assets.view'];
/** The compliance sources (RPT-15). */
export const COMPLIANCE_PERMS = [...ADMIN_PERMS, 'scheduling.view', 'inventory.view', 'assets.view', 'records.view', 'qualifications.view'];

// ------------------------------------------------------------------------------------------------ budgets (RPT-27)

type Row = {
  category: string; label: string; budgetUsd: number | null; actualUsd: number | null; varianceUsd: number | null; variancePct: number | null; percentText: string | null;
  notSetUp: boolean; noBudget: boolean; partial: boolean; notAvailableOrders: number; note: string | null;
};
const line = (category: string, label: string, budgetUsd: number | null, actualUsd: number | null, varianceUsd: number | null, variancePct: number | null,
  o: Partial<Row> = {}): Row => ({ category, label, budgetUsd, actualUsd, varianceUsd, variancePct, percentText: null, notSetUp: false, noBudget: false, partial: false,
  notAvailableOrders: 0, note: null, ...o });

/** BudgetVsActualView of Site A, March 2026 (RPT-27-AC2: the entry's numbers; variance = actual minus budget, from the SERVER). */
export function vsActual(o: Record<string, unknown> = {}) {
  return {
    siteId: 's1', siteName: 'Northgate Plant', periodStart: '2026-03-01', periodEnd: '2026-03-31', grain: 'month', live: true, notSetUp: false,
    rows: [
      line('labor', 'Labor', 10000, 9400, -600, -6.0),
      line('parts', 'Parts', 4000, 4600, 600, 15.0, { partial: true, notAvailableOrders: 2, note: PARTIAL_2 }),
      line('other', 'Other', 1000, 700, -300, -30.0),
      line('total', 'Total', 15000, 14700, -300, -2.0, { partial: true, notAvailableOrders: 2, note: PARTIAL_2 }),
    ],
    excludedOrders: 0, coverage: null, kpiCode: 'cost.budget_vs_actual', versionNo: 1, computedAt: '2026-11-09T16:00:00Z', ...o,
  };
}

/**
 * A SENTINEL answer: the labor variance is -611.11 although actual minus budget is -600.00. The screen must print the server's figure; a
 * client that computes the variance prints -600.00 and fails (r2 binding: budget variance from the server, never computed in the client).
 */
export const vsActualSentinel = () => vsActual({ rows: [line('labor', 'Labor', 10000, 9400, -611.11, -6.11), line('total', 'Total', 10000, 9400, -611.11, -6.11)] });

/** Site B with no budget for the month (RPT-27-AC3): no figure, never 0 and never a variance. Actuals are non-zero so a 0.00 can only be invented. */
export const vsActualNotSetUp = () => vsActual({
  siteId: 's2', siteName: 'Riverside Depot', notSetUp: true,
  rows: [
    line('labor', 'Labor', null, 250, null, null, { notSetUp: true, note: 'Not set up' }),
    line('parts', 'Parts', null, 80, null, null, { notSetUp: true, note: 'Not set up' }),
    line('other', 'Other', null, 45.5, null, null, { notSetUp: true, note: 'Not set up' }),
    line('total', 'Total', null, 375.5, null, null, { notSetUp: true, note: 'Not set up' }),
  ],
});

/** Zero budget is a value; a category with no budget line is "No budget" and out of the total (RPT-27-AC3). */
export const vsActualZeroAndNoBudget = () => vsActual({
  rows: [
    line('labor', 'Labor', 10000, 9400, -600, -6.0),
    line('parts', 'Parts', 0, 120, 120, null, { percentText: ZERO_BUDGET }),
    line('other', 'Other', null, 700, null, null, { noBudget: true, note: 'No budget' }),
    line('total', 'Total', 10000, 9520, -480, -4.8, { note: '1 category with no budget left out of the total' }),
  ],
});

/** The annual roll-up never hides missing months (RPT-27-AC6). */
export const vsActualYear = () => vsActual({ grain: 'year', periodStart: '2026-01-01', periodEnd: '2026-12-31', coverage: 'budget covers 10 of 12 months' });

/** ReportBudgetView (GET /reports/budgets, POST /reports/budgets, POST .../retire). */
export function budget(o: Record<string, unknown> = {}) {
  return {
    id: 'b1', siteId: 's1', siteName: 'Northgate Plant', periodStart: '2026-03-01', category: 'labor', assetClassId: null, amountUsd: 10000, note: 'Plant plan 2026',
    setBy: ME_ID, setByName: 'Avery Admin', setAt: '2026-11-09T15:00:00Z', retiredAt: null, retiredBy: null, retiredReason: null, rowVersion: 1, ...o,
  };
}
export const BUDGETS = () => [budget(), budget({ id: 'b2', category: 'parts', amountUsd: 4000 }), budget({ id: 'b3', category: 'other', amountUsd: 1000 })];

// ------------------------------------------------------------------------------------------------ data quality (RPT-18)

const kind = (k: string, label: string, open: number, oldestDays: number | null) => ({ kind: k, label, open, oldestDays, link: `/assets/data-quality?kind=${k}` });

/** DataQualityDashboardView (RPT-18-AC1/AC2/AC4): live counts, the acknowledged count apart, the three WOM-46 tiles, a three-snapshot trend. */
export function dq(o: Record<string, unknown> = {}) {
  return {
    asOf: null, live: true, open: 6, acknowledged: 2,
    byKind: [kind('duplicate_serial', 'Duplicate serial number', 3, 45), kind('catch_all_asset', 'Catch-all asset', 2, 100),
      kind('meter_outlier', 'Meter reading out of the expected range', 1, 1)],
    bySite: [{ siteId: 's1', siteName: 'Northgate Plant', open: 6 }],
    ageBuckets: [
      { key: '0-7', label: '0 to 7 days', open: 3, fromDays: 0, toDays: 7 }, { key: '8-30', label: '8 to 30 days', open: 1, fromDays: 8, toDays: 30 },
      { key: '31-90', label: '31 to 90 days', open: 1, fromDays: 31, toDays: 90 }, { key: '91+', label: '91 days or more', open: 1, fromDays: 91, toDays: null },
    ],
    measures: [
      { key: 'dq_breakdown_no_code', label: 'Breakdown work orders with no failure code', count: 2, excluded: { kpi_excluded: 1 }, excludedText: 'excluded: 1 flagged kpi_excluded',
        link: '/work-orders?closeoutLevel=breakdown' },
      { key: 'dq_breakdown_no_time', label: 'Breakdown work orders with no failure time', count: 1, excluded: { kpi_excluded: 1 }, excludedText: 'excluded: 1 flagged kpi_excluded',
        link: '/work-orders?closeoutLevel=breakdown' },
    ],
    notSetUp: [
      { key: 'placeholder_notes', title: 'Closed work orders with placeholder notes', label: WOM46, module: 'WOM-46' },
      { key: 'parts_not_issued', title: 'Parts not issued', label: WOM46, module: 'WOM-46' },
      { key: 'required_fields_pct', title: 'Closed work orders meeting their required fields', label: WOM46, module: 'WOM-46' },
    ],
    trend: {
      code: 'dq.open_by_kind', periodKind: 'day', siteId: null, asOf: '2026-11-09T08:00:00Z', scopeLabel: 'All sites', restricted: false, mixedRules: false, target: [],
      definitionMarkers: [],
      points: [5, 6, 7].map((v, i) => ({ periodStart: `2026-11-0${6 + i}`, periodEnd: `2026-11-0${6 + i}`, value: v, numerator: v, denominator: 1, reasonCode: null, versionNo: 1,
        computedAt: `2026-11-0${7 + i}T08:00:00Z`, excluded: {}, rag: null, ragText: null })),
    },
    trendLabel: 'as of 2026-11-09 08:00 UTC', emptyText: null, listLink: '/assets/data-quality', ...o,
  };
}

// ------------------------------------------------------------------------------------------------ compliance (RPT-15)

/** ComplianceReportListItem[] (GET /reports/compliance): eight built reports and the two "Not set up" sources (K306). */
export function complianceList() {
  const item = (code: string, title: string, sourceArea: string, o: Record<string, unknown> = {}) =>
    ({ code, title, available: true, reason: null, module: null, sourceArea, sourceVerb: 'view', ...o });
  return [
    item('cmp_pm', 'PM schedule performance', 'scheduling'),
    item('cmp_inspections', 'Regulated inspections due and overdue', 'scheduling'),
    item('cmp_calibration', 'Calibration due and overdue', 'inventory'),
    item('cmp_clock_breaches', 'Clock breaches', 'work_orders'),
    item('cmp_qualifications', 'Certificate and qualification expiry', 'qualifications'),
    item('cmp_permit_register', 'Permit register (Safety pack)', 'work_orders', { available: false, module: 'Safety pack (Module K/F1)',
      reason: 'Not set up: the Safety pack permit register is not built; only work-order permits exist (see Work-order permit expiry).' }),
    item('cmp_permits', 'Work-order permit expiry', 'work_orders'),
    item('cmp_oos_log', 'Out-of-service log with return-to-service sign-offs', 'assets'),
    item('cmp_legal_holds', 'Records on legal hold', 'records'),
    item('cmp_hold_workflow', 'Hold workflow items (Module K)', 'records', { available: false, module: 'Module K',
      reason: 'Not set up: custodian notices and release approvals belong to the Module K hold workflow, which is not built; the holds themselves are listed in Records on legal hold.' }),
  ];
}

export const CAL_COLUMNS = [
  { key: 'assetTag', label: 'Instrument tag', type: 'text', cost: false }, { key: 'assetName', label: 'Instrument', type: 'text', cost: false },
  { key: 'siteName', label: 'Site', type: 'text', cost: false }, { key: 'status', label: 'Calibration status', type: 'text', cost: false },
  { key: 'nextDue', label: 'Next due', type: 'date', cost: false }, { key: 'lastPerformedOn', label: 'Last calibrated', type: 'date', cost: false },
];

/** ReportRunResult of cmp_calibration in the SERVER's order (never calibrated first, then overdue, due soon; RPT-15-AC3, RS11). */
export function calibrationReport(o: Record<string, unknown> = {}) {
  return {
    code: 'cmp_calibration', title: 'Calibration due and overdue', available: true, live: true, siteId: null, columns: CAL_COLUMNS,
    rows: [
      { id: 'a7', assetTag: 'TW-07', assetName: 'Torque wrench', siteName: 'Northgate Plant', status: 'Never calibrated', nextDue: null, lastPerformedOn: null },
      { id: 'a22', assetTag: 'PG-22', assetName: 'Pressure gauge', siteName: 'Northgate Plant', status: 'Overdue', nextDue: '2026-10-20', lastPerformedOn: '2025-10-20' },
      { id: 'a2', assetTag: 'SC-02', assetName: 'Scale', siteName: 'Riverside Depot', status: 'Due soon', nextDue: '2026-11-12', lastPerformedOn: '2026-05-12' },
    ],
    total: 3, truncated: false, page: 1, pageSize: 2000, maxRows: 2000, summary: { never: 1, overdue: 1, dueSoon: 1, current: 0 }, emptyText: 'Nothing due in this window', ...o,
  };
}

/** ReportRunResult of cmp_pm with the live pm.compliance summary (RPT-15-AC1: 6 of 8 = 75.0 percent, excluded 4). */
export function pmReport(o: Record<string, unknown> = {}) {
  return {
    code: 'cmp_pm', title: 'PM schedule performance', available: true, live: true, siteId: null,
    columns: [{ key: 'pmNumber', label: 'PM', type: 'text', cost: false }, { key: 'siteName', label: 'Site', type: 'text', cost: false },
      { key: 'dueDate', label: 'Due', type: 'date', cost: false }, { key: 'outcome', label: 'Outcome', type: 'text', cost: false },
      { key: 'definitionVersion', label: 'Recorded under version', type: 'number', cost: false }],
    rows: [{ id: 'c1', pmNumber: 'PM-000012', siteName: 'Northgate Plant', dueDate: '2026-10-12', outcome: 'completed', definitionVersion: 1 }],
    total: 1, truncated: false, page: 1, pageSize: 2000, maxRows: 2000, emptyText: 'Nothing due in this window',
    summary: { cycles: 12, regulated: 3, late: 1, kpi: 'pm.compliance', percent: 75.0, reasonCode: null, versionNo: 1, excluded: { cancelled: 4 }, live: true }, ...o,
  };
}

// ------------------------------------------------------------------------------------------------ KPI cards (RPT-08-AC6, AC4; RPT-13-AC7; K302, K303)

const latest = (o: Record<string, unknown> = {}) => ({
  value: 23, reasonCode: null, periodStart: '2026-11-08', periodEnd: '2026-11-08', asOf: '2026-11-09T08:00:00Z', versionNo: 1, scopeLabel: 'All sites', excluded: {}, mixedRules: false, ...o,
});

/** KpiListItem[] with R2 latest values: excluded counts and the server-built line, a mixed-rules roll-up, a no-data site, a restricted cost KPI. */
export function kpiListR2() {
  const base = kpiList({ pending: false }) as Record<string, unknown>[];
  const by = (code: string) => base.find((k) => k['code'] === code)!;
  return [
    { ...by('wo.backlog_open'), latest: latest({ value: 40, mixedRules: true }) },
    { ...by('wo.overdue_count'), latest: latest({ excluded: { imported: 9, kpi_excluded: 3 }, excludedText: '12 records excluded (imported 9, excluded flag 3)' }) },
    { ...by('wo.schedule_compliance'), computed: true, latest: latest({ value: undefined, reasonCode: 'no_data' }) },
    { ...by('cost.downtime'), computed: true, latest: latest({ value: undefined, reasonCode: 'restricted' }) },
    { code: 'inv.scrap_cost', name: 'Scrap cost', family: 'inventory', unit: 'usd', direction: 'down', grain: 'site', needsCost: true, computed: true,
      current: { versionNo: 1, effectiveFrom: '2026-11-09', formulaText: 'Scrap cost = scrap quantity times the booked unit cost, in USD.', inclusionRules: '', timeBasis: '', citation: null },
      pendingDraft: null, target: null, parameterSchema: [], latest: latest({ value: undefined, reasonCode: 'restricted' }) },
  ].map((k) => {
    const l = k.latest as Record<string, unknown>;
    if (l['value'] === undefined) delete l['value'];
    return k;
  });
}
