import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';

/**
 * Run 9 R1 frontend (QA, red first: the screens do not exist yet). The calculation screens (thin admin screens, spec 6), reached through ONE lazy
 * parent the app declares at 'admin/calculations' (loadChildren, needs('calculations.view')), found at run time: while it is missing every test
 * lands on the blank page and fails on its own assertion (no import of a file that does not exist yet).
 * Routes: admin/calculations (scr-calc-list: registered calculations and parameter sets, "New run"), admin/calculations/sets/new and /sets/:id
 * (scr-calc-parameter-set-form: Save draft with calculations.edit; Approve with calculations.approve, never by the author; Withdraw),
 * admin/calculations/runs/:id (scr-calc-run-detail: inputs, results, version, parameter set, supersedes chain, Replay, Correct by addendum).
 * API (built in R1a, CalculationContracts.cs, camelCase): GET /calculations -> [{ name, version, citation, inputs, results, events }];
 * GET|POST /calculations/parameter-sets; POST .../{id}/approve | withdraw; POST /calculations/runs (X-Client-Operation-Id); GET /calculations/runs/{id};
 * POST /calculations/runs/{id}/replay -> { match, storedResults, replayedResults, storedResultHash, replayedResultHash }.
 * QA assumptions (one line each): forms carry data-ww-form calc-set and calc-run; inputs are typed as text (decimal strings, D3) and the run form
 * refuses a JSON-number-like value ("1e3") at the field before sending; the replay outcome reads "Replay matches" (or "does not match").
 */

const ME = 'u-me';

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: ME, name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions,
    sites: [{ id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' }],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));

async function request(http: HttpTestingController, url: string, method = 'GET', h?: { detectChanges(): void }): Promise<TestRequest> {
  for (let i = 0; i < 80; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick();
    h?.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) r.flush(table[path(r.request)] as object);
    await tick();
  }
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await tick();
    h.detectChanges();
  }
}

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const buttons = (root: ParentNode, name: RegExp) => [...root.querySelectorAll('button')].filter((b) => name.test(b.getAttribute('aria-label') || text(b))) as HTMLButtonElement[];
const button = (root: ParentNode, name: RegExp) => buttons(root, name)[0];

function field(root: ParentNode, label: RegExp): HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement | null {
  for (const l of [...root.querySelectorAll('label')]) {
    if (!label.test(text(l))) continue;
    const id = l.getAttribute('for');
    const c = id ? (root.querySelector(`[id="${id}"]`) ?? l.ownerDocument.getElementById(id)) : l.querySelector('input, select, textarea');
    if (c) return c as HTMLInputElement;
  }
  return null;
}

