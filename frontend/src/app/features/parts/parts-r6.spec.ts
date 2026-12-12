import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { partRoutes } from './parts.routes';
import { workOrderRoutes } from '../work-orders/work-orders.routes';

/**
 * Run 12 R6 screens (B30, red first): safety data sheets (SAF-64; K-SDS2 to K-SDS6; F919, F930, F1006).
 * - The part's attachments show a sheet's revision label and date received; "Revision and date" (inventory.edit) PATCHes sds-details and a
 *   422 names its field.
 * - The use areas (from the part context, F1006) are listed with a link to the area sheets; removing one and saving PUTs the set with an
 *   operation id.
 * - The area page lists each chemical's current sheet; "Print area sheets" POSTs the print and opens the print dialog only after the answer;
 *   a refused print opens nothing.
 * - The work order safety panel lists the current sheet of each hazardous line, or the server's "no sheet" sentence verbatim.
 */

const SITE = { id: 's1', name: 'Plant 1', shortCode: 'P1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-gwen', name: 'Gwen Hebert', email: 'gwen@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions,
    sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const button = (root: ParentNode, label: RegExp) => [...root.querySelectorAll('button')].find((b) => label.test(text(b))) as HTMLButtonElement | undefined;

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

function set(root: ParentNode, selector: string, value: string): void {
  const c = root.querySelector(selector) as HTMLInputElement;
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
}

@Component({ template: '' })
class Blank {}

const PART = {
  id: 'p1', partNumber: 'CHM-0001', description: 'Isopropyl alcohol 99%', status: 'active', hazardous: true, unitId: 'u1', unitName: 'Each', rowVersion: 1,
  stockTotal: 0, critical: false,
};
const CONTEXT = {
  alternates: [], suitability: [], hazardous: true, currentSdsId: 'att-c',
  attachments: [
    { id: 'att-c', kind: 'sds', title: 'IPA sheet', isPrimary: false, superseded: false, addedAt: '2027-01-15T16:00:00Z', addedByName: 'Gwen Hebert', contentType: 'application/pdf',
      held: false, revisionLabel: '2026-C', receivedOn: '2027-01-15' },
  ],
  sdsUseAreas: [{ id: 'n-mix', name: 'Mixing Room' }, { id: 'n-booth', name: 'Paint Booth' }],
};
const PART_TABLE: Record<string, unknown> = { '/api/v1/parts/p1': PART, '/api/v1/parts/p1/context': CONTEXT, '/api/v1/sites': [SITE] };
const EDIT = ['inventory.view', 'inventory.edit', 'locations.view'];

async function open(url: string, routes = partRoutes, prefix = 'parts', permissions = EDIT, table: Record<string, unknown> = PART_TABLE) {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([prefix ? { path: prefix, children: routes } : { path: '', children: routes }, { path: '**', component: Blank }])],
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
  return { el: h.routeNativeElement as HTMLElement, h, http, table };
}

/** The part's Attachments tab (ww-prt-context, the component the part detail draws for the tab) with the part and its context. */
async function attachments() {
  const { PrtContext } = await import('./prt-context');
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
  const http = TestBed.inject(HttpTestingController);
  signInAs(EDIT);
  const fx = TestBed.createComponent(PrtContext);
  fx.componentRef.setInput('part', PART);
  fx.componentRef.setInput('ctx', CONTEXT);
  fx.componentRef.setInput('tab', 'attachments');
  fx.detectChanges();
  await settle(fx);
  return { el: fx.nativeElement as HTMLElement, h: fx, http, table: PART_TABLE };
}

