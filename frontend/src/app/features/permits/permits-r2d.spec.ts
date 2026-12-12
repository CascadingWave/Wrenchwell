import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { MENU } from '../../shell/menu';
import { leaveGuard } from '../../shell/dirty';
import { ExecuteView } from '../work-orders/models-r4b';
import { WoSafety } from '../work-orders/wo-safety';
import { PermitCancelDialog } from './permit-cancel';
import { PermitNewPage } from './permit-new';
import { permitRoutes } from './permits.routes';

/**
 * Run 12 R2d (SAF-47 to SAF-53; spec R2 section 6; F525, F536): the permit screens on the R2 API shapes (synthetic fixtures; no permit
 * standard text). The board asks for one site (never without siteId) and shows "Past end, not cancelled"; the detail marks EVERY field a
 * 422 permit_field_required names under its own input; the cancel dialog posts the child decisions and the override reason (POST
 * /permits/{id}/cancel, or PUT through the work order from the safety panel); scr-prm-new shows the template maximum and refuses a longer
 * duration before sending; the print page shows the QR code and the path it opens; the review list asks for one site with needsReview.
 */

const S1 = { id: 's1', name: 'Houma Plant', shortCode: 'HP', city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const S2 = { id: 's2', name: 'Gray Yard', shortCode: 'GY', city: 'Gray', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[], sites = [S1, S2]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Dana Whitfield', email: 'dana@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites,
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

async function request(http: HttpTestingController, url: string, method = 'GET', h?: { detectChanges(): void }): Promise<TestRequest> {
  for (let i = 0; i < 80; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick();
    h?.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8, h?: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) r.flush(table[path(r.request)] as object);
    await tick();
    h?.detectChanges();
  }
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await tick();
    h.detectChanges();
  }
}

function set(c: Element | null, value: string): void {
  if (!c) throw new Error('no control');
  (c as HTMLInputElement).value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

function submit(root: ParentNode, key: string): void {
  const f = root.querySelector(`form[data-ww-form="${key}"]`) as HTMLFormElement | null;
  if (!f) throw new Error(`no form ${key}`);
  f.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
}

function button(root: ParentNode, name: RegExp): HTMLButtonElement {
  const b = [...root.querySelectorAll('button')].find((x) => name.test(x.getAttribute('aria-label') || text(x))) as HTMLButtonElement | undefined;
  if (!b) throw new Error(`no button ${name}`);
  return b;
}

const refused = (status: number, body: Record<string, unknown>) => ({ status, statusText: 'Error', body: { type: 'urn:x', title: 'Request refused', status, ...body } });

@Component({ template: '' })
class Blank {}

const USERS = { items: [{ id: 'u2', fullName: 'Sam Ortiz' }] };
const TEMPLATES = { items: [{ id: 'pt1', name: 'Confined space entry', active: true }, { id: 'pt2', name: 'Hot work', active: true }] };
const BASE: Record<string, unknown> = { '/api/v1/users': USERS, '/api/v1/checklists/permit-templates': TEMPLATES };

async function open(url: string, permissions: string[], table: Record<string, unknown> = {}, shellSite = 's1', sites = [S1, S2]) {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'permits', children: permitRoutes }, { path: '**', component: Blank }])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions, sites);
  TestBed.inject(Session).siteId.set(shellSite);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, { ...BASE, ...table });
  await nav;
  await settle(h);
  await pump(http, { ...BASE, ...table }, 4, h);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

// ------------------------------------------------------------------------------------------------ fixtures (synthetic, structure only)

const ROW = (over: Record<string, unknown> = {}) => ({
  id: 'p1', permitNumber: 'CSE-0041', permitTemplateId: 'pt1', templateName: 'Confined space entry', templateCode: 'cse', versionNo: 2, subjectKind: 'asset', subjectId: 'a1',
  subjectName: 'TK-4 Tank 4', workOrderId: null, siteId: 's1', supervisorUserId: 'u2', supervisorName: 'Sam Ortiz', status: 'expired', boardState: 'past_end_not_cancelled',
  issuedAt: '2026-11-17T13:00:00Z', expiresAt: '2026-11-17T17:00:00Z', expiresAtLocal: '11:00 AM CST', minutesLeft: -15, entrantsCount: 2, openChildren: 0, ...over,
});

