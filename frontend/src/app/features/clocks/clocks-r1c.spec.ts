import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { ClkTemplateList } from './clk-template-list';
import { ClkTemplateForm } from './clk-template-form';
import { ClkWoPanel } from './clk-wo-panel';

/**
 * Run 4 R1c frontend (QA, red first; the components do not exist yet, so an import error is the expected red).
 * Contract: brief qa_r1c "Component contract" (ClkTemplateList, ClkTemplateForm, ClkWoPanel); API shapes: ClockEndpoints.cs and
 * ClockContracts.cs (JSON camelCase). Mockups: scr-clk-template-list, scr-clk-template-form, scr-clk-wo-panel.
 * ACs: PEN-01-AC12 (Try it saves nothing, exact notice), PEN-01-AC13 (clocks.view only: no create), PMS-21-AC2 (chain shown),
 * AC3 (extension beyond the cap: inline error), AC4 (old start and due stay visible), AC6 (site zone label on the panel dates).
 * Developer ruling R1c (mockups are the sole UI source): list "Add template", columns Template / Rule / Cap / Version / Status (Regulated
 * chip); form buttons "Save" (new), "Save as new version" (existing, reason), "Retire template" (dialog, reason), "Cancel"; Try it panel
 * button "Calculate" (or "Try it"); panel table "Clocks on this work order" (Clock / Started / Target / Due / State) with the CK-C2 verb
 * buttons in a row-actions area under the table. The form fields stay the Clocks spec 4.1 version fields (finding F30).
 * QA assumptions (selectors, one line each):
 * - "disabled with a reason" = the control is disabled and aria-describedby names an element with text (UX1 rule 9.4, ww-main-action).
 * - a verb button is looked up in the clock's row first, else in the panel; a shared Request extension dialog with a Clock select gets the clock chosen.
 * - a zone label is the IANA id or its abbreviation (America/Chicago, CST, CT; Pacific/Auckland, NZDT, NZST).
 * - dates may render yyyy-MM-dd or "d MMM yyyy"; both are accepted.
 * - "Link n of chain": n is not pinned (linkIndex or linkIndex + 1); the text appears only on a chained clock (linkIndex > 0).
 */

const ME = 'u-me';
const OTHER = 'u-other';

