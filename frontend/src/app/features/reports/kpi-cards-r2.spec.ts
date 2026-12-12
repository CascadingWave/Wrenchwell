import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { SettingsPage } from '../config/settings';
import { leaveGuard } from '../../shell/dirty';
import { REPORTS_ROUTES } from './reports.routes';
import {
  ACCESS_ADMIN, ACCESS_URL, ADMIN_PERMS, BARE_ZERO, Blank, KPIS_URL, KPI_URL, LIVE, LIVE_URL, NOT_AVAILABLE, TREND_URL, definition, links, open, pump, rowOf, seen, settle,
  signInAs, text, trend,
} from './reports-spec-kit';
import { ACCESS_SUPERVISOR_COSTS, SUPERVISOR_COST_PERMS, kpiListR2 } from './reports-spec-kit-r2';

/**
 * Run 6 R2b (QA, red first): the R2 additions to the KPI library rows ("cards") and the KPI trend, carried from R1 by the orchestrator's R2
 * rulings (r2_contract.md sections 0 and 1): RPT-08-AC6 the excluded counts on a card as the SERVER's line latest.excludedText ("12 records
 * excluded (imported 9, excluded flag 3)"; never composed on the client), RPT-08-AC4 / RPT-13-AC5 the "mixed rules" words only for a
 * roll-up whose window spans versions (latest.mixedRules, trend.mixedRules) and always the marker "Definition vN from <date>", RPT-13-AC7 and
 * K303 a no-data value says "No data" (never 0, never 100 percent), K302 the new cost KPI inv.scrap_cost reads "Not available for your role"
 * when restricted. Budgets (RPT-27) are reached from the KPI library: a link to /reports/budgets only when the server's access says
 * reports.administer (draftKpi) AND cost access (viewCosts not none) (K304). C-16: the organization settings screen shows a pointer
 * "KPI settings" to /reports/kpi/settings only when the server's GET /reports/access says catalog. Also the R2 route table (binding UI decisions).
 * QA assumptions (named in the report): the excluded line and the mixed-rules words sit in the KPI's library row; the Budgets link is a page
 * action (or on the cost KPI rows) with an href ending /reports/budgets.
 */

afterEach(() => { seen.length = 0; });

const LIB = '/reports/kpi';
const libTable = () => ({ [KPIS_URL]: kpiListR2() });

describe('scr-kpi-library, R2 cards (RPT-08-AC6, AC4; RPT-13-AC7; K302, K303, K304)', () => {
  it('RPT08_AC6_GivenExcludedCounts_WhenTheLibraryIsShown_ThenTheRowCarriesTheServerExcludedLineVerbatim', async () => {
    const { el } = await open(LIB, libTable());
    const row = rowOf(el, 'Overdue work orders')!;
    expect(text(row)).toContain('12 records excluded (imported 9, excluded flag 3)');
    expect(text(row), 'the latest value').toMatch(/\b23\b/);
  });

  it('RPT08_AC4_GivenAMixedRulesRollUp_WhenShown_ThenTheRowSaysMixedRulesAndOthersDoNot', async () => {
    const { el } = await open(LIB, libTable());
    expect(text(rowOf(el, 'Open work order backlog'))).toMatch(/mixed rules/i);
    expect(text(rowOf(el, 'Overdue work orders'))).not.toMatch(/mixed rules/i);
  });

  it('RPT13_AC7_K303_GivenNoData_WhenShown_ThenNoDataNeverZeroOrHundredPercent', async () => {
    const { el } = await open(LIB, libTable());
    const row = rowOf(el, 'Schedule compliance')!;
    expect(text(row)).toMatch(/No data/);
    expect(text(row)).not.toMatch(/(?<![\d.])(0|100)(\.0+)?\s?%/);
  });

  it('K302_GivenTheScrapCostKpiRestricted_WhenShown_ThenNotAvailableForYourRoleAndNoFigure', async () => {
    const { el } = await open(LIB, libTable(), ['reports.view', 'reports.create', 'reports.export', 'work_orders.view'], { ...ACCESS_ADMIN, viewCosts: 'none' });
    const row = rowOf(el, 'Scrap cost')!;
    expect(row, 'inv.scrap_cost row (K302)').toBeTruthy();
    expect(text(row)).toContain(NOT_AVAILABLE);
    expect(text(row).replace('inv.scrap_cost', '').replace(/\bv1\b/, '').replace(/\d{4}-\d{2}-\d{2}/g, '')).not.toMatch(BARE_ZERO);
  });

  it('K304_GivenAnAdministratorWithCosts_WhenTheLibraryIsShown_ThenALinkToBudgets', async () => {
    const { el } = await open(LIB, libTable());
    expect(links(el, /\/reports\/budgets$/).length).toBeGreaterThan(0);
  });

  it('K304_GivenASupervisorWithViewCostsButNoAdminister_WhenTheLibraryIsShown_ThenNoBudgetsLink', async () => {
    const { el } = await open(LIB, libTable(), SUPERVISOR_COST_PERMS, ACCESS_SUPERVISOR_COSTS);
    expect(links(el, /\/reports\/budgets$/).length).toBe(0);
  });

  it('K304_GivenAnAdministratorWithoutCostAccess_WhenTheLibraryIsShown_ThenNoBudgetsLink', async () => {
    const { el } = await open(LIB, libTable(), ADMIN_PERMS.filter((p) => p !== 'work_orders.view_costs'), { ...ACCESS_ADMIN, viewCosts: 'none' });
    expect(links(el, /\/reports\/budgets$/).length).toBe(0);
  });
});

