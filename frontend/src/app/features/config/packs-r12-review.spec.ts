import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { PackSwitchesPage } from './packs';

/**
 * Run 12 R1 review fix slice (QA, red first), item 3 (MEDIUM): a pack with TWO applicability notices in force is switched on. Each 422
 * notice_confirmation_required names one notice; the Packs screen opens that notice's dialog and, once read, sends the switch again with the
 * confirmations ACCUMULATED (every notice confirmed so far, each {code, version} once). When the same notice code is refused a second time the
 * screen stops retrying and shows the refusal (no loop, no further POST). Sibling: a one-notice pack is switched on after one confirmation.
 */
async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 80; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(h: RouterTestingHarness): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

const SWITCH = '/api/v1/packs/p-ec/switch';

const PACKS = [
  { packId: 'p-ec', code: 'safety_energy_control', name: 'Energy control (lockout and tagout)', organizationState: 'off', organizationReason: null, changedAt: null, changedByName: null,
    hasContent: true, sites: [{ siteId: 's1', siteName: 'Plant 1', override: null, effective: false }] },
];

function notice(code: string, version: number, body: string) {
  return {
    packId: 'p-ec', packCode: 'safety_energy_control', packName: 'Energy control (lockout and tagout)', code, version,
    effectiveFrom: '2027-01-01', citation: 'counsel to confirm', textStatus: 'placeholder', body, confirmed: false,
    statements: [{ code: 'excl_' + code, text: 'Statement of ' + code, counselToConfirm: true }],
  };
}

const APPLICABILITY = notice('energy_control_applicability', 1, 'Applicability notice text supplied by the licensee or counsel.');
const EXCLUSIONS = notice('energy_control_exclusions', 2, 'Exclusions notice text supplied by the licensee or counsel.');

function required(n: ReturnType<typeof notice>) {
  return {
    type: 'urn:wrenchwell:problem:notice-confirmation-required', title: 'Request refused', status: 422, code: 'notice_confirmation_required',
    detail: `Confirm the notice ${n.code} (version ${n.version}) before turning this pack on.`, notice: n,
  };
}

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Dana Whitfield', email: 'dana@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

function button(root: ParentNode, text: string): HTMLButtonElement {
  return [...root.querySelectorAll('button')].find((b) => b.textContent?.trim() === text) as HTMLButtonElement;
}

/** The open notice dialog showing <paramref name="body"/> (the newest one when several match). */
function noticeDialog(body: string): HTMLElement {
  const found = ([...document.querySelectorAll('ww-confirm')] as HTMLElement[]).filter((d) => d.textContent?.includes(body));
  expect(found.length, `a notice dialog showing "${body}" is open`).toBeGreaterThan(0);
  return found[found.length - 1];
}

/** Plant 1 "Set site override on" with a reason; the first switch-on (no confirmation) is answered 422 for <paramref name="first"/>. */
async function switchOnRefused(first: ReturnType<typeof notice>): Promise<{ h: RouterTestingHarness; http: HttpTestingController }> {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'admin/packs', component: PackSwitchesPage }])] });
  const http = TestBed.inject(HttpTestingController);
  signInAs(['configuration.view', 'configuration.edit']);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/admin/packs');
  (await request(http, '/api/v1/packs/switches')).flush(PACKS);
  await nav;
  await settle(h);
  button(h.routeNativeElement as HTMLElement, 'Set site override on').click();
  await settle(h);
  const dialog = document.querySelector('ww-confirm') as HTMLElement;
  const reason = dialog.querySelector('textarea') as HTMLTextAreaElement;
  reason.value = 'Plant 1 runs lockout on presses';
  reason.dispatchEvent(new Event('input'));
  await settle(h);
  button(dialog, 'Set site override on').click();
  await settle(h);
  const post = await request(http, SWITCH, 'POST');
  expect(post.request.body.noticeConfirmations, 'the first switch-on carries no confirmation').toBeUndefined();
  post.flush(required(first), { status: 422, statusText: 'Unprocessable Entity' });
  await settle(h);
  return { h, http };
}

function confirmations(r: TestRequest): { code: string; version: number }[] {
  return (r.request.body.noticeConfirmations ?? []) as { code: string; version: number }[];
}

describe('Item 3: pack switch-on with several notices in force', () => {
  afterEach(() => document.querySelectorAll('.cdk-overlay-container').forEach((o) => (o.innerHTML = '')));

  it('Item3_GivenTwoNotices_WhenBothReadInTurn_ThenConfirmationsAccumulateAndSwitchSucceeds', async () => {
    const { h, http } = await switchOnRefused(APPLICABILITY);
    button(noticeDialog(APPLICABILITY.body), 'I have read the notice').click();
    await settle(h);

    const second = await request(http, SWITCH, 'POST');
    expect(confirmations(second)).toEqual([{ code: 'energy_control_applicability', version: 1 }]);
    second.flush(required(EXCLUSIONS), { status: 422, statusText: 'Unprocessable Entity' });
    await settle(h);

    // item 3: the second notice's dialog opens (it was skipped once noticeConfirmations was set) and its confirmation is added to the first
    button(noticeDialog(EXCLUSIONS.body), 'I have read the notice').click();
    await settle(h);
    const third = await request(http, SWITCH, 'POST');
    expect(third.request.body).toEqual(expect.objectContaining({ scope: 'site', siteId: 's1', state: 'on', reason: 'Plant 1 runs lockout on presses' }));
    const sent = confirmations(third);
    expect(sent.length, 'both confirmations, each once').toBe(2);
    expect([...sent].sort((a, b) => a.code.localeCompare(b.code))).toEqual([
      { code: 'energy_control_applicability', version: 1 }, { code: 'energy_control_exclusions', version: 2 },
    ]);
    third.flush({}, { status: 200, statusText: 'OK' });
    await settle(h);
    (await request(http, '/api/v1/packs/switches')).flush(PACKS);
    await settle(h);
    http.expectNone((r) => r.method === 'POST' && r.url === SWITCH);
  });

  it('Item3_GivenSameNoticeRefusedTwice_WhenRetried_ThenStopsWithErrorAndNoLoop', async () => {
    const { h, http } = await switchOnRefused(APPLICABILITY);
    button(noticeDialog(APPLICABILITY.body), 'I have read the notice').click();
    await settle(h);

    const second = await request(http, SWITCH, 'POST');
    expect(confirmations(second)).toEqual([{ code: 'energy_control_applicability', version: 1 }]);
    second.flush(required(APPLICABILITY), { status: 422, statusText: 'Unprocessable Entity' });
    await settle(h);
    await settle(h);

    http.expectNone((r) => r.method === 'POST' && r.url === SWITCH);
    const alerts = [...(h.routeNativeElement as HTMLElement).querySelectorAll('[role="alert"]')].map((a) => a.textContent ?? '').join(' | ');
    expect(alerts, 'the refusal is shown on the screen').toContain(required(APPLICABILITY).detail);
  });

  it('Item3_GivenOneNotice_WhenRead_ThenSwitchSucceedsWithOneConfirmation', async () => {
    const { h, http } = await switchOnRefused(APPLICABILITY);
    button(noticeDialog(APPLICABILITY.body), 'I have read the notice').click();
    await settle(h);
    const second = await request(http, SWITCH, 'POST');
    expect(confirmations(second)).toEqual([{ code: 'energy_control_applicability', version: 1 }]);
    second.flush({}, { status: 200, statusText: 'OK' });
    await settle(h);
    (await request(http, '/api/v1/packs/switches')).flush(PACKS);
    await settle(h);
    http.expectNone((r) => r.method === 'POST' && r.url === SWITCH);
  });
});
