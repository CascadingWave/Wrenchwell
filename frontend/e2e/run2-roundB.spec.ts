import { Page, expect, test } from '@playwright/test';
import { existsSync, readFileSync } from 'node:fs';
import { devPassword, freshCode, signIn, stateFile, userLink } from './support';

// Run 2 Round B on the live stack (scripts/dev/stack.ps1), signed in as the seeded acme administrator.
// C-03: a qualification of a type that requires evidence is saved with an evidence PDF (generated here) and no certificate
//       number; the file name shows and the download is a 200 attachment.
// C-04: typed values on the Add qualification form survive an idle timeout (forced with page.clock) and come back after the
//       same person signs in again, with the notice; an explicit sign-out leaves no draft in sessionStorage.
// L-R3 and C-08: no screen of their own (API and script items); covered by the backend and shell harness tests.
// Values are asserted as visible text (Standards Guide #1). Data: seed-dev plus what this spec creates through the UI.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const menu = (page: Page) => page.getByRole('navigation', { name: 'Main navigation' });
const leaveDialog = (page: Page) => page.getByRole('alertdialog').filter({ has: page.getByRole('heading', { name: 'Leave this page?' }) });
const NOTICE = 'We restored what you typed before you were signed out.';

function pdf(text: string): Buffer {
  return Buffer.from(`%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\n% ${text}\ntrailer << /Root 1 0 R >>\n%%EOF\n`, 'ascii');
}

async function openPatPlanner(page: Page): Promise<void> {
  await page.goto('/admin/users');
  await (await userLink(page, 'Pat Planner')).click(); // F1929: another spec invites "Pat Planner <stamp>"
  await expect(page.locator('#t-qual').getByRole('heading', { name: 'Qualifications', level: 2 })).toBeVisible();
}

/** Signs in on the sign-in page that is already open (keeps its return target): password, then an authenticator code. */
async function signInHere(page: Page, org: string, email: string): Promise<void> {
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password').fill(devPassword());
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('heading', { name: 'Enter authenticator code' })).toBeVisible();
  const file = stateFile(org, email);
  if (!existsSync(file)) throw new Error(`No stored authenticator key for ${email}; run a spec that enrols it first.`);
  await page.getByLabel('Authenticator code').fill(await freshCode(page, file, readFileSync(file, 'utf8').trim()));
  await page.getByRole('button', { name: 'Sign in' }).click();
}

const draftKeys = (page: Page) =>
  page.evaluate(() => Array.from({ length: sessionStorage.length }, (_, i) => sessionStorage.key(i)!).filter((k) => k.startsWith('ww.draft')));

test.describe('C-03', () => {
  test('C03_AC1/AC2: a qualification of an evidence type is saved with a PDF and no number; the file name shows; the download is an attachment', async ({ page }) => {
    await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
    const typeName = `E2E evidence ${stamp}`;
    await page.goto('/admin/qualification-types');
    await page.getByRole('button', { name: 'Add qualification type' }).first().click();
    await page.getByLabel(/^Name/).fill(typeName);
    await page.getByLabel(/^Every qualification of this type needs an evidence/).check();
    await page.getByRole('button', { name: 'Save type' }).click();
    await expect(page.getByRole('table', { name: 'Qualification types' }).getByRole('cell', { name: typeName, exact: true })).toBeVisible();

    await openPatPlanner(page);
    const quals = page.locator('#t-qual');
    await quals.getByRole('button', { name: 'Add qualification' }).click();
    await quals.getByLabel(/^Type/).selectOption({ label: typeName });
    await expect(quals.getByText('Files are not scanned for malware. PDF, PNG or JPEG.')).toBeVisible();
    const fileName = `evidence-${stamp}.pdf`;
    await quals.getByLabel(/^Evidence file/).setInputFiles({ name: fileName, mimeType: 'application/pdf', buffer: pdf(`C-03 ${stamp}`) });
    await quals.getByRole('button', { name: 'Save qualification' }).click();
    await expect(quals.getByText('Qualification saved.')).toBeVisible();
    const row = quals.getByRole('row').filter({ hasText: typeName });
    await expect(row).toContainText('Valid');

    // the file name shows with its Download link (on the qualification, opened for edit)
    await row.getByRole('button', { name: `Edit qualification: ${typeName}` }).click();
    await expect(quals.getByText(fileName)).toBeVisible();
    const download = quals.getByRole('link', { name: /^Download/ });
    await expect(download).toBeVisible();
    const href = (await download.getAttribute('href'))!;
    expect(href).toMatch(/^\/api\/v1\/users\/[0-9a-f-]{36}\/qualifications\/[0-9a-f-]{36}\/evidence$/);
    const res = await page.request.get(href);
    expect(res.status()).toBe(200);
    expect(res.headers()['content-disposition'] ?? '').toContain('attachment');
    expect((await res.body()).subarray(0, 5).toString('ascii')).toBe('%PDF-');
    await quals.getByRole('button', { name: 'Cancel', exact: true }).click();
  });
});

