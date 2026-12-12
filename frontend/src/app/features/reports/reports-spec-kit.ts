import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { Toast } from '../../shell/toast';
import { REPORTS_ROUTES } from './reports.routes';

/**
 * Test-only support of the Run 6 R1b reporting specs (QA; imported by the *.spec.ts files of this folder only, never by a component; the
 * pattern of features/labels/qr-fixtures.ts). Fixtures follow the BUILT shapes (backend Wrenchwell.Modules.Reporting.Contracts/
 * ReportingContracts.cs, camelCase JSON; contract r1_contract.md sections 2, 5, 6, 7). All data is synthetic.
 * The screens are reached through REPORTS_ROUTES mounted under 'reports' (the app's ONE lazy parent), so every component stays lazy.
 */

@Component({ template: '' })
export class Blank {}

export const API = '/api/v1/reports';
export const ACCESS_URL = `${API}/access`;
export const KPIS_URL = `${API}/kpis`;
export const KPI_URL = (code: string) => `${KPIS_URL}/${code}`;
export const PREVIEW_URL = (code: string) => `${KPIS_URL}/${code}/preview`;
export const VERSIONS_URL = (code: string) => `${KPIS_URL}/${code}/versions`;
export const VERSION_ACTION_URL = (code: string, n: number, action: 'approve' | 'reject' | 'withdraw') => `${KPIS_URL}/${code}/versions/${n}/${action}`;
export const SETTINGS_URL = `${API}/settings`;
export const TARGETS_URL = `${API}/targets`;
export const TREND_URL = (code: string) => `${KPIS_URL}/${code}/trend`;
export const LIVE_URL = (code: string) => `${KPIS_URL}/${code}/live`;
export const RECOMPUTE_URL = (code: string) => `${KPIS_URL}/${code}/snapshots/recompute`;

export const FORM_KEYS = { version: 'kpi-version-form', settings: 'kpi-settings-form', target: 'kpi-target-form', recompute: 'rpt-recompute-form' } as const;
export const NOT_AVAILABLE = 'Not available for your role';
export const DEFINITION_ONLY = 'Definition only, not yet computed';
export const YOU_DRAFTED = 'You drafted this version';

// ------------------------------------------------------------------------------------------------ people and access

