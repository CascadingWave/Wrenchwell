import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { ntf } from '../../core/strings/notifications';
import { InboxPage } from './inbox';
import { PreferencesPage, quietText } from './preferences';
import { InboxItem, PreferencesView, validateQuiet } from './models';

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Pat Planner', email: 'pat@acme.test' }, organization: ORG, permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 50; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(h: RouterTestingHarness): Promise<void> {
  for (let i = 0; i < 5; i++) await new Promise((r) => setTimeout(r, 0));
  h.detectChanges();
}

function item(over: Partial<InboxItem>): InboxItem {
  return {
    id: 'n1', typeCode: 'transfer_requested', typeName: 'Asset transfer requested', subject: 'Transfer awaiting approval', body: 'A transfer is waiting.',
    subjectRecordType: null, subjectRecordId: null, createdAt: '2026-10-30T12:30:00Z', readAt: null, acknowledgedAt: null, acknowledgedByName: null,
    emergency: false, requiresAcknowledgement: false, ...over,
  };
}

describe('notification helpers', () => {
  it('validateQuiet needs both times or neither, and different times', () => {
    expect(validateQuiet('', '')).toEqual({});
    expect(validateQuiet('22:00', '')).toEqual({ quietHours: 'both' });
    expect(validateQuiet('', '06:00')).toEqual({ quietHours: 'both' });
    expect(validateQuiet('22:00', '22:00')).toEqual({ quietEnd: 'same' });
    expect(validateQuiet('22:00', '06:00')).toEqual({});
  });

  it('quietText summarizes the window', () => {
    expect(quietText('', '', [])).toBe('None');
    expect(quietText('22:00', '06:00', [])).toBe('Every day 22:00-06:00');
    expect(quietText('22:00', '06:00', [5, 1])).toBe('Mon, Fri 22:00-06:00');
  });
});

describe('scr-ntf-inbox-list (PLT-27 AC1-AC3)', () => {
  let http: HttpTestingController;
  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'notifications', component: InboxPage }])] });
    http = TestBed.inject(HttpTestingController);
    signInAs([]);
  });

  async function open(items: InboxItem[], unread = 1): Promise<{ h: RouterTestingHarness; el: HTMLElement }> {
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/notifications');
    (await request(http, '/api/v1/notifications/types')).flush([{ code: 'transfer_requested', name: 'Asset transfer requested', emergency: false, defaultChannels: ['in_app'] }]);
    (await request(http, '/api/v1/notifications')).flush({ items, total: items.length, pageNumber: 1, pageSize: 25, unread });
    await nav;
    await settle(h);
    return { h, el: h.routeNativeElement as HTMLElement };
  }

  it('shows the API rows with the emergency pinned and labelled, recipient as self, and acknowledge for it', async () => {
    const { el } = await open([
      item({ id: 'e1', typeName: 'Audit chain break detected', subject: 'Audit chain break detected', emergency: true, requiresAcknowledgement: true }),
      item({ id: 'n2', readAt: '2026-10-30T13:00:00Z', subject: 'Import finished: IMP-1' }),
    ]);
    const rows = [...el.querySelectorAll('tbody tr')];
    expect(rows.length).toBe(2);
    expect(rows[0].textContent).toContain(ntf.inbox.emergencyPinned);
    expect(rows[0].textContent).toContain('Audit chain break detected');
    expect(rows[0].textContent).toContain('Pat Planner (self)');
    expect(rows[0].textContent).toContain(ntf.inbox.ackRequired);
    expect(rows[1].textContent).toContain(ntf.inbox.stateRead);
    expect(rows[1].textContent).not.toContain(ntf.inbox.emergencyPinned);
    const ack = [...rows[0].querySelectorAll('button')].find((b) => b.textContent?.startsWith(ntf.inbox.acknowledge))!;
    expect(ack).toBeTruthy();
  });

  it('acknowledge posts and the row shows who and when', async () => {
    const { h, el } = await open([item({ id: 'e1', emergency: true, requiresAcknowledgement: true, subject: 'Emergency one' })]);
    const ack = [...el.querySelectorAll('tbody button')].find((b) => b.textContent?.startsWith(ntf.inbox.acknowledge)) as HTMLButtonElement;
    ack.click();
    (await request(http, '/api/v1/notifications/e1/acknowledge', 'POST')).flush(item({
      id: 'e1', emergency: true, requiresAcknowledgement: true, subject: 'Emergency one', readAt: '2026-10-30T14:00:00Z',
      acknowledgedAt: '2026-10-30T14:00:00Z', acknowledgedByName: 'Pat Planner',
    }));
    await settle(h);
    const row = el.querySelector('tbody tr')!;
    expect(row.textContent).toContain('Acknowledged 2026-10-30');
    expect(row.textContent).toContain('by Pat Planner');
    expect(row.textContent).not.toContain(ntf.inbox.emergencyPinned);
  });

  it('empty (nothing yet) offers the next step', async () => {
    const empty = await open([], 0);
    expect(empty.el.querySelector('.ww-empty h2')?.textContent).toBe(ntf.inbox.empty);
    expect(empty.el.querySelector('a[href="/account/notifications"]')).toBeTruthy();
  });

  it('an unavailable source is never shown as empty', async () => {
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/notifications');
    (await request(http, '/api/v1/notifications/types')).flush([]);
    (await request(http, '/api/v1/notifications')).flush({ title: 'Unavailable', status: 503, type: 'x', detail: 'down' }, { status: 503, statusText: 'Unavailable' });
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(el.querySelector('.ww-banner--unavailable')?.textContent).toContain(ntf.inbox.unavailableTitle);
    expect(el.querySelector('.ww-empty')).toBeNull();
    expect(el.querySelector('tbody')).toBeNull();
  });
});