describe('Run 12 R6 screens: safety data sheets on the part (SAF-64, K-SDS2, K-SDS3, F1006)', () => {
  it('the current sheet shows its revision and date received; Revision and date PATCHes sds-details', async () => {
    const { el, h, http } = await attachments();
    expect(text(el.querySelector('[data-testid="sds-revision"]'))).toBe('Revision 2026-C, received 2027-01-15');
    button(el, /^Revision and date$/)!.click();
    await settle(h);
    const f = document.querySelector('form[data-ww-form="part-sds-details"]') as HTMLFormElement;
    expect((f.querySelector('#pc-sds-rev') as HTMLInputElement).value).toBe('2026-C');
    set(f, '#pc-sds-rev', '2027-A');
    set(f, '#pc-sds-rec', '2027-03-01');
    await settle(h);
    button(f, /^Save$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/parts/p1/attachments/att-c/sds-details', 'PATCH', h);
    expect(req.request.body).toEqual({ revisionLabel: '2027-A', receivedOn: '2027-03-01' });
  });

  it('a refused revision (422 fields_invalid on revisionLabel) is shown under its field with the entry kept', async () => {
    const { el, h, http } = await attachments();
    button(el, /^Revision and date$/)!.click();
    await settle(h);
    const f = document.querySelector('form[data-ww-form="part-sds-details"]') as HTMLFormElement;
    set(f, '#pc-sds-rev', 'R9');
    await settle(h);
    button(f, /^Save$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/parts/p1/attachments/att-c/sds-details', 'PATCH', h);
    req.flush({ type: 'https://wrenchwell/problems/validation', title: 'Invalid', status: 422, errors: { revisionLabel: ['Use 1 to 40 characters for the revision label.'] } },
      { status: 422, statusText: 'Unprocessable Entity' });
    await settle(h);
    expect(text(f.querySelector('#pc-sds-rev')?.closest('.ww-field'))).toContain('Use 1 to 40 characters for the revision label.');
    expect((f.querySelector('#pc-sds-rev') as HTMLInputElement).value).toBe('R9');
  });

  it('the use areas are listed with their area sheet links; removing one and saving PUTs the remaining set with an operation id', async () => {
    const { el, h, http } = await attachments();
    const sec = el.querySelector('[data-testid="sds-use-areas"]')!;
    expect(sec, 'the use areas section').not.toBeNull();
    const links = [...sec.querySelectorAll('a')].map((a) => [text(a), a.getAttribute('href')]);
    expect(links).toEqual([['Mixing Room', '/parts/sds/areas/n-mix'], ['Paint Booth', '/parts/sds/areas/n-booth']]);
    sec.querySelector<HTMLButtonElement>('button[aria-label="Remove Mixing Room"]')!.click();
    await settle(h);
    button(sec, /^Save use areas$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/parts/p1/sds-use-areas', 'PUT', h);
    expect(req.request.body).toEqual({ locationNodeIds: ['n-booth'] });
    expect(req.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
  });
});

describe('Run 12 R6 screens: the area sheets page (SAF-64 AC3, K-SDS6)', () => {
  const AREA = { locationNodeId: 'n-booth', items: [{ partId: 'p1', description: 'Isopropyl alcohol 99%', sheetId: 'att-c', revisionLabel: '2026-C', receivedOn: '2027-01-15' }], emptyText: null };

  it('lists each chemical with its sheet; Print area sheets posts the print and then opens the print dialog', async () => {
    const printed = vi.spyOn(window, 'print').mockImplementation(() => undefined);
    const { el, h, http } = await open('/parts/sds/areas/n-booth', partRoutes, 'parts', ['inventory.view'], { '/api/v1/inventory/sds/areas/n-booth': AREA });
    const row = el.querySelector('tbody tr');
    expect(text(row)).toContain('Isopropyl alcohol 99%');
    expect(text(row)).toContain('2026-C');
    expect(row?.querySelector('a[target="_blank"]')?.getAttribute('href')).toBe('/api/v1/parts/p1/attachments/att-c/content?surface=area_list');
    button(el, /^Print area sheets$/)!.click();
    await settle(h);
    expect(printed).not.toHaveBeenCalled();
    (await request(http, '/api/v1/inventory/sds/areas/n-booth/print', 'POST', h)).flush(AREA);
    await settle(h);
    expect(printed).toHaveBeenCalledTimes(1);
    printed.mockRestore();
  });

  it('a refused print opens no print dialog and says why; an empty area shows the server sentence', async () => {
    const printed = vi.spyOn(window, 'print').mockImplementation(() => undefined);
    const { el, h, http } = await open('/parts/sds/areas/n-booth', partRoutes, 'parts', ['inventory.view'], { '/api/v1/inventory/sds/areas/n-booth': AREA });
    button(el, /^Print area sheets$/)!.click();
    await settle(h);
    (await request(http, '/api/v1/inventory/sds/areas/n-booth/print', 'POST', h)).flush({ code: 'audit_write_failed', detail: 'The print could not be recorded.' }, { status: 500, statusText: 'Server Error' });
    await settle(h);
    expect(printed).not.toHaveBeenCalled();
    expect(text(el)).toContain('The print was not recorded, so nothing was printed.');
    printed.mockRestore();
    TestBed.resetTestingModule();
    const empty = await open('/parts/sds/areas/n-x', partRoutes, 'parts', ['inventory.view'],
      { '/api/v1/inventory/sds/areas/n-x': { locationNodeId: 'n-x', items: [], emptyText: 'No chemicals recorded for this area' } });
    expect(text(empty.el)).toContain('No chemicals recorded for this area');
  });
});

describe('Run 12 R6 screens: the work order safety panel lists the current sheets (SAF-64 AC1, AC2, K-SDS4)', () => {
  it('a hazardous line shows its current sheet link with revision; a line without a sheet shows the server sentence verbatim', async () => {
    const { WoSdsSection } = await import('../work-orders/wo-sds');
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
    const http = TestBed.inject(HttpTestingController);
    signInAs(['work_orders.view']);
    const fx = TestBed.createComponent(WoSdsSection);
    fx.componentRef.setInput('workOrderId', 'wo-2210');
    fx.detectChanges();
    (await request(http, '/api/v1/work-orders/wo-2210/safety/sds', 'GET', fx)).flush({ workOrderId: 'wo-2210', items: [
      { partLineId: 'pl1', partId: 'p1', description: 'Isopropyl alcohol 99%', sheetId: 'att-c', revisionLabel: '2026-C', receivedOn: '2027-01-15', noSheetText: null },
      { partLineId: 'pl2', partId: 'p2', description: 'Degreaser X', sheetId: null, revisionLabel: null, receivedOn: null, noSheetText: 'No safety data sheet on file for this chemical' },
    ] });
    await settle(fx);
    const el = fx.nativeElement as HTMLElement;
    const items = [...el.querySelectorAll('li')];
    expect(items[0].querySelector('a')?.getAttribute('href')).toBe('/api/v1/work-orders/wo-2210/safety/sds/att-c/content');
    expect(text(items[0])).toContain('Revision 2026-C, received 2027-01-15');
    expect(text(items[1])).toContain('No safety data sheet on file for this chemical');
    expect(items[1].querySelector('a')).toBeNull();
  });

  it('the safety panel route family is unchanged (the section lives inside the lazy work order screens)', () => {
    expect(workOrderRoutes.every((r) => !!r.loadComponent || !!r.redirectTo)).toBe(true);
  });
});