export const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
export const SITE2 = { id: 's2', name: 'Riverside Depot', shortCode: 'RD1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };

export const ADMIN_PERMS = ['reports.view', 'reports.create', 'reports.edit', 'reports.approve', 'reports.export', 'reports.administer', 'work_orders.view', 'work_orders.view_costs'];
export const SUPERVISOR_PERMS = ['reports.view', 'reports.create', 'reports.export', 'work_orders.view'];
export const TECH_PERMS = ['reports.view', 'work_orders.view'];

/** ReportAccessView (GET /reports/access). */
export type Access = { dashboards: boolean; catalog: boolean; draftKpi: boolean; approveKpi: boolean; editTargets: boolean; export: boolean; viewCosts: 'all' | 'some' | 'none' };
export const ACCESS_ADMIN: Access = { dashboards: true, catalog: true, draftKpi: true, approveKpi: true, editTargets: true, export: true, viewCosts: 'all' };
export const ACCESS_SUPERVISOR: Access = { dashboards: true, catalog: true, draftKpi: false, approveKpi: false, editTargets: false, export: true, viewCosts: 'none' };
export const ACCESS_TECH: Access = { dashboards: true, catalog: false, draftKpi: false, approveKpi: false, editTargets: false, export: false, viewCosts: 'none' };

export const ME_ID = 'u-me';
export const DANA_ID = 'u-dana';

export function signInAs(permissions: string[], name = 'Avery Admin'): void {
  TestBed.inject(Session).me.set({
    user: { id: ME_ID, name, email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [SITE, SITE2],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

// ------------------------------------------------------------------------------------------------ fixtures (built shapes)

export const OVERDUE_TEXT = (grace: number) =>
  `Overdue = open work orders (requested, approved, planned, scheduled, in progress, on hold) whose due date plus ${grace} grace day(s) is earlier than the date in the site time zone. Basis: the due date of the order. Completed, closed, cancelled and declined orders are never overdue.`;
export const INCLUSION = 'Imported orders are left out and counted. Open orders without a due date are left out and counted as no due date.';
export const TIME_BASIS = 'Point in time: the state at the end of the period (site-local date).';

const current = (o: Record<string, unknown> = {}) => ({ versionNo: 1, effectiveFrom: '2026-11-09', formulaText: OVERDUE_TEXT(0), inclusionRules: INCLUSION, timeBasis: TIME_BASIS,
  citation: 'orchestrator default 2026-11-09, to confirm', ...o });

/** KpiListItem[] (GET /reports/kpis). */
export function kpiList(o: { pending?: boolean; target?: boolean } = {}) {
  return [
    { code: 'wo.backlog_open', name: 'Open work order backlog', family: 'work', unit: 'count', direction: 'down', grain: 'site', needsCost: false, computed: true,
      current: current({ formulaText: 'Open backlog = the number of work orders whose status at the end of the period is open.' }), pendingDraft: null, target: null },
    { code: 'wo.overdue_count', name: 'Overdue work orders', family: 'work', unit: 'count', direction: 'down', grain: 'site', needsCost: false, computed: true,
      current: current(), pendingDraft: null,
      target: o.target === false ? null : { value: 15, direction: 'lower_is_better', siteId: null, rag: 'off', ragText: 'Off target' } },
    { code: 'wo.schedule_compliance', name: 'Schedule compliance', family: 'work', unit: 'percent', direction: 'up', grain: 'site_period', needsCost: false, computed: false,
      current: current({ formulaText: 'Schedule compliance = work orders completed in their scheduled week / work orders scheduled in the week, as a percentage.' }),
      pendingDraft: o.pending === false ? null : { versionNo: 2, createdBy: DANA_ID, createdByName: 'Dana Whitfield', createdAt: '2026-11-06T20:20:00Z', effectiveFrom: '2026-12-01' },
      target: null },
    { code: 'cost.downtime', name: 'Downtime cost', family: 'cost', unit: 'usd', direction: 'down', grain: 'asset', needsCost: true, computed: false,
      current: current({ formulaText: 'Downtime cost = downtime hours times the downtime cost rate of the asset, in USD.' }), pendingDraft: null, target: null },
    { code: 'inv.stock_value', name: 'Stock value', family: 'inventory', unit: 'usd', direction: 'none', grain: 'site', needsCost: true, computed: false,
      current: current({ formulaText: 'Stock value = on-hand quantity times the average unit cost, in USD.' }), pendingDraft: null, target: null },
  ];
}

/** KpiVersionView. */
export function version(n: number, o: Record<string, unknown> = {}) {
  return {
    versionNo: n, status: 'approved', parameters: { grace_days: 0, overdue_basis: 'due_date', include_imported: false }, formulaText: OVERDUE_TEXT(0), inclusionRules: INCLUSION,
    timeBasis: TIME_BASIS, effectiveFrom: '2026-11-09', effectiveTo: null, changeReason: null, citation: 'orchestrator default 2026-11-09, to confirm', createdBy: 'u-system',
    createdByName: 'System default', createdAt: '2026-11-09T08:00:00Z', approvedBy: 'u-system', approvedByName: 'System default', approvedAt: '2026-11-09T08:00:00Z',
    supersededReason: null, supersededNote: null, rowVersion: 1, actions: [] as string[], disabledReason: null as string | null, ...o,
  };
}

export const DRAFT_V2 = (o: Record<string, unknown> = {}) => version(2, {
  status: 'draft', parameters: { grace_days: 2, overdue_basis: 'due_date', include_imported: false }, formulaText: OVERDUE_TEXT(2), effectiveFrom: '2026-12-01',
  changeReason: 'Align with the plant maintenance agreement (2 days grace).', createdBy: DANA_ID, createdByName: 'Dana Whitfield', createdAt: '2026-11-06T20:20:00Z',
  approvedBy: null, approvedByName: null, approvedAt: null, rowVersion: 3, actions: ['approve', 'reject', 'withdraw'], disabledReason: null, ...o,
});

/** KpiDefinitionView (GET /reports/kpis/{code}). */
export function definition(versions: unknown[] = [version(1)], o: Record<string, unknown> = {}) {
  return { code: 'wo.overdue_count', name: 'Overdue work orders', family: 'work', unit: 'count', direction: 'down', grain: 'site', needsCost: false, computed: true,
    sourceNote: 'Work orders (due date, site time zone); spec R 12.1 and R 17', sourceArea: 'work_orders', sourceVerb: 'view', current: current(), versions, ...o };
}

/** KpiSettingView[] (GET /reports/settings). */
export function settings(o: { pending?: boolean; costHidden?: boolean } = {}) {
  return [
    { key: 'overdue_rule', kpiCode: 'wo.overdue_count',
      inForce: { versionNo: 1, parameters: { grace_days: 0, overdue_basis: 'due_date', include_imported: false }, effectiveFrom: '2026-11-09', text: OVERDUE_TEXT(0) },
      pending: o.pending === false ? null : { versionNo: 2, parameters: { grace_days: 2, overdue_basis: 'due_date', include_imported: false }, effectiveFrom: '2026-12-01',
        text: OVERDUE_TEXT(2), createdBy: DANA_ID, createdByName: 'Dana Whitfield', createdAt: '2026-11-06T20:20:00Z' } },
    { key: 'schedule_compliance_basis', kpiCode: 'wo.schedule_compliance',
      inForce: { versionNo: 1, parameters: { basis: 'count', include_imported: false }, effectiveFrom: '2026-11-09',
        text: 'Schedule compliance = work orders completed in their scheduled week / work orders scheduled in the week, as a percentage. Basis: count.' }, pending: null },
    { key: 'downtime_cost_source', kpiCode: 'cost.downtime',
      inForce: { versionNo: 1, parameters: o.costHidden ? { rate_source: 'flat' } : { rate_source: 'flat', flat_usd_per_hour: 850 }, effectiveFrom: '2026-11-09',
        text: o.costHidden ? 'Downtime cost = downtime hours times a flat rate per hour.' : 'Downtime cost = downtime hours times a flat rate of 850.00 USD per hour.' }, pending: null },
    { key: 'slow_mover_days', kpiCode: 'inv.slow_movers',
      inForce: { versionNo: 1, parameters: { no_issue_days: 180 }, effectiveFrom: '2026-11-09', text: 'Slow movers = parts with stock on hand and no issue in the last 180 days.' }, pending: null },
  ];
}

/** KpiTargetView. */
export function target(o: Record<string, unknown> = {}) {
  return { id: 't1', kpiCode: 'wo.overdue_count', kpiName: 'Overdue work orders', siteId: null, siteName: null, value: 15, direction: 'lower_is_better',
    effectiveFrom: '2026-11-09', effectiveTo: null, note: 'Plant agreement', setBy: ME_ID, setByName: 'Avery Admin', setAt: '2026-11-09T15:00:00Z', rowVersion: 1,
    rag: 'off', ragText: 'Off target', ...o };
}

/** KpiTrendView (GET /reports/kpis/{code}/trend); periods are closed days; the third under version 2. */
export function trend(o: Record<string, unknown> = {}) {
  const p = (d: string, value: number | null, versionNo: number, extra: Record<string, unknown> = {}) => ({
    periodStart: d, periodEnd: d, ...(value === null ? {} : { value, numerator: value, denominator: 1 }), reasonCode: value === null ? 'no_data' : null, versionNo,
    computedAt: `${d}T08:00:00Z`, excluded: { imported: 2 }, rag: value === null ? null : value <= 15 ? 'on' : 'off', ragText: value === null ? null : value <= 15 ? 'On target' : 'Off target', ...extra,
  });
  return {
    code: 'wo.overdue_count', periodKind: 'day', siteId: null, asOf: '2026-11-09T08:00:00Z',
    points: [p('2026-11-06', 23, 1), p('2026-11-07', null, 1), p('2026-11-08', 12, 2)],
    target: [{ value: 15, siteId: null, effectiveFrom: '2026-11-01', effectiveTo: null }],
    definitionMarkers: [{ versionNo: 2, from: '2026-11-08', label: 'Definition v2 from 2026-11-08' }],
    scopeLabel: 'All sites', restricted: false, ...o,
  };
}

export const LIVE = { code: 'wo.overdue_count', siteId: null, value: 9, numerator: 9, denominator: 1, reasonCode: null, versionNo: 2, excluded: {}, scopeLabel: 'All sites', live: true,
  computedAt: '2026-11-09T16:00:00Z' };

// ------------------------------------------------------------------------------------------------ harness

export const path = (r: { url: string }) => r.url.split('?')[0];
export const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));

export function param(req: TestRequest, key: string): string | null {
  return req.request.params.get(key) ?? new URLSearchParams(req.request.urlWithParams.split('?')[1] ?? '').get(key);
}

export const seen: TestRequest[] = [];

/** Answers every pending GET whose path is in the table (a value or a function of the request) for a few rounds. */
export async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) {
      seen.push(r);
      const body = table[path(r.request)];
      r.flush((typeof body === 'function' ? (body as (q: TestRequest) => unknown)(r) : body) as object);
    }
    await tick();
  }
}

