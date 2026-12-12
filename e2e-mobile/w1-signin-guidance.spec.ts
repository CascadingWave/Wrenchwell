// Run 8 WIRING ROUND W1 (QA, RED): sign-in guidance on the REAL scr-mob-signin (K8-87 live defect 2). A person whose
// authenticator enrolment is still pending signs in on the phone; the server answers mfa_enrolment_required and the
// screen must say WHAT TO DO (set up multi-factor sign-in, on the web), never the wrong-credentials line.
//
// The person is synthetic: invited by the administrator through the API, password set on the real web invitation
// wizard, the wizard left at the authenticator step (enrolment pending).
import { randomUUID } from 'node:crypto';
import { expect, test } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { WebBase, adminAsync, submitMobileSignInAsync } from './support-w1';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

const Generic = 'Sign-in did not work. Check the organization, email and password.';

test('a person whose authenticator enrolment is pending is told to set it up, not to check the organization, email and password', async ({ page, browser }) => {
  test.setTimeout(150_000);
  const admin = await adminAsync(browser);
  const roles = await admin.api<unknown>('GET', '/api/v1/roles');
  const role = ((roles.body as { items?: { id: string; name: string }[] }).items ?? (roles.body as { id: string; name: string }[]))
    .find(r => /^technician/i.test(r.name));
  expect(role, 'a baseline Technician role').toBeTruthy();
  const stamp = `${Date.now().toString(36)}`;
  const email = `e2e.w1.pending.${stamp}@acme.test`;
  const password = `E2e-${stamp}-W1-Pending!`;
  const invite = await admin.api<{ acceptPath: string }>('POST', '/api/v1/users',
    { fullName: `W1 Pending ${stamp}`, email, employeeNumber: null, roleId: role!.id, allSites: true, siteIds: [], reason: 'E2E W1 pending enrolment', primarySiteId: null });
  expect(invite.status, JSON.stringify(invite.body)).toBe(201);

  // the person sets a password on the real web wizard and stops at the authenticator step
  const guest = await browser.newContext({ baseURL: WebBase, viewport: { width: 1280, height: 900 }, isMobile: false, hasTouch: false });
  const g = await guest.newPage();
  await g.goto(invite.body.acceptPath);
  await expect(g.getByRole('heading', { name: 'Set up your account', level: 1 })).toBeVisible();
  await g.getByLabel(/^Full name/).fill(`W1 Pending ${stamp}`);
  await g.getByLabel(/^New password/).fill(password);
  await g.getByLabel(/^Confirm new password/).fill(password);
  await g.locator('.wz-frame, .ww-formfoot').getByRole('button', { name: 'Next', exact: true }).first().click();
  await expect(g.getByTestId('manual-key')).toBeVisible(); // enrolment offered, deliberately NOT completed
  await guest.close();

  // out-of-band API truth: the server answers mfa_enrolment_required for this person (the precondition is real)
  const probe = await page.request.post('/api/v1/mobile/auth/sign-in', {
    data: { organization: 'acme', email, password, device: { installId: randomUUID(), platform: 'web', osVersion: '0', appVersion: '1.0.0' } },
    headers: { 'X-App-Version': '1.0.0', 'X-Client-Platform': 'web' },
  });
  const probeBody = await probe.json().catch(() => ({}));
  expect(probeBody.status, `server answer ${probe.status()} ${JSON.stringify(probeBody)}`).toBe('mfa_enrolment_required');

  // the REAL phone screen
  await page.goto('/sign-in');
  await submitMobileSignInAsync(page, email, password);
  // the screen answers with SOME message first (either the wrong one or the guidance), then it must not be the generic one
  await expect(page.getByText(Generic).or(page.getByTestId('ww-signin-message')).first()).toBeVisible({ timeout: 15_000 });
  await expect(page.getByText(Generic), 'mfa_enrolment_required must not read as wrong credentials').toHaveCount(0);
  await expect(page.getByTestId('ww-signin-message')).toContainText(/set up multi-factor sign-in/i);
  await expect(page.getByTestId('ww-signin-message')).toContainText(/web|browser|computer/i);
  await admin.ctx.close();
});