const FIELDS = [
  { key: 'atmos', label: 'Atmosphere test', type: 'text', required: true },
  { key: 'attendant', label: 'Attendant', type: 'person', required: true, roleCode: 'attendant' },
  { key: 'note', label: 'Note', type: 'text', required: false },
  { key: 'problems_noted', label: 'Problems noted', type: 'text', required: false, postSign: true },
];
const DETAIL = (over: Record<string, unknown> = {}) => ({
  id: 'p1', status: 'pending', current: false, permitTemplateId: 'pt1', name: 'Confined space entry', permitTemplateVersionId: 'v2', versionNo: 2, maxDurationMinutes: 480,
  minWaitMinutes: null, earlyClose: null, fieldsSchema: FIELDS, signerSlots: [{ slotNo: 1, meaning: 'Entry supervisor', signerRole: null, required: true }],
  slots: [{ slotNo: 1, meaning: 'Entry supervisor', signerRole: null, required: true, signedByUserId: null, signedByName: null, signedAt: null, signatureId: null }],
  fieldValues: { note: 'North hatch' }, permitNumber: 'CSE-0041', issuedAt: null, expiresAt: null, expiredAt: null, cancelledAt: null, cancelReason: null, workOrderId: null,
  subjectKind: 'asset', subjectId: 'a1', siteId: 's1', hardStop: true, enteredBy: 'u-me', links: [], rowVersion: 4, requestedDurationMinutes: 240, entries: [], children: [],
  ...over,
});

const PREVIEW = (over: Record<string, unknown> = {}) => ({
  permitId: 'p1', status: 'current', children: [{ permitId: 'c1', permitNumber: 'HW-0007', status: 'current', expiresAt: '2026-11-17T20:00:00Z', name: 'Hot work' }],
  atCancelFields: [{ key: 'problems_noted', label: 'Problems noted', type: 'text', required: false, postSign: true }],
  minimumWait: { outcome: 'none', earliestCloseAt: null, earliestCloseLocal: null, anchorField: null }, overrideNeeded: true, ...over,
});

// ------------------------------------------------------------------------------------------------ menu and routes

describe('Run 12 R2d permits: menu and lazy routes (F536)', () => {
  it('R2D_MENU_GivenTheMenu_WhenRead_ThenOnePermitsItemInWorkOrdersAfterSafety', () => {
    const all = MENU.flatMap((g) => g.items);
    expect(all.filter((i) => i.label === 'Permits').length).toBe(1);
    expect(all.filter((i) => i.route === '/permits').length).toBe(1);
    const wo = MENU.find((g) => g.id === 'work_orders')!.items;
    const at = wo.findIndex((i) => i.label === 'Permits');
    expect([wo[at].route, wo[at].permission]).toEqual(['/permits', 'work_orders.view']);
    expect(wo[at - 1].label).toBe('Safety');
  });

  it('R2D_ROUTES_GivenThePermitTree_WhenRead_ThenEachChildHasTitleVerbAndLeaveGuardInOrder', () => {
    expect(permitRoutes.map((r) => r.path)).toEqual(['', 'new', 'review', ':id/print', ':id']);
    for (const r of permitRoutes) {
      expect(r.title, `${r.path} title`).toMatch(/ - Wrenchwell$/);
      expect(r.canActivate?.length, `${r.path} guard`).toBe(1);
      expect(r.canDeactivate, `${r.path} leave guard`).toContain(leaveGuard);
      expect(typeof r.loadComponent, `${r.path} lazy`).toBe('function');
    }
  });
});

// ------------------------------------------------------------------------------------------------ scr-prm-board

