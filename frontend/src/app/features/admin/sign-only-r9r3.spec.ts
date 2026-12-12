import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Router, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';
import { when } from '../records/common';

/**
 * Run 9 R3 frontend (QA, red first): sign-only account admin (PEN-25; K526: one table app.external_account, kind sign_only; the screens keep
 * the spec's names). Reached through the app routes by URL at run time (no import of a file that does not exist yet).
 * - scr-sign-only-list '/admin/people/sign-only' needs('users.view'): GET /api/v1/sign-only-accounts (array or { items }) rows { id, userId,
 *   name, email, status ('active'|'expired'|'deactivated'), expiresAt, recordTypeCode, slotNo, slotLabel, extendedCount }; status labels
 *   "Active", "Expired", "Deactivated"; the expiry is shown in the site zone (the shared when() formatter) inside <time datetime="{expiresAt}">.
 *   Button "New sign-only account" (users.administer).
 * - scr-sign-only-detail '/admin/people/sign-only/new' (needs users.administer) and '/admin/people/sign-only/:id' (needs users.view): form
 *   data-ww-form="sign-only" (Name, Email, Record type, Slot, Expires at as a site-local datetime-local) POSTs /api/v1/sign-only-accounts
 *   { name, email, recordTypeCode, slotNo, expiresAt (ISO instant) }; detail GET /api/v1/sign-only-accounts/{id}; Extend (form
 *   data-ww-form="sign-only-extend": New expiry, Reason) POSTs .../{id}/extend { expiresAt, reason }; Deactivate (form
 *   data-ww-form="sign-only-deactivate": Reason) POSTs .../{id}/deactivate { reason }. An expired or deactivated account offers no Extend
 *   (never reactivated, PEN-25-AC4). Refusals show the server sentence (problem "detail").
 */