test.describe('C-04', () => {
  test('C04_AC1: typed values survive an idle timeout and come back after signing in again, with the notice; the form is unsaved again', async ({ page, context }) => {
    await page.clock.install(); // before navigation: the session band's timer runs on the controlled clock
    await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
    await openPatPlanner(page);
    const quals = page.locator('#t-qual');
    await quals.getByRole('button', { name: 'Add qualification' }).click();
    const issuer = `Board ${stamp}`;
    const cert = `DRAFT-${stamp}`;
    await quals.getByLabel(/^Issuer/).fill(issuer);
    await quals.getByLabel(/^Certificate number/).fill(cert);
    const detailPath = new URL(page.url()).pathname;

    // force the idle timeout: jump past the idle expiry the server reports, so the band reaches zero and signs out
    const idleExpiresAt = await page.evaluate(async () => (await (await fetch('/api/v1/auth/me')).json()).session.idleExpiresAt as string);
    const browserNow = await page.evaluate(() => Date.now());
    await page.clock.fastForward(Date.parse(idleExpiresAt) - browserNow + 5_000);
    await expect(page).toHaveURL((u) => u.pathname === '/sign-in' && u.searchParams.get('reason') === 'timeout');
    await expect(page.getByText('Your session ended. Sign in again to continue.')).toBeVisible();
    expect((await draftKeys(page)).length).toBe(1); // the draft is in this tab's sessionStorage
    await page.clock.setSystemTime(new Date()); // back to real time
    await context.clearCookies({ name: 'ww_session' }); // the server session has ended too

    await signInHere(page, 'acme', 'admin@acme.test');
    await expect(page).toHaveURL((u) => u.pathname === detailPath);
    await expect(quals.getByRole('heading', { name: 'Qualifications', level: 2 })).toBeVisible();
    await expect(quals.getByText(NOTICE)).toBeVisible();
    await expect(quals.getByRole('button', { name: 'Discard' })).toBeVisible();
    await expect(quals.getByLabel(/^Issuer/)).toHaveValue(issuer);
    await expect(quals.getByLabel(/^Certificate number/)).toHaveValue(cert);
    expect(await draftKeys(page)).toEqual([]); // taken on restore

    // the restored form is unsaved again: leaving asks
    await menu(page).getByRole('link', { name: 'Roles', exact: true }).click();
    await expect(leaveDialog(page)).toBeVisible();
    await leaveDialog(page).getByRole('button', { name: 'Keep editing' }).click();
    await expect(quals.getByLabel(/^Certificate number/)).toHaveValue(cert);
    await quals.getByRole('button', { name: 'Cancel', exact: true }).click();
  });

  test('C04_AC4: an explicit sign-out with a typed form leaves no draft; after signing in no notice is shown', async ({ page }) => {
    await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
    await openPatPlanner(page);
    const quals = page.locator('#t-qual');
    await quals.getByRole('button', { name: 'Add qualification' }).click();
    await quals.getByLabel(/^Certificate number/).fill(`SIGNOUT-${stamp}`);
    // a draft left from an earlier timeout in this tab is purged too
    await page.evaluate(() => sessionStorage.setItem('ww.draft.v1.stale.user./admin/users', JSON.stringify({ savedAt: new Date().toISOString(), url: '/admin/users', forms: {} })));

    await page.getByRole('banner').getByRole('button', { name: 'Sign out' }).click();
    await expect(leaveDialog(page)).toBeVisible();
    await leaveDialog(page).getByRole('button', { name: 'Leave and discard' }).click();
    await expect(page).toHaveURL(/\/sign-in/);
    expect(await draftKeys(page)).toEqual([]);

    await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
    await openPatPlanner(page);
    await expect(page.locator('#t-qual').getByText(NOTICE)).toHaveCount(0);
    await expect(page.locator('#t-qual').getByLabel(/^Certificate number/)).toHaveCount(0); // the form is not reopened
    expect(await draftKeys(page)).toEqual([]);
  });
});
