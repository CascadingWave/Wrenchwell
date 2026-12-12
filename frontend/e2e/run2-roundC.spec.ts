import { CDPSession, Page, expect, test } from '@playwright/test';
import { devPassword, signIn } from './support';

// Run 2 Round C on the live stack (scripts/dev/stack.ps1). C-02 passkeys as a second factor, Chromium only, with the CDP
// virtual authenticator (ctap2, internal, no resident key, user verification on and verified).
// RP SETUP NEEDED: WebAuthn needs a secure context and refuses an IP address as the RP id, so this spec runs on
// http://localhost:<port> (not 127.0.0.1): base URL WW_E2E_PASSKEY_BASE_URL, else WW_E2E_BASE_URL with 127.0.0.1 replaced
// by localhost (for example http://localhost:4410), and the stack must run with Fido2:ServerDomain=localhost and
// Fido2:Origins=http://localhost:4410 (WW_Fido2__ServerDomain / WW_Fido2__Origins).
// Flow: sign in as the seeded acme auditor (password + authenticator code), My account, Add a passkey (named), listed;
// sign out; sign in with the password; on the second step "Use a passkey"; signed in; then the passkey is removed again
// from My account (so the spec can run again). Values asserted as visible text (Standards Guide #1).
// C-09 and C-10: no screen (scripts and CI); covered by the shell harnesses and the structural tests.

const passkeyBase = process.env['WW_E2E_PASSKEY_BASE_URL'] ?? (process.env['WW_E2E_BASE_URL'] ?? '').replace('127.0.0.1', 'localhost');
test.use({ baseURL: passkeyBase });
test.describe.configure({ mode: 'serial' });

const ORG = 'acme';
const EMAIL = 'auditor@acme.test';
const NAME = 'Audra Auditor';
const stamp = Date.now().toString(36);
const label = `E2E passkey ${stamp}`;

async function virtualAuthenticator(page: Page): Promise<{ cdp: CDPSession; id: string }> {
  const cdp = await page.context().newCDPSession(page);
  await cdp.send('WebAuthn.enable');
  const { authenticatorId } = await cdp.send('WebAuthn.addVirtualAuthenticator', {
    options: { protocol: 'ctap2', transport: 'internal', hasResidentKey: false, hasUserVerification: true, isUserVerified: true },
  });
  return { cdp, id: authenticatorId };
}

const factors = (page: Page) => page.getByRole('table', { name: 'Factors' });

test.describe('C-02', () => {
  test.skip(({ browserName }) => browserName !== 'chromium', 'the CDP virtual authenticator is Chromium only');

  test('C02_AC1/AC2/AC5: add a passkey on My account, sign in with password + passkey, remove it', async ({ page }) => {
    const { cdp, id } = await virtualAuthenticator(page);

    // AC1: enrol from My account
    await signIn(page, ORG, EMAIL, NAME);
    await page.goto('/account');
    await expect(page.getByRole('heading', { name: 'Multi-factor', exact: false }).first()).toBeVisible();
    await page.getByLabel(/^Passkey name/).fill(label);
    await page.getByRole('button', { name: 'Add a passkey' }).click();
    await expect(factors(page).getByRole('cell', { name: label, exact: true })).toBeVisible();
    const creds = await cdp.send('WebAuthn.getCredentials', { authenticatorId: id });
    expect(creds.credentials.length).toBe(1);

    // sign out
    await page.getByRole('banner').getByRole('button', { name: 'Sign out' }).click();
    await expect(page.getByRole('heading', { name: 'Sign in' }).first()).toBeVisible();

    // AC2: password, then the passkey on the second step
    await page.goto(`/sign-in?org=${ORG}`);
    await page.getByLabel('Email').fill(EMAIL);
    await page.getByLabel('Password').fill(devPassword());
    await page.getByRole('button', { name: 'Sign in' }).click();
    await expect(page.getByRole('heading', { name: 'Enter authenticator code' })).toBeVisible();
    await expect(page.getByText('Passkeys are not available in this version')).toHaveCount(0);
    await page.getByRole('button', { name: 'Use a passkey' }).click();
    await expect(page.getByRole('banner').getByRole('link', { name: `My account: ${NAME}` })).toBeVisible();
    const after = await cdp.send('WebAuthn.getCredentials', { authenticatorId: id });
    expect(after.credentials[0].signCount).toBeGreaterThan(0);

    // AC5: remove it again (confirmation first); it is no longer listed
    await page.goto('/account');
    const row = factors(page).getByRole('row').filter({ hasText: label });
    await expect(row).toBeVisible();
    await row.getByRole('button', { name: 'Remove factor' }).click();
    const dialog = page.getByRole('dialog').or(page.getByRole('alertdialog'));
    await expect(dialog).toBeVisible();
    await dialog.getByRole('button', { name: /^Remove/ }).click();
    await expect(factors(page).getByRole('cell', { name: label, exact: true })).toHaveCount(0);

    await cdp.send('WebAuthn.removeVirtualAuthenticator', { authenticatorId: id });
  });
});
