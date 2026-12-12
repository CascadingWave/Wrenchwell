import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';

/**
 * Run 9 R1 frontend (QA, red first: the screens do not exist yet). Review tasks, PEN-10: lazy route 'reviews' (needs('reviews.view')) found in
 * app.routes at run time (red by absence: the blank page). Screens: scr-rvw-task-list at /reviews (tabs Open, Late, Done; columns Record, Role,
 * Due, State; Claim), scr-rvw-task-detail at /reviews/:id (the clock card, Extend, Complete, Cancel), scr-rvw-template-list at /reviews/templates
 * (reviews.administer; code, role, clock template, state).
 * API (brief K509, camelCase): GET /reviews/tasks?state=open|late|done -> [{ id, state, late, recordLabel, roleName, dueLocalDate, siteTzId,
 * claimedByName, clockId }]; GET /reviews/tasks/{id} adds clock { dueLocalDate, status, explanation } and extensions[]; POST /reviews/tasks/{id}/claim |
 * complete { outcome } | cancel { reason } | extensions { newDueLocalDate, reason }; GET /reviews/templates -> [{ id, code, name, roleName,
 * clockTemplateCode, status }].
 * QA assumptions: tabs are role="tab" named Open, Late, Done and each asks the server with ?state= (the queue is filtered in the query, SME Priya
 * Nair); forms carry data-ww-form rvw-extend (New due date, Reason) and rvw-cancel (Reason); a missing reason is refused at the field before sending.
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

// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const TASK = (o: Record<string, unknown> = {}) => ({
  id: 'k1', state: 'open', late: false, recordLabel: 'batch-2027-0042', roleName: 'Quality reviewer', dueLocalDate: '2027-03-04', siteTzId: 'America/Chicago',
  claimedBy: null, claimedByName: null, clockId: 'c1', templateName: 'Batch review', subjectKind: 'location', batchRef: null, batchItems: null, outcome: null, ...o,
});
const LATE = TASK({ id: 'k2', recordLabel: 'batch-2027-0031', dueLocalDate: '2027-02-25', late: true });
const DONE = TASK({ id: 'k3', recordLabel: 'batch-2027-0019', state: 'done', dueLocalDate: '2027-02-21', outcome: 'accepted' });
const DETAIL = { ...TASK(), clock: { id: 'c1', dueLocalDate: '2027-03-04', status: 'running', explanation: ['Start Mon 1 Mar 2027 not counted; + 3 days = Thu 4 Mar 2027'] }, extensions: [] };
const TEMPLATES = [{ id: 'tp1', code: 'test_pack_batch_review', name: 'Batch review', roleName: 'Quality reviewer', clockTemplateCode: 'test_pack_review_3d', status: 'active' }];

function stateOf(r: TestRequest): string | null {
  return r.request.params.get('state') ?? new URLSearchParams(r.request.urlWithParams.split('?')[1] ?? '').get('state');
}

function tasksFor(r: TestRequest): unknown {
  const state = stateOf(r);
  return state === 'late' ? [LATE] : state === 'done' ? [DONE] : [TASK(), LATE];
}

const asked: (string | null)[] = [];

async function open(url: string, permissions: string[]) {
  const parent = parentOf('reviews');
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(parent ? [{ path: 'reviews', loadChildren: parent.loadChildren, canActivate: parent.canActivate } as Route] : []),
      { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  const answer = async (rounds: number) => {
    for (let i = 0; i < rounds; i++) {
      for (const r of http.match((x) => x.method === 'GET' && path(x) === '/api/v1/reviews/tasks')) {
        asked.push(stateOf(r));
        r.flush(tasksFor(r) as object);
      }
      await pump(http, { '/api/v1/reviews/tasks/k1': DETAIL, '/api/v1/reviews/templates': TEMPLATES, '/api/v1/sites': [] }, 1);
    }
  };
  await answer(8);
  await nav;
  await settle(h);
  await answer(4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http, answer };
}

const REVIEWER = ['reviews.view', 'reviews.approve'];

afterEach(() => {
  asked.length = 0;
});

describe('scr-rvw-task-list (PEN-10-AC2)', () => {
  it('RVW_LIST_PEN10_AC2_GivenTasks_WhenTabsChosen_ThenOpenLateAndDoneAskedFromTheServer', async () => {
    const { el, h, answer } = await open('/reviews', REVIEWER);
    const tabs = [...el.querySelectorAll('[role="tab"]')].map((t) => text(t));
    for (const t of ['Open', 'Late', 'Done']) expect(tabs.some((x) => x.startsWith(t)), `tab ${t}`).toBe(true);
    expect(text(el)).toContain('batch-2027-0042');
    expect(text(el)).toContain('batch-2027-0031');
    ([...el.querySelectorAll('[role="tab"]')].find((t) => text(t).startsWith('Late')) as HTMLElement).click();
    await settle(h);
    await answer(4);
    await settle(h);
    const rows = [...el.querySelectorAll('tbody tr')].map((r) => text(r));
    expect(rows.length).toBe(1);
    expect(rows[0]).toContain('batch-2027-0031');
    expect(asked).toContain('late');
  });

  it('RVW_LIST_GivenRows_WhenShown_ThenRecordRoleDueAndStateColumns', async () => {
    const { el } = await open('/reviews', REVIEWER);
    const heads = [...el.querySelectorAll('thead th')].map((t) => text(t));
    for (const c of ['Record', 'Role', 'Due', 'State']) expect(heads.some((x) => x.startsWith(c)), `column ${c}`).toBe(true);
    expect(text(el)).toContain('Quality reviewer');
  });

  it('RVW_LIST_PEN10_AC6_GivenOpenTask_WhenClaimed_ThenPostsClaim', async () => {
    const { el, h, http } = await open('/reviews', REVIEWER);
    const row = [...el.querySelectorAll('tbody tr')].find((r) => text(r).includes('batch-2027-0042'))!;
    button(row, /^Claim$/)!.click();
    await settle(h);
    await request(http, '/api/v1/reviews/tasks/k1/claim', 'POST', h);
  });
});

describe('scr-rvw-task-detail (PEN-10-AC3, AC7, AC8)', () => {
  it('RVW_DETAIL_GivenTask_WhenOpened_ThenClockCardAndActions', async () => {
    const { el } = await open('/reviews/k1', [...REVIEWER, 'reviews.administer']);
    expect(text(el)).toContain('batch-2027-0042');
    expect(text(el)).toMatch(/2027-03-04|4 Mar 2027/);
    for (const b of [/^Extend$/, /^Complete$/, /^Cancel( task)?$/]) expect(button(el, b), `button ${b}`).toBeTruthy();
  });

  it('RVW_DETAIL_PEN10_AC3_GivenExtendWithoutReason_WhenSent_ThenRefusedAtTheReasonField', async () => {
    const { el, h, http } = await open('/reviews/k1', REVIEWER);
    button(el, /^Extend$/)!.click();
    await settle(h);
    const f = form(el, 'rvw-extend');
    fill(f, /^New due date/, '2027-03-06');
    await settle(h);
    button(f, /^(Extend|Request extension)$/)!.click();
    await settle(h);
    expect(field(f, /^Reason/)!.getAttribute('aria-invalid')).toBe('true');
    http.expectNone((r) => r.method === 'POST' && path(r) === '/api/v1/reviews/tasks/k1/extensions');
  });

  it('RVW_DETAIL_PEN10_AC7_GivenClaimedTask_WhenCompleted_ThenPostsOutcome', async () => {
    const { el, h, http } = await open('/reviews/k1', REVIEWER);
    button(el, /^Complete$/)!.click();
    await settle(h);
    const d = document.querySelector('[role="dialog"], dialog') ?? el;
    const outcome = field(d, /^Outcome/);
    if (outcome) {
      if (outcome.tagName === 'SELECT') {
        const s = outcome as HTMLSelectElement;
        s.value = [...s.options].find((o) => /accept/i.test(o.value) || /accept/i.test(text(o)))?.value ?? s.options[s.options.length - 1]!.value;
        s.dispatchEvent(new Event('change', { bubbles: true }));
      } else fill(d, /^Outcome/, 'accepted');
    }
    await settle(h);
    button(d, /^Complete( task)?$/)?.click();
    await settle(h);
    const req = await request(http, '/api/v1/reviews/tasks/k1/complete', 'POST', h);
    expect((req.request.body as { outcome?: string }).outcome).toBeTruthy();
  });

  it('RVW_DETAIL_PEN10_AC8_GivenCancelWithReason_WhenSent_ThenPostsCancel', async () => {
    const { el, h, http } = await open('/reviews/k1', [...REVIEWER, 'reviews.administer']);
    button(el, /^Cancel( task)?$/)!.click();
    await settle(h);
    const f = form(el, 'rvw-cancel');
    fill(f, /^Reason/, 'Batch withdrawn by the customer');
    await settle(h);
    button(f, /^Cancel( task)?$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/reviews/tasks/k1/cancel', 'POST', h);
    expect((req.request.body as { reason: string }).reason).toBe('Batch withdrawn by the customer');
  });

  it('RVW_DETAIL_GivenNoAdminister_WhenOpened_ThenCancelNotOffered', async () => {
    const { el } = await open('/reviews/k1', REVIEWER);
    expect(text(el)).toContain('batch-2027-0042');
    const b = button(el, /^Cancel( task)?$/);
    expect(!b || b.disabled).toBe(true);
  });
});

describe('scr-rvw-template-list (PEN-10)', () => {
  it('RVW_TEMPLATES_GivenAdminister_WhenOpened_ThenCodeRoleClockTemplateAndState', async () => {
    const { el } = await open('/reviews/templates', ['reviews.view', 'reviews.administer']);
    for (const v of ['test_pack_batch_review', 'Quality reviewer', 'test_pack_review_3d']) expect(text(el)).toContain(v);
  });
});