function signInAs(permissions: string[], userId = ME): void {
  TestBed.inject(Session).me.set({
    user: { id: userId, name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions,
    sites: [{ id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' }],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 60; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

/** Answers every open GET whose path is in the table (other requests stay open for the test to take). */
async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) r.flush(table[path(r.request)] as object);
    await new Promise((r) => setTimeout(r, 0));
  }
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

function buttons(root: ParentNode, name: RegExp): HTMLButtonElement[] {
  return [...root.querySelectorAll('button')].filter((b) => name.test(text(b))) as HTMLButtonElement[];
}

function button(root: ParentNode, name: RegExp): HTMLButtonElement | undefined {
  return buttons(root, name)[0];
}

/** The control a label names (label[for] or a nested control). */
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

/** Selects the first option whose value or text matches. */
function choose(root: ParentNode, label: RegExp, option: RegExp): void {
  const s = field(root, label) as HTMLSelectElement | null;
  if (!s || s.tagName !== 'SELECT') throw new Error(`no select labelled ${label}`);
  const o = [...s.options].find((x) => option.test(x.value) || option.test(text(x)));
  if (!o) throw new Error(`no option ${option} in ${label}`);
  s.value = o.value;
  s.dispatchEvent(new Event('change', { bubbles: true }));
}

function check(root: ParentNode, label: RegExp, on = true): void {
  const c = field(root, label) as HTMLInputElement | null;
  if (c && c.type === 'checkbox') {
    if (c.checked !== on) c.click();
    return;
  }
  const b = button(root, label);
  if (!b) throw new Error(`no toggle ${label}`);
  b.click();
}

function disabledWithReason(root: ParentNode, b: HTMLButtonElement | HTMLInputElement | undefined | null, what: string): void {
  expect(b, `${what} is shown`).toBeTruthy();
  expect(b!.disabled, `${what} is disabled`).toBe(true);
  const ids = (b!.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean);
  const why = ids.map((id) => text(root.querySelector(`[id="${id}"]`) ?? b!.ownerDocument.getElementById(id))).join(' ');
  expect(why.length, `${what} names its reason`).toBeGreaterThan(0);
}

/** Absent, or disabled with a reason. */
function notOffered(root: ParentNode, name: RegExp, what: string): void {
  const b = button(root, name);
  if (b) disabledWithReason(root, b, what);
}

function form(root: ParentNode, key: string): HTMLFormElement {
  const f = root.querySelector(`form[data-ww-form="${key}"]`) ?? document.querySelector(`form[data-ww-form="${key}"]`);
  if (!f) throw new Error(`no form ${key}`);
  return f as HTMLFormElement;
}

const CHICAGO = /America\/Chicago|\bC[SD]?T\b/;
const AUCKLAND = /Pacific\/Auckland|\bNZ[SD]?T\b/;
const date = (iso: string) => {
  const [y, m, d] = iso.split('-').map(Number);
  const mon = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'][m - 1];
  return new RegExp(`${iso}|\\b${d} ${mon} ${y}\\b`);
};
const problem = (errors: Record<string, string[]>) => ({ type: 'about:blank', title: 'One or more validation errors occurred.', status: 422, errors });
const unprocessable = { status: 422, statusText: 'Unprocessable Entity' };

// ------------------------------------------------------------------------------------------------ fixtures (ClockContracts.cs)

const SUMMARY = (o: Record<string, unknown>) => ({
  id: 't1', code: 'LEAK-30', name: 'Leak repair', state: 'active', regulated: true, currentVersion: 2, kind: 'capped', length: 30, unit: 'days', effectiveFrom: '2026-10-01', ...o,
});
const LIST = { items: [SUMMARY({}), SUMMARY({ id: 't2', code: 'VER-10', name: 'Leak verification', regulated: false, currentVersion: 1, kind: 'duration', length: 10 })] };
const RETIRED = SUMMARY({ id: 't3', code: 'OLD-8', name: 'Old response clock', state: 'retired', currentVersion: 3, kind: 'working_days', length: 8, unit: 'working_days' });

const VERSION = (n: number, o: Record<string, unknown> = {}) => ({
  id: `v${n}`, version: n, kind: 'capped', unit: 'days', length: 30, capDays: 120, capAnchor: 'start', fixedMonth: null, fixedDay: null, fixedYearOffset: 0,
  startDayCounts: false, endInclusive: true, roll: 'forward', citation: '40 CFR 60.482-7', effectiveFrom: '2026-10-01', effectiveTo: n === 1 ? '2026-10-31' : null,
  warnLeadDays: [7, 1], escalationRoleId: null, extensionMaxCount: 1, extensionCapDays: 60, publishedBy: ME, publishedByName: 'Avery Admin',
  publishedAt: '2026-10-01T14:00:00Z', reason: n === 1 ? 'First version' : 'Cap from the 2026 rule', ...o,
});
const TEMPLATE = {
  id: 't1', code: 'LEAK-30', name: 'Leak repair', state: 'active', regulated: true, startEventCode: null, nextTemplateId: 't2', rowVersion: 3,
  current: VERSION(2), versions: [VERSION(2), VERSION(1)],
};
const SITES = [{ id: 's1', name: 'Northgate Plant', shortCode: 'NG1', addressLine1: '100 Example Way', city: 'Springfield', region: 'IL', country: 'US', timeZone: 'America/Chicago', status: 'active' }];
const COMMON = { '/api/v1/sites': SITES, '/api/v1/time-zones': ['America/Chicago', 'Pacific/Auckland'], '/api/v1/clocks/templates': LIST };

function bed(): HttpTestingController {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'clocks/templates', component: ClkTemplateList },
      { path: 'clocks/templates/new', component: ClkTemplateForm },
      { path: 'clocks/templates/:id', component: ClkTemplateForm },
    ])],
  });
  return TestBed.inject(HttpTestingController);
}

async function open(http: HttpTestingController, url: string, table: Record<string, unknown> = {}): Promise<{ el: HTMLElement; h: RouterTestingHarness }> {
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, { ...COMMON, ...table });
  await nav;
  await settle(h);
  await pump(http, { ...COMMON, ...table }, 3);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h };
}

// ================================================================================================ scr-clk-template-list

