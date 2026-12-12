import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { SettingsPage } from './settings';

/**
 * Run 7 R2a, CO-R7-10 (screen part): the mail tab's "Send test email".
 * Contract: the test send names its recipient (the signed-in person's own address, Session.user.email) in the body the server
 * requires ({ to }); the screen shows the server's decision as it came (sent / failed / suppressed with the server's reason),
 * never re-deriving it: a sandbox suppression is an info banner, not an error; the hint names the address the test goes to.
 */
const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };
const ME_EMAIL = 'avery.admin@acme.test';
const SANDBOX_REASON = 'This is a sandbox organization; no email is sent.';

function signInAs(permissions: string[], email: string | null = ME_EMAIL): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email } as never, organization: ORG, permissions, sites: [],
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
  for (let i = 0; i < 5; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

const SETTINGS = {
  id: 'cfg1', organization: { ...ORG, status: 'active' }, licenseeDisplayName: 'Acme Facilities Inc.',
  branding: { licenseeDisplayName: 'Acme Facilities Inc.', topBar: 'brand', hasLogo: false, logoName: null, logoContentType: null },
  policy: { passwordMinLength: 12, passwordHistoryDepth: 5, passwordAgingDays: null, lockoutThreshold: 5, lockoutMinutes: 15, sessionIdleMinutes: 30, sessionAbsoluteMinutes: 720, importDraftDays: 30 },
  diagnosticsOptIn: false, ssoEnabled: false, creatorCannotApprove: true, mailSecretSet: true, rowVersion: 7,
  platformDefaults: [], topBarPalette: ['brand', 'tint', 'info'], updatedAt: '2026-10-29T14:02:00Z', updatedByName: 'Ada Admin',
};
// the sender address is deliberately NOT the signed-in person's address, so a hint naming the sender cannot pass case 5
const MAIL = { host: 'smtp.example.test', port: 587, security: 'starttls', senderName: 'Wrenchwell', senderAddress: 'ww@example.test', accountName: 'ww', secretSet: true, rowVersion: 3 };

interface Opened { el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController }

async function openMailTab(email: string | null = ME_EMAIL): Promise<Opened> {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'admin/settings', component: SettingsPage }])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(['organization.view', 'organization.edit'], email);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/admin/settings?tab=mail');
  (await request(http, '/api/v1/settings')).flush(SETTINGS);
  (await request(http, '/api/v1/settings/mail')).flush(MAIL);
  await nav;
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

function testButton(el: HTMLElement): HTMLButtonElement {
  const b = [...el.querySelectorAll('button')].find((x) => x.textContent?.trim() === 'Send test email') as HTMLButtonElement | undefined;
  expect(b, 'the Send test email button is on the mail tab').toBeTruthy();
  return b!;
}

async function sendTest(o: Opened, answer: object): Promise<TestRequest> {
  testButton(o.el).click();
  const req = await request(o.http, '/api/v1/settings/mail/test', 'POST');
  req.flush(answer);
  await settle(o.h);
  return req;
}

/** The test-result banner: the role=status banner that is not the mail-missing one, in the mail tab. */
function resultBanner(el: HTMLElement): HTMLElement | null {
  return ([...el.querySelectorAll('.ww-banner[role="status"]')] as HTMLElement[]).find((b) => b.dataset['testid'] !== 'mail-missing') ?? null;
}

/** The banner's text without decorative aria-hidden parts (the icon glyph), whitespace collapsed. */
function spokenText(el: HTMLElement): string {
  const c = el.cloneNode(true) as HTMLElement;
  c.querySelectorAll('[aria-hidden="true"]').forEach((x) => x.remove());
  return (c.textContent ?? '').replace(/\s+/g, ' ').trim();
}

describe('CO-R7-10 mail tab test send', () => {
  it('CO_R7_10_GivenSignedInPerson_WhenSendingTestEmail_ThenPostsToTheirOwnAddress', async () => {
    const o = await openMailTab();
    const req = await sendTest(o, { outcome: 'sent', reason: null });
    expect(req.request.body, 'the server requires the recipient; RED today: the body is {}').toEqual({ to: ME_EMAIL });
  });

  it('CO_R7_10_GivenSandboxOrganization_WhenServerSuppresses_ThenInfoBannerWithServerReason', async () => {
    const o = await openMailTab();
    await sendTest(o, { outcome: 'suppressed', reason: SANDBOX_REASON });
    const banner = resultBanner(o.el);
    expect(banner, 'a result banner is shown').toBeTruthy();
    expect(banner!.getAttribute('role')).toBe('status');
    expect(banner!.classList.contains('ww-banner--info'), 'suppressed is information, not a failure (RED today: error banner)').toBe(true);
    expect(banner!.classList.contains('ww-banner--error')).toBe(false);
    expect(banner!.classList.contains('ww-banner--success')).toBe(false);
    expect(spokenText(banner!), 'the screen shows the server reason as it came').toBe(SANDBOX_REASON);
    expect(o.el.textContent).not.toContain('The test email failed');
  });

  it('CO_R7_10_GivenServerSent_WhenSendingTestEmail_ThenSuccessBanner (pin)', async () => {
    const o = await openMailTab();
    await sendTest(o, { outcome: 'sent', reason: null });
    const banner = resultBanner(o.el);
    expect(banner?.classList.contains('ww-banner--success')).toBe(true);
    expect(banner?.classList.contains('ww-banner--error')).toBe(false);
    expect(banner?.textContent).toContain('Test email sent.');
  });

  it('CO_R7_10_GivenServerFailed_WhenSendingTestEmail_ThenErrorBannerWithReason (pin)', async () => {
    const o = await openMailTab();
    await sendTest(o, { outcome: 'failed', reason: 'x' });
    const banner = resultBanner(o.el);
    expect(banner?.classList.contains('ww-banner--error')).toBe(true);
    expect(banner?.classList.contains('ww-banner--success')).toBe(false);
    expect(banner?.textContent).toContain('The test email failed: x');
  });

  it('CO_R7_10_GivenMailTab_WhenShown_ThenHintNamesTheTestRecipientAddress', async () => {
    const o = await openMailTab();
    const form = o.el.querySelector('form[data-ww-form="settings-mail"]')!;
    const hints = ([...form.querySelectorAll('.ww-hint')] as HTMLElement[]).map((x) => x.textContent ?? '');
    expect(hints.some((t) => t.includes(ME_EMAIL)), 'a hint on the mail form names the address the test goes to (RED today)').toBe(true);
  });
  // ---- Run 7 review fix round 1 (qa10, red first): item 20 of fixitems_r1a (independent review of R2b at 487defb) ----
  for (const [what, email] of [['empty', ''], ['null', null]] as const) {
    it(`FIX-R1-20 GivenSignedInPersonWith${what}Email_WhenMailTabShown_ThenSendTestEmailDisabledAndNothingSent`, async () => {
      const o = await openMailTab(email);
      const b = testButton(o.el);
      expect(b.disabled, 'RED today: the button only checks canEdit and busy, so it posts { to: null } and gets 400').toBe(true);
      b.click();
      await settle(o.h);
      expect(o.http.match((r) => r.url === '/api/v1/settings/mail/test').length, 'nothing sent').toBe(0);
    });
  }

  it('FIX-R1-20 sibling GivenSignedInPersonWithEmail_WhenMailTabShown_ThenSendTestEmailEnabled (pin)', async () => {
    const o = await openMailTab();
    expect(testButton(o.el).disabled).toBe(false);
  });
});
