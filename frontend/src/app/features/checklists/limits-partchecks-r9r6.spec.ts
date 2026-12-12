import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';
import { RULE_KINDS } from './models';

/**
 * Run 9 R6 frontend (QA, red first): limit sets and the attach-by-flag rule (PEN-43, PEN-44), part checks and the Food-grade part field
 * (PEN-46, AM-18-AC3, RS-19). Contract: R6Support.cs T4, T5, T7. Screens are lazy (D27: the initial bundle has no room). QA readings:
 * - limit sets '/checklists/limit-sets' (checklists.administer): GET /api/v1/checklists/limit-sets answers { items: [...], note }; each row shows
 *   the limit key, the minimum and maximum and the effective date; the page shows "A change applies to work orders created after the change.".
 *   "Add limit set" opens form data-ww-form="limit-set" (Source (asset_class|pack), Asset class, Limit key, Minimum, Maximum, Unit, Effective
 *   from) that POSTs /api/v1/checklists/limit-sets; a 422 limit_range_invalid shows its message and the form stays open.
 * - template editor rule kinds: RULE_KINDS gains 'pack_flag' (shown "Asset flag"; the picker lists flag definitions of packs that are on).
 * - part checks '/parts/checks' (inventory.administer): GET /api/v1/inventory/part-checks; each row shows the flag code, applies-to and the
 *   message; "Retire" POSTs /api/v1/inventory/part-checks/{id}/retire { reason }.
 * - part editor '/parts/new': a field labelled "Food-grade" (a select: "" not recorded, "true" Yes, "false" No); the create body carries
 *   foodGrade (true, false or null).
 */

const SITE = { id: 's1', name: 'Houma Plant', shortCode: 'HP', city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Priya Okafor', email: 'priya@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, allSitesPermissions: permissions, // K248: /parts/new is guarded by needsOnAllSites (grants on all sites)
    sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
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

const seen: string[] = [];

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) {
      seen.push(r.request.urlWithParams);
      r.flush(table[path(r.request)] as object);
    }
    await tick();
  }
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await tick();
    h.detectChanges();
  }
}

const buttons = (root: ParentNode, name: RegExp) =>
  [...root.querySelectorAll('button, [role="tab"], a.ww-btn')].filter((b) => name.test(b.getAttribute('aria-label') || text(b))) as HTMLButtonElement[];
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

function choose(root: ParentNode, label: RegExp, value: string): void {
  const s = field(root, label) as HTMLSelectElement | null;
  if (!s || s.tagName !== 'SELECT') throw new Error(`no select labelled ${label}`);
  const o = [...s.options].find((x) => x.value === value);
  if (!o) throw new Error(`no option ${value} in ${label}`);
  s.value = o.value;
  s.dispatchEvent(new Event('change', { bubbles: true }));
}

function form(root: ParentNode, key: string): HTMLFormElement {
  const f = root.querySelector(`form[data-ww-form="${key}"]`) ?? document.querySelector(`form[data-ww-form="${key}"]`);
  if (!f) throw new Error(`no form ${key}`);
  return f as HTMLFormElement;
}

function card(root: ParentNode, heading: RegExp): HTMLElement | undefined {
  return [...root.querySelectorAll('section, .ww-card')].find((c) => [...c.querySelectorAll('h2, h3')].some((x) => heading.test(text(x)))) as HTMLElement | undefined;
}

const rowWith = (root: ParentNode, ...parts: string[]) =>
  [...root.querySelectorAll('tbody tr, li, dl > div, [role="row"]')].find((r) => parts.every((p) => text(r).includes(p))) as HTMLElement | undefined;

async function click(root: ParentNode, name: RegExp, h: { detectChanges(): void }): Promise<void> {
  const b = button(root, name);
  if (!b) throw new Error(`no button ${name}`);
  b.click();
  await settle(h);
}

@Component({ template: '' })
class Blank {}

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