describe('scr-ntf-preferences (PLT-27 AC2, AC6; PLT-28 AC6)', () => {
  let http: HttpTestingController;
  const VIEW: PreferencesView = {
    types: [
      { typeCode: 'audit_chain_break', typeName: 'Audit chain break detected', emergency: true, inApp: true, email: true, defaultChannels: ['in_app', 'email'] },
      { typeCode: 'transfer_requested', typeName: 'Asset transfer requested', emergency: false, inApp: true, email: false, defaultChannels: ['in_app', 'email'] },
    ],
    quietHours: { start: '22:00', end: '06:00', days: [1, 2, 3, 4, 5] }, digest: 'none', timeZone: 'America/Chicago', version: 2, locked: false,
    pushNote: 'Push notifications are not available in this version.',
  };

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'account/notifications', component: PreferencesPage }])] });
    http = TestBed.inject(HttpTestingController);
    signInAs([]);
  });

  async function open(view: PreferencesView = VIEW): Promise<{ h: RouterTestingHarness; el: HTMLElement }> {
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/account/notifications');
    (await request(http, '/api/v1/notifications/preferences')).flush(view);
    await nav;
    await settle(h);
    return { h, el: h.routeNativeElement as HTMLElement };
  }

  it('emergency types are always on with no switch; push is stated unavailable; no push or SMS control exists', async () => {
    const { el } = await open();
    const rows = [...el.querySelectorAll('tbody tr')];
    expect(rows[0].textContent).toContain(ntf.prefs.alwaysOn);
    expect(rows[0].textContent).toContain(ntf.prefs.overrides);
    expect(rows[0].querySelectorAll('input').length).toBe(0);
    expect(rows[1].querySelectorAll('input[type="checkbox"]').length).toBe(2);
    expect(rows[1].textContent).toContain('Mon, Tue, Wed, Thu, Fri 22:00-06:00');
    expect(el.textContent).toContain(ntf.prefs.push);
    const labels = [...el.querySelectorAll('label')].map((l) => l.textContent ?? '');
    expect(labels.some((l) => /push|sms/i.test(l))).toBe(false);
    // every control has a programmatic label
    for (const input of el.querySelectorAll('input, select')) expect(el.querySelector(`label[for="${input.id}"]`) ?? input.closest('fieldset')).toBeTruthy();
  });

  it('saves the channels (emergency types excluded), quiet hours and version; a stale version shows the conflict state', async () => {
    const { h, el } = await open();
    const email = el.querySelector('#em1') as HTMLInputElement;
    email.click();
    await settle(h);
    (el.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit'));
    const put = await request(http, '/api/v1/notifications/preferences', 'PUT');
    expect(put.request.body).toEqual({
      types: [{ typeCode: 'transfer_requested', inApp: true, email: true }], quietStart: '22:00', quietEnd: '06:00', quietDays: [1, 2, 3, 4, 5], digest: 'none', version: 2,
    });
    put.flush({ title: 'Changed by someone else', status: 412, type: 'urn:wrenchwell:problem:concurrency', detail: 'x' }, { status: 412, statusText: 'Precondition Failed' });
    await settle(h);
    expect(el.querySelector('[role="alert"]')?.textContent).toContain(ntf.prefs.conflictTitle);
  });

  it('a start without an end is refused at the field and nothing is sent', async () => {
    const { h, el } = await open({ ...VIEW, quietHours: { start: null, end: null, days: [] } });
    const start = el.querySelector('#qs') as HTMLInputElement;
    start.value = '22:00';
    start.dispatchEvent(new Event('input'));
    await settle(h);
    (el.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit'));
    await settle(h);
    expect(el.querySelector('#qh-err')?.textContent).toBe(ntf.prefs.bothTimes);
    expect(el.querySelector('#pref-summary')?.textContent).toContain('1 problem(s)');
    http.expectNone((r) => r.method === 'PUT');
  });
});
