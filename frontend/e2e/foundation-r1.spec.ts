import { expect, test } from '@playwright/test';
import { signIn, userLink } from './support';

// Round 1 journey on the live stack: sign-in with MFA, organization-scoped users and roles, invite and accept, role-
// limited navigation, and blocked paths (generic failure, validation, self-deactivation refused). Values are asserted
// as visible text (Standards Guide #1). Data comes from seed-dev plus what this spec creates through the UI.

test.describe.configure({ mode: 'serial' });

test('PLT-13: a wrong password shows the one generic message (no account enumeration)', async ({ page }) => {
  await page.goto('/sign-in?org=acme');
  await expect(page.getByText('Acme Facilities')).toBeVisible();
  await page.getByLabel('Email').fill('nobody@acme.test');
  await page.getByLabel('Password').fill('not-the-password');
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('alert')).toContainText('We could not sign you in with those details.');
});

test('PLT-09/13/15/16: admin signs in with MFA, sees only own-organization users, invites a user who accepts', async ({ page, browser }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  await page.getByRole('link', { name: 'Users' }).first().click();
  await expect(page.getByRole('heading', { name: 'Users', level: 1 })).toBeVisible();
  await expect(await userLink(page, 'Toni Tech')).toBeVisible(); // F1933: searched (the table is paged)
  // PLT-09 AC5: ops@x.test also exists in birch (Sam Supervisor); acme lists only its own people (searched for: no row)
  await expect(await userLink(page, 'Sam Supervisor')).toHaveCount(0);
  await expect(await userLink(page, 'Blake Admin')).toHaveCount(0); // birch's administrator: searched for, no row

  // invite through the form; first the blocked path (nothing is sent)
  const stamp = Date.now().toString(36);
  const email = `e2e.${stamp}@acme.test`;
  await page.getByRole('link', { name: 'Invite user' }).first().click();
  await page.getByRole('button', { name: 'Send invitation' }).click();
  await expect(page.getByText('Please fix 2 problem(s) before continuing')).toBeVisible();
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Full name').fill(`Erin E2E ${stamp}`);
  await page.getByLabel('Role').selectOption({ label: 'Technician' });
  await page.getByRole('button', { name: 'Send invitation' }).click();
  const link = (await page.getByTestId('invite-link').textContent())!.trim();

  const guest = await browser.newContext();
  const g = await guest.newPage();
  await g.goto(link);
  await expect(g.getByText(`You were invited to Acme Facilities as ${email}.`)).toBeVisible();
  await g.getByLabel(/^New password/).fill('short');
  await g.getByLabel('Confirm new password').fill('short');
  await g.getByRole('button', { name: 'Next', exact: true }).click(); // UX1 Round B: step 1 of the setup wizard (Run 1: 'Set password')
  await expect(g.getByRole('alert')).toContainText('Use at least');
  const pw = `E2e-${stamp}-pass-Ok`;
  await g.getByLabel(/^New password/).fill(pw);
  await g.getByLabel('Confirm new password').fill(pw);
  await g.getByRole('button', { name: 'Next', exact: true }).click(); // UX1 Round B: step 1 of the setup wizard (Run 1: 'Set password')
  await expect(g.getByText('Your password is set.')).toBeVisible();
  await signIn(g, 'acme', email, `Erin E2E ${stamp}`, pw);
  // PLT-16: a technician sees no Users link and is refused the route
  await expect(g.getByRole('link', { name: 'Users' })).toHaveCount(0);
  await g.goto('/admin/users');
  await expect(g.getByText('You do not have permission to do this')).toBeVisible();
  await guest.close();

  // the new user is listed as Active with the Technician role
  await page.goto('/admin/users');
  await page.getByLabel('Search').fill(stamp);
  await page.getByRole('button', { name: 'Apply filters' }).click();
  const row = page.getByRole('row', { name: new RegExp(`Erin E2E ${stamp}`) });
  await expect(row).toContainText('Active');
  await expect(row).toContainText('Technician');
});

test('PLT-15/16: an administrator cannot deactivate themselves; baseline roles are listed', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  await page.getByRole('link', { name: 'Users' }).first().click();
  await (await userLink(page, 'Avery Admin')).click();
  await page.getByRole('button', { name: 'Deactivate user' }).click();
  await page.getByRole('dialog').getByLabel('Reason').fill('E2E check');
  await page.getByRole('dialog').getByRole('button', { name: 'Deactivate user' }).click();
  await expect(page.getByRole('alert')).toContainText('You cannot deactivate your own account.');
  await page.getByRole('link', { name: 'Roles' }).first().click();
  for (const r of ['Administrator', 'Planner/Scheduler', 'Supervisor/Approver', 'Technician', 'Read-only/Auditor']) {
    await expect(page.getByRole('link', { name: r, exact: true })).toBeVisible();
  }
});

test('@phone sign-in and the users list are operable at phone width', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  await page.getByRole('button', { name: 'Menu' }).click();
  await page.getByRole('link', { name: 'Users' }).first().click();
  // Developer, Gate 4 full regression (disclosed edit): later specs add many users, so the seeded Toni Tech may be past the first page
  await page.getByRole('searchbox', { name: /^Search/ }).fill('Toni Tech');
  await page.getByRole('searchbox', { name: /^Search/ }).press('Enter');
  await (await userLink(page, 'Toni Tech')).click();
  await expect(page.getByRole('heading', { name: 'Toni Tech', level: 1 })).toBeVisible();
});
