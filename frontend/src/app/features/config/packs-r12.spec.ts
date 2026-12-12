import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { PackSwitchesPage } from './packs';

/**
 * Run 12 R1b (SAF-12 AC1, AC2): the Packs screen turns a pack with an applicability notice on only with the notice read: the switch-on
 * answered 422 notice_confirmation_required (with the notice) opens the notice dialog (body, statements marked counsel to confirm, version and
 * date); "I have read the notice" sends the switch again with noticeConfirmations [{code, version}]; cancelling sends nothing more.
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

const PACKS = [
  { packId: 'p-ec', code: 'safety_energy_control', name: 'Energy control (lockout and tagout)', organizationState: 'off', organizationReason: null, changedAt: null, changedByName: null,
    hasContent: true, sites: [{ siteId: 's1', siteName: 'Plant 1', override: null, effective: false }] },
];

const NOTICE = {
  packId: 'p-ec', packCode: 'safety_energy_control', packName: 'Energy control (lockout and tagout)', code: 'energy_control_applicability', version: 1,
  effectiveFrom: '2027-01-01', citation: '29 CFR 1910.147(a)(1)(ii)(A) to (E); counsel to confirm', textStatus: 'placeholder',
  body: 'Notice text supplied by the licensee or counsel.', confirmed: false,
  statements: [{ code: 'excl_maritime', text: 'Maritime work', counselToConfirm: true }],
};

const REQUIRED = {
  type: 'urn:wrenchwell:problem:notice-confirmation-required', title: 'Request refused', status: 422, code: 'notice_confirmation_required',
  detail: 'Confirm the applicability notice (version 1) before turning this pack on.', notice: NOTICE,
};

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

async function switchOnAtPlant1(): Promise<{ h: RouterTestingHarness; http: HttpTestingController; first: TestRequest }> {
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
  const first = await request(http, '/api/v1/packs/p-ec/switch', 'POST');
  expect(first.request.body.noticeConfirmations, 'the first switch-on carries no confirmation').toBeUndefined();
  first.flush(REQUIRED, { status: 422, statusText: 'Unprocessable Entity' });
  await settle(h);
  return { h, http, first };
}

describe('SAF-12 notice dialog on the Packs screen', () => {
  afterEach(() => document.querySelectorAll('.cdk-overlay-container').forEach((o) => (o.innerHTML = '')));

  it('SAF12_AC1_GivenNoticeRequired_WhenReadAndConfirmed_ThenSwitchResentWithTheConfirmation', async () => {
    const { h, http } = await switchOnAtPlant1();
    const dialogs = [...document.querySelectorAll('ww-confirm')] as HTMLElement[];
    const notice = dialogs[dialogs.length - 1];
    expect(notice.textContent).toContain('Confirm the applicability notice of Energy control (lockout and tagout)');
    expect(notice.textContent).toContain('Notice text supplied by the licensee or counsel.');
    expect(notice.textContent).toContain('Notice version 1, effective 2027-01-01');
    expect(notice.textContent).toContain('Maritime work (Counsel to confirm)');
    button(notice, 'I have read the notice').click();
    await settle(h);
    const second = await request(http, '/api/v1/packs/p-ec/switch', 'POST');
    expect(second.request.body).toEqual({
      scope: 'site', siteId: 's1', state: 'on', reason: 'Plant 1 runs lockout on presses',
      noticeConfirmations: [{ code: 'energy_control_applicability', version: 1 }],
    });
  });

  it('SAF12_AC2_GivenNoticeRequired_WhenDialogCancelled_ThenNothingMoreIsSent', async () => {
    const { h, http } = await switchOnAtPlant1();
    const dialogs = [...document.querySelectorAll('ww-confirm')] as HTMLElement[];
    button(dialogs[dialogs.length - 1], 'Cancel').click();
    await settle(h);
    http.expectNone((r) => r.method === 'POST' && r.url === '/api/v1/packs/p-ec/switch');
  });
});
