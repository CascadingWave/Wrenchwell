import { execFileSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';

// Run 2 Round D on the live stack (scripts/dev/stack.ps1). C-01 SAML 2.0, the configuration screen and the sign-in button only:
// the full IdP round trip (signed assertion -> ACS) is covered by the backend integration tests (Run2/SamlSignInTests), because
// there is no real IdP here (no egress). The IdP metadata is built in the spec around a throwaway self-signed certificate
// created at run time with openssl (child_process) in a temporary folder that is removed at once; nothing is committed and the
// certificate is never printed. If openssl is not on PATH the test is skipped with that reason.
// Flow: the acme administrator opens Admin > Settings > "Open sign-in providers", adds a provider, chooses SAML 2.0, pastes the
// metadata, "Read metadata" fills the IdP entityID and SSO URL, saves, enables; signs out; the sign-in page shows
// "Sign in with <name>". Cleanup: the provider is disabled again (one enabled provider per organization), so the spec can run
// again and other specs keep the local sign-in page. Values asserted as visible text (Standards Guide #1).

test.describe.configure({ mode: 'serial' });

const ORG = 'acme';
const EMAIL = 'admin@acme.test';
const NAME = 'Avery Admin';
const stamp = Date.now().toString(36);
const providerName = `E2E SAML ${stamp}`;
const ENTITY_ID = 'https://idp.qa.test/saml';
const SSO_URL = 'https://idp.qa.test/sso';

/** A self-signed RSA 2048 certificate (base64 DER body of the PEM), or null with the reason when openssl is unavailable. */
function throwawayCertificate(): { body: string | null; reason: string } {
  const dir = mkdtempSync(join(tmpdir(), 'ww-e2e-saml-'));
  try {
    execFileSync('openssl', ['req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-sha256', '-days', '2', '-subj', '/CN=Wrenchwell E2E Test IdP',
      '-keyout', join(dir, 'k.pem'), '-out', join(dir, 'c.pem')], { stdio: 'ignore', timeout: 30000 });
    const pem = readFileSync(join(dir, 'c.pem'), 'utf8');
    const body = pem.replace(/-----(BEGIN|END) CERTIFICATE-----/g, '').replace(/\s+/g, '');
    return { body, reason: '' };
  } catch {
    return { body: null, reason: 'openssl is not available on PATH: the run-time throwaway certificate cannot be created' };
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
}

function metadata(certBody: string): string {
  return '<md:EntityDescriptor xmlns:md="urn:oasis:names:tc:SAML:2.0:metadata" entityID="' + ENTITY_ID + '">' +
    '<md:IDPSSODescriptor protocolSupportEnumeration="urn:oasis:names:tc:SAML:2.0:protocol">' +
    '<md:KeyDescriptor use="signing"><ds:KeyInfo xmlns:ds="http://www.w3.org/2000/09/xmldsig#"><ds:X509Data><ds:X509Certificate>' + certBody +
    '</ds:X509Certificate></ds:X509Data></ds:KeyInfo></md:KeyDescriptor>' +
    '<md:NameIDFormat>urn:oasis:names:tc:SAML:2.0:nameid-format:persistent</md:NameIDFormat>' +
    '<md:SingleSignOnService Binding="urn:oasis:names:tc:SAML:2.0:bindings:HTTP-Redirect" Location="' + SSO_URL + '"/>' +
    '</md:IDPSSODescriptor></md:EntityDescriptor>';
}

async function openProviders(page: Page): Promise<void> {
  await page.goto('/admin/settings');
  await expect(page.getByRole('heading', { name: 'Organization settings', level: 1 })).toBeVisible();
  await page.getByRole('link', { name: 'Open sign-in providers' }).click();
  await expect(page.getByRole('heading', { name: 'Single sign-on providers', level: 1 })).toBeVisible();
}

const providerRow = (page: Page) => page.getByRole('row').filter({ hasText: providerName });

test.describe('C-01', () => {
  test('C01_AC5: configure a SAML 2.0 provider from its metadata, enable it, and the sign-in page offers "Sign in with <name>"', async ({ page }) => {
    const cert = throwawayCertificate();
    test.skip(cert.body === null, cert.reason);

    await signIn(page, ORG, EMAIL, NAME);
    await openProviders(page);
    await expect(page.getByText('SAML 2.0 is not available')).toHaveCount(0);
    // one enabled provider per organization: a provider left enabled by an interrupted earlier run is disabled first
    for (const stale of await page.getByRole('button', { name: 'Disable provider' }).all()) await stale.click();
    await expect(page.getByRole('button', { name: 'Disable provider' })).toHaveCount(0);
    await page.getByRole('button', { name: 'Add provider' }).first().click();
    const form = page.locator('form[data-ww-form="sso-save"]');
    await expect(form).toBeVisible();

    // protocol choice: a radio or a select option named SAML 2.0
    const radio = form.getByRole('radio', { name: 'SAML 2.0' });
    if (await radio.count()) await radio.check();
    else await form.getByRole('combobox', { name: /Protocol/ }).selectOption({ label: 'SAML 2.0' });

    await form.getByLabel(/^Name/).fill(providerName);
    await form.getByLabel(/^IdP metadata/).fill(metadata(cert.body!));
    await form.getByRole('button', { name: 'Read metadata' }).click();
    await expect(form.getByLabel(/^IdP entityID/)).toHaveValue(ENTITY_ID);
    await expect(form.getByLabel(/^SSO URL/)).toHaveValue(SSO_URL);
    await form.getByRole('button', { name: 'Save' }).click();

    // listed as saml2, then enabled
    await expect(providerRow(page)).toBeVisible();
    await expect(providerRow(page).getByRole('cell', { name: 'saml2', exact: true })).toBeVisible();
    await providerRow(page).getByRole('button', { name: 'Enable provider' }).click();
    await expect(providerRow(page).getByText('Enabled', { exact: true })).toBeVisible();

    // signed out, the sign-in page offers the provider by name
    await page.getByRole('banner').getByRole('button', { name: 'Sign out' }).click();
    await expect(page.getByRole('heading', { name: 'Sign in' }).first()).toBeVisible();
    await page.goto(`/sign-in?org=${ORG}`);
    await expect(page.getByRole('button', { name: 'Sign in with company account' })).toBeVisible(); // label unchanged for SAML (spec 2.6)

    // cleanup: disable it again (the local sign-in page of the other specs stays as it was)
    await signIn(page, ORG, EMAIL, NAME);
    await openProviders(page);
    await providerRow(page).getByRole('button', { name: 'Disable provider' }).click();
    await expect(providerRow(page).getByText('Disabled', { exact: true })).toBeVisible();
  });

  test('C01_AC5 negative: metadata that is not XML is refused on "Read metadata" and nothing is saved', async ({ page }) => {
    await signIn(page, ORG, EMAIL, NAME);
    await openProviders(page);
    const before = await page.getByRole('row').count();
    await page.getByRole('button', { name: 'Add provider' }).first().click();
    const form = page.locator('form[data-ww-form="sso-save"]');
    await expect(form).toBeVisible(); // the choice is counted only once the form is shown
    const radio = form.getByRole('radio', { name: 'SAML 2.0' });
    if (await radio.count()) await radio.check();
    else await form.getByRole('combobox', { name: /Protocol/ }).selectOption({ label: 'SAML 2.0' });
    await form.getByLabel(/^IdP metadata/).fill('this is not xml');
    await form.getByRole('button', { name: 'Read metadata' }).click();
    await expect(page.getByRole('alert').first()).toBeVisible();
    await expect(form.getByLabel(/^IdP entityID/)).toHaveValue('');
    await form.getByRole('button', { name: 'Cancel' }).click();
    await expect(page.getByRole('row')).toHaveCount(before);
  });
});
