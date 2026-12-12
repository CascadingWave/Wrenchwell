import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { PolicyDetailPage } from './retention';

/**
 * Run 12 R6 screens (B30, red first): the retention floor holder rule of the Safety pack types (SAF-68 AC2, AC3; F913, F923, S23).
 * - A holder of retention.acknowledge_floor sees "Acknowledge a shorter period" on a type with a source floor and posts
 *   POST /records/retention/acknowledgments {recordTypeId, periodValue, periodUnit, reason}; a 422 names its field; nothing for a non-holder.
 * - A proposal sent again with an acknowledgment reason by a person without the verb gets 409 retention_acknowledgment_required: the
 *   server's sentence is shown under the action and the reason is kept.
 */

const SITE = { id: 's1', name: 'Plant 1', shortCode: 'P1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[], allSitesPermissions: string[] = []): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions,
    allSitesPermissions,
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

function set(root: ParentNode, selector: string, value: string, event: 'input' | 'change' = 'input'): void {
  const c = root.querySelector(selector) as HTMLInputElement;
  c.value = value;
  c.dispatchEvent(new Event(event, { bubbles: true }));
}

@Component({ template: '' })
class Blank {}

const RT = {
  id: 'rt-inc', code: 'safety_incident', name: 'Safety incident or near miss', owningModule: 'records', tableName: 'app.pack_record', triggerEvent: 'closed',
  purgeSupported: false, description: 'Incident records', regulated: true, packCode: 'safety_incidents', levelNow: 'simple',
  floorValue: 5, floorUnit: 'year', floorCitation: 'Test source 1904.33', acknowledgment: null,
};
const TABLE = {
  '/api/v1/records/record-types': [RT], '/api/v1/records/policies': [], '/api/v1/records/proposals': [], '/api/v1/records/record-types/safety_incident/signature-levels': [],
};

async function open(permissions: string[], allSitesPermissions: string[] = []) {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'records/retention/:id', component: PolicyDetailPage }, { path: '**', component: Blank }])] });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions, allSitesPermissions);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/records/retention/rt-inc');
  await pump(http, TABLE);
  await nav;
  await settle(h);
  await pump(http, TABLE, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

describe('Run 12 R6 screens: the retention floor holder acknowledgment (SAF-68 AC3, F913)', () => {
  it('a holder of retention.acknowledge_floor records a shorter period with a reason (POST /records/retention/acknowledgments)', async () => {
    const { el, h, http } = await open(['records.view', 'retention.acknowledge_floor'], ['retention.acknowledge_floor']); // Run 12 Gate 4 (disclosed amendment, F1133): the holder holds the verb on all sites
    const card = el.querySelector('[data-testid="retention-holder-card"]')!;
    expect(text(card)).toContain('Acknowledge a shorter period');
    set(card, '#ha-pv', '3');
    set(card, '#ha-pu', 'year', 'change');
    set(card, '#ha-reason', 'Counsel advised three years for near misses without injury');
    await settle(h);
    button(card, /^Record acknowledgment$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/records/retention/acknowledgments', 'POST', h);
    expect(req.request.body).toEqual({ recordTypeId: 'rt-inc', periodValue: 3, periodUnit: 'year', reason: 'Counsel advised three years for near misses without injury' });
  });

  it('a short reason is refused before sending; a 422 on periodValue is shown under its field', async () => {
    const { el, h, http } = await open(['records.view', 'retention.acknowledge_floor'], ['retention.acknowledge_floor']); // Run 12 Gate 4 (disclosed amendment, F1133): the holder holds the verb on all sites
    const card = el.querySelector('[data-testid="retention-holder-card"]')!;
    set(card, '#ha-pv', '3');
    set(card, '#ha-reason', 'too short');
    await settle(h);
    button(card, /^Record acknowledgment$/)!.click();
    await settle(h);
    expect(text(card)).toContain('Give a reason of 10 to 1000 characters.');
    expect(http.match((r) => path(r) === '/api/v1/records/retention/acknowledgments').length).toBe(0);
    set(card, '#ha-reason', 'Counsel advised a shorter period for this record type');
    await settle(h);
    button(card, /^Record acknowledgment$/)!.click();
    await settle(h);
    (await request(http, '/api/v1/records/retention/acknowledgments', 'POST', h)).flush(
      { type: 'https://wrenchwell/problems/validation', title: 'Invalid', status: 422, errors: { periodValue: ['This period is not shorter than a source floor; no acknowledgment is needed.'] } },
      { status: 422, statusText: 'Unprocessable Entity' });
    await settle(h);
    expect(text(card.querySelector('#ha-pv')?.closest('.ww-field'))).toContain('This period is not shorter than a source floor');
    expect((card.querySelector('#ha-reason') as HTMLTextAreaElement).value).toBe('Counsel advised a shorter period for this record type');
  });

  it('a person without the verb is not offered the holder form', async () => {
    const { el } = await open(['records.view', 'records.administer']);
    expect(text(el.querySelector('h1'))).toBeTruthy();
    expect(el.querySelector('[data-testid="retention-holder-card"]')).toBeNull();
  });
});

describe('Run 12 Gate 4 (F1133): the holder form only for a holder of retention.acknowledge_floor on ALL sites (the server rule F1061, F1070)', () => {
  it('a holder on one site only is not offered the holder form', async () => {
    const { el } = await open(['records.view', 'retention.acknowledge_floor'], []);
    expect(text(el.querySelector('h1'))).toBeTruthy();
    expect(el.querySelector('[data-testid="retention-holder-card"]')).toBeNull();
    expect(el.querySelector('form[data-ww-form="retention-holder-ack"]')).toBeNull();
  });

  it('a holder on all sites is offered the holder form', async () => {
    const { el } = await open(['records.view', 'retention.acknowledge_floor'], ['retention.acknowledge_floor']);
    expect(el.querySelector('form[data-ww-form="retention-holder-ack"]')).not.toBeNull();
    expect(text(el.querySelector('[data-testid="retention-holder-card"]'))).toContain('Acknowledge a shorter period');
  });

  it('a non-holder is not offered the holder form, even with other all-sites grants', async () => {
    const { el } = await open(['records.view', 'records.administer'], ['records.administer']);
    expect(text(el.querySelector('h1'))).toBeTruthy();
    expect(el.querySelector('[data-testid="retention-holder-card"]')).toBeNull();
  });
});

describe('Run 12 R6 screens: a shorter proposal needs a holder (SAF-68 AC2, 409 retention_acknowledgment_required)', () => {
  it('the refused acknowledgment shows the server sentence under the action and keeps the reason', async () => {
    const { el, h, http } = await open(['records.view', 'records.administer']);
    const f = el.querySelector('form[data-ww-form="retention-propose"]')!;
    set(f, '#pv', '2');
    await settle(h);
    button(f, /^(Create|Propose|Save)/)!.click();
    await settle(h);
    (await request(http, '/api/v1/records/proposals', 'POST', h)).flush(
      { code: 'retention_below_floor', detail: 'This is shorter than the 5 years the source requires. Record why before saving a shorter period.' }, { status: 422, statusText: 'Unprocessable Entity' });
    await settle(h);
    const ack = el.querySelector('form[data-ww-form="retention-ack"]')!;
    set(ack, '#ack-reason', 'Counsel advised two years for this record type');
    await settle(h);
    button(ack, /^Save/)!.click();
    await settle(h);
    (await request(http, '/api/v1/records/proposals', 'POST', h)).flush(
      { code: 'retention_acknowledgment_required', detail: 'A person with the right to acknowledge a retention floor must approve a shorter period.' }, { status: 409, statusText: 'Conflict' });
    await settle(h);
    expect(text(ack.querySelector('[data-testid="retention-holder-needed"]'))).toContain('A person with the right to acknowledge a retention floor must approve a shorter period.');
    expect((ack.querySelector('#ack-reason') as HTMLTextAreaElement).value).toBe('Counsel advised two years for this record type');
  });
});