describe('scr-kpi-trend, R2 mixed rules (RPT-08-AC4, RPT-13-AC5, C-04)', () => {
  const CODE = 'wo.overdue_count';
  const URL = `/reports/kpi/${CODE}/trend`;
  const base = (t: unknown) => ({ [KPI_URL(CODE)]: definition(), [TREND_URL(CODE)]: t, [LIVE_URL(CODE)]: LIVE });

  it('RPT13_AC5_GivenAWindowSpanningVersions_WhenShown_ThenMixedRulesAndTheMarkerDefinitionV2From', async () => {
    const { el } = await open(URL, base(trend({ mixedRules: true })));
    expect(text(el)).toMatch(/mixed rules/i);
    expect(text(el)).toContain('Definition v2 from 2026-11-08');
  });

  it('C04_GivenOneVersionInTheWindow_WhenShown_ThenTheMarkerStaysButNoMixedRulesWords', async () => {
    const { el } = await open(URL, base(trend({ mixedRules: false })));
    expect(text(el)).toContain('Definition v2 from 2026-11-08');
    expect(text(el)).not.toMatch(/mixed rules/i);
  });

  it('RPT08_AC6_GivenTheLiveValueCarriesAnExcludedLine_WhenShown_ThenTheServerLineIsPrinted', async () => {
    const live = { ...LIVE, excluded: { imported: 2 }, excludedText: '2 records excluded (imported 2)' };
    const { el } = await open(URL, { ...base(trend()), [LIVE_URL(CODE)]: live });
    expect(text(el)).toContain('2 records excluded (imported 2)');
  });
});

describe('REPORTS_ROUTES, Run 6 R2 children (binding UI decisions)', () => {
  const R2: [string, RegExp][] = [
    ['budgets', /^Budgets - Wrenchwell$/],
    ['data-quality', /^Data quality - Wrenchwell$/],
    ['compliance', /^Compliance reports - Wrenchwell$/],
    ['compliance/:code', /- Wrenchwell$/],
  ];

  it('R6R2_ROUTES_GivenTheTable_WhenRead_ThenTheFourR2ChildrenAreLazyCatalogGuardedLeaveGuardedAndTitled', async () => {
    for (const [p, title] of R2) {
      const r = REPORTS_ROUTES.filter((x) => x.path === p);
      expect(r.length, `exactly one '${p}'`).toBe(1);
      expect(r[0].component, `${p} is not eager`).toBeUndefined();
      expect(typeof r[0].loadComponent, `${p} loadComponent`).toBe('function');
      expect(String(r[0].title ?? ''), `${p} title`).toMatch(title);
      expect((r[0].canActivate ?? []).length, `${p} guarded beyond reports.view`).toBeGreaterThan(0);
      expect(r[0].canDeactivate ?? [], `${p} leave guard`).toContain(leaveGuard);
    }
    const paths = REPORTS_ROUTES.map((r) => r.path ?? '');
    expect(paths.indexOf('compliance'), 'the list before the code parameter').toBeLessThan(paths.indexOf('compliance/:code'));
  });
});

