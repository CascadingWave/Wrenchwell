import { Page, expect, test } from '@playwright/test';
import { signIn, userLink } from './support';

// Run 2 Round A on the live stack (scripts/dev/stack.ps1), signed in as the seeded acme administrator.
// C-14: a rate-limited sign-in (429 + Retry-After, intercepted) says how long to wait.
// C-16: an invitation link carries its token in the fragment; the page cleans the address bar; the old path form still
//       opens the form and is cleaned to /invitation.
// C-15: the dev stack runs without a key-ring certificate, so About says "Key ring not encrypted".
// UX1-CANCEL: Cancel on the Add qualification form forgets its unsaved state (no "Leave this page?" afterwards).
// Values are asserted as visible text (Standards Guide #1). Data: seed-dev plus what this spec creates through the UI.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const menu = (page: Page) => page.getByRole('navigation', { name: 'Main navigation' });
const leaveDialog = (page: Page) => page.getByRole('alertdialog').filter({ has: page.getByRole('heading', { name: 'Leave this page?' }) });

test.describe('C-14', () => {
  test('C14_AC5: a 429 on sign-in with Retry-After 20 shows "You are going too fast. Try again in 20 seconds."', async ({ page }) => {
    await page.route('**/api/v1/auth/sign-in', (route) => route.fulfill({
      status: 429,
      headers: { 'Retry-After': '20', 'Content-Type': 'application/problem+json' },
      body: JSON.stringify({ type: 'urn:wrenchwell:problem:rate-limited', title: 'Too many attempts', status: 429, detail: 'Too many attempts.' }),
    }));
    await page.goto('/sign-in?org=acme');
    await expect(page.getByText('Acme Facilities')).toBeVisible();
    await page.getByLabel('Email').fill('admin@acme.test');
    await page.getByLabel('Password').fill('not-the-password');
    await page.getByRole('button', { name: 'Sign in' }).click();
    await expect(page.getByText('You are going too fast. Try again in 20 seconds.')).toBeVisible();
    await expect(page.getByText('We could not sign you in with those details.')).toHaveCount(0);
  });
});

test.describe('C-16', () => {
  test('C16_AC1/AC2: the invite link carries the token after #; the page cleans the address; the old path form is cleaned to /invitation', async ({ page, browser }) => {
    await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
    await page.goto('/admin/users');
    await page.getByRole('link', { name: 'Invite user' }).first().click();
    const email = `e2e.c16.${stamp}@acme.test`;
    await page.getByLabel('Email').fill(email);
    await page.getByLabel('Full name').fill(`Hana Hash ${stamp}`);
    await page.getByLabel('Role').selectOption({ label: 'Technician' });
    await page.getByRole('button', { name: 'Send invitation' }).click();
    const link = (await page.getByTestId('invite-link').textContent())!.trim();
    expect(link).toContain('/invitation#');
    const url = new URL(link);
    expect(url.pathname).toBe('/invitation');
    expect(url.search).toBe('');
    const token = url.hash.slice(1);
    expect(token).toMatch(/^[0-9a-f]{32}\.\S+$/);

    // the old path form built from the same token still opens the form, and the address is cleaned to /invitation
    const old = await browser.newContext();
    const o = await old.newPage();
    await o.goto(`/invitation/${token}`);
    await expect(o.getByText(`You were invited to Acme Facilities as ${email}.`)).toBeVisible();
    await expect(o).toHaveURL((u) => u.pathname === '/invitation' && u.hash === '' && !u.href.includes(token));
    await old.close();

    // the new link: the page loads, the address bar holds no # and no token, acceptance completes
    const guest = await browser.newContext();
    const g = await guest.newPage();
    await g.goto(link);
    await expect(g.getByText(`You were invited to Acme Facilities as ${email}.`)).toBeVisible();
    expect(g.url()).not.toContain('#');
    expect(g.url()).not.toContain(token);
    expect(new URL(g.url()).pathname).toBe('/invitation');
    const pw = `E2e-${stamp}-c16-Ok`;
    await g.getByLabel(/^New password/).fill(pw);
    await g.getByLabel(/^Confirm new password/).fill(pw);
    await g.locator('.wz-frame, .ww-formfoot').getByRole('button', { name: 'Next', exact: true }).first().click();
    await expect(g.locator('li.wz-step[aria-current="step"]')).toContainText('Enrol MFA'); // accepted: step 2 of the setup
    expect(g.url()).not.toContain(token);
    await guest.close();
  });
});

test.describe('C-15', () => {
  test('C15_AC2: the dev stack has no key-ring certificate, so About says "Key ring not encrypted"', async ({ page }) => {
    await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
    await page.goto('/about');
    await expect(page.getByRole('heading', { name: 'About', level: 1 })).toBeVisible();
    await expect(page.getByText('Key ring not encrypted')).toBeVisible();
    await expect(page.getByText('Encrypted with a certificate')).toHaveCount(0);
  });
});

test.describe('UX1-CANCEL', () => {
  async function openAddQualification(page: Page): Promise<void> {
    await page.goto('/admin/users');
    await (await userLink(page, 'Pat Planner')).click();
    const quals = page.locator('#t-qual');
    await expect(quals.getByRole('heading', { name: 'Qualifications', level: 2 })).toBeVisible();
    await quals.getByRole('button', { name: 'Add qualification' }).click();
    await quals.getByLabel(/^Certificate number/).fill(`CANCEL-${stamp}`);
  }

  test('UXCANCEL_AC1: Cancel on Add qualification forgets the typing (no leave dialog); without Cancel the dialog asks', async ({ page }) => {
    await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
    await openAddQualification(page);
    await page.locator('#t-qual').getByRole('button', { name: 'Cancel', exact: true }).click();
    await menu(page).getByRole('link', { name: 'Roles', exact: true }).click();
    await expect(page.getByRole('heading', { name: 'Roles', level: 1 })).toBeVisible();
    await expect(leaveDialog(page)).toHaveCount(0);

    // without Cancel: leaving asks; Keep editing keeps the page and the typed value
    await openAddQualification(page);
    await menu(page).getByRole('link', { name: 'Roles', exact: true }).click();
    await expect(leaveDialog(page)).toBeVisible();
    await leaveDialog(page).getByRole('button', { name: 'Keep editing' }).click();
    await expect(leaveDialog(page)).toHaveCount(0);
    await expect(page.locator('#t-qual').getByLabel(/^Certificate number/)).toHaveValue(`CANCEL-${stamp}`);
  });
});
