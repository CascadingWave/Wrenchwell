import { Page, expect, test } from '@playwright/test';
import { signIn, userLink } from './support';

// Round R6c identity and access screens on the live stack (PLT-17..21). Happy path created through the UI: the
// administrator adds a service account, creates an API key and sees it exactly once; adds a team and a member; adds a
// qualification type and records a qualification of that type on Pat Planner. Blocked path: a service account saved
// without a scope shows the field error and nothing is stored (checked out of band through the API).
// The dev seed provides Toni Tech and Pat Planner in acme and at least one active site.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const accountName = `E2E sync ${stamp}`;
const teamName = `E2E crew ${stamp}`;
const typeName = `E2E certificate ${stamp}`;
const sidebar = (page: Page) => page.getByRole('navigation', { name: 'Main navigation' });

interface PageJson<T> { items: T[]; total: number }
interface AccountJson { id: string; name: string; activeKeys: number }

function inDays(days: number): string {
  return new Date(Date.now() + days * 86_400_000).toISOString().slice(0, 10);
}

test('R6c happy path: service account and key shown once, team with a member, qualification on a user', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');

  // ---- service account through the form ----
  await sidebar(page).getByRole('link', { name: 'Service accounts' }).click();
  await expect(page.getByRole('heading', { name: 'Service accounts', level: 1 })).toBeVisible();
  await page.getByRole('link', { name: 'Add service account' }).first().click();
  await page.getByLabel(/^Name/).fill(accountName);
  await page.getByLabel(/^Purpose/).fill('End-to-end check of the service account form');
  await page.getByLabel(/^Owner/).selectOption({ label: 'Avery Admin' });
  await page.getByLabel('Assets: read').check();
  await page.getByRole('button', { name: 'Save service account' }).click();
  await expect(page.getByRole('heading', { name: accountName, level: 1 })).toBeVisible();
  await expect(page.getByText('A key in a web address is rejected; keys go in a request header (X-Api-Key).').first()).toBeVisible();

  // ---- create a key: shown once in the dialog, never on the page afterwards ----
  await page.getByLabel(/^Set expiry/).fill(inDays(30));
  await page.getByRole('button', { name: 'Create API key' }).click();
  const dialog = page.getByRole('dialog');
  await expect(dialog.getByRole('heading', { name: `New API key for ${accountName}` })).toBeVisible();
  const key = await dialog.getByLabel('API key value').inputValue();
  expect(key).toMatch(/^wwk_/);
  await dialog.getByRole('button', { name: 'I have copied the key' }).click();
  await expect(dialog).toBeHidden();
  await expect(page.getByRole('table', { name: 'API keys (only a verifier is stored)' }).getByRole('row')).toHaveCount(2);
  expect(await page.content()).not.toContain(key);
  expect(page.url()).not.toContain(key);
  const list = (await (await page.request.get(`/api/v1/service-accounts?search=${encodeURIComponent(accountName)}`)).json()) as PageJson<AccountJson>;
  expect(list.items.find((a) => a.name === accountName)?.activeKeys).toBe(1);

  // ---- team with a member ----
  await sidebar(page).getByRole('link', { name: 'Teams' }).click();
  await expect(page.getByRole('heading', { name: 'Teams', level: 1 })).toBeVisible();
  await page.getByRole('link', { name: 'Add team' }).first().click();
  await page.getByLabel(/^Name/).fill(teamName);
  await page.getByLabel(/^Description/).fill('End-to-end crew');
  await page.getByRole('main').getByLabel(/^Site/).selectOption({ index: 1 }); // the top-bar site switcher is also labelled Site
  await page.getByRole('button', { name: 'Save team' }).click();
  await expect(page.getByRole('heading', { name: teamName, level: 1 })).toBeVisible();
  await page.getByLabel(/^Person to add/).selectOption({ label: 'Toni Tech' });
  await page.getByRole('button', { name: 'Add member', exact: true }).click();
  await expect(page.getByText('Toni Tech was added.')).toBeVisible();
  await expect(page.getByRole('table', { name: 'Members' }).getByRole('cell', { name: 'Toni Tech', exact: true })).toBeVisible();

  // ---- qualification type, then a qualification of that type on Pat Planner ----
  await sidebar(page).getByRole('link', { name: 'Qualification types' }).click();
  await expect(page.getByText('There is no delete. A type in use can only be made inactive.')).toBeVisible();
  await page.getByRole('button', { name: 'Add qualification type' }).first().click();
  await page.getByLabel(/^Name/).fill(typeName);
  await page.getByLabel('Every qualification of this type needs an expiry date').check();
  await page.getByRole('button', { name: 'Save type' }).click();
  await expect(page.getByRole('table', { name: 'Qualification types' }).getByRole('cell', { name: typeName, exact: true })).toBeVisible();

  await sidebar(page).getByRole('link', { name: 'Users', exact: true }).click();
  await (await userLink(page, 'Pat Planner')).click();
  const quals = page.locator('#t-qual');
  await expect(quals.getByRole('heading', { name: 'Qualifications', level: 2 })).toBeVisible();
  await quals.getByRole('button', { name: 'Add qualification' }).click();
  await quals.getByLabel(/^Type/).selectOption({ label: typeName });
  await quals.getByLabel(/^Certificate number/).fill(`E2E-${stamp}`);
  await quals.getByLabel(/^Expires on/).fill(inDays(400));
  await quals.getByRole('button', { name: 'Save qualification' }).click();
  await expect(quals.getByText('Qualification saved.')).toBeVisible();
  const row = quals.getByRole('row').filter({ hasText: `E2E-${stamp}` });
  await expect(row).toContainText(`E2E-${stamp}`);
  await expect(row).toContainText('Valid');
});

test('R6c blocked path: a service account without a scope shows the field error and nothing is stored', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  const blockedName = `E2E blocked ${stamp}`;
  await page.goto('/admin/service-accounts/new');
  await page.getByLabel(/^Name/).fill(blockedName);
  await page.getByLabel(/^Purpose/).fill('Must not be saved');
  await page.getByRole('button', { name: 'Save service account' }).click();
  await expect(page.getByRole('alert').filter({ hasText: 'Choose at least one scope.' })).toBeVisible();
  await expect(page.getByRole('group', { name: /^Scopes/ })).toContainText('Choose at least one scope.');
  await expect(page).toHaveURL(/\/admin\/service-accounts\/new$/);
  const list = (await (await page.request.get(`/api/v1/service-accounts?search=${encodeURIComponent(blockedName)}`)).json()) as PageJson<AccountJson>;
  expect(list.total).toBe(0);
});
