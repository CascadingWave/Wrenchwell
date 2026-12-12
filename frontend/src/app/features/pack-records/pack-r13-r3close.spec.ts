import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';

/**
 * Run 13 R3 close, Developer decision F1281 (R3-Q2; red first): the New record form opened for an asset (?assetId=, the asset page's
 * "New <type>" link) shows the record's asset field as read-only text (the asset's tag and name, from GET /assets/{id}) instead of a text input
 * asking for an id, and sends the asset id both as assetId and as the asset field's value. Opened without an asset, the field stays an input
 * (as before). Synthetic data; a generic test type (no pack literal).
 */

const SITE = { id: 's1', name: 'Depot North', shortCode: 'DN', city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Ivan Inspector', email: 'ivan@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Freight', defaultTimeZone: 'America/Chicago' },
    permissions,
    sites: [SITE],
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

const REPORT_TYPE = {
  code: 'test_vehicle_report', name: 'Vehicle report (test)', regulated: true, levelNow: 'simple', packCode: 'test_pack',
  statuses: [{ code: 'open', label: 'Open', closing: false }, { code: 'certified', label: 'Certified', closing: true }],
  fields: [
    { code: 'inspected_on', label: 'Inspected on', kind: 'date', required: false, scale: null, choices: null },
    { code: 'vehicle', label: 'Vehicle', kind: 'asset_ref', required: false, scale: null, choices: null },
  ],
};
const TABLE = {
  '/api/v1/pack-records/types': [REPORT_TYPE], '/api/v1/sites': [SITE], '/api/v1/pack-records': { items: [], total: 0 },
  '/api/v1/assets/a-trk-101': { id: 'a-trk-101', tag: 'TRK-101', name: 'Tractor 101' },
};

async function open(url: string) {
  const hit = routeAt(['records/pack']);
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(hit ? [{ path: hit.full, loadChildren: hit.route.loadChildren, canActivate: hit.route.canActivate } as Route] : []),
      { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(['pack_records.view', 'pack_records.create', 'pack_records.edit', 'assets.view']);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, TABLE);
  await nav;
  await settle(h);
  await pump(http, TABLE, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

async function create(el: HTMLElement, h: { detectChanges(): void }, http: HttpTestingController) {
  const f = el.querySelector('form[data-ww-form="pack-record-new"]') as HTMLFormElement;
  const title = f.querySelector('#nf-title') as HTMLInputElement;
  title.value = 'PIR-0001';
  title.dispatchEvent(new Event('input', { bubbles: true }));
  await settle(h);
  ([...f.querySelectorAll('button')].find((b) => text(b) === 'Create') as HTMLButtonElement).click();
  await settle(h);
  return (await request(http, '/api/v1/pack-records', 'POST', h)).request.body as { assetId?: unknown; fields?: Record<string, unknown> };
}

describe('Run 13 R3 close: the New record form opened for a vehicle names the vehicle (F1281, R3-Q2)', () => {
  it('F1281_GivenAssetLink_WhenFormOpens_ThenTheAssetFieldIsReadOnlyTagAndName', async () => {
    const { el } = await open('/records/pack/test_vehicle_report/new?assetId=a-trk-101');
    const f = el.querySelector('form[data-ww-form="pack-record-new"]') as HTMLFormElement;
    expect(f.querySelector('#nf-vehicle'), 'no input asks for the asset id').toBeNull();
    const shown = f.querySelector('[data-testid="pack-new-asset"]');
    expect(text(shown?.querySelector('dt'))).toBe('Vehicle');
    expect(text(shown?.querySelector('dd'))).toBe('TRK-101 Tractor 101');
    expect(f.querySelector('#nf-inspected_on'), 'the other fields stay inputs').toBeTruthy();
  });

  it('F1281_GivenAssetLink_WhenCreated_ThenTheAssetIdIsSentAsAssetIdAndAsTheFieldValue', async () => {
    const { el, h, http } = await open('/records/pack/test_vehicle_report/new?assetId=a-trk-101');
    const body = await create(el, h, http);
    expect(body.assetId).toBe('a-trk-101');
    expect(body.fields?.['vehicle']).toBe('a-trk-101');
  });

  it('sibling: opened without an asset, the asset field is still a text input and assetId is null', async () => {
    const { el, h, http } = await open('/records/pack/test_vehicle_report/new');
    expect(el.querySelector('#nf-vehicle')).toBeTruthy();
    expect(el.querySelector('[data-testid="pack-new-asset"]')).toBeNull();
    const body = await create(el, h, http);
    expect(body.assetId).toBeNull();
  });
});
