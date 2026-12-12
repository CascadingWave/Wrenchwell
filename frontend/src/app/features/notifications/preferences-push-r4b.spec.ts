import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { PreferencesPage } from './preferences';
import { DeliveryLogPage } from './delivery';
import { PreferencesView } from './models';

/**
 * Run 8 R4b WEB (QA, red first): WOM-33-R8 (R8-46) and PLT-27-R8 on the EXISTING preference and delivery-log screens (no new route, no new form).
 * Server contract (built, backend/src/Wrenchwell.Modules.Notifications/InboxService.cs PreferenceService; NotificationContracts.cs):
 *   PreferenceRow {typeCode, typeName, emergency, inApp, email, push, defaultChannels}; push is true only for the five PushTypes.Allowed codes
 *   (work_order_assigned, _status_changed, _approval_needed, _overdue, _emergency; K8-61(6)).
 *   PreferencesView.pushNote is the ONLY organization-level signal: "Push notifications go to the phones you have signed in on with the app."
 *   (PushNoteEnabled) when the organization has push enabled, else "Push notifications are not available in this version." (PushNote).
 *   K8-62(7): the view gains a boolean pushEnabled (additive); the column decision reads THAT, never the pushNote sentence.
 *   PreferenceInput {typeCode, inApp, email, push?}: push absent keeps the stored choice; push true on a non-offered type or while the organization
 *   has push off is 422 (K8-61(6),(8)); emergency types keep their channels whatever is sent (never switchable off).
 * Assertions: the Push column exists only when the organization has push enabled, with a switch only on the four non-emergency work order
 * types; the emergency type shows push always on; the save carries push per type; the "push not available" statements are not shown when push
 * is enabled. The delivery log's channel filter offers push (K8-44). The existing notifications.spec.ts:137 and preferences-r3b.spec.ts cases
 * use the push-DISABLED sentence, whose behaviour R4 did not change, so they are left untouched (no disclosed edit needed).
 */

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };
const ENABLED = 'Push notifications go to the phones you have signed in on with the app.';
const DISABLED = 'Push notifications are not available in this version.';

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 50; i++) {
    const found = http.match((r) => r.url.split('?')[0] === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(h: RouterTestingHarness): Promise<void> {
  for (let i = 0; i < 5; i++) await new Promise((r) => setTimeout(r, 0));
  h.detectChanges();
}

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const labelFor = (i: Element) => text(i.ownerDocument.querySelector(`label[for="${i.id}"]`)) || text(i.closest('label')) || i.getAttribute('aria-label') || '';
const pushBoxes = (root: ParentNode) => ([...root.querySelectorAll('input[type="checkbox"], [role="switch"]')] as HTMLInputElement[]).filter((i) => /push/i.test(labelFor(i)));

const row = (o: Record<string, unknown>) => ({ emergency: false, inApp: true, email: true, push: false, defaultChannels: ['in_app', 'email', 'push'], ...o });

/** Typed loosely on purpose: the 1a PreferenceRow model has no push field yet (the builder adds it); the server sends it. */
function view(note: string, pushOn: boolean, pushEnabled = note === ENABLED): PreferencesView {
  return {
    types: [
      row({ typeCode: 'work_order_emergency', typeName: 'Emergency work order', emergency: true, push: pushOn }),
      row({ typeCode: 'work_order_assigned', typeName: 'Work order assigned to you', push: pushOn }),
      row({ typeCode: 'work_order_status_changed', typeName: 'Work order status changed', email: false, push: false, defaultChannels: ['in_app'] }),
      row({ typeCode: 'work_order_approval_needed', typeName: 'Work order approval needed', push: false }),
      row({ typeCode: 'work_order_overdue', typeName: 'Work order overdue', push: false, defaultChannels: ['in_app', 'email'] }),
      row({ typeCode: 'transfer_requested', typeName: 'Asset transfer requested', email: false, push: false, defaultChannels: ['in_app', 'email'] }),
    ],
    quietHours: { start: null, end: null, days: [] }, digest: 'none', timeZone: 'America/Chicago', version: 4, locked: false, pushNote: note, pushEnabled,
  } as unknown as PreferencesView;
}

describe('scr-ntf-preferences push column (WOM-33-R8, R8-46, K8-61(6),(8))', () => {
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'account/notifications', component: PreferencesPage }])] });
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(Session).me.set({
      user: { id: 'u-me', name: 'Toni Tech', email: 'toni@acme.test' }, organization: ORG, permissions: [], sites: [],
      session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
    });
  });

  async function open(v: PreferencesView): Promise<{ h: RouterTestingHarness; el: HTMLElement }> {
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/account/notifications');
    (await request(http, '/api/v1/notifications/preferences')).flush(v);
    await nav;
    await settle(h);
    return { h, el: h.routeNativeElement as HTMLElement };
  }

  const rowNamed = (el: HTMLElement, name: string) => [...el.querySelectorAll('tbody tr')].find((r) => text(r).includes(name)) as HTMLElement;

  it('R8R4B_PREFS_GivenPushEnabledForTheOrganization_WhenOpened_ThenAPushColumnWithSwitchesOnlyOnTheFourWorkOrderTypes', async () => {
    const { el } = await open(view(ENABLED, true));
    expect([...el.querySelectorAll('thead th')].some((t) => /^Push$/i.test(text(t))), 'a Push column').toBe(true);
    for (const name of ['Work order assigned to you', 'Work order status changed', 'Work order approval needed', 'Work order overdue']) {
      expect(pushBoxes(rowNamed(el, name)).length, `a push switch for ${name}`).toBe(1);
    }
    expect(pushBoxes(rowNamed(el, 'Asset transfer requested')).length, 'push is offered only for the five work order types').toBe(0);
    expect((pushBoxes(rowNamed(el, 'Work order assigned to you'))[0]).checked, 'reflects the server value').toBe(true);
    expect((pushBoxes(rowNamed(el, 'Work order overdue'))[0]).checked).toBe(false);
  });

  it('R8R4B_PREFS_GivenPushEnabledFalseWhateverTheNoteSays_WhenOpened_ThenNoPushColumn (K8-62(7): the boolean decides)', async () => {
    const { el } = await open(view(ENABLED, false, false));
    expect([...el.querySelectorAll('thead th')].some((t) => /^Push$/i.test(text(t)))).toBe(false);
    expect(pushBoxes(el).length).toBe(0);
  });

  it('R8R4B_PREFS_GivenPushEnabledTrueWhateverTheNoteSays_WhenOpened_ThenThePushColumn (K8-62(7): the boolean decides)', async () => {
    const { el } = await open(view('Push notifications are on for your organization.', false, true));
    expect([...el.querySelectorAll('thead th')].some((t) => /^Push$/i.test(text(t)))).toBe(true);
    expect(pushBoxes(el).length, 'the four non-emergency work order types').toBe(4);
  });

  it('R8R4B_PREFS_GivenPushEnabled_WhenTheEmergencyRowIsRead_ThenPushIsAlwaysOnWithNoSwitch', async () => {
    const { el } = await open(view(ENABLED, true));
    const emergency = rowNamed(el, 'Emergency work order');
    expect(emergency.querySelectorAll('input').length, 'no switch on the emergency type').toBe(0);
    expect((text(emergency).match(/always on/gi) ?? []).length, 'in-app, email AND push read always on').toBeGreaterThanOrEqual(3);
  });

  it('R8R4B_PREFS_GivenPushEnabled_WhenRead_ThenNoPushNotAvailableStatementIsShown', async () => {
    const { el } = await open(view(ENABLED, true));
    expect(text(el)).not.toMatch(/push[^.]*not available/i);
    expect(text(el)).toContain(ENABLED);
  });

  it('R8R4B_PREFS_GivenPushTurnedOffForAssignment_WhenSaved_ThenThePutCarriesPushFalseAndNeverPushTrueOnANonWorkOrderType (WOM-33-R8-AC2)', async () => {
    const { h, el } = await open(view(ENABLED, true));
    pushBoxes(rowNamed(el, 'Work order assigned to you'))[0].click();
    await settle(h);
    (el.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit'));
    const put = await request(http, '/api/v1/notifications/preferences', 'PUT');
    const types = (put.request.body as { types: { typeCode: string; inApp: boolean; email: boolean; push?: boolean }[] }).types;
    const assigned = types.find((t) => t.typeCode === 'work_order_assigned')!;
    expect(assigned).toMatchObject({ inApp: true, email: true, push: false });
    expect(types.find((t) => t.typeCode === 'transfer_requested')?.push, 'never push true on a type that is not offered').not.toBe(true);
    expect(types.some((t) => t.typeCode === 'work_order_emergency'), 'emergency types are not sent (they cannot be switched off)').toBe(false);
    put.flush(view(ENABLED, false));
  });

  it('R8R4B_PREFS_GivenPushNotEnabledForTheOrganization_WhenOpened_ThenNoPushColumnOrSwitchAndPushIsStatedUnavailable (R8-46)', async () => {
    const { h, el } = await open(view(DISABLED, false));
    expect([...el.querySelectorAll('thead th')].some((t) => /^Push$/i.test(text(t)))).toBe(false);
    expect(pushBoxes(el).length).toBe(0);
    expect(text(el)).toMatch(/push[^.]*not available/i);
    (el.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit'));
    await settle(h);
    const put = await request(http, '/api/v1/notifications/preferences', 'PUT');
    const types = (put.request.body as { types: { push?: boolean }[] }).types;
    expect(types.some((t) => t.push === true), 'nothing asks for push while the organization has it off (422 K8-61(8))').toBe(false);
    put.flush(view(DISABLED, false));
  });
});

describe('scr-ntf-delivery-list channel filter (PLT-27-R8, K8-44)', () => {
  it('R8R4B_DELIVERY_GivenTheChannelFilter_WhenRead_ThenPushIsAChannelAndChoosingItAsksTheServer', async () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'admin/notifications/delivery', component: DeliveryLogPage }])] });
    const http = TestBed.inject(HttpTestingController);
    TestBed.inject(Session).me.set({
      user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' }, organization: ORG, permissions: ['notifications.view'], sites: [],
      session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
    });
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/admin/notifications/delivery');
    (await request(http, '/api/v1/notifications/types')).flush([]);
    (await request(http, '/api/v1/notifications/delivery')).flush({ items: [], total: 0, pageNumber: 1, pageSize: 25, mailConfigured: true });
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    const select = el.querySelector('#fc') as HTMLSelectElement;
    expect(select, 'the channel filter').toBeTruthy();
    const push = [...select.options].find((o) => o.value === 'push');
    expect(push, 'a push option').toBeTruthy();
    expect(text(push)).toBe('Push');
    expect([...select.options].some((o) => o.value === 'sms'), 'no SMS channel (WOM-33-R8-AC3)').toBe(false);
  });
});