const ME = 'u-me';
const SITE = { id: 's1', name: 'Houma Plant', shortCode: 'HP', city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: ME, name: 'Priya Okafor', email: 'priya@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions,
    sites: [SITE],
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
const buttons = (root: ParentNode, name: RegExp) =>
  [...root.querySelectorAll('button, [role="tab"]')].filter((b) => name.test(b.getAttribute('aria-label') || text(b))) as HTMLButtonElement[];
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

/** The table row whose text holds every one of `parts` (never the first row by position). */
const rowWith = (root: ParentNode, ...parts: string[]) => [...root.querySelectorAll('tbody tr, [role="row"], li')].find((r) => parts.every((p) => text(r).includes(p))) as HTMLElement | undefined;

@Component({ template: '' })
class Blank {}

/**
 * The app route that loads code (loadChildren or loadComponent) whose full path pattern covers `url`: a loadChildren parent whose pattern is a
 * prefix of the URL, or a loadComponent route matching it whole (':x' segments match any value). Found at run time, so a missing screen
 * compiles and lands on the blank page.
 */
function routeFor(url: string, list: Routes = appRoutes, prefix: string[] = []): { full: string; route: Route } | undefined {
  const segs = url.split('?')[0].split('/').filter((s) => s !== '');
  for (const r of list) {
    const own = (r.path ?? '').split('/').filter((s) => s !== '');
    const full = [...prefix, ...own];
    const fits = full.length <= segs.length && full.every((p, i) => p.startsWith(':') || p === segs[i]);
    if (!fits) continue;
    if (r.loadChildren && full.length > 0) return { full: full.join('/'), route: r };
    if (r.loadComponent && full.length === segs.length) return { full: full.join('/'), route: r };
    const inner = r.children ? routeFor(url, r.children, full) : undefined;
    if (inner) return inner;
  }
  return undefined;
}

async function open(url: string, permissions: string[], table: Record<string, unknown> = {}) {
  const hit = routeFor(url);
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(hit ? [{ path: hit.full, loadChildren: hit.route.loadChildren, loadComponent: hit.route.loadComponent, canActivate: hit.route.canActivate } as Route] : []),
      { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, table);
  await nav;
  await settle(h);
  await pump(http, table, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http, router: TestBed.inject(Router) };
}

async function fail(http: HttpTestingController, url: string, method: string, h: { detectChanges(): void }, status: number, code: string, detail: string) {
  (await request(http, url, method, h)).flush({ type: `urn:wrenchwell:problem:${code}`, status, code, detail }, { status, statusText: 'Refused' });
  await settle(h);
}


// ------------------------------------------------------------------------------------------------ fixtures (synthetic; PEN-25)

const JORDAN = { id: 'so1', userId: 'u-jordan', name: 'Jordan Rey', email: 'jordan.rey@contractor.test', status: 'active', expiresAt: '2026-11-20T23:00:00Z',
  recordTypeCode: 'test_pack_extension_request', recordTypeName: 'Extension request (test pack)', slotNo: 2, slotLabel: 'Company official', extendedCount: 0,
  lastExtensionReason: null, deactivatedAt: null, deactivatedReason: null };
const EXPIRED = { ...JORDAN, id: 'so2', userId: 'u-kim', name: 'Kim Lowe', email: 'kim.lowe@contractor.test', status: 'expired', expiresAt: '2026-11-10T23:00:00Z' };
const LIST = { items: [EXPIRED, JORDAN] };
const TYPES = [{ code: 'test_pack_extension_request', name: 'Extension request (test pack)' }];
const SLOTS = { items: [
  { id: 'sr3', recordTypeCode: 'test_pack_extension_request', slotNo: 2, label: 'Company official', meaning: 'approved', signOnlyMaxDays: 7 },
  { id: 'sr5', recordTypeCode: 'test_pack_extension_request', slotNo: 1, label: 'Requester', meaning: 'authored', signOnlyMaxDays: null } ] };
const TABLE = { '/api/v1/sign-only-accounts': LIST, '/api/v1/sign-only-accounts/so1': JORDAN, '/api/v1/sign-only-accounts/so2': EXPIRED,
  '/api/v1/pack-records/types': TYPES, '/api/v1/signing/slot-rules': SLOTS };
const ADMIN = ['users.view', 'users.administer'];

describe('scr-sign-only-list (PEN-25; /admin/people/sign-only)', () => {
  it('SO_LIST_PEN25_GivenAccounts_WhenOpened_ThenNameStatusSlotAndExpiryInTheSiteZone', async () => {
    const { el } = await open('/admin/people/sign-only', ['users.view'], TABLE);
    const row = rowWith(el, 'Jordan Rey');
    expect(row, 'the Jordan Rey row').toBeTruthy();
    expect(text(row)).toContain('Active');
    expect(text(row)).toContain('Company official');
    expect(row!.querySelector('time')?.getAttribute('datetime')).toBe('2026-11-20T23:00:00Z');
    expect(text(row)).toContain(when('2026-11-20T23:00:00Z').split(' ')[0]); // the site-zone date of the expiry
    expect(text(rowWith(el, 'Kim Lowe'))).toContain('Expired');
  });

  it('SO_LIST_PEN25_GivenViewOnly_WhenOpened_ThenNoNewAccountAction', async () => {
    const { el } = await open('/admin/people/sign-only', ['users.view'], TABLE);
    expect(text(el)).toContain('Jordan Rey');
    const b = button(el, /^New sign-only account$/);
    expect(!b || b.disabled).toBe(true);
  });

  it('SO_LIST_PEN25_GivenNoUsersView_WhenOpened_ThenDenied', async () => {
    const { router, http } = await open('/admin/people/sign-only', ['pack_records.view'], TABLE);
    expect(router.url).toBe('/denied');
    http.expectNone((r) => path(r) === '/api/v1/sign-only-accounts');
    expect(routeFor('/admin/people/sign-only'), 'the screen route exists').toBeTruthy();
  });
});

describe('scr-sign-only-detail (PEN-25-AC1/AC3/AC4; /admin/people/sign-only/new and /:id)', () => {
  async function newForm(expires: string) {
    const o = await open('/admin/people/sign-only/new', ADMIN, TABLE);
    const f = form(o.el, 'sign-only');
    fill(f, /^Name/, 'Jordan Rey');
    fill(f, /^Email/, 'jordan.rey@contractor.test');
    choose(f, /^Record type/, /test_pack_extension_request|Extension request/);
    choose(f, /^Slot/, /^2$|Company official/);
    fill(f, /^Expires/, expires);
    await settle(o.h);
    button(f, /^(Create|Create account|Save)$/)!.click();
    await settle(o.h);
    return o;
  }

  it('SO_NEW_PEN25_AC1_GivenForm_WhenCreated_ThenPostsNameEmailTypeSlotAndExpiry', async () => {
    const { h, http } = await newForm('2026-11-20T17:00');
    const req = await request(http, '/api/v1/sign-only-accounts', 'POST', h);
    const body = req.request.body as { name: string; email: string; recordTypeCode: string; slotNo: number; expiresAt: string };
    expect(body.name).toBe('Jordan Rey');
    expect(body.email).toBe('jordan.rey@contractor.test');
    expect(body.recordTypeCode).toBe('test_pack_extension_request');
    expect(Number(body.slotNo)).toBe(2);
    expect(new Date(body.expiresAt).toISOString()).toBe('2026-11-20T23:00:00.000Z'); // 17:00 in the site zone (America/Chicago, CST)
  });

  it('SO_NEW_PEN25_AC3_GivenExpiryBeyondTheCap_WhenRefused422_ThenTheServerSentenceShown', async () => {
    const { el, h, http } = await newForm('2026-12-05T17:00');
    await fail(http, '/api/v1/sign-only-accounts', 'POST', h, 422, 'sign_only_expiry_too_long', 'The expiry is longer than this slot allows (7 days).');
    expect(text(el)).toContain('The expiry is longer than this slot allows (7 days).');
  });

  it('SO_DETAIL_PEN25_AC4_GivenActiveAccount_WhenExtended_ThenPostsNewExpiryAndReason', async () => {
    const { el, h, http } = await open('/admin/people/sign-only/so1', ADMIN, TABLE);
    expect(text(el)).toContain('Jordan Rey');
    button(el, /^Extend$/)!.click();
    await settle(h);
    const f = form(el, 'sign-only-extend');
    fill(f, /^New expiry/, '2026-11-24T17:00');
    fill(f, /^Reason/, 'Inspection moved to Tuesday');
    await settle(h);
    button(f, /^Extend$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/sign-only-accounts/so1/extend', 'POST', h);
    const body = req.request.body as { expiresAt: string; reason: string };
    expect(new Date(body.expiresAt).toISOString()).toBe('2026-11-24T23:00:00.000Z');
    expect(body.reason).toBe('Inspection moved to Tuesday');
  });

  it('SO_DETAIL_PEN25_AC4_GivenExpiredAccount_WhenOpened_ThenExpiredAndNoExtend', async () => {
    const { el } = await open('/admin/people/sign-only/so2', ADMIN, TABLE);
    expect(text(el)).toContain('Kim Lowe');
    expect(text(el)).toContain('Expired');
    const b = button(el, /^Extend$/);
    expect(!b || b.disabled).toBe(true);
  });

  it('SO_DETAIL_PEN25_GivenActiveAccount_WhenDeactivated_ThenPostsTheReason', async () => {
    const { el, h, http } = await open('/admin/people/sign-only/so1', ADMIN, TABLE);
    button(el, /^Deactivate$/)!.click();
    await settle(h);
    const f = form(el, 'sign-only-deactivate');
    fill(f, /^Reason/, 'Contract ended early');
    await settle(h);
    button(f, /^Deactivate$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/sign-only-accounts/so1/deactivate', 'POST', h);
    expect((req.request.body as { reason: string }).reason).toBe('Contract ended early');
  });

  it('SO_DETAIL_PEN25_GivenViewOnly_WhenOpened_ThenNoExtendOrDeactivate', async () => {
    const { el } = await open('/admin/people/sign-only/so1', ['users.view'], TABLE);
    expect(text(el)).toContain('Jordan Rey');
    for (const name of [/^Extend$/, /^Deactivate$/]) {
      const b = button(el, name);
      expect(!b || b.disabled).toBe(true);
    }
  });
});
