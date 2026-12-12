import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Router, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';

/**
 * Run 13 review fix round 2, item A6 (R4 review 693965d2..38f536c8, nit; red first): the slot signing dialog keeps the qualification reason box
 * (qualAsked) and its text (qualReason) after it closes, so the next opening, of this slot or another, shows the box and the old reason before
 * the server has asked for it. Both are reset when the dialog opens and when it closes; the box's label and its validation sentence come from
 * the signing strings module (sg.pack), not hard-coded English in the component. Helpers copied from pack-signing-r9r3.spec.ts (each spec
 * file keeps its own, the established pattern). Synthetic data.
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

function form(root: ParentNode, key: string): HTMLFormElement {
  const f = root.querySelector(`form[data-ww-form="${key}"]`) ?? document.querySelector(`form[data-ww-form="${key}"]`);
  if (!f) throw new Error(`no form ${key}`);
  return f as HTMLFormElement;
}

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


// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const TYPE = {
  code: 'test_pack_slotted_action', name: 'Slotted action (test pack)', regulated: true, levelNow: 'part11', packCode: 'test_pack',
  statuses: [{ code: 'open', label: 'Open', closing: false }, { code: 'closed', label: 'Closed', closing: true }],
  fields: [{ code: 'root_cause', label: 'Root cause', kind: 'text', required: true, scale: null, choices: null }],
};
const MEETING = {
  code: 'test_pack_safety_meeting', name: 'Safety meeting (test pack)', regulated: false, levelNow: 'simple', packCode: 'test_pack',
  statuses: [{ code: 'open', label: 'Open', closing: false }, { code: 'closed', label: 'Closed', closing: true }],
  fields: [{ code: 'topic', label: 'Topic', kind: 'text', required: true, scale: null, choices: null }],
};
const SIGNED_1 = { id: 'rs1', slotNo: 1, recordVersion: 4, level: 'part11', authMethod: 'credential_and_second_factor', hashAlg: 'sha256-jcs', hashPrefix: '3f9a0c51e2b7',
  meaning: 'authored', meaningLabel: 'Authored', signerName: 'Dana Whitfield', signedAt: '2026-11-16T15:30:00Z', sessionId: 'sess-1', capturedOffline: false, clientTime: null };
const RECORD = (o: Record<string, unknown> = {}) => ({
  id: 'pr1', recordTypeCode: TYPE.code, recordTypeName: TYPE.name, siteId: 's1', siteName: 'Houma Plant', assetId: null, title: 'SA-0001', status: 'open',
  fields: { root_cause: 'worn seal' }, recordVersion: 4, rowVersion: 5, closedAt: null, closedByName: null, sealedRegulated: false, addenda: [], signatures: [SIGNED_1],
  updatedAt: '2026-11-16T15:00:00Z', ...o,
});
const SLOTS = (o: Record<string, unknown>[] = []) => ({ items: [
  { slotNo: 1, label: 'Author', meaning: 'authored', meaningLabel: 'Authored', signerMode: 'single', state: 'signed', reasonCode: null, reason: null, allowOverride: false, signatures: [SIGNED_1] },
  { slotNo: 2, label: 'Reviewer', meaning: 'reviewed', meaningLabel: 'Reviewed', signerMode: 'single', state: 'open', reasonCode: null, reason: null, allowOverride: false, signatures: [] },
  { slotNo: 3, label: 'Approver', meaning: 'approved', meaningLabel: 'Approved', signerMode: 'single', state: 'blocked', reasonCode: 'signature_slot_out_of_order',
    reason: 'Slot 2 (Reviewer, reviewed) must be signed first.', allowOverride: false, signatures: [] },
  ...o] });
const POLICY = (componentsRequired: number, firstInSession = true) => ({
  level: 'part11', requires: componentsRequired === 2 ? ['credential', 'second_factor'] : ['credential'], stepUpMode: componentsRequired === 2 ? 'strict' : 'session_relaxed',
  firstInSession, componentsRequired, meanings: [], subjectMeaning: null,
});
// Run 9 R3 (test fix K618): the dialog asks the pack-record policy route (GET /pack-records/{id}/signature-policy?slotNo=N under pack_records.sign)
const POLICY_URL = '/api/v1/pack-records/pr1/signature-policy';
const BASE = {
  '/api/v1/pack-records/types': [TYPE, MEETING], '/api/v1/sites': [{ id: 's1', name: 'Houma Plant' }],
  '/api/v1/pack-records/pr1': RECORD(), '/api/v1/pack-records/pr1/signatures': { items: [SIGNED_1] }, '/api/v1/pack-records/pr1/signature-slots': SLOTS(),
  '/api/v1/pack-records/pr1/signatures/pending': { items: [] },
  // Run 9 R3 (test fix K618): the dialog asks the pack-record policy route
  [POLICY_URL]: POLICY(2),
};
const SIGNER = ['pack_records.view', 'pack_records.sign'];
const URL1 = '/records/pack/test_pack_slotted_action/pr1';

async function openSlot(n: number, table: Record<string, unknown> = {}) {
  const o = await open(URL1, SIGNER, { ...BASE, ...table });
  const b = button(o.el, new RegExp(`^Sign slot ${n}$`));
  expect(b, `a "Sign slot ${n}" action`).toBeTruthy();
  b!.click();
  await settle(o.h);
  await pump(o.http, { ...BASE, ...table }, 6);
  await settle(o.h);
  return { ...o, f: form(o.el, 'pack-sign') };
}


describe('pack record detail: the qualification reason box is reset with the slot dialog (Run 13 fix round 2, A6)', () => {
  const QUAL = /^Reason to sign without the qualification/;

  async function warned() {
    const o = await openSlot(2);
    fill(o.f, /^Password/, 'not-a-real-password');
    fill(o.f, /^Authenticator code/, '123456');
    await settle(o.h);
    button(o.f, /^Sign$/)!.click();
    await settle(o.h);
    await fail(o.http, '/api/v1/pack-records/pr1/signatures', 'POST', o.h, 409, 'qualification_warning',
      'Qualification warning: Periodic vehicle inspector is missing. Give a reason to sign anyway.');
    await pump(o.http, BASE, 6); // the 409 reads the record again (the dialog stays busy until it is served)
    await settle(o.h);
    expect(field(form(o.el, 'pack-sign'), QUAL), 'the reason box after the qualification warning').toBeTruthy();
    fill(form(o.el, 'pack-sign'), QUAL, 'Inspector out today; the lead reviews');
    await settle(o.h);
    return o;
  }

  async function reopen(o: Awaited<ReturnType<typeof warned>>) {
    button(form(o.el, 'pack-sign'), /^Cancel$/)!.click();
    await settle(o.h);
    button(o.el, /^Sign slot 2$/)!.click();
    await settle(o.h);
    await pump(o.http, BASE, 6);
    await settle(o.h);
    return form(o.el, 'pack-sign');
  }

  it('Fix2_A6_GivenQualificationWarning_WhenDialogCancelledAndReopened_ThenNoReasonBox', async () => {
    // A6 (R4 review): red at 38f536c8: qualAsked stays true after Cancel, so the reopened dialog shows the box with the old reason
    const o = await warned();
    const f = await reopen(o);
    expect(field(f, QUAL), 'no reason box before the server asks again').toBeNull();
    expect(text(f)).not.toContain('Inspector out today');
  });

  it('Fix2_A6_GivenQualificationWarningAgain_WhenReopened_ThenTheReasonBoxIsEmpty', async () => {
    // A6 (R4 review): red at 38f536c8: qualReason keeps the earlier text; after the reopening and a new warning the box is empty
    const o = await warned();
    const f = await reopen(o);
    fill(f, /^Password/, 'not-a-real-password');
    fill(f, /^Authenticator code/, '123456');
    await settle(o.h);
    button(f, /^Sign$/)!.click();
    await settle(o.h);
    await fail(o.http, '/api/v1/pack-records/pr1/signatures', 'POST', o.h, 409, 'qualification_warning',
      'Qualification warning: Periodic vehicle inspector is missing. Give a reason to sign anyway.');
    const box = field(form(o.el, 'pack-sign'), QUAL);
    expect(box, 'the reason box after the second warning').toBeTruthy();
    expect(box!.value).toBe('');
  });

  it('Fix2_A6_GivenReasonBoxEmpty_WhenSigned_ThenTheStringsModuleSentenceShown', async () => {
    // A6 (R4 review): the label and the 3-character validation sentence come from sg.pack (green at 38f536c8 by text; guards the move)
    const o = await warned();
    fill(form(o.el, 'pack-sign'), QUAL, 'x');
    await settle(o.h);
    button(form(o.el, 'pack-sign'), /^Sign$/)!.click();
    await settle(o.h);
    const all = text(form(o.el, 'pack-sign'));
    expect(all, all).toContain('Give the reason, in 3 to 1000 characters.');
  });
});
