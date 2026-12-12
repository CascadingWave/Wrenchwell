import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { requestStaffRoutes } from './requests.routes';

/**
 * Run 12 R6 screens (B30, red first): request triage "Convert to incident" (SAF-67; F530, F921, F1006). A safety concern request that the
 * reviewer may convert also offers Convert to incident when the reviewer may create pack records; the dialog chooses the incident type and
 * severity from the incident layout's list values (GET /pack-records/types), the occurred-at on the site's clock (zone named), and posts
 * POST /requests/{id}/convert-to-incident with X-Client-Operation-Id. A refusal (409 request_already_converted, 422
 * request_not_safety_concern) is shown under the action with the entries kept. A converted request links to the incident only when the
 * server names it (convertedIncidentId: only to a reader who sees the incident).
 */

const SITE = { id: 's1', name: 'Plant 1', shortCode: 'P1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-dana', name: 'Dana Ortiz', email: 'dana@acme.test' },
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

function select(root: ParentNode, id: string, value: string): void {
  const s = root.querySelector(`#${id}`) as HTMLSelectElement;
  s.value = value;
  s.dispatchEvent(new Event('change', { bubbles: true }));
}

@Component({ template: '' })
class Blank {}

const REQ = (o: Record<string, unknown> = {}) => ({
  id: 'rq1', referenceCode: 'REQ0412', status: 'in_review', statusLabel: 'In review', source: 'staff', siteId: 's1', siteName: 'Plant 1', locationId: 'l3',
  locationLabel: 'Line 3', assetId: 'a-cv3', assetName: 'Conveyor 3', description: 'Guard missing on conveyor 3', submittedDescription: 'Guard missing on conveyor 3',
  suggestedUrgency: 'normal', safetyFlag: true, requesterKind: 'user', requesterUserId: 'u-tom', requesterName: 'Tom Ware', submittedAt: '2027-06-02T13:30:00Z',
  updatedAt: '2027-06-02T13:30:00Z', attachments: [], rowVersion: 3, history: [], comments: [], allowedActions: ['convert', 'ask', 'propose-decline', 'merge', 'comments'],
  triage: { safetyAcknowledgedAt: '2027-06-02T13:40:00Z' }, ...o,
});
const INCIDENT_TYPE = {
  code: 'safety_incident', name: 'Safety incident or near miss', regulated: true, levelNow: 'simple', statuses: [], fields: [],
  layout: { layoutVersion: 1, fields: [
    { code: 'incident_type', label: 'Incident type', kind: 'list', required: true, values: [{ code: 'near_miss', label: 'Near miss', active: true }, { code: 'unsafe_condition', label: 'Unsafe condition', active: true }, { code: 'other', label: 'Other', active: false }] },
    { code: 'severity', label: 'Severity', kind: 'list', values: [{ code: 'minor', label: 'Minor', active: true }, { code: 'serious', label: 'Serious', active: true }] },
  ] },
};
const TABLE = (r: unknown = REQ()) => ({ '/api/v1/requests/rq1': r, '/api/v1/pack-records/types': [INCIDENT_TYPE], '/api/v1/requests/rq1/duplicates': [] });
const REVIEWER = ['requests.view', 'requests.triage', 'work_orders.view', 'work_orders.create', 'pack_records.view', 'pack_records.create'];

async function open(permissions = REVIEWER, table: Record<string, unknown> = TABLE()) {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([...requestStaffRoutes, { path: '**', component: Blank }])] });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/requests/rq1');
  await pump(http, table);
  await nav;
  await settle(h);
  await pump(http, table, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http, table };
}

async function openDialog(): Promise<{ el: HTMLElement; h: { detectChanges(): void }; http: HttpTestingController; form: HTMLFormElement }> {
  const { el, h, http, table } = await open();
  button(el, /^Convert to incident$/)!.click();
  await settle(h);
  await pump(http, table, 3);
  await settle(h);
  return { el, h, http, form: document.querySelector('form[data-ww-form="request-convert-incident"]') as HTMLFormElement };
}

