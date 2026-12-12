import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';

/**
 * Run 9 R4 frontend (QA, red first): location and storeroom Fields and Flags cards (PEN-40, D18; storerooms are app.stock_location kind
 * storeroom, K530). The existing screens are reached through the app routes by URL. QA readings (the Developer's markup must match or Gate 4
 * names the difference):
 * - location detail '/locations/:id' (existing; overview tab): GET /api/v1/locations/{id} gains fields [{ definitionId, label, dataKind, required,
 *   value }] and packFlags [{ code, name, note, setAt, setByName, packOn }]. A card headed "Fields" shows each label and value (boolean "Yes"/"No")
 *   with an "Edit fields" action (locations.edit) opening form data-ww-form="location-fields" (one control per field, labelled by the field
 *   label) that PUTs /api/v1/locations/{id}/fields { fields: [{ definitionId, value }] } (values as strings: "true"/"false"). A card headed
 *   "Flags" lists the live flags by name; a flag whose pack is off (packOn false) shows "pack off". "Set flag" (locations.edit) opens form
 *   data-ww-form="location-flag" (Flag select of the codes, Note) that POSTs /api/v1/locations/{id}/flags { code, note }; "Clear" on a flag row
 *   POSTs /api/v1/locations/{id}/flags/{code}/clear. Refusals show the server detail. Without locations.edit no write action is offered.
 *   The settable flag codes come from GET /api/v1/locations/{id}/flags/available (QA name; array of { code, name, appliesTo }) or the detail's
 *   availableFlags array; either is served here.
 * - storeroom (existing scr-stk-rooms '/parts/storerooms', one card per storeroom): each storeroom card has a "Fields and flags" action
 *   (aria-label "Fields and flags: {code}") that reads GET /api/v1/stock-locations/{id}/fields ({ fields, packFlags }) and shows the same two
 *   cards; writes go to PUT /api/v1/stock-locations/{id}/fields and POST /api/v1/stock-locations/{id}/flags (inventory.edit).
 */