describe('scr-clk-template-list (ClkTemplateList, PEN-01, PMS-20)', () => {
  it('CLK_LIST_GivenTemplates_WhenOpened_ThenTitleColumnsAndOneRowPerActiveTemplate', async () => {
    const http = bed();
    signInAs(['clocks.view', 'clocks.administer']);
    const { el } = await open(http, '/clocks/templates');
    expect(text(el.querySelector('h1'))).toBe('Clock templates');
    const heads = [...el.querySelectorAll('thead th')].map((th) => text(th));
    // mockup header order (Developer ruling R1c-1): Template, Rule, Cap, Version, Status
    const want = ['Template', 'Rule', 'Cap', 'Version', 'Status'];
    const idx = want.map((h) => heads.findIndex((x) => x.startsWith(h)));
    for (let i = 0; i < want.length; i++) expect(idx[i], `column ${want[i]}`).toBeGreaterThanOrEqual(0);
    expect([...idx].sort((a, b) => a - b)).toEqual(idx);
    const rows = [...el.querySelectorAll('tbody tr')].map((r) => text(r));
    expect(rows.length).toBe(2);
    expect(rows[0]).toContain('Leak repair');
    expect(rows[0]).toContain('LEAK-30');
    expect(rows[0]).toMatch(/\b30 days\b/);
    expect(rows[0]).toMatch(/\bv?2\b/);
    expect(rows[0]).toMatch(/Active/);
    expect(rows[0]).toMatch(/Regulated/);
    expect(rows[1]).toMatch(/\b10 days\b/);
    expect(rows[1]).not.toMatch(/Regulated/);
    expect(rows.join(' ')).not.toContain('OLD-8');
  });

  it('CLK_LIST_GivenAWorkingDayTemplate_WhenShown_ThenTheRuleReadsWorkingDays', async () => {
    const http = bed();
    signInAs(['clocks.view', 'clocks.administer']);
    const { el } = await open(http, '/clocks/templates', { '/api/v1/clocks/templates': { items: [SUMMARY({ id: 't5', code: 'WD-5', name: 'Five working days', kind: 'working_days', length: 5, unit: 'working_days', regulated: false })] } });
    expect(text(el.querySelector('tbody tr'))).toMatch(/\b5 working days\b/);
  });

  it('CLK_LIST_GivenShowRetired_WhenTicked_ThenAsksIncludeRetiredAndListsTheRetiredTemplate', async () => {
    const http = bed();
    signInAs(['clocks.view', 'clocks.administer']);
    const { el, h } = await open(http, '/clocks/templates');
    check(el, /Show retired/);
    await settle(h);
    const again = await request(http, '/api/v1/clocks/templates');
    expect(again.request.params.get('includeRetired')).toBe('true');
    again.flush({ items: [...LIST.items, RETIRED] });
    await settle(h);
    const rows = [...el.querySelectorAll('tbody tr')].map((r) => text(r));
    expect(rows.length).toBe(3);
    expect(rows.find((r) => r.includes('OLD-8'))).toMatch(/Retired/);
  });

  it('CLK_LIST_PEN01_AC13_GivenClocksViewOnly_WhenOpened_ThenAddTemplateIsDisabledWithAReasonAndNoLink', async () => {
    const http = bed();
    signInAs(['clocks.view']);
    const { el } = await open(http, '/clocks/templates');
    expect(el.querySelector('a[href="/clocks/templates/new"]')).toBeNull();
    disabledWithReason(el, button(el, /^Add template$/), 'Add template');
  });

  it('CLK_LIST_GivenClocksAdminister_WhenOpened_ThenAddTemplateLinksToTheNewForm', async () => {
    const http = bed();
    signInAs(['clocks.view', 'clocks.administer']);
    const { el } = await open(http, '/clocks/templates');
    const add = [...el.querySelectorAll('a, button')].find((x) => text(x) === 'Add template') as HTMLAnchorElement | HTMLButtonElement | undefined;
    expect(add, 'Add template').toBeTruthy();
    if (add instanceof HTMLButtonElement) expect(add.disabled).toBe(false);
    else expect(add!.getAttribute('href')).toBe('/clocks/templates/new');
  });
});

// ================================================================================================ scr-clk-template-form

/** The Try it panel's button: the mockup says "Calculate"; "Try it" is accepted (Developer ruling R1c-1). */
const TRY = /^(Calculate|Try it)$/;

/** Fills the rule of a 30 day duration template on the form. */
function fillRule(el: HTMLElement, code = 'LEAK-30'): HTMLFormElement {
  const f = form(el, 'clk-template-form');
  fill(f, /^Code/, code);
  fill(f, /^Name/, 'Leak repair');
  choose(f, /^Kind/, /^duration$|Duration/);
  fill(f, /^Length/, '30');
  choose(f, /^Unit/, /^days$|^Days$/);
  return f;
}

