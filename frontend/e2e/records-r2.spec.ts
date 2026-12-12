import { expect, test } from '@playwright/test';
import { signIn, userLink } from './support';

// Round 2 on the live stack: audit trail, security events, chain verification, legal holds, exports with hash
// verification and the retention no-policy wording (decision D32). Data is created through the UI where the step is
// about a change; values are asserted as visible text. Signed in as the seeded acme administrator (all permissions).

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);

test.beforeEach(async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
});

test('PLT-22: the audit trail shows a change made through the UI a moment ago (role.created)', async ({ page }) => {
  const roleName = `E2E Audit ${stamp}`;
  await page.getByRole('link', { name: 'Roles' }).first().click();
  await page.getByRole('link', { name: 'Add role' }).first().click();
  await page.getByLabel('Name').fill(roleName);
  await page.getByRole('checkbox', { name: 'View Users' }).check();
  await page.getByRole('button', { name: 'Save role' }).click();
  await expect(page.getByRole('heading', { name: 'Roles', level: 1 })).toBeVisible();

  await page.getByRole('link', { name: 'Audit trail', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Audit trail', level: 1 })).toBeVisible();
  await page.getByLabel('Record type').selectOption({ label: 'Role' });
  await page.getByLabel('Action').selectOption({ label: 'create' });
  await page.getByRole('button', { name: 'Apply filters' }).click();
  const row = page.getByRole('table', { name: 'Audit events' }).getByRole('row', { name: new RegExp(roleName) });
  await expect(row).toContainText('role.created');
  await expect(row).toContainText('Avery Admin (user)');

  // the event opens read only: no control edits or deletes it
  await row.getByRole('link', { name: 'Open event' }).click();
  await expect(page.getByRole('heading', { name: /Audit event \d+/, level: 1 })).toBeVisible();
  await expect(page.getByText('This is a view of a record the application cannot change.')).toBeVisible();
  await expect(page.getByRole('main').getByRole('textbox')).toHaveCount(0);
  await expect(page.getByRole('main').getByRole('button', { name: /edit|delete|save/i })).toHaveCount(0);
});

test('PLT-26: security events show a count for each kind, as numbers, never blank', async ({ page }) => {
  await page.getByRole('link', { name: 'Security events' }).click();
  await expect(page.getByRole('heading', { name: 'Security events', level: 1 })).toBeVisible();
  // the role created above is an administrator change inside the last 7 days
  for (const kind of ['failed_sign_in', 'permission_denied', 'lockout', 'admin_change']) {
    await expect(page.getByTestId(`count-${kind}`)).toHaveText(/^\d+$/);
  }
  await expect(page.getByTestId('count-admin_change')).not.toHaveText('0');
  await expect(page.getByRole('table', { name: 'Counts by kind and day' })).toBeVisible();
  await expect(page.getByText(/^As of /)).toBeVisible();
});

test('PLT-22 AC4: verify chain now records an intact result', async ({ page }) => {
  await page.getByRole('link', { name: 'Audit chain' }).click();
  await expect(page.getByRole('heading', { name: 'Audit chain verification', level: 1 })).toBeVisible();
  await page.getByRole('button', { name: 'Verify chain now' }).first().click();
  await expect(page.getByRole('status').filter({ hasText: 'Verification complete and recorded' })).toContainText('all seals intact');
  await expect(page.getByText(/Chain break found/)).toHaveCount(0);
});

test('PLT-23/WOM-49: place a legal hold on a user and see it listed as active', async ({ page }) => {
  // the hold target is a real user id taken from the users list (the hold form takes an identifier)
  await page.getByRole('link', { name: 'Users' }).first().click();
  await (await userLink(page, 'Toni Tech')).click();
  await expect(page.getByRole('heading', { name: 'Toni Tech', level: 1 })).toBeVisible();
  const userId = page.url().split('/').pop()!;

  await page.getByRole('link', { name: 'Legal holds' }).click();
  await page.getByRole('link', { name: 'Place hold' }).first().click();
  // blocked path first: nothing is placed
  await page.getByRole('button', { name: 'Place hold' }).click();
  await expect(page.getByRole('alert').filter({ hasText: '2 field(s) need attention' })).toBeVisible();
  await expect(page.getByText('Scope target is required.')).toBeVisible();

  const reason = `E2E dispute ${stamp}`;
  await page.getByLabel('A user').check();
  await page.getByLabel('Scope target').fill(userId);
  await page.getByLabel('Reason').fill(reason);
  await page.getByRole('button', { name: 'Place hold' }).click();
  await expect(page.getByRole('heading', { name: 'Legal holds', level: 1 })).toBeVisible();
  await expect(page.getByRole('status').filter({ hasText: /Legal hold HOLD-.* placed\./ })).toBeVisible();
  const row = page.getByRole('table', { name: 'Legal holds' }).getByRole('row', { name: new RegExp(reason) });
  await expect(row).toContainText('A user');
  await expect(row).toContainText(userId);
  await expect(row).toContainText('Active');
  await expect(row).toContainText('Avery Admin');
});

test('PLT-24: a single-record export of a user is produced and its hashes verify', async ({ page }) => {
  await page.getByRole('link', { name: 'Users' }).first().click();
  await (await userLink(page, 'Toni Tech')).click();
  await page.getByRole('link', { name: 'Export with audit trail' }).click();
  await expect(page.getByRole('heading', { name: 'Request export', level: 1 })).toBeVisible();
  await expect(page.getByText(/^Pre-filled from User /)).toBeVisible();
  await expect(page.getByLabel('Single record with audit trail')).toBeChecked();
  await page.getByRole('button', { name: 'Request export' }).click();

  await expect(page.getByRole('heading', { name: 'Exports', level: 1 })).toBeVisible();
  await expect(page.getByRole('status').filter({ hasText: /Export EXP-.* requested\./ })).toBeVisible();
  const row = page.getByRole('table', { name: 'Exports' }).getByRole('row').filter({ hasText: 'Single record with audit trail' }).first();
  await expect(row).toContainText('app_user');
  await expect(row.getByRole('link', { name: 'Download export' })).toBeVisible();
  await row.getByRole('button', { name: 'Verify hashes' }).click();
  await expect(page.getByRole('status').filter({ hasText: 'Hashes verified: all match' })).toBeVisible();
});

test('D32: a record type with no approved policy reads "No policy set", never blank or a number', async ({ page }) => {
  await page.getByRole('link', { name: 'Retention policies' }).click();
  await expect(page.getByRole('heading', { name: 'Retention policies', level: 1 })).toBeVisible();
  const noPolicy = page.getByRole('table', { name: 'Retention policies' }).getByTestId('no-policy').first();
  await expect(noPolicy).toHaveText('No policy set: records are kept and not stamped');
  // the record type's own page says the same for its current period
  const typeName = (await noPolicy.locator('xpath=ancestor::tr').getByRole('link').textContent())!.trim();
  await page.getByRole('link', { name: typeName, exact: true }).first().click();
  await expect(page.getByTestId('current-period')).toHaveText('No policy set: records are kept and not stamped');
});