describe('Run 12 R2d scr-prm-board (SAF-53)', () => {
  it('R2D_BOARD_GivenTheShellOnAllSites_WhenOpened_ThenTheRequestCarriesThePersonsFirstSite', async () => {
    const { el, h, http } = await open('/permits', ['work_orders.view'], {}, '');
    const r = await request(http, '/api/v1/permits', 'GET', h);
    expect(r.request.params.get('siteId')).toBe('s1');
    r.flush({ items: [ROW()], nextCursor: null });
    await settle(h);
    const row = el.querySelector('tr[data-ww-permit="p1"]');
    expect(text(row)).toContain('Past end, not cancelled');
    expect(text(row)).toContain('15 min past end');
    expect(text(row)).toContain('11:00 AM CST');
    expect(row?.querySelector('a')?.getAttribute('href')).toBe('/permits/p1');
  });

  it('R2D_BOARD_GivenAStatusFilter_WhenChosen_ThenTheNextRequestKeepsTheSiteAndAddsTheStatus', async () => {
    const { el, h, http } = await open('/permits', ['work_orders.view'], {}, 's2');
    const first = await request(http, '/api/v1/permits', 'GET', h);
    expect(first.request.params.get('siteId')).toBe('s2');
    first.flush({ items: [], nextCursor: null });
    await settle(h);
    set(el.querySelector('#pb-status'), 'expired');
    const next = await request(http, '/api/v1/permits', 'GET', h);
    expect(next.request.params.get('siteId')).toBe('s2');
    expect(next.request.params.get('status')).toBe('expired');
    next.flush({ items: [], nextCursor: null });
  });

  it('R2D_BOARD_GivenAPersonWithoutSites_WhenOpened_ThenNoBoardRequestIsSent', async () => {
    const { el, h, http } = await open('/permits', ['work_orders.view'], {}, '', []);
    await settle(h);
    expect(http.match((r) => path(r) === '/api/v1/permits').length).toBe(0);
    expect(text(el)).toContain('You have no site to show permits for.');
  });
});

// ------------------------------------------------------------------------------------------------ scr-prm-detail