describe('scr-clk-template-form (ClkTemplateForm, PEN-01-AC12, PMS-21)', () => {
  it('CLK_FORM_GivenANewTemplate_WhenTheServerRefusesWith422_ThenEachMessageShowsAtItsFieldAndTheFieldIsMarkedInvalid', async () => {
    const http = bed();
    signInAs(['clocks.view', 'clocks.administer']);
    const { el, h } = await open(http, '/clocks/templates/new');
    expect(text(el.querySelector('h1'))).toBe('Clock template');
    const f = fillRule(el);
    await settle(h);
    expect(button(f, /^Save as new version$/), 'a new template is saved with "Save"').toBeUndefined();
    button(f, /^Save$/)!.click();
    await settle(h);
    const post = await request(http, '/api/v1/clocks/templates', 'POST');
    const body = post.request.body as { code: string; name: string; version: { kind: string; length: number; unit: string } };
    expect(body.code).toBe('LEAK-30');
    expect(body.version.length).toBe(30);
    expect(body.version.kind).toBe('duration');
    post.flush(problem({ length: ['The length can be at most 3650.'], citation: ['A regulated clock needs the citation of its rule.'] }), unprocessable);
    await settle(h);
    const f2 = form(el, 'clk-template-form');
    expect(text(f2)).toContain('The length can be at most 3650.');
    expect(text(f2)).toContain('A regulated clock needs the citation of its rule.');
    expect(field(f2, /^Length/)!.getAttribute('aria-invalid')).toBe('true');
    expect(field(f2, /^Citation/)!.getAttribute('aria-invalid')).toBe('true');
  });

  it('CLK_FORM_PEN01_AC12_GivenUnsavedRule_WhenTryIt_ThenDueWithZoneExplanationAndTheExactNoticeAndNothingSaved', async () => {
    const http = bed();
    signInAs(['clocks.view', 'clocks.administer']);
    const { el, h } = await open(http, '/clocks/templates/new');
    fillRule(el);
    const t = form(el, 'clk-template-try');
    expect(field(t, /^Second date/), 'Second date only when counting from the second date').toBeNull();
    choose(t, /^Site/, /s1|Northgate/);
    fill(t, /^Start date/, '2026-03-01');
    await settle(h);
    button(t, TRY)!.click();
    await settle(h);
    const tr = await request(http, '/api/v1/clocks/templates/try', 'POST');
    const body = tr.request.body as { siteId: string; startLocalDate: string; secondInputLocalDate?: string | null; version: { length: number; kind: string; unit: string } };
    expect(body.siteId).toBe('s1');
    expect(body.startLocalDate).toBe('2026-03-01');
    expect(body.secondInputLocalDate ?? null).toBeNull();
    expect(body.version.length).toBe(30);
    expect(body.version.kind).toBe('duration');
    tr.flush({
      due: '2026-03-31', cap: null, capWon: false, completeBefore: null, siteTimeZone: 'America/Chicago', calendarAssumed: false,
      explanation: ['Start Sun 1 Mar 2026 not counted; + 30 days = Tue 31 Mar 2026', 'Tuesday, working day; no roll needed', 'Due Tue 31 Mar 2026'],
      notice: 'Not saved. This does not create a clock.',
    });
    await settle(h);
    const panel = form(el, 'clk-template-try').closest('.ww-card') ?? form(el, 'clk-template-try');
    const shown = text(panel);
    expect(shown).toMatch(date('2026-03-31'));
    expect(shown).toMatch(CHICAGO);
    expect(shown).toContain('Tuesday, working day; no roll needed');
    expect(shown).toContain('Not saved. This does not create a clock.');
    // PEN-01-AC12: Try it never saves the template
    http.expectNone((r) => r.method !== 'GET' && path(r) === '/api/v1/clocks/templates');
    http.expectNone((r) => r.method === 'POST' && /\/versions$/.test(path(r)));
  });

  it('CLK_FORM_GivenCountsFromTheSecondDate_WhenChosen_ThenTryItAsksForTheSecondDateAndSendsIt', async () => {
    const http = bed();
    signInAs(['clocks.view', 'clocks.administer']);
    const { el, h } = await open(http, '/clocks/templates/new');
    const f = fillRule(el);
    choose(f, /^Counts from/, /second/i);
    await settle(h);
    const t = form(el, 'clk-template-try');
    choose(t, /^Site/, /s1|Northgate/);
    fill(t, /^Start date/, '2026-03-01');
    fill(t, /^Second date/, '2026-03-10');
    await settle(h);
    button(t, TRY)!.click();
    await settle(h);
    const tr = await request(http, '/api/v1/clocks/templates/try', 'POST');
    const body = tr.request.body as { secondInputLocalDate: string; version: { capAnchor: string } };
    expect(body.secondInputLocalDate).toBe('2026-03-10');
    expect(body.version.capAnchor).toBe('second_input');
  });

  it('CLK_FORM_PMS21_AC5_GivenAnExistingTemplate_WhenSaveAsNewVersionWithoutReason_ThenRefusedAtTheReasonAndWithAReasonPostsTheVersionWithRowVersion', async () => {
    const http = bed();
    signInAs(['clocks.view', 'clocks.administer']);
    const { el, h } = await open(http, '/clocks/templates/t1', { '/api/v1/clocks/templates/t1': TEMPLATE });
    const f = form(el, 'clk-template-form');
    expect((field(f, /^Code/) as HTMLInputElement).value).toBe('LEAK-30');
    expect(button(f, /^Save$/), 'an existing template is never saved over').toBeUndefined();
    expect(button(f, /^Cancel$/) ?? [...f.querySelectorAll('a')].find((a) => text(a) === 'Cancel'), 'Cancel').toBeTruthy();
    // the versions table lists each published version
    const versions = [...el.querySelectorAll('table')].find((t) => [...t.querySelectorAll('th')].some((th) => /^Version/.test(text(th))));
    expect(versions, 'versions table').toBeTruthy();
    expect(versions!.querySelectorAll('tbody tr').length).toBe(2);
    expect(text(versions)).toContain('Cap from the 2026 rule');

    fill(f, /^Length/, '45');
    await settle(h);
    button(el, /^Save as new version$/)!.click();
    await settle(h);
    // a dialog may ask for the reason: confirm it empty
    const confirm = buttons(document.body, /^(Save( as new version)?|Publish)$/).filter((b) => b.closest('[role="dialog"], dialog'));
    if (confirm.length) confirm[confirm.length - 1].click();
    await settle(h);
    http.expectNone((r) => r.method === 'POST' && path(r) === '/api/v1/clocks/templates/t1/versions');
    expect(text(document.body)).toMatch(/reason/i);

    fill(document.body, /^Reason/, 'Length from the 2026 permit');
    await settle(h);
    const again = buttons(document.body, /^(Save( as new version)?|Publish)$/);
    again[again.length - 1].click();
    await settle(h);
    const post = await request(http, '/api/v1/clocks/templates/t1/versions', 'POST');
    const body = post.request.body as { reason: string; rowVersion: number; version: { length: number } };
    expect(body.reason).toBe('Length from the 2026 permit');
    expect(body.rowVersion).toBe(3);
    expect(body.version.length).toBe(45);
  });

  it('CLK_FORM_GivenAnExistingTemplate_WhenRetireTemplate_ThenADialogAsksForAReasonAndPostsRetireWithRowVersion', async () => {
    const http = bed();
    signInAs(['clocks.view', 'clocks.administer']);
    const { el, h } = await open(http, '/clocks/templates/t1', { '/api/v1/clocks/templates/t1': TEMPLATE });
    button(el, /^Retire template$/)!.click();
    await settle(h);
    const dialog = document.querySelector('[role="dialog"], dialog');
    expect(dialog, 'retire dialog').toBeTruthy();
    const go = () => buttons(dialog!, /^Retire( template)?$/).pop()!.click();
    go();
    await settle(h);
    http.expectNone((r) => r.method === 'POST' && /\/retire$/.test(path(r)));
    fill(dialog!, /^Reason/, 'Replaced by the 2027 rule');
    await settle(h);
    go();
    await settle(h);
    const post = await request(http, '/api/v1/clocks/templates/t1/retire', 'POST');
    expect(post.request.body).toEqual({ reason: 'Replaced by the 2027 rule', rowVersion: 3 });
  });

  it('CLK_FORM_PEN01_AC13_GivenClocksViewOnly_WhenAnExistingTemplateOpens_ThenSaveAsNewVersionAndRetireAreNotOffered', async () => {
    const http = bed();
    signInAs(['clocks.view']);
    const { el } = await open(http, '/clocks/templates/t1', { '/api/v1/clocks/templates/t1': TEMPLATE });
    notOffered(el, /^Save as new version$/, 'Save as new version');
    notOffered(el, /^Retire/, 'Retire template');
    http.expectNone((r) => r.method === 'POST');
  });
});