async function open(url: string, permissions: string[], table: Record<string, unknown>, direct?: Route) {
  const hit = direct ? undefined : routeFor(url);
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(direct ? [direct] : []),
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
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const SET = { id: 'ls1', sourceKind: 'asset_class', assetClassId: 'c-cool', assetClassName: 'Walk-in cooler', packCode: null, limitKey: 'cooler_temp_c', minValue: '2.0000',
  maxValue: '8.0000', unitValueId: 'u-degc', unitLabel: 'degrees C', effectiveFrom: '2027-01-01', retiredAt: null, citation: null, rowVersion: 1 };
const NOTE = 'A change applies to work orders created after the change.';
const ADMIN = ['checklists.view', 'checklists.administer', 'checklists.create', 'asset_classes.view', 'inventory.view', 'inventory.administer', 'inventory.create', 'inventory.edit'];

describe('limit sets (PEN-44)', () => {
  it('LIM_PEN44_AC3_GivenSets_WhenOpened_ThenRowsAndChangeNoteShown', async () => {
    const { el } = await open('/checklists/limit-sets', ADMIN, { '/api/v1/checklists/limit-sets': { items: [SET], note: NOTE } });
    const row = rowWith(el, 'cooler_temp_c');
    expect(row, 'the limit set row').toBeTruthy();
    expect(text(row)).toContain('2.0');
    expect(text(row)).toContain('8.0');
    expect(text(row)).toContain('2027-01-01');
    expect(text(el)).toContain(NOTE);
  });

  it('LIM_PEN44_AC4_GivenInvalidRange_WhenSaved_ThenPostsAndShowsMessage', async () => {
    const { el, h, http } = await open('/checklists/limit-sets', ADMIN, { '/api/v1/checklists/limit-sets': { items: [], note: NOTE } });
    await click(el, /^Add limit set$/, h);
    const f = form(el, 'limit-set');
    fill(f, /^Limit key/, 'cooler_temp_c');
    fill(f, /^Minimum/, '9.0');
    fill(f, /^Maximum/, '2.0');
    fill(f, /^Effective from/, '2027-03-11');
    await settle(h);
    await click(f, /^(Save|Add limit set)$/, h);
    const req = await request(http, '/api/v1/checklists/limit-sets', 'POST', h);
    expect(req.request.body).toEqual(expect.objectContaining({ limitKey: 'cooler_temp_c', effectiveFrom: '2027-03-11' }));
    expect(Number(req.request.body.minValue)).toBe(9);
    expect(Number(req.request.body.maxValue)).toBe(2);
    req.flush({ code: 'limit_range_invalid', detail: 'Give a minimum, a maximum, or both; the minimum cannot be above the maximum.' }, { status: 422, statusText: 'Unprocessable Entity' });
    await settle(h);
    expect(text(el)).toContain('Give a minimum, a maximum, or both; the minimum cannot be above the maximum.');
    expect(document.querySelector('form[data-ww-form="limit-set"]'), 'the form stays open').toBeTruthy();
  });

  it('LIM_PEN44_GivenViewerWithoutAdminister_WhenOpened_ThenRouteRefused', async () => {
    const { el } = await open('/checklists/limit-sets', ['checklists.view'], { '/api/v1/checklists/limit-sets': { items: [SET], note: NOTE } });
    expect(rowWith(el, 'cooler_temp_c')).toBeUndefined();
  });
});

describe('attach by asset flag (PEN-43)', () => {
  it('ATT_PEN43_GivenRuleKinds_WhenRead_ThenAssetFlagOffered', () => {
    expect([...RULE_KINDS] as string[]).toContain('pack_flag');
    expect([...RULE_KINDS] as string[]).toEqual(expect.arrayContaining(['work_order_type', 'asset_class']));
  });
});

describe('part checks and the Food-grade field (PEN-46, AM-18-AC3)', () => {
  const CHECK = { id: 'pc1', packCode: 'test_pack', partAttribute: 'food_grade', requiredValue: true, targetFlagCode: 'food_contact', appliesTo: 'asset', onEvents: ['issue'],
    message: 'This part is not food grade and the equipment is food-contact.', active: true, retiredAt: null, rowVersion: 1 };

  it('PCK_PEN46_GivenChecks_WhenOpened_ThenFlagAndMessageShown', async () => {
    const { el } = await open('/parts/checks', ADMIN, { '/api/v1/inventory/part-checks': { items: [CHECK] } });
    const row = rowWith(el, 'food_contact');
    expect(row, 'the part check row').toBeTruthy();
    expect(text(row)).toContain('This part is not food grade and the equipment is food-contact.');
  });

  it('PCK_PEN46_GivenActiveCheck_WhenRetired_ThenPostsRetireWithReason', async () => {
    const { el, h, http } = await open('/parts/checks', ADMIN, { '/api/v1/inventory/part-checks': { items: [CHECK] } });
    await click(rowWith(el, 'food_contact')!, /^Retire/, h);
    const reason = field(document, /^Reason/);
    if (reason) {
      fill(document, /^Reason/, 'Pack content replaced');
      await settle(h);
      const confirm = buttons(document, /^Retire$/).filter((b) => !b.disabled);
      confirm[confirm.length - 1]?.click();
      await settle(h);
    }
    const req = await request(http, '/api/v1/inventory/part-checks/pc1/retire', 'POST', h);
    expect(req.request.body).toEqual(expect.objectContaining({ reason: expect.any(String) }));
  });

  it('FG_AM18_AC3_GivenPartEditor_WhenOpened_ThenFoodGradeFieldWithNotRecorded', async () => {
    const { el } = await open('/parts/new', ADMIN, { '/api/v1/inventory/units': { items: [] }, '/api/v1/parts/lookups': {} });
    const s = field(el, /^Food-grade/) as HTMLSelectElement | null;
    expect(s, 'a Food-grade field on the part editor').toBeTruthy();
    expect(s!.tagName).toBe('SELECT');
    expect([...s!.options].map((o) => o.value)).toEqual(expect.arrayContaining(['', 'true', 'false']));
  });
});