describe('Run 12 R6 screens: request triage Convert to incident (SAF-67, F530, F921)', () => {
  it('a safety concern the reviewer may convert offers Convert to incident; not without pack_records.create; not on a request without the safety flag', async () => {
    const { el } = await open();
    expect(button(el, /^Convert to incident$/), 'offered').toBeTruthy();
    TestBed.resetTestingModule();
    const without = await open(REVIEWER.filter((p) => p !== 'pack_records.create'));
    expect(button(without.el, /^Convert to incident$/), 'not offered without pack_records.create').toBeUndefined();
    TestBed.resetTestingModule();
    const unflagged = await open(REVIEWER, TABLE(REQ({ safetyFlag: false })));
    expect(button(unflagged.el, /^Convert to incident$/), 'not offered on a request that is not a safety concern').toBeUndefined();
  });

  it('the dialog offers the active incident types and severities, names the site zone, and posts the conversion with an operation id', async () => {
    const { h, http, form } = await openDialog();
    expect(form, 'the conversion dialog').not.toBeNull();
    const types = [...(form.querySelector('#rq-in-t') as HTMLSelectElement).options].map((o) => text(o));
    expect(types).toEqual(['Choose a type', 'Near miss', 'Unsafe condition']);
    expect(text(form)).toContain('America/Chicago');
    button(form, /^Convert to incident$/)!.click();
    await settle(h);
    expect(text(form)).toContain('Choose the incident type.');
    expect(http.match((r) => path(r) === '/api/v1/requests/rq1/convert-to-incident').length).toBe(0);
    select(form, 'rq-in-t', 'unsafe_condition');
    select(form, 'rq-in-s', 'serious');
    await settle(h);
    button(form, /^Convert to incident$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/requests/rq1/convert-to-incident', 'POST', h);
    expect(req.request.body).toEqual({ incidentType: 'unsafe_condition', severity: 'serious', occurredAt: null });
    expect(req.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
  });

  it('409 request_already_converted is shown under the action with the choice kept', async () => {
    const { h, http, form } = await openDialog();
    select(form, 'rq-in-t', 'near_miss');
    await settle(h);
    button(form, /^Convert to incident$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/requests/rq1/convert-to-incident', 'POST', h);
    req.flush({ code: 'request_already_converted', detail: 'This request has already been converted.' }, { status: 409, statusText: 'Conflict' });
    await settle(h);
    const refused = form.querySelector('[data-testid="rq-incident-refused"]');
    expect(text(refused)).toContain('This request has already been converted.');
    expect((form.querySelector('#rq-in-t') as HTMLSelectElement).value).toBe('near_miss');
  });

  it('422 request_not_safety_concern is shown under the action', async () => {
    const { h, http, form } = await openDialog();
    select(form, 'rq-in-t', 'near_miss');
    await settle(h);
    button(form, /^Convert to incident$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/requests/rq1/convert-to-incident', 'POST', h);
    req.flush({ code: 'request_not_safety_concern', detail: 'Only a request marked as a safety concern can be converted to an incident.' }, { status: 422, statusText: 'Unprocessable Entity' });
    await settle(h);
    expect(text(form.querySelector('[data-testid="rq-incident-refused"]'))).toContain('Only a request marked as a safety concern can be converted to an incident.');
  });

  it('a converted request links to the incident only when the server names it (an incident viewer); otherwise the banner has no link', async () => {
    const converted = REQ({ status: 'converted_to_incident', statusLabel: 'Converted to incident', allowedActions: ['comments'], convertedIncidentId: 'inc-12' });
    const { el } = await open(REVIEWER, TABLE(converted));
    const banner = el.querySelector('[data-testid="rq-incident"]');
    expect(text(banner)).toContain('Converted to an incident');
    const link = banner?.querySelector('a');
    expect(link?.getAttribute('href')).toBe('/records/pack/safety_incident/inc-12');
    TestBed.resetTestingModule();
    const hidden = await open(REVIEWER, TABLE(REQ({ status: 'converted_to_incident', statusLabel: 'Converted to incident', allowedActions: ['comments'] })));
    const b2 = hidden.el.querySelector('[data-testid="rq-incident"]');
    expect(text(b2)).toContain('Converted to an incident');
    expect(b2?.querySelector('a')).toBeNull();
  });
});
