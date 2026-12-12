import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';

/**
 * Run 12 R4c fix slice (QA, red first): D-2 of the R4 runtime validation (dev_scratch\r4\runtime_validation_r4.md). The generic New record
 * form (/records/pack/:typeCode/new, pack-pages.ts PackNewPage) always sends assetId null, so a crane component certification is never linked
 * to the hook and the server's prefill of item_identifier from the hook's serial never applies through the UI.
 * QA reading: the entry point names the asset with the query parameter assetId (the hook's asset page links to
 * /records/pack/crane_component_certification/new?assetId=<hook id>, the Developer's link); the form sends that id as assetId in the
 * POST /pack-records body (the server checks it: unknown or another organization's id is refused there, integration R4cFixTests C4). Sibling:
 * without the parameter the create keeps sending assetId null. Synthetic data; the type is a generic test type (no pack literal needed).
 */

const ME = 'u-me';
const SITE = { id: 's1', name: 'Plant 1', shortCode: 'P1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: ME, name: 'Joseph Inspector', email: 'joseph@acme.test' },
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

function field(root: ParentNode, label: RegExp): HTMLInputElement | HTMLSelectElement | null {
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

@Component({ template: '' })
class Blank {}

function routeAt(paths: string[], list: Routes = appRoutes, prefix = ''): { full: string; route: Route } | undefined {
  for (const r of list) {
    const full = [prefix, r.path ?? ''].filter((x) => x !== '').join('/');
    if (paths.includes(full) && (r.loadChildren || r.loadComponent)) return { full, route: r };
    const inner = r.children ? routeAt(paths, r.children, full) : undefined;
    if (inner) return inner;
  }
  return undefined;
}

const CERT_TYPE = {
  code: 'test_component_certification', name: 'Component certification (test)', regulated: true, levelNow: 'simple', packCode: 'test_pack',
  statuses: [{ code: 'open', label: 'Open', closing: false }, { code: 'certified', label: 'Certified', closing: true }],
  fields: [
    { code: 'inspected_on', label: 'Inspected on', kind: 'date', required: false, scale: null, choices: null },
    { code: 'item_identifier', label: 'Item identifier', kind: 'text', required: false, scale: null, choices: null },
  ],
};
const TABLE = { '/api/v1/pack-records/types': [CERT_TYPE], '/api/v1/sites': [SITE], '/api/v1/pack-records': { items: [], total: 0 } };
const PERMS = ['pack_records.view', 'pack_records.create', 'pack_records.edit', 'pack_records.sign', 'assets.view'];

async function open(url: string) {
  const hit = routeAt(['records/pack']);
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(hit ? [{ path: hit.full, loadChildren: hit.route.loadChildren, canActivate: hit.route.canActivate } as Route] : []),
      { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(PERMS);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, TABLE);
  await nav;
  await settle(h);
  await pump(http, TABLE, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

async function createAndReadBody(url: string): Promise<{ assetId?: unknown; recordTypeCode?: string; fields?: Record<string, unknown> }> {
  const { el, h, http } = await open(url);
  const f = el.querySelector('form[data-ww-form="pack-record-new"]') as HTMLFormElement | null;
  if (!f) throw new Error('no form pack-record-new');
  fill(f, /^Title/, 'Hook HK-41 monthly');
  fill(f, /^Inspected on/, '2027-03-31');
  await settle(h);
  ([...f.querySelectorAll('button')].find((b) => /^(Create|Save)$/.test(text(b))) as HTMLButtonElement).click();
  await settle(h);
  const req = await request(http, '/api/v1/pack-records', 'POST', h);
  return req.request.body as { assetId?: unknown; recordTypeCode?: string; fields?: Record<string, unknown> };
}

describe('Run 12 R4c: a certification opened from the hook names the hook (D-2, SAF-59-AC1)', () => {
  it('the New record form opened with ?assetId= sends that asset id in the create', async () => {
    const body = await createAndReadBody('/records/pack/test_component_certification/new?assetId=a-hook-41');
    expect(body.recordTypeCode).toBe('test_component_certification');
    expect(body.assetId).toBe('a-hook-41');
  });

  it('sibling: opened without an asset, the create sends assetId null (as before)', async () => {
    const body = await createAndReadBody('/records/pack/test_component_certification/new');
    expect(body.assetId).toBeNull();
  });

  it('the identifier the server fills from the serial is not overwritten: an empty identifier is not sent as a value', async () => {
    const body = await createAndReadBody('/records/pack/test_component_certification/new?assetId=a-hook-41');
    expect(body.fields?.['item_identifier'] ?? null).toBeNull();
  });
});