// ================================================================================================ scr-clk-wo-panel

const EXT = (o: Record<string, unknown> = {}) => ({
  id: 'x1', status: 'requested', requestedBy: ME, requestedByName: 'Avery Admin', requestedAt: '2026-11-05T15:00:00Z', requestDate: '2026-11-05',
  newDueLocalDate: '2026-11-30', reason: 'Parts on order', decidedBy: null, decidedByName: null, decidedAt: null, decisionReason: null, ...o,
});
const CLOCK = (o: Record<string, unknown> = {}) => ({
  id: 'c1', templateId: 't1', templateCode: 'LEAK-30', templateName: 'Leak repair', version: 1, startEventRef: 'leak_found', startedAt: '2026-11-02T15:00:00Z',
  startLocalDate: '2026-11-02', siteTzId: 'America/Chicago', dueLocalDate: '2026-12-02', capLocalDate: '2027-03-02', completeBefore: null, status: 'satisfied', regulated: true,
  linkIndex: 0, chainParentClockId: null, explanation: ['Start Mon 2 Nov 2026 not counted; + 30 days = Wed 2 Dec 2026', 'Due Wed 2 Dec 2026'], satisfiedAt: '2026-11-14T16:00:00Z',
  late: false, closedReasonText: null, daysRemaining: 0, rowVersion: 2, extensions: [], corrections: [], ...o,
});
const PANEL = {
  response: { state: 'running', startedAt: '2026-11-05T15:00:00Z', targetMinutes: 240, remainingMinutes: 160, breachedAt: null, basis: 'wall', calendarFallback: false, responseMetAt: null },
  deadlines: [
    CLOCK(),
    CLOCK({
      id: 'c2', templateId: 't2', templateCode: 'VER-10', templateName: 'Leak verification', version: 1, startedAt: '2026-11-14T16:00:00Z', startLocalDate: '2026-11-14',
      dueLocalDate: '2026-11-24', capLocalDate: null, status: 'running', regulated: false, linkIndex: 1, chainParentClockId: 'c1', satisfiedAt: null, daysRemaining: 19, rowVersion: 1,
      explanation: ['Start Sat 14 Nov 2026 not counted; + 10 days = Tue 24 Nov 2026', 'Due Tue 24 Nov 2026'], extensions: [EXT()],
    }),
    CLOCK({
      id: 'c3', templateId: 't4', templateCode: 'NZ-14', templateName: 'Auckland permit window', version: 2, startedAt: '2026-12-31T10:30:00Z', startLocalDate: '2026-12-31',
      siteTzId: 'Pacific/Auckland', dueLocalDate: '2027-01-14', capLocalDate: null, status: 'breached', regulated: true, satisfiedAt: null, daysRemaining: 0, rowVersion: 4,
      explanation: ['Due Thu 14 Jan 2027'],
      corrections: [{
        id: 'k1', oldStartedAt: '2026-12-30T10:30:00Z', oldStartLocalDate: '2026-12-30', oldDueLocalDate: '2027-01-13', newStartedAt: '2026-12-31T10:30:00Z',
        newStartLocalDate: '2026-12-31', newDueLocalDate: '2027-01-14', reason: 'Start entered a day early', correctedBy: ME, correctedByName: 'Avery Admin', recordedAt: '2027-01-02T01:00:00Z',
      }],
    }),
    CLOCK({ id: 'c4', templateId: 't5', templateCode: 'EXT-60', templateName: 'Extended repair', status: 'extended', linkIndex: 0, satisfiedAt: null, daysRemaining: 40,
      extensions: [EXT({ id: 'x2', status: 'approved', decidedBy: OTHER, decidedByName: 'Sid Supervisor', decidedAt: '2026-11-06T15:00:00Z', decisionReason: 'Agreed' })] }),
    CLOCK({ id: 'c5', templateId: 't6', templateCode: 'CLS-5', templateName: 'Closed window', status: 'closed', closedReasonText: 'Work cancelled', satisfiedAt: null }),
  ],
};