function fill(root: ParentNode, label: RegExp, value: string): void {
  const c = field(root, label);
  if (!c) throw new Error(`no field labelled ${label}`);
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

function choose(root: ParentNode, label: RegExp, option: RegExp): void {
  const s = field(root, label) as HTMLSelectElement | null;
  if (!s || s.tagName !== 'SELECT') throw new Error(`no select labelled ${label}`);
  const o = [...s.options].find((x) => option.test(x.value) || option.test(text(x)));
  if (!o) throw new Error(`no option ${option} in ${label}`);
  s.value = o.value;
  s.dispatchEvent(new Event('change', { bubbles: true }));
}

function form(root: ParentNode, key: string): HTMLFormElement {
  const f = root.querySelector(`form[data-ww-form="${key}"]`) ?? document.querySelector(`form[data-ww-form="${key}"]`);
  if (!f) throw new Error(`no form ${key}`);
  return f as HTMLFormElement;
}

@Component({ template: '' })
class Blank {}

function parentOf(p: string, list: Routes = appRoutes): Route | undefined {
  for (const r of list) {
    if (r.path === p && r.loadChildren) return r;
    const inner = r.children ? parentOf(p, r.children) : undefined;
    if (inner) return inner;
  }
  return undefined;
}

// ------------------------------------------------------------------------------------------------ fixtures (synthetic, the R1a contract)

const CALCS = [
  { name: 'ratio_annualized', version: 1, citation: 'fixture: rate = added / charge x 365 / days x 100', inputs: ['quantity_added', 'charge', 'period_start', 'period_end'], results: ['rate_percent'], events: ['limit_exceeded'] },
  { name: 'difference_from_reference', version: 1, citation: 'fixture: reading - reference', inputs: ['reading', 'reference'], results: ['difference', 'within_tolerance'], events: [] },
  { name: 'running_total', version: 1, citation: 'fixture: windowed sum', inputs: ['quantity'], results: ['total'], events: ['limit_exceeded'] },
];
const SET = (o: Record<string, unknown> = {}) => ({
  id: 'p1', code: 'test_pack.leak.default', calculation: 'ratio_annualized', calculationVersion: 1, setVersion: 1, parameters: { limit: '20.00', rounding_mode: 'half_away_from_zero', rounding_scale: '2' },
  citation: 'fixture', effectiveFrom: '2027-01-01', effectiveTo: null, status: 'draft', packCode: 'test_pack', createdBy: 'u-other', createdByName: 'Bea Approver', approvedBy: null, approvedByName: null, ...o,
});
const RUN = {
  id: 'r1', calculation: 'ratio_annualized', version: 1, parameterSetId: 'p1', parameterSetCode: 'test_pack.leak.default', inputs: { quantity_added: '6.000', charge: '120.000', period_start: '2027-01-01', period_end: '2027-03-15' },
  results: { rate_percent: '25.00' }, asOfDate: '2027-03-16', occurredAt: '2027-03-16T15:00:00Z', createdAt: '2027-04-10T15:00:00Z', actorKind: 'user', siteId: 's1',
  supersedesRunId: 'r0', supersededByRunId: null, correctionReason: 'Charge corrected from the service record', resultHash: 'abc', emittedEvents: ['calc.limit_exceeded'],
};
const COMMON = { '/api/v1/calculations': CALCS, '/api/v1/calculations/parameter-sets': [SET({ status: 'approved' })], '/api/v1/calculations/runs': [RUN], '/api/v1/calculations/runs/r1': RUN, '/api/v1/calculations/parameter-sets/p1': SET(), '/api/v1/sites': [] };

async function open(url: string, permissions: string[], table: Record<string, unknown> = {}) {
  const parent = parentOf('admin/calculations');
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(parent ? [{ path: 'admin/calculations', loadChildren: parent.loadChildren, canActivate: parent.canActivate } as Route] : []),
      { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  const all = { ...COMMON, ...table };
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, all);
  await nav;
  await settle(h);
  await pump(http, all, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

const ALL = ['calculations.view', 'calculations.create', 'calculations.edit', 'calculations.approve', 'calculations.administer'];

describe('scr-calc-list (PEN-06, admin/calculations)', () => {
  it('CALC_LIST_GivenRegistry_WhenOpened_ThenCalculationsWithVersionCitationAndParameterSets', async () => {
    const { el } = await open('/admin/calculations', ['calculations.view']);
    const all = text(el);
    for (const c of CALCS) expect(all).toContain(c.name);
    expect(all).toContain('fixture: windowed sum');
    expect(all).toContain('test_pack.leak.default');
  });

  it('CALC_LIST_GivenViewOnly_WhenOpened_ThenNoNewRunOrNewSet', async () => {
    const { el } = await open('/admin/calculations', ['calculations.view']);
    expect(text(el)).toContain('ratio_annualized');
    for (const b of [...buttons(el, /^New run$/), ...buttons(el, /^New parameter set$/)]) expect(b.disabled).toBe(true);
  });

  it('CALC_RUN_FORM_PEN08_GivenNumberLikeInput_WhenRun_ThenRefusedAtTheFieldAndNothingSent', async () => {
    const { el, h, http } = await open('/admin/calculations', ALL);
    button(el, /^New run$/)!.click();
    await settle(h);
    const f = form(el, 'calc-run');
    choose(f, /^Calculation/, /ratio_annualized/);
    await settle(h);
    fill(f, /^Quantity added/, '1e3');
    fill(f, /^Charge/, '120.000');
    await settle(h);
    button(f, /^Run$/)!.click();
    await settle(h);
    expect(field(f, /^Quantity added/)!.getAttribute('aria-invalid')).toBe('true');
    http.expectNone((r) => r.method === 'POST' && path(r) === '/api/v1/calculations/runs');
  });

  it('CALC_RUN_FORM_GivenValidInputs_WhenRun_ThenPostsDecimalStringsWithOperationIdAndOpensTheRun', async () => {
    const { el, h, http } = await open('/admin/calculations', ALL);
    button(el, /^New run$/)!.click();
    await settle(h);
    const f = form(el, 'calc-run');
    choose(f, /^Calculation/, /ratio_annualized/);
    await settle(h);
    fill(f, /^Quantity added/, '6.000');
    fill(f, /^Charge/, '120.000');
    fill(f, /^Period start/, '2027-01-01');
    fill(f, /^Period end/, '2027-03-15');
    await settle(h);
    button(f, /^Run$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/calculations/runs', 'POST', h);
    const body = req.request.body as { calculation: string; inputs: Record<string, unknown> };
    expect(body.calculation).toBe('ratio_annualized');
    expect(body.inputs['quantity_added']).toBe('6.000'); // a string, never a JSON number (D3)
    expect(req.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
  });
});

describe('scr-calc-parameter-set-form (PEN-06-AC4, admin/calculations/sets)', () => {
  it('CALC_SET_GivenNewSet_WhenSaveDraft_ThenPostsParametersAsStrings', async () => {
    const { el, h, http } = await open('/admin/calculations/sets/new', ALL);
    const f = form(el, 'calc-set');
    fill(f, /^Code/, 'test_pack.leak.default');
    choose(f, /^Calculation/, /ratio_annualized/);
    await settle(h);
    fill(f, /^Limit/, '20.00');
    fill(f, /^Citation/, 'fixture');
    fill(f, /^Effective from/, '2027-01-01');
    await settle(h);
    button(f, /^Save draft$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/calculations/parameter-sets', 'POST', h);
    const body = req.request.body as { code: string; parameters: Record<string, unknown> };
    expect(body.code).toBe('test_pack.leak.default');
    expect(body.parameters['limit']).toBe('20.00');
  });

  it('CALC_SET_GivenDraftByAnother_WhenApproved_ThenPostsApprove', async () => {
    const { el, h, http } = await open('/admin/calculations/sets/p1', ALL);
    expect(text(el)).toContain('20.00');
    button(el, /^Approve$/)!.click();
    await settle(h);
    await request(http, '/api/v1/calculations/parameter-sets/p1/approve', 'POST', h);
  });

  it('CALC_SET_GivenOwnDraft_WhenOpened_ThenApproveNotOfferedToTheAuthor', async () => {
    const { el } = await open('/admin/calculations/sets/p1', ALL, { '/api/v1/calculations/parameter-sets/p1': SET({ createdBy: ME, createdByName: 'Avery Admin' }) });
    expect(text(el)).toContain('test_pack.leak.default');
    const b = button(el, /^Approve$/);
    expect(!b || b.disabled, 'the author cannot approve').toBe(true);
    expect(button(el, /^Withdraw$/), 'the author may withdraw').toBeTruthy();
  });
});

describe('scr-calc-run-detail (PEN-06-AC1/AC2, admin/calculations/runs/:id)', () => {
  it('CALC_RUN_GivenRun_WhenOpened_ThenInputsResultsVersionSetAndSupersedesChain', async () => {
    const { el } = await open('/admin/calculations/runs/r1', ['calculations.view']);
    const all = text(el);
    for (const v of ['25.00', '6.000', '120.000', 'ratio_annualized', 'test_pack.leak.default', 'Charge corrected from the service record']) expect(all).toContain(v);
    expect([...el.querySelectorAll('a')].some((a) => /\/admin\/calculations\/runs\/r0$/.test(a.getAttribute('href') ?? '')), 'link to the superseded run').toBe(true);
  });

  it('CALC_RUN_PEN06_AC1_GivenRun_WhenReplayed_ThenShowsTheMatch', async () => {
    const { el, h, http } = await open('/admin/calculations/runs/r1', ['calculations.view', 'calculations.create']);
    button(el, /^Replay$/)!.click();
    await settle(h);
    (await request(http, '/api/v1/calculations/runs/r1/replay', 'POST', h)).flush({ match: true, storedResults: { rate_percent: '25.00' }, replayedResults: { rate_percent: '25.00' }, storedResultHash: 'abc', replayedResultHash: 'abc' });
    await settle(h);
    expect(text(el)).toMatch(/Replay matches/i);
  });

  it('CALC_RUN_PEN06_AC2_GivenRun_WhenOpened_ThenCorrectByAddendumAndNoEditOrDelete', async () => {
    const { el } = await open('/admin/calculations/runs/r1', ['calculations.view', 'calculations.create']);
    expect(button(el, /^Correct by addendum$/)).toBeTruthy();
    expect(button(el, /^(Edit|Delete)$/)).toBeUndefined();
  });
});