// ================================================================================================ C-16: organization settings pointer

describe('scr-plt-orgsettings-detail, C-16 pointer "KPI settings"', () => {
  const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };
  const SETTINGS = {
    id: 'cfg1', organization: { ...ORG, status: 'active' }, licenseeDisplayName: 'Acme Facilities Inc.',
    branding: { licenseeDisplayName: 'Acme Facilities Inc.', topBar: 'brand', hasLogo: false, logoName: null, logoContentType: null },
    policy: { passwordMinLength: 12, passwordHistoryDepth: 5, passwordAgingDays: null, lockoutThreshold: 5, lockoutMinutes: 15, sessionIdleMinutes: 30, sessionAbsoluteMinutes: 720, importDraftDays: 30 },
    diagnosticsOptIn: false, ssoEnabled: false, creatorCannotApprove: true, mailSecretSet: false, rowVersion: 7,
    platformDefaults: [{ key: 'session.idle_minutes', number: 30, bool: null, unit: 'minutes', citation: 'Platform security baseline', version: 1, effectiveFrom: '2026-01-01' }],
    topBarPalette: ['brand', 'tint', 'info'], updatedAt: '2026-10-29T14:02:00Z', updatedByName: 'Ada Admin',
  };
  const MAIL = { host: 'smtp.example.test', port: 587, security: 'starttls', senderName: 'Wrenchwell', senderAddress: 'ww@example.test', accountName: 'ww', secretSet: true, rowVersion: 3 };

  async function openSettings(permissions: string[], catalog: boolean): Promise<{ el: HTMLElement; http: HttpTestingController; asked: () => number }> {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
        { path: 'admin/settings', component: SettingsPage }, { path: 'reports', children: REPORTS_ROUTES }, { path: '**', component: Blank }])],
    });
    const http = TestBed.inject(HttpTestingController);
    signInAs(permissions);
    let n = 0;
    const table = { '/api/v1/settings': SETTINGS, '/api/v1/settings/mail': MAIL, [ACCESS_URL]: () => { n++; return { ...ACCESS_ADMIN, catalog }; } };
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/admin/settings');
    await pump(http, table);
    await nav;
    await settle(h);
    await pump(http, table, 4);
    await settle(h);
    return { el: h.routeNativeElement as HTMLElement, http, asked: () => n };
  }

  const pointer = (el: HTMLElement) => [...el.querySelectorAll('a[href]')].filter((a) => /\/reports\/kpi\/settings$/.test(a.getAttribute('href') ?? ''));

  it('C16_GivenTheServerSaysCatalog_WhenOrganizationSettingsIsShown_ThenAKpiSettingsPointer', async () => {
    const { el } = await openSettings(['organization.view', 'organization.edit', 'reports.view', 'reports.administer'], true);
    const p = pointer(el);
    expect(p.length).toBe(1);
    expect(text(p[0])).toBe('KPI settings');
  });

  it('C16_GivenTheServerSaysNo_WhenOrganizationSettingsIsShown_ThenNoPointer', async () => {
    const { el } = await openSettings(['organization.view', 'reports.view'], false);
    expect(pointer(el).length).toBe(0);
  });

  it('C16_GivenNoReportsView_WhenOrganizationSettingsIsShown_ThenNoAccessRequestAndNoPointer', async () => {
    const { el, asked } = await openSettings(['organization.view', 'organization.edit'], true);
    expect(asked(), 'no GET /reports/access without reports.view').toBe(0);
    expect(pointer(el).length).toBe(0);
  });
});