function panelBed(): HttpTestingController {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
  return TestBed.inject(HttpTestingController);
}

async function mountPanel(http: HttpTestingController, body: unknown = PANEL) {
  const fixture = TestBed.createComponent(ClkWoPanel);
  fixture.componentRef.setInput('workOrderId', 'w1');
  fixture.detectChanges();
  (await request(http, '/api/v1/work-orders/w1/clocks')).flush(body as object);
  await settle(fixture);
  await pump(http, { ...COMMON }, 3);
  await settle(fixture);
  return { el: fixture.nativeElement as HTMLElement, f: fixture };
}

/** The element of one clock (row, card or list item) holding the template name. */
function line(el: HTMLElement, name: string, withButton?: RegExp): HTMLElement {
  const all = [...el.querySelectorAll('tr, li, article, .ww-card, section, tbody, div')].filter((x) => text(x).includes(name)) as HTMLElement[];
  expect(all.length, `a line for ${name}`).toBeGreaterThan(0);
  const pool = withButton ? all.filter((x) => button(x, withButton)) : all.filter((x) => x.matches('tr, li, article, .ww-card, section'));
  return (pool.length ? pool : all).sort((a, b) => text(a).length - text(b).length)[0];
}

describe('scr-clk-wo-panel (ClkWoPanel, PMS-21)', () => {
  it('CLK_PANEL_GivenClocks_WhenShown_ThenTheMockupTableClockStartedTargetDueStateWithTheResponseAndEachDeadlineRow', async () => {
    const http = panelBed();
    signInAs(['work_orders.view']);
    const { el } = await mountPanel(http);
    const table = [...el.querySelectorAll('table')].find((t) => text(t.querySelector('caption')) === 'Clocks on this work order')
      ?? [...el.querySelectorAll('table')].find((t) => t.getAttribute('aria-label') === 'Clocks on this work order');
    expect(table, 'table "Clocks on this work order"').toBeTruthy();
    const heads = [...table!.querySelectorAll('thead th')].map((th) => text(th));
    const want = ['Clock', 'Started', 'Target', 'Due', 'State'];
    const idx = want.map((h) => heads.findIndex((x) => x.startsWith(h)));
    for (let i = 0; i < want.length; i++) expect(idx[i], `column ${want[i]}`).toBeGreaterThanOrEqual(0);
    expect([...idx].sort((a, b) => a - b)).toEqual(idx);
    const rows = [...table!.querySelectorAll('tbody tr')].map((r) => text(r));
    expect(rows.some((r) => /Response/i.test(r)), 'the response clock row').toBe(true);
    for (const n of ['Leak repair', 'Leak verification', 'Auckland permit window', 'Extended repair', 'Closed window']) expect(rows.some((r) => r.includes(n)), n).toBe(true);
  });

  it('CLK_PANEL_PMS21_AC6_GivenClocksInTwoZones_WhenShown_ThenEachDateCarriesItsSiteZoneLabel', async () => {
    const http = panelBed();
    signInAs(['work_orders.view']);
    const { el } = await mountPanel(http);
    expect([...el.querySelectorAll('h2, h3')].some((x) => text(x) === 'Clocks')).toBe(true);
    const leak = text(line(el, 'Leak repair'));
    expect(leak).toMatch(/v\s?1|version 1/i);
    expect(leak).toMatch(date('2026-11-02'));
    expect(leak).toMatch(date('2026-12-02'));
    expect(leak).toMatch(CHICAGO);
    const nz = text(line(el, 'Auckland permit window'));
    expect(nz).toMatch(date('2026-12-31'));
    expect(nz).toMatch(date('2027-01-14'));
    expect(nz).toMatch(AUCKLAND);
    expect(text(line(el, 'Leak verification'))).toMatch(/\b19\b/); // days remaining
  });

  it('CLK_PANEL_GivenEachStatus_WhenShown_ThenRunningExtendedBreachedSatisfiedClosedChips', async () => {
    const http = panelBed();
    signInAs(['work_orders.view']);
    const { el } = await mountPanel(http);
    expect(text(line(el, 'Leak repair'))).toMatch(/Satisfied/);
    expect(text(line(el, 'Leak verification'))).toMatch(/Running/);
    expect(text(line(el, 'Auckland permit window'))).toMatch(/Breached/);
    expect(text(line(el, 'Extended repair'))).toMatch(/Extended/);
    expect(text(line(el, 'Closed window'))).toMatch(/Closed/);
    for (const raw of ['satisfied', 'running', 'breached', 'extended']) expect(text(el)).not.toMatch(new RegExp(`\\b${raw}\\b`)); // words, not codes
  });

  it('CLK_PANEL_PMS21_AC2_AC4_GivenAChainAndACorrection_WhenShown_ThenLinkTextOnTheChainedClockExplanationAndTheOldStartAndDueStayVisible', async () => {
    const http = panelBed();
    signInAs(['work_orders.view']);
    const { el } = await mountPanel(http);
    expect(text(line(el, 'Leak verification'))).toMatch(/Link \d+ of chain/);
    expect(text(line(el, 'Leak repair'))).not.toMatch(/Link \d+ of chain/);
    expect(text(el)).toContain('Start Sat 14 Nov 2026 not counted; + 10 days = Tue 24 Nov 2026');
    // AC4: the correction keeps the old start and the old due date on screen, with the reason
    expect(text(el)).toContain('Start entered a day early');
    expect(text(el)).toMatch(date('2026-12-30'));
    expect(text(el)).toMatch(date('2027-01-13'));
    // the extension history
    expect(text(el)).toContain('Parts on order');
    expect(text(el)).toMatch(date('2026-11-30'));
  });

  it('CLK_PANEL_PMS21_AC3_GivenTheRequester_WhenTheyHoldApprove_ThenApproveIsNotOfferedToThemButIsToAnotherApprover', async () => {
    let http = panelBed();
    signInAs(['work_orders.view', 'work_orders.edit', 'work_orders.approve'], ME);
    let { el } = await mountPanel(http);
    // x1 (on Leak verification) is the only requested extension in the fixture
    notOffered(el, /^Approve$/, 'Approve for the requester');
    notOffered(el, /^Refuse$/, 'Refuse for the requester');

    TestBed.resetTestingModule();
    http = panelBed();
    signInAs(['work_orders.view', 'work_orders.approve'], OTHER);
    ({ el } = await mountPanel(http));
    const approve = button(el, /^Approve$/);
    expect(approve, 'Approve for another approver').toBeTruthy();
    expect(approve!.disabled).toBe(false);
    expect(button(el, /^Refuse$/)?.disabled).toBe(false);
  });

  it('CLK_PANEL_GivenViewOnly_WhenShown_ThenEachVerbIsDisabledWithAReason', async () => {
    const http = panelBed();
    signInAs(['work_orders.view']);
    const { el } = await mountPanel(http);
    disabledWithReason(el, button(el, /^Add clock$/), 'Add clock'); // Developer rename (Run 3 WOM-04 keeps /^Start/ unique on the detail page)
    disabledWithReason(el, button(line(el, 'Leak verification', /^Request extension$/), /^Request extension$/), 'Request extension');
    disabledWithReason(el, button(line(el, 'Leak verification', /^Correct start$/), /^Correct start$/), 'Correct start');
    disabledWithReason(el, button(line(el, 'Leak verification', /^End clock$/), /^End clock$/), 'End clock');
    notOffered(el, /^Approve$/, 'Approve without work_orders.approve');
  });

  it('CLK_PANEL_PMS21_AC3_GivenAnExtensionPastTheCap_WhenTheServerRefuses_ThenTheMessageShowsAtTheNewDueDateInTheDialog', async () => {
    const http = panelBed();
    signInAs(['work_orders.view', 'work_orders.edit']);
    const { el, f } = await mountPanel(http);
    expect(button(el, /^Add clock$/)!.disabled).toBe(false);
    button(line(el, 'Leak verification', /^Request extension$/), /^Request extension$/)!.click();
    await settle(f);
    const x = form(el, 'clk-extension');
    // the actions sit under the table (Developer ruling R1c-2): a dialog that asks which clock gets Leak verification
    if (field(x, /^Clock/)) choose(x, /^Clock/, /^c2$|Leak verification/);
    fill(x, /^New due date/, '2027-04-01');
    fill(x, /^Reason/, 'Waiting for the vendor');
    await settle(f);
    (buttons(x, /Request|Save|Send/).pop() ?? x.querySelector('button[type="submit"]') as HTMLButtonElement).click();
    await settle(f);
    const post = await request(http, '/api/v1/work-orders/w1/clocks/c2/extensions', 'POST');
    expect(post.request.body).toEqual({ newDueLocalDate: '2027-04-01', reason: 'Waiting for the vendor' });
    post.flush(problem({ newDueLocalDate: ['The new due date is past the cap of 2027-03-02.'] }), unprocessable);
    await settle(f);
    const x2 = form(el, 'clk-extension');
    expect(text(x2)).toContain('The new due date is past the cap of 2027-03-02.');
    expect(field(x2, /^New due date/)!.getAttribute('aria-invalid')).toBe('true');
  });

  it('CLK_PANEL_GivenAnotherApprover_WhenApprove_ThenPostsDecideWithApproveTrue', async () => {
    const http = panelBed();
    signInAs(['work_orders.view', 'work_orders.approve'], OTHER);
    const { el, f } = await mountPanel(http);
    button(el, /^Approve$/)!.click();
    await settle(f);
    const d = form(el, 'clk-decide');
    const reason = field(d, /^Reason/);
    if (reason) fill(d, /^Reason/, 'Vendor confirmed the date');
    await settle(f);
    (buttons(d, /^Approve/).pop() ?? d.querySelector('button[type="submit"]') as HTMLButtonElement).click();
    await settle(f);
    const post = await request(http, '/api/v1/work-orders/w1/clocks/c2/extensions/x1/decide', 'POST');
    expect((post.request.body as { approve: boolean }).approve).toBe(true);
  });
});