const SITE = { id: 's1', name: 'Houma Plant', shortCode: 'HP', city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Priya Okafor', email: 'priya@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions,
    sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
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

/** Run 9 R4 (QA fix of the own red test): the GET paths pump() flushed, so a test can assert a read the pump already answered. */
const flushed: string[] = [];

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) {
      flushed.push(path(r.request));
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

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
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

/** A boolean field: a checkbox (ticked to match) or a select (yes/true option). */
function setBool(root: ParentNode, label: RegExp, on: boolean): void {
  const c = field(root, label);
  if (!c) throw new Error(`no field labelled ${label}`);
  if (c instanceof HTMLInputElement && c.type === 'checkbox') {
    if (c.checked !== on) c.click();
    return;
  }
  const s = c as HTMLSelectElement;
  const o = [...s.options].find((x) => (on ? /^(true|yes)$/i : /^(false|no)$/i).test(x.value) || (on ? /^Yes$/ : /^No$/).test(text(x)));
  if (!o) throw new Error(`no yes/no option in ${label}`);
  s.value = o.value;
  s.dispatchEvent(new Event('change', { bubbles: true }));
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

/** The card (section or .ww-card) whose heading is `heading`. */
function card(root: ParentNode, heading: RegExp): HTMLElement | undefined {
  return [...root.querySelectorAll('section, .ww-card')].find((c) => [...c.querySelectorAll('h2, h3')].some((x) => heading.test(text(x)))) as HTMLElement | undefined;
}

const rowWith = (root: ParentNode, ...parts: string[]) =>
  [...root.querySelectorAll('tbody tr, li, dl > div, [role="row"]')].find((r) => parts.every((p) => text(r).includes(p))) as HTMLElement | undefined;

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

async function open(url: string, permissions: string[], table: Record<string, unknown>) {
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
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

async function fail(http: HttpTestingController, url: string, method: string, h: { detectChanges(): void }, status: number, code: string, detail: string) {
  (await request(http, url, method, h)).flush({ type: `urn:wrenchwell:problem:${code}`, status, code, detail }, { status, statusText: 'Refused' });
  await settle(h);
}

async function click(root: ParentNode, name: RegExp, h: { detectChanges(): void }): Promise<void> {
  const b = button(root, name);
  if (!b) throw new Error(`no button ${name}`);
  b.click();
  await settle(h);
}

// ------------------------------------------------------------------------------------------------ fixtures (synthetic; PEN-40)

const GUIDE = { warnAboveLevels: 8, citation: 'Wrenchwell platform default', exceeded: false };
const CONTROLLED = { definitionId: 'cf-ctl', label: 'Controlled environment', dataKind: 'boolean', required: true, value: 'false' };
const POWER = { code: 'emergency_power', name: 'Emergency power supplied', note: 'Generator B feeds this room', setAt: '2027-01-05T15:00:00Z', setByName: 'Ada Admin', packOn: true };
const OLD = { code: 'test_pack_old_flag', name: 'Old pack flag', note: null, setAt: '2026-06-01T15:00:00Z', setByName: 'Ada Admin', packOn: false };
const AVAILABLE = [{ code: 'emergency_power', name: 'Emergency power supplied', appliesTo: 'location' }, { code: 'toxic_materials', name: 'Toxic materials stored', appliesTo: 'any' }];
const BOILER = {
  id: 'l1', name: 'Boiler room B', shortCode: 'BRB', nodeTypeId: 't-room', nodeTypeName: 'Room', parentId: 'n-hp', parentPath: 'Houma Plant', isRoot: false, description: null,
  externalKey: null, status: 'active', rowVersion: 3, siteId: 's1', siteName: 'Houma Plant', siteShortCode: 'HP', siteTimeZone: 'America/Chicago', level: 2,
  path: [{ id: 'n-hp', name: 'Houma Plant', shortCode: 'HP', nodeTypeId: 't-site', nodeTypeName: 'Site', status: 'active', level: 1 },
    { id: 'l1', name: 'Boiler room B', shortCode: 'BRB', nodeTypeId: 't-room', nodeTypeName: 'Room', status: 'active', level: 2 }],
  closedAncestorName: null, guidance: GUIDE, children: [], assetCount: 0, assets: [], moves: [], updatedAt: '2027-01-05T15:00:00Z', updatedByName: 'Ada Admin',
  fields: [CONTROLLED], packFlags: [POWER, OLD], availableFlags: AVAILABLE,
};
const LT: Record<string, unknown> = {
  '/api/v1/locations/l1': BOILER, '/api/v1/location-types': [], '/api/v1/locations/l1/flags/available': AVAILABLE,
  '/api/v1/locations/l1/fields': { fields: [CONTROLLED] },
};
const EDIT = ['locations.view', 'locations.edit'];

describe('location detail Fields card (PEN-40-AC1)', () => {
  it('LOCF_PEN40_AC1_GivenFieldValue_WhenOpened_ThenFieldsCardShowsLabelAndValue', async () => {
    const { el } = await open('/locations/l1', ['locations.view'], LT);
    expect(text(el)).toContain('Boiler room B');
    const c = card(el, /^Fields$/);
    expect(c, 'a Fields card').toBeTruthy();
    expect(text(c)).toContain('Controlled environment');
    expect(text(c)).toContain('No');
  });

  it('LOCF_PEN40_AC1_GivenEditor_WhenFieldSaved_ThenPutsTheValueAsText', async () => {
    const { el, h, http } = await open('/locations/l1', EDIT, LT);
    await click(card(el, /^Fields$/)!, /^Edit fields$/, h);
    const f = form(el, 'location-fields');
    setBool(f, /^Controlled environment/, true);
    await settle(h);
    await click(f, /^(Save|Save fields)$/, h);
    const req = await request(http, '/api/v1/locations/l1/fields', 'PUT', h);
    expect(req.request.body).toEqual({ fields: [{ definitionId: 'cf-ctl', value: 'true' }] });
  });

  it('LOCF_PEN40_AC1_GivenMissingRequired_WhenRefused422_ThenTheFieldNamed', async () => {
    const { el, h, http } = await open('/locations/l1', EDIT, LT);
    await click(card(el, /^Fields$/)!, /^Edit fields$/, h);
    await click(form(el, 'location-fields'), /^(Save|Save fields)$/, h);
    await fail(http, '/api/v1/locations/l1/fields', 'PUT', h, 422, 'validation', 'Controlled environment is required.');
    expect(text(el)).toContain('Controlled environment is required.');
  });

  it('LOCF_PEN40_GivenViewOnly_WhenOpened_ThenNoEditFields', async () => {
    const { el } = await open('/locations/l1', ['locations.view'], LT);
    const c = card(el, /^Fields$/);
    expect(c, 'a Fields card').toBeTruthy();
    const b = button(c!, /^Edit fields$/);
    expect(!b || b.disabled).toBe(true);
  });
});

describe('location detail Flags card (PEN-40-AC2/AC4)', () => {
  it('LOCG_PEN40_AC2_GivenFlags_WhenOpened_ThenLiveFlagAndPackOffShown', async () => {
    const { el } = await open('/locations/l1', ['locations.view'], LT);
    const c = card(el, /^Flags$/);
    expect(c, 'a Flags card').toBeTruthy();
    expect(text(rowWith(c!, 'Emergency power supplied'))).toContain('Generator B feeds this room');
    expect(text(rowWith(c!, 'Old pack flag'))).toContain('pack off');
  });

  it('LOCG_PEN40_AC2_GivenEditor_WhenFlagSet_ThenPostsCodeAndNote', async () => {
    const { el, h, http } = await open('/locations/l1', EDIT, LT);
    await click(card(el, /^Flags$/)!, /^Set flag$/, h);
    await pump(http, LT, 3);
    await settle(h);
    const f = form(el, 'location-flag');
    choose(f, /^Flag/, 'toxic_materials');
    fill(f, /^Note/, 'Solvent cabinet in the corner');
    await settle(h);
    await click(f, /^(Set flag|Save)$/, h);
    const req = await request(http, '/api/v1/locations/l1/flags', 'POST', h);
    expect(req.request.body).toEqual(expect.objectContaining({ code: 'toxic_materials', note: 'Solvent cabinet in the corner' }));
  });

  it('LOCG_PEN40_AC2_GivenPackOff_WhenRefused422_ThenTheServerSentenceShown', async () => {
    const { el, h, http } = await open('/locations/l1', EDIT, LT);
    await click(card(el, /^Flags$/)!, /^Set flag$/, h);
    await pump(http, LT, 3);
    const f = form(el, 'location-flag');
    choose(f, /^Flag/, 'toxic_materials');
    await settle(h);
    await click(f, /^(Set flag|Save)$/, h);
    await fail(http, '/api/v1/locations/l1/flags', 'POST', h, 422, 'validation', "This flag's pack is not switched on for this site.");
    expect(text(el)).toContain("This flag's pack is not switched on for this site.");
  });

  it('LOCG_PEN40_AC2_GivenWrongTarget_WhenRefused422_ThenTheServerSentenceShown', async () => {
    const { el, h, http } = await open('/locations/l1', EDIT, LT);
    await click(card(el, /^Flags$/)!, /^Set flag$/, h);
    await pump(http, LT, 3);
    const f = form(el, 'location-flag');
    choose(f, /^Flag/, 'toxic_materials');
    await settle(h);
    await click(f, /^(Set flag|Save)$/, h);
    await fail(http, '/api/v1/locations/l1/flags', 'POST', h, 422, 'flag_not_for_location', 'This flag applies to assets, not to locations.');
    expect(text(el)).toContain('This flag applies to assets, not to locations.');
  });

  it('LOCG_PEN40_GivenLiveFlag_WhenCleared_ThenPostsClearForTheCode', async () => {
    const { el, h, http } = await open('/locations/l1', EDIT, LT);
    const row = rowWith(card(el, /^Flags$/)!, 'Emergency power supplied');
    await click(row!, /^Clear/, h);
    const confirms = buttons(document, /^Clear( flag)?$/).filter((b) => !b.disabled && !row!.contains(b));
    if (confirms.length) {
      confirms[confirms.length - 1].click();
      await settle(h);
    }
    await request(http, '/api/v1/locations/l1/flags/emergency_power/clear', 'POST', h);
  });

  it('LOCG_PEN40_GivenViewOnly_WhenOpened_ThenNoSetOrClear', async () => {
    const { el } = await open('/locations/l1', ['locations.view'], LT);
    const c = card(el, /^Flags$/);
    expect(c, 'a Flags card').toBeTruthy();
    for (const n of [/^Set flag$/, /^Clear/]) {
      const b = button(c!, n);
      expect(!b || b.disabled).toBe(true);
    }
  });
});

// ------------------------------------------------------------------------------------------------ storerooms (PEN-40-AC3)

const ROOM = { id: 'st1', kind: 'storeroom', siteId: 's1', parentId: null, code: 'CHEM', name: 'Chemical store', description: null, isDefault: false, shortCode: null,
  status: 'active', closedReason: null, binCount: 0, onHandUnits: 0, rowVersion: 2 };
const HAZARD = { definitionId: 'cf-haz', label: 'Hazard class', dataKind: 'text', required: false, value: null };
const TOXIC = { code: 'toxic_materials', name: 'Toxic materials stored', note: 'Class 6.1 drums', setAt: '2027-01-06T15:00:00Z', setByName: 'Ada Admin', packOn: true };
const ST: Record<string, unknown> = {
  '/api/v1/inventory/locations': [ROOM], '/api/v1/stock-locations/st1/fields': { fields: [HAZARD], packFlags: [TOXIC], availableFlags: AVAILABLE },
  '/api/v1/stock-locations/st1/flags/available': AVAILABLE, '/api/v1/sites': [SITE],
};
const IEDIT = ['inventory.view', 'inventory.edit'];

async function roomPanel(perms: string[]) {
  const o = await open('/parts/storerooms', perms, ST);
  const section = [...o.el.querySelectorAll('section')].find((s) => text(s).includes('Chemical store')) as HTMLElement | undefined;
  expect(section, 'the Chemical store card').toBeTruthy();
  flushed.length = 0;
  await click(section!, /^Fields and flags(: CHEM)?$/, o.h);
  await pump(o.http, ST, 4);
  await settle(o.h);
  return o;
}

describe('storeroom Fields and Flags (PEN-40-AC3; scr-stk-rooms)', () => {
  it('STKF_PEN40_AC3_GivenStoreroom_WhenOpened_ThenFieldsAndFlagShown', async () => {
    const { el } = await roomPanel(['inventory.view']);
    // QA fix (own red test): the panel's GET is answered inside pump(), so it is asserted from the flushed list, not looked up afterwards
    expect(flushed).toContain('/api/v1/stock-locations/st1/fields');
    expect(text(card(el, /^Fields$/))).toContain('Hazard class');
    expect(text(rowWith(card(el, /^Flags$/)!, 'Toxic materials stored'))).toContain('Class 6.1 drums');
  });

  it('STKF_PEN40_AC3_GivenInventoryEditor_WhenFieldSaved_ThenPutsToTheStockLocation', async () => {
    const { el, h, http } = await roomPanel(IEDIT);
    await click(card(el, /^Fields$/)!, /^Edit fields$/, h);
    const f = form(el, 'location-fields');
    fill(f, /^Hazard class/, '6.1');
    await settle(h);
    await click(f, /^(Save|Save fields)$/, h);
    const req = await request(http, '/api/v1/stock-locations/st1/fields', 'PUT', h);
    expect(req.request.body).toEqual({ fields: [{ definitionId: 'cf-haz', value: '6.1' }] });
  });

  it('STKF_PEN40_AC3_GivenInventoryEditor_WhenFlagSet_ThenPostsToTheStockLocation', async () => {
    const { el, h, http } = await roomPanel(IEDIT);
    await click(card(el, /^Flags$/)!, /^Set flag$/, h);
    await pump(http, ST, 3);
    const f = form(el, 'location-flag');
    choose(f, /^Flag/, 'emergency_power');
    fill(f, /^Note/, 'Backup lighting circuit');
    await settle(h);
    await click(f, /^(Set flag|Save)$/, h);
    const req = await request(http, '/api/v1/stock-locations/st1/flags', 'POST', h);
    expect(req.request.body).toEqual(expect.objectContaining({ code: 'emergency_power', note: 'Backup lighting circuit' }));
  });

  it('STKF_PEN40_GivenViewOnly_WhenOpened_ThenNoWriteAction', async () => {
    const { el } = await roomPanel(['inventory.view']);
    for (const n of [/^Edit fields$/, /^Set flag$/]) {
      const b = button(el, n);
      expect(!b || b.disabled).toBe(true);
    }
  });
});
