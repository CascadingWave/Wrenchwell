import { Page, expect, test } from '@playwright/test';
import { operatorSignIn, signIn, userLink } from './support';

// UX1 review fix round 1 (Orchestrator 2026-11-01). M2: saving one form on a page must not forget unsaved edits in another
// form on the same page (organization settings sections, user detail profile vs role assignment, site overview vs
// business calendar). M1: the operator console asks before a route change loses typed input. Signed in as the seeded
// acme administrator; the operator console with the bootstrap operator.

test.describe.configure({ mode: 'default' });

const stamp = Date.now().toString(36);
const leaveDialog = (page: Page) => page.getByRole('alertdialog').filter({ has: page.getByRole('heading', { name: 'Leave this page?' }) });
const menu = (page: Page) => page.getByRole('navigation', { name: 'Main navigation' });

async function expectAskedThenDiscard(page: Page): Promise<void> {
  await expect(leaveDialog(page)).toBeVisible();
  await leaveDialog(page).getByRole('button', { name: 'Keep editing' }).click();
  await expect(leaveDialog(page)).toHaveCount(0);
}

test('M2 settings: saving the policy section keeps the unsaved licensee edit of the organization section', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  await page.goto('/admin/settings');
  await page.getByLabel(/^Licensee name/).fill(`Unsaved licensee ${stamp}`);
  await page.getByRole('link', { name: 'Password and session policy' }).click();
  const minLength = page.getByLabel(/^Minimum password length/);
  await minLength.fill(await minLength.inputValue()); // same value: the save changes nothing in the organization
  await page.getByRole('button', { name: 'Save settings' }).click();
  await expect(page.getByRole('status').filter({ hasText: /settings saved\./i })).toBeVisible();
  await menu(page).getByRole('link', { name: 'Users', exact: true }).click();
  await expectAskedThenDiscard(page);
  await expect(page.getByRole('heading', { name: 'Organization settings', level: 1 })).toBeVisible();
});

test('M2 user detail: assigning a role keeps the unsaved profile edit', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  await page.goto('/admin/users/new');
  const name = `Dirty Forms ${stamp}`;
  await page.getByLabel(/^Full name/).fill(name);
  await page.getByLabel(/^Email/).fill(`dirty.${stamp}@acme.test`);
  await page.getByLabel(/^Role/).first().selectOption({ label: 'Technician' });
  await page.getByRole('button', { name: 'Send invitation' }).click();
  await expect(page.getByRole('status').filter({ hasText: `dirty.${stamp}@acme.test` }).first()).toBeVisible(); // the save toast names the email
  await page.goto('/admin/users');
  await (await userLink(page, name)).click(); // F1933: the users table is paged
  await page.locator('#emp').fill(`EMP-${stamp}`);
  await page.locator('#ar').selectOption({ index: 1 });
  await page.locator('#areason').fill('Review fix test');
  await page.getByRole('button', { name: 'Assign role' }).click();
  await expect(page.getByRole('status').filter({ hasText: /\S/ }).last()).toBeVisible();
  await menu(page).getByRole('link', { name: 'Roles', exact: true }).click();
  await expectAskedThenDiscard(page);
});

test('M2 site detail: saving a calendar exception keeps the unsaved overview edit', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  await page.goto('/admin/sites');
  await page.getByRole('link', { name: /North Plant/ }).first().click();
  await page.getByLabel(/^Street address/).fill(`${stamp} Unsaved Street`);
  await page.getByRole('navigation', { name: 'Sections' }).getByRole('link', { name: 'Business calendar' }).click();
  await page.getByRole('button', { name: 'Add calendar exception' }).click();
  const day = 1 + (parseInt(stamp.slice(-3), 36) % 27);
  await page.locator('#xd').fill(`2031-0${1 + (day % 9)}-${String(day).padStart(2, '0')}`);
  await page.locator('#xk').selectOption('closed');
  await page.getByRole('button', { name: 'Save exception' }).click();
  await expect(page.getByRole('status').filter({ hasText: /\S/ }).last()).toBeVisible();
  await menu(page).getByRole('link', { name: 'Users', exact: true }).click();
  await expectAskedThenDiscard(page);
});

test('M1 operator console: a route change with typed input asks first', async ({ page }) => {
  await operatorSignIn(page);
  await page.goto('/operator/accounts/new');
  await page.locator('#on').fill(`Unsaved Operator ${stamp}`);
  await page.getByRole('navigation', { name: 'Operator console navigation' }).getByRole('link', { name: 'Templates' }).click();
  await expectAskedThenDiscard(page);
  await expect(page.locator('#on')).toHaveValue(`Unsaved Operator ${stamp}`);
});
