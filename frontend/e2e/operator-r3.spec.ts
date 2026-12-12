import { Page, expect, test } from '@playwright/test';
// CO-R7-18 row 29 (lead E7): the operator sign-in and fresh-code helpers are the shared copies in support.ts (no local duplicates)
import { operatorSignIn } from './support';

// Round 3 operator console on the live stack (PLT-43, PLT-44, PLT-46 hook, PLT-47). Signs in as a bootstrap operator
// (Tools create-operator) whose email is WW_E2E_OPERATOR_EMAIL and whose password file is WW_E2E_OPERATOR_PASSWORD_FILE;
// the authenticator key enrolled at first sign-in is kept in WW_E2E_STATE_DIR. One chained journey: template ->
// provision -> suspend -> reactivate -> offboard (export, delivery, keep) -> offboarded; then an operator account and
// the operations register; plus one negative spec per create form. Values are asserted as visible text.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);

async function confirmWithReason(page: Page, button: string, reason: string): Promise<void> {
  const dialog = page.getByRole('dialog');
  await dialog.getByRole('textbox').fill(reason);
  await dialog.getByRole('button', { name: button }).click();
  await expect(dialog).toBeHidden();
}

test.beforeEach(async ({ page }) => {
  await operatorSignIn(page);
});

test('PLT-43/44/47 chained journey: template, provision, suspend, reactivate, offboard with export and keep', async ({ page }) => {
  const templateName = `E2E template ${stamp}`;
  const tenantName = `E2E Tenant ${stamp}`;
  const code = `e2e-${stamp}`;

  // PLT-44: a provisioning template created through the form
  await page.getByRole('navigation', { name: 'Operator console navigation' }).getByRole('link', { name: 'Templates' }).click();
  await page.getByRole('link', { name: 'Add template' }).first().click();
  await page.getByLabel('Name').fill(templateName);
  await page.getByLabel('Default configuration values').fill('{"licensee_display_name": "E2E Licensee"}');
  await page.getByLabel('Default pack switches').fill('{"core": "on"}');
  await page.getByLabel('Default roles to seed').fill('["Administrator", "Technician"]');
  await page.getByRole('button', { name: 'Save template' }).click();
  await expect(page.getByText('Template saved as version 1.')).toBeVisible();
  await page.getByRole('navigation', { name: 'Operator console navigation' }).getByRole('link', { name: 'Templates' }).click();
  await expect(page.getByRole('table', { name: 'Provisioning templates' }).getByRole('row', { name: new RegExp(templateName) })).toContainText('Active');

  // PLT-44 AC1: provision from the template; the first administrator's link is shown once
  await page.getByRole('navigation', { name: 'Operator console navigation' }).getByRole('link', { name: 'Tenants' }).click();
  await page.getByRole('link', { name: 'Provision tenant' }).first().click();
  await page.getByLabel('Choose template').selectOption({ label: `${templateName} v1` });
  await page.getByLabel('Name').fill(tenantName);
  await page.getByLabel('Short code').fill(code);
  await page.getByLabel('Default time zone').selectOption('America/Chicago');
  await page.getByLabel('First administrator email').fill(`first.admin@${code}.example.test`);
  await page.getByRole('button', { name: 'Provision tenant' }).click();
  await expect(page.getByText(`${tenantName} is provisioned and active`)).toBeVisible();
  await expect(page.getByTestId('accept-link')).toContainText(/\/invitation[/#]/); // Run 2 C-16: the token moved to the fragment (/invitation#...)
  await page.getByRole('link', { name: 'Open tenant' }).click();
  await expect(page.getByRole('heading', { name: `Tenant: ${tenantName} (${code})`, level: 1 })).toBeVisible();
  await expect(page.getByText(`${templateName} v1`)).toBeVisible();
  await expect(page.getByText('This console has no access to tenant data')).toBeVisible();

  // PLT-43 AC1/AC2: suspend with a reason, then reactivate
  await page.getByRole('button', { name: 'Suspend' }).click();
  await confirmWithReason(page, 'Suspend', 'E2E payment review');
  await expect(page.getByRole('heading', { name: 'Tenant is suspended' })).toBeVisible();
  await page.getByRole('button', { name: 'Reactivate' }).click();
  await confirmWithReason(page, 'Reactivate', 'E2E review complete');
  await expect(page.getByText('Tenant reactivated.')).toBeVisible();
  await page.getByRole('link', { name: 'Lifecycle events' }).click();
  const events = page.getByRole('table', { name: 'Lifecycle events (read-only ledger)' });
  await expect(events.getByRole('row', { name: /Suspended/ })).toContainText('E2E payment review');
  await expect(events.getByRole('row', { name: /Reactivated/ })).toContainText('E2E review complete');
  await expect(events.getByRole('row', { name: /Provisioned/ })).toContainText(`${templateName} v1`);

  // PLT-47: start offboarding; keep-or-purge is not offered before the export delivery is recorded
  await page.getByRole('link', { name: 'Status and lifecycle' }).click();
  await page.getByRole('button', { name: 'Start offboarding' }).click();
  await confirmWithReason(page, 'Start offboarding', 'E2E end of contract');
  await expect(page.getByText('Offboarding started.')).toBeVisible();
  await expect(page.getByText('The tenant export is produced and its delivery recorded before keep or purge can be chosen.')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Choose keep or purge' })).toHaveCount(0);

  // PLT-46 hook: request the tenant export (produced under the organization's context; contents never shown)
  await page.getByRole('link', { name: 'Backup and export' }).click();
  await page.getByRole('button', { name: 'Request tenant export' }).click();
  await expect(page.getByText(/Tenant export EXP-[0-9A-F]{6} succeeded/)).toBeVisible();
  await page.getByRole('link', { name: 'Status and lifecycle' }).click();
  await page.getByRole('button', { name: 'Record export delivery' }).click();
  await confirmWithReason(page, 'Record export delivery', 'Customer IT by secure transfer');
  await expect(page.getByText('Export delivery recorded.')).toBeVisible();

  // PLT-47 AC3: keep is the default
  await page.getByRole('button', { name: 'Choose keep or purge' }).click();
  const dialog = page.getByRole('dialog');
  await expect(dialog.getByLabel('Keep the data (default)')).toBeChecked();
  await dialog.getByLabel('Reason').fill('E2E contract keeps data');
  await dialog.getByRole('button', { name: 'Record decision' }).click();
  await expect(page.getByText('Keep recorded. Nothing was purged.')).toBeVisible();
  await page.getByRole('button', { name: 'Mark offboarded' }).click();
  await confirmWithReason(page, 'Mark offboarded', 'E2E offboarding complete');
  await expect(page.getByRole('heading', { name: 'Read only' })).toBeVisible();

  // the list shows the tenant with status as icon and text
  await page.getByRole('navigation', { name: 'Operator console navigation' }).getByRole('link', { name: 'Tenants' }).click();
  await page.getByLabel('Search').fill(code);
  await page.getByRole('button', { name: 'Apply filters' }).click();
  await expect(page.getByRole('table', { name: 'Tenants' }).getByRole('row', { name: new RegExp(tenantName) })).toContainText('Offboarded');
});

test('PLT-43: a console administrator adds an operator; the one-time setup link is shown', async ({ page }) => {
  await page.getByRole('navigation', { name: 'Operator console navigation' }).getByRole('link', { name: 'Operator accounts' }).click();
  await page.getByRole('link', { name: 'Add operator' }).click();
  await page.getByLabel('Name').fill(`E2E Operator ${stamp}`);
  await page.getByLabel('Email').fill(`e2e.operator.${stamp}@example.test`);
  await page.getByLabel('Operator role').selectOption({ label: 'Operator' });
  await page.getByRole('button', { name: 'Save operator' }).click();
  await expect(page.getByTestId('setup-link')).toContainText('/operator/sign-in#setup='); // Run 2 C-16: token in the fragment
  await page.getByRole('link', { name: 'Operator accounts' }).last().click();
  await expect(page.getByRole('table', { name: 'Operator accounts' }).getByRole('row', { name: new RegExp(`E2E Operator ${stamp}`) })).toContainText('Setup link not used yet');
});

test('PLT-46: the operations register is read only and states that operations run by command', async ({ page }) => {
  await page.getByRole('navigation', { name: 'Operator console navigation' }).getByRole('link', { name: 'Operations' }).click();
  await expect(page.getByRole('heading', { name: 'Operations register', level: 1 })).toBeVisible();
  await expect(page.getByText('Backups, upgrades and restores are run by documented commands, not buttons.')).toBeVisible();
});

test('negative: an empty provision form is refused at the fields and nothing is created', async ({ page }) => {
  await page.getByRole('link', { name: 'Provision tenant' }).first().click();
  await page.getByRole('button', { name: 'Provision tenant' }).click();
  await expect(page.getByText(/Please fix \d problem\(s\) before continuing/)).toBeVisible();
  await expect(page.getByText('Enter the organization name')).toBeVisible();
  await expect(page.getByText('Enter a valid email address')).toBeVisible();
  const res = await page.request.get('/api/v1/operator/tenants?search=e2e-neg');
  expect(await res.json()).toEqual([]);
});

test('negative: a template with an unknown configuration key is refused and not listed', async ({ page }) => {
  const name = `E2E bad ${stamp}`;
  await page.getByRole('navigation', { name: 'Operator console navigation' }).getByRole('link', { name: 'Templates' }).click();
  await page.getByRole('link', { name: 'Add template' }).first().click();
  await page.getByLabel('Name').fill(name);
  await page.getByLabel('Default configuration values').fill('{"password_min_length": 4}');
  await page.getByRole('button', { name: 'Save template' }).click();
  await expect(page.getByText(/Unknown configuration key "password_min_length"/)).toBeVisible();
  const res = await page.request.get(`/api/v1/operator/templates?search=${encodeURIComponent(name)}`);
  expect(await res.json()).toEqual([]);
});