describe('Run 12 R2d scr-prm-detail (SAF-47, SAF-48)', () => {
  it('R2D_DETAIL_GivenSignRefusedWithEmptyFields_WhenSigned_ThenEveryNamedFieldShowsItsOwnMessage', async () => {
    const { el, h, http } = await open('/permits/p1', ['work_orders.view', 'work_orders.execute', 'work_orders.sign'], { '/api/v1/permits/p1': DETAIL() });
    expect(text(el.querySelector('h1'))).toBe('Confined space entry CSE-0041');
    button(el, /^Sign slot 1: Entry supervisor$/).click();
    await settle(h);
    (await request(http, '/api/v1/signature-policy', 'GET', h)).flush({ level: 'part11', requires: ['password', 'second_factor'], meanings: ['Entry supervisor'] });
    await settle(h);
    set(el.querySelector('#sig-pw'), 'correct horse');
    set(el.querySelector('#sig-code'), '123456');
    submit(el, 'sig-dialog');
    const post = await request(http, '/api/v1/permits/p1/slots/1/sign', 'POST', h);
    expect(post.request.body).toEqual({ password: 'correct horse', secondFactorCode: '123456', rowVersion: 4 });
    expect(post.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    const r = refused(422, { detail: 'Enter Atmosphere test, Attendant before signing.', code: 'permit_field_required',
      fields: [{ key: 'atmos', label: 'Atmosphere test' }, { key: 'attendant', label: 'Attendant' }] });
    post.flush(r.body, { status: r.status, statusText: r.statusText });
    await settle(h);
    for (const key of ['atmos', 'attendant']) {
      const c = el.querySelector(`#pd-f-${key}`)!;
      expect(c.getAttribute('aria-invalid'), key).toBe('true');
      expect(text(el.querySelector(`#${c.getAttribute('aria-describedby')}`)), key).toBe('Needed before signing.');
    }
    expect(el.querySelector('#pd-f-note')!.getAttribute('aria-invalid')).toBe('false');
    expect(text(el.querySelector('[role="alert"]'))).toContain('Complete the fields marked below before signing.');
    expect(text(el.querySelector('[role="alert"]'))).toContain('Enter Atmosphere test, Attendant before signing.');
    // the entries stay in the form, and the password is never kept
    expect((el.querySelector('#pd-f-note') as HTMLInputElement).value).toBe('North hatch');
  });

  it('R2D_DETAIL_GivenADraftWithGaps_WhenSaved_ThenOnlyFilledValuesAndTheDurationAreSent', async () => {
    const { el, h, http } = await open('/permits/p1', ['work_orders.view', 'work_orders.execute'], { '/api/v1/permits/p1': DETAIL() });
    set(el.querySelector('#pd-f-atmos'), ' O2 20.9 ');
    set(el.querySelector('#pd-duration'), '120');
    submit(el, 'prm-fields');
    const put = await request(http, '/api/v1/permits/p1', 'PUT', h);
    expect(put.request.body).toEqual({ fieldValues: { atmos: 'O2 20.9', note: 'North hatch' }, rowVersion: 4, requestedDurationMinutes: 120 });
    put.flush(DETAIL({ fieldValues: { atmos: 'O2 20.9', note: 'North hatch' }, rowVersion: 5, requestedDurationMinutes: 120 }));
    await settle(h);
    expect(text(el.querySelector('.ww-banner--success'))).toContain('Fields still empty are needed before the first signature.');
  });

  it('R2D_DETAIL_GivenACurrentPermit_WhenAnEntryIsAdded_ThenTheEntryIsPostedWithTheTesterLabel', async () => {
    const { el, h, http } = await open('/permits/p1', ['work_orders.view', 'work_orders.execute'],
      { '/api/v1/permits/p1': DETAIL({ status: 'current', current: true, slots: [{ slotNo: 1, meaning: 'Entry supervisor', required: true, signedByName: 'Sam Ortiz', signedAt: '2026-11-17T13:00:00Z', signatureId: 'g1' }] }) });
    expect(el.querySelector('#pd-f-atmos')).toBeNull(); // read only once signed
    button(el, /^Add entry$/).click();
    await settle(h);
    set(el.querySelector('#pe-v-problems_noted'), 'Gas reading high at 10:40');
    set(el.querySelector('#pe-tester'), 'SO');
    submit(el, 'prm-entry');
    const post = await request(http, '/api/v1/permits/p1/entries', 'POST', h);
    expect(post.request.body).toEqual({ fieldKey: 'problems_noted', value: 'Gas reading high at 10:40', testerLabel: 'SO', occurredAt: null });
    expect(post.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
  });
});

// ------------------------------------------------------------------------------------------------ the shared cancel dialog

async function mountCancel(permissions: string[], inputs: Record<string, unknown>) {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
  signInAs(permissions);
  const http = TestBed.inject(HttpTestingController);
  const f = TestBed.createComponent(PermitCancelDialog);
  for (const [k, v] of Object.entries(inputs)) f.componentRef.setInput(k, v);
  f.detectChanges();
  return { el: f.nativeElement as HTMLElement, http, h: { detectChanges: () => f.detectChanges() }, f };
}

describe('Run 12 R2d permit cancel dialog (SAF-48, SAF-51; F525)', () => {
  it('R2D_CANCEL_GivenAChildAndAnAdministrator_WhenSubmitted_ThenTheBodyCarriesChildDecisionsEntriesAndOverrideReason', async () => {
    const { el, http, h, f } = await mountCancel(['work_orders.view', 'permits.administer'], { permitId: 'p1', number: 'CSE-0041' });
    let done = 0;
    f.componentInstance.cancelled.subscribe(() => done++);
    (await request(http, '/api/v1/permits/p1/cancel-preview', 'GET', h)).flush(PREVIEW());
    await settle(h);
    set(el.querySelector('#pc-reason'), 'Work complete');
    set(el.querySelector('#pc-f-problems_noted'), 'Gas reading high at 10:40');
    // a missing child decision and override reason are refused before anything is sent
    submit(el, 'prm-cancel');
    await settle(h);
    expect(http.match((r) => r.method === 'POST').length).toBe(0);
    expect(text(el)).toContain('Choose cancel or keep for HW-0007.');
    expect(text(el.querySelector('#pc-override-e'))).toBe('Give the reason you cancel as a permit administrator.');
    (el.querySelector('#pc-k-c1') as HTMLInputElement).click();
    set(el.querySelector('#pc-override'), 'Entry supervisor off shift');
    await settle(h);
    submit(el, 'prm-cancel');
    const post = await request(http, '/api/v1/permits/p1/cancel', 'POST', h);
    expect(post.request.body).toEqual({
      reason: 'Work complete', entries: [{ fieldKey: 'problems_noted', value: 'Gas reading high at 10:40' }],
      childDecisions: [{ childPermitId: 'c1', action: 'keep', reason: null }], overrideReason: 'Entry supervisor off shift', password: null, secondFactorCode: null,
    });
    expect(post.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    post.flush({ id: 'p1', status: 'cancelled' });
    await settle(h);
    expect(done).toBe(1);
  });

  it('R2D_CANCEL_GivenTheMinimumWaitNotReached_WhenOpened_ThenTheEarliestSiteTimeIsShown', async () => {
    const { el, http, h } = await mountCancel(['work_orders.view'], { permitId: 'p1', number: 'HW-0007' });
    (await request(http, '/api/v1/permits/p1/cancel-preview', 'GET', h)).flush(PREVIEW({ children: [], overrideNeeded: false,
      minimumWait: { outcome: 'not_reached', earliestCloseAt: '2026-11-17T21:30:00Z', earliestCloseLocal: '3:30 PM CST', anchorField: 'work_ended_at' } }));
    await settle(h);
    expect(text(el.querySelector('[data-testid="prm-wait"] p'))).toBe('This permit can be closed from 3:30 PM CST; its minimum wait has not passed.');
    expect(el.querySelector('#pc-override')).toBeNull();
  });

  it('R2D_CANCEL_GivenARequiredAtCancelRefusal_WhenSubmitted_ThenTheNamedFieldShowsItsMessageAndEntriesAreKept', async () => {
    const { el, http, h } = await mountCancel(['work_orders.view'], { permitId: 'p1', number: 'CSE-0041' });
    (await request(http, '/api/v1/permits/p1/cancel-preview', 'GET', h)).flush(PREVIEW({ children: [], overrideNeeded: false }));
    await settle(h);
    set(el.querySelector('#pc-reason'), 'Work complete');
    submit(el, 'prm-cancel');
    const post = await request(http, '/api/v1/permits/p1/cancel', 'POST', h);
    const r = refused(422, { detail: 'Enter Problems noted before cancelling this permit.', code: 'permit_field_required_at_cancel', fields: [{ key: 'problems_noted', label: 'Problems noted' }] });
    post.flush(r.body, { status: r.status, statusText: r.statusText });
    await settle(h);
    const c = el.querySelector('#pc-f-problems_noted')!;
    expect(c.getAttribute('aria-invalid')).toBe('true');
    expect(text(el.querySelector('#pc-f-problems_noted-e'))).toBe('Needed before cancelling.');
    expect((el.querySelector('#pc-reason') as HTMLTextAreaElement).value).toBe('Work complete');
  });
});

// ------------------------------------------------------------------------------------------------ scr-prm-new

describe('Run 12 R2d scr-prm-new (SAF-48 AC1, SAF-50)', () => {
  const TEMPLATE = { id: 'pt1', name: 'Confined space entry', versions: [
    { id: 'v3', versionNo: 3, state: 'draft', fieldsSchema: [], maxDurationMinutes: 60 },
    { id: 'v2', versionNo: 2, state: 'published', fieldsSchema: FIELDS, maxDurationMinutes: 480, durationRequired: true },
  ] };

  async function ready() {
    const o = await open('/permits/new', ['work_orders.view', 'work_orders.execute'], { '/api/v1/checklists/permit-templates/pt1': TEMPLATE });
    set(o.el.querySelector('#pn-template'), 'pt1');
    await pump(o.http, { '/api/v1/checklists/permit-templates/pt1': TEMPLATE }, 4, o.h);
    await settle(o.h);
    const page = o.h.routeDebugElement!.componentInstance as PermitNewPage;
    page.asset.set({ id: 'a1', label: 'TK-4 Tank 4' });
    o.h.detectChanges();
    return o;
  }

  it('R2D_NEW_GivenATemplate_WhenChosen_ThenItsMaximumIsShownAndALongerDurationIsRefusedBeforeSending', async () => {
    const { el, h, http } = await ready();
    expect(text(el.querySelector('[data-testid="prm-duration-max"]'))).toBe('At most 480 minutes for this permit.');
    expect(el.querySelector('#pn-duration')!.getAttribute('max')).toBe('480');
    expect(el.querySelector('#pn-f-problems_noted')).toBeNull(); // post-sign fields are entries after signing
    set(el.querySelector('#pn-duration'), '600');
    submit(el, 'prm-new');
    await settle(h);
    expect(http.match((r) => r.method === 'POST').length).toBe(0);
    expect(text(el.querySelector('#pn-duration-e'))).toBe('Enter whole minutes from 1 to 480.');
    set(el.querySelector('#pn-duration'), '90');
    set(el.querySelector('#pn-f-atmos'), 'O2 20.9');
    submit(el, 'prm-new');
    const post = await request(http, '/api/v1/permits', 'POST', h);
    expect(post.request.body).toEqual(expect.objectContaining({
      subjectKind: 'asset', subjectId: 'a1', permitTemplateVersionId: 'v2', templateGroup: null, requestedDurationMinutes: 90, fieldValues: { atmos: 'O2 20.9' },
    }));
    expect(typeof post.request.body.id).toBe('string');
  });

  it('R2D_NEW_GivenTheAssetFlagPicksTheOtherPermit_WhenSaved_ThenTheRefusalShowsUnderThePermitAndOffersTheGroup', async () => {
    const { el, h, http } = await ready();
    set(el.querySelector('#pn-duration'), '60');
    submit(el, 'prm-new');
    const post = await request(http, '/api/v1/permits', 'POST', h);
    const r = refused(422, { detail: 'The asset\'s flag decides which of these permits applies; create the permit from its group (templateGroup) or choose the other one.',
      code: 'permit_mode_selected_by_asset', field: 'permitTemplateVersionId', templateGroup: 'hot_work', flagSet: true });
    post.flush(r.body, { status: r.status, statusText: r.statusText });
    await settle(h);
    expect(text(el.querySelector('#pn-template-e'))).toContain('The asset\'s flag decides which of these permits applies');
    expect((el.querySelector('#pn-duration') as HTMLInputElement).value).toBe('60');
    button(el, /^Create it from group hot_work$/).click();
    await settle(h);
    expect((el.querySelector('#pn-group') as HTMLInputElement).value).toBe('hot_work');
  });
});

// ------------------------------------------------------------------------------------------------ scr-prm-print and scr-prm-review

describe('Run 12 R2d scr-prm-print and scr-prm-review (SAF-48 AC5, SAF-49)', () => {
  it('R2D_PRINT_GivenThePrintModel_WhenOpened_ThenTheQrImageAndItsTargetAreShown', async () => {
    const PRINT = {
      permitId: 'p1', templateName: 'Confined space entry', versionNo: 2, permitNumber: 'CSE-0041', status: 'current', hardStop: true, siteName: null,
      fields: [{ key: 'atmos', label: 'Atmosphere test', value: 'O2 20.9' }],
      entries: [{ id: 'e1', fieldKey: 'problems_noted', entrySeq: 1, value: 'None', testerLabel: 'SO', enteredBy: 'u2', enteredByName: 'Sam Ortiz' }],
      signatures: [{ slotNo: 1, meaning: 'Entry supervisor', signerName: 'Sam Ortiz', signedAt: '2026-11-17T13:00:00Z', signedAtLocal: '2026-11-17 07:00 (7:00 AM CST)' }],
      issuedAtLocal: '2026-11-17 07:00 (7:00 AM CST)', expiresAtLocal: '2026-11-17 11:00 (11:00 AM CST)', cancelledAtLocal: null, cancelReason: null, qrTarget: '/permits/p1',
    };
    const { el } = await open('/permits/p1/print', ['work_orders.view'], { '/api/v1/permits/p1/print': PRINT });
    expect(text(el.querySelector('[data-testid="prm-qr-target"]'))).toBe('/permits/p1');
    const img = el.querySelector('[data-testid="prm-qr"] img') as HTMLImageElement;
    expect(img.getAttribute('src')).toBe('/api/v1/labels/permits/p1');
    expect(img.getAttribute('alt')).toBe('QR code opening /permits/p1');
    expect(text(el)).toContain('Sam Ortiz');
    expect(text(el)).toContain('Problems noted #1');
  });

  it('R2D_REVIEW_GivenTheReviewList_WhenOpened_ThenOneSiteWithNeedsReviewIsAskedAndTheRecordScreensAreLinked', async () => {
    const { el, h, http } = await open('/permits/review', ['reports.view', 'pack_records.view', 'pack_records.create'], {}, 's2');
    const r = await request(http, '/api/v1/permits/review-list', 'GET', h);
    expect(r.request.params.get('siteId')).toBe('s2');
    expect(r.request.params.get('needsReview')).toBe('true');
    r.flush({ items: [{ permitId: 'p1', permitNumber: 'CSE-0041', permitTemplateId: 'pt1', templateName: 'Confined space entry', siteId: 's2', problemsNoted: true,
      problemsText: 'Gas reading high', listedBecause: 'problems', reviewedInRecordId: null, reviewDue: '2027-11-17' }] });
    await settle(h);
    expect(el.querySelector('[data-testid="prm-review-new"]')!.getAttribute('href')).toBe('/records/pack/permit_program_review/new');
    expect(el.querySelector('[data-testid="prm-review-records"]')!.getAttribute('href')).toBe('/records/pack/permit_program_review');
    expect(text(el.querySelector('tbody'))).toContain('Problems noted');
  });
});

// ------------------------------------------------------------------------------------------------ the work order safety panel (F525)

describe('Run 12 R2d work order safety panel: duration and the shared cancel dialog (F525)', () => {
  const VIEW = {
    id: 'wo1', number: 'WO-4100', title: 'Tank entry', status: 'in_progress', siteId: 's1', siteTimeZone: 'America/Chicago', rowVersion: 3,
    safety: {
      items: [{ kind: 'permit', text: 'Confined space entry', required: true, permitTemplateId: 'pt1', legallyRequired: true }],
      permits: [{ id: 'p1', permitTemplateId: 'pt1', name: 'Confined space entry', permitNumber: 'CSE-0041', status: 'current', expiresAt: '2099-01-01T00:00:00Z', rowVersion: 2,
        permitTemplateVersionId: null }],
      acknowledged: true,
    },
  } as unknown as ExecuteView;
  const DET = { id: 'pt1', name: 'Confined space entry', versions: [{ id: 'v2', versionNo: 2, state: 'published', fieldsSchema: [], maxDurationMinutes: 240, signerSlots: [] }] };

  async function mountPanel() {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
    signInAs(['work_orders.view', 'work_orders.execute', 'checklists.view']);
    const http = TestBed.inject(HttpTestingController);
    const f = TestBed.createComponent(WoSafety);
    f.componentRef.setInput('view', VIEW);
    f.detectChanges();
    return { el: f.nativeElement as HTMLElement, http, h: { detectChanges: () => f.detectChanges() } };
  }

  it('R2D_PANEL_GivenAddPermit_WhenADurationOverTheMaximumIsTyped_ThenItIsRefusedAndAValidOneIsSent', async () => {
    const { el, http, h } = await mountPanel();
    button(el, /^Add permit$/).click();
    await pump(http, { '/api/v1/checklists/permit-templates': { items: [{ id: 'pt1', name: 'Confined space entry', active: true }] }, '/api/v1/checklists/permit-templates/pt1': DET }, 5, h);
    expect(text(el.querySelector('#sf-d-h'))).toBe('At most 240 minutes for this permit.');
    set(el.querySelector('#sf-n'), 'CSE-0042');
    set(el.querySelector('#sf-d'), '300');
    submit(el, 'wom-permit');
    await settle(h);
    expect(http.match((r) => r.method === 'POST').length).toBe(0);
    expect(text(el.querySelector('#sf-d-e'))).toBe('Enter whole minutes from 1 to 240.');
    set(el.querySelector('#sf-d'), '120');
    submit(el, 'wom-permit');
    const post = await request(http, '/api/v1/work-orders/wo1/permits', 'POST', h);
    expect(post.request.body).toEqual({ permitTemplateId: 'pt1', permitNumber: 'CSE-0042', permitTemplateVersionId: 'v2', requestedDurationMinutes: 120 });
  });

  it('R2D_PANEL_GivenACurrentPermit_WhenCancelled_ThenTheSharedDialogPutsThroughTheWorkOrderWithChildDecisions', async () => {
    const { el, http, h } = await mountPanel();
    button(el, /^Cancel permit CSE-0041$/).click();
    await settle(h);
    (await request(http, '/api/v1/permits/p1/cancel-preview', 'GET', h)).flush(PREVIEW({ overrideNeeded: false }));
    await settle(h);
    expect(el.querySelector('form[data-ww-form="wom-permit-cancel"]')).not.toBeNull();
    set(el.querySelector('#pc-reason'), 'Entry finished');
    (el.querySelector('#pc-c-c1') as HTMLInputElement).click();
    await settle(h);
    submit(el, 'wom-permit-cancel');
    const put = await request(http, '/api/v1/work-orders/wo1/permits/p1', 'PUT', h);
    expect(put.request.body).toEqual({
      status: 'cancelled', reason: 'Entry finished', rowVersion: 2, overrideReason: null,
      childDecisions: [{ childPermitId: 'c1', action: 'cancel', reason: 'Entry finished' }], entries: [],
    });
  });
});