export async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await tick();
    h.detectChanges();
  }
}

export type Opened = { el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController; table: Record<string, unknown> };

/** Opens a reports URL as a person (permissions + the server's access decision), answering the GETs of the table. */
export async function open(url: string, table: Record<string, unknown>, permissions = ADMIN_PERMS, access: Access = ACCESS_ADMIN): Promise<Opened> {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'reports', children: REPORTS_ROUTES }, { path: '**', component: Blank }])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  const all = { [ACCESS_URL]: access, ...table };
  const h = await RouterTestingHarness.create();
  // Run 6 K295: the tracker watches forms inside .ww-app main, so the routed page is mounted in the same wrapper the real shell uses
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

/** Re-renders after an action and answers follow-up GETs. */
export async function step(o: Opened, extra: Record<string, unknown> = {}): Promise<HTMLElement> {
  await settle(o.h);
  await pump(o.http, { ...o.table, ...extra }, 4);
  await settle(o.h);
  o.el = o.h.routeNativeElement as HTMLElement;
  return o.el;
}

export async function request(o: Opened, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = o.http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick(i < 20 ? 0 : 25);
    o.h.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

export const pending = (o: Opened, url: string, method = 'POST') => o.http.match((r) => path(r) === url && r.method === method);
export const routerUrl = () => TestBed.inject(Router).url;

// ------------------------------------------------------------------------------------------------ DOM helpers

export const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const nameOf = (b: Element) => b.getAttribute('aria-label') || text(b);
export const buttons = (root: ParentNode, name: RegExp) => [...root.querySelectorAll('button')].filter((b) => name.test(nameOf(b))) as HTMLButtonElement[];
export const controls = (root: ParentNode, name: RegExp) =>
  [...root.querySelectorAll('button, a, [role="tab"]')].filter((b) => name.test(nameOf(b))) as HTMLElement[];
export const isOff = (c: HTMLElement) => (c as HTMLButtonElement).disabled === true || c.getAttribute('aria-disabled') === 'true';
export const links = (root: ParentNode, href: RegExp) => [...root.querySelectorAll('a[href]')].filter((a) => href.test(a.getAttribute('href') ?? '')) as HTMLAnchorElement[];

type Control = HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement;

export function field(root: ParentNode, label: RegExp): Control | null {
  for (const l of [...root.querySelectorAll('label')]) {
    if (!label.test(text(l))) continue;
    const id = l.getAttribute('for');
    const c = id ? (root.querySelector(`[id="${id}"]`) ?? l.ownerDocument.getElementById(id)) : l.querySelector('input, select, textarea');
    if (c) return c as Control;
  }
  return null;
}

export function set(c: Control, value: string): void {
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

export function fill(root: ParentNode, label: RegExp, value: string): void {
  const c = field(root, label);
  if (!c) throw new Error(`no field labelled ${label}`);
  set(c, value);
}

export function choose(root: ParentNode, label: RegExp, value: string, words: RegExp): void {
  const s = field(root, label) as HTMLSelectElement | null;
  if (!s || s.tagName !== 'SELECT') throw new Error(`no select labelled ${label}`);
  const o = [...s.options].find((x) => x.value === value) ?? [...s.options].find((x) => words.test(text(x)));
  if (!o) throw new Error(`no option ${value} in ${label}`);
  s.value = o.value;
  s.dispatchEvent(new Event('change', { bubbles: true }));
}

function describedText(c: HTMLElement): string {
  const ids = (c.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean);
  return ids.map((id) => text(c.ownerDocument.getElementById(id))).join(' ');
}

/** The error text bound to a control: its aria-describedby, or the .ww-error inside its field. */
export function errorAt(c: Element | null | undefined): string {
  if (!c) return '';
  const box = c.closest('.ww-field, fieldset, [role="group"]');
  return `${describedText(c as HTMLElement)} ${[...(box?.querySelectorAll('.ww-error, [role="alert"]') ?? [])].map((e) => text(e)).join(' ')}`.trim();
}

/** The reason a disabled control carries: aria-describedby, title, or the text beside it. */
export function reasonOf(c: HTMLElement): string {
  return `${describedText(c)} ${c.getAttribute('title') ?? ''} ${text(c.parentElement)}`;
}

export function form(key: string): HTMLFormElement | null {
  return document.querySelector(`form[data-ww-form="${key}"]`) as HTMLFormElement | null;
}

/** The smallest table row / card holding the needle. */
export const rowOf = (root: ParentNode, needle: string) =>
  ([...root.querySelectorAll('tbody tr, li, .ww-card, [role="row"], section')].filter((r) => text(r).includes(needle)).sort((a, b) => text(a).length - text(b).length)[0] as HTMLElement | undefined);

/** Everything the person can read: the routed page, a dialog outside it and the toast. */
export const visible = (el: Element) => `${text(el)} ${text(document.querySelector('[role="dialog"], dialog, .cdk-overlay-container'))} ${TestBed.inject(Toast).current()?.text ?? ''}`;

/** A bare zero as a value (not part of 2026, 10, 0.5 ...). */
export const BARE_ZERO = /(?<![\w.,])0(\.0+)?(?![\w.,%])/;

export const opIdOf = (r: TestRequest) => r.request.headers.get('X-Client-Operation-Id');

/** A problem body (status, title, code, detail, errors, traceId). */
export const problem = (status: number, code: string, errors: Record<string, string[]> = {}, detail = 'Refused.') =>
  ({ status, title: 'Refused', code, detail, errors, traceId: '00-e2e' });

export function flushProblem(r: TestRequest, status: number, code: string, errors: Record<string, string[]> = {}, detail?: string): void {
  r.flush(problem(status, code, errors, detail), { status, statusText: 'Refused' });
}
