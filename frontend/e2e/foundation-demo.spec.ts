import { appendFileSync, mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { Page, expect, test } from '@playwright/test';
import { required, signIn, userLink } from './support';
import { demoNote, demoOn, narrate } from './support-demo';

// Narrated foundation demo (obligation O8). Each step prints its narration, asserts what the audience should see, and
// saves a screenshot. Output goes outside the repo: WW_E2E_STATE_DIR/demo/<timestamp>/ (narration.md + PNGs).
// Run as the watch run: WW_E2E_SLOWMO=400 npx playwright test --project=demo --headed
// With WW_DEMO_OUT set (the Run 13 demo runner), the steps are written through support-demo instead: one narration.md shared with the
// steps of each walkthrough spec run in the same invocation, numbered across the spec files.

const stamp = new Date().toISOString().replace(/[:.]/g, '-');
const outDir = () => {
  const d = join(required('WW_E2E_STATE_DIR'), 'demo', stamp);
  mkdirSync(d, { recursive: true });
  return d;
};
let n = 0;

async function step(page: Page, title: string, narration: string, check: () => Promise<void>): Promise<void> {
  if (demoOn()) {
    await check();
    await narrate(page, title, narration);
    return;
  }
  n += 1;
  const line = `${n}. ${title}: ${narration}`;
  console.log(line);
  await check();
  const shot = `${String(n).padStart(2, '0')}-${title.toLowerCase().replace(/[^a-z0-9]+/g, '-')}.png`;
  await page.screenshot({ path: join(outDir(), shot), fullPage: true });
  appendFileSync(join(outDir(), 'narration.md'), `${line}\n\n![${title}](${shot})\n\n`);
}

test('@demo Wrenchwell foundation demo', async ({ page, browser }) => {
  if (demoOn()) demoNote('## Foundation');
  else appendFileSync(join(outDir(), 'narration.md'), `# Wrenchwell foundation demo (${stamp})\n\nSynthetic data only.\n\n`);

  await step(page, 'Sign in', 'Avery, the Acme Facilities administrator, signs in with email, password and an authenticator code.', async () => {
    await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
    await expect(page.getByRole('heading', { name: 'Acme Facilities' })).toBeVisible();
  });

  await step(page, 'Users of this organization', 'The users list shows only Acme people. Deactivated users stay listed; nothing is ever deleted.', async () => {
    await page.getByRole('link', { name: 'Users' }).first().click();
    // Developer, Gate 4 full regression (disclosed edit): later specs add many users, so the seeded Toni Tech may be past the first page
    await page.getByRole('searchbox', { name: /^Search/ }).fill('Toni Tech');
    await page.getByRole('searchbox', { name: /^Search/ }).press('Enter');
    await expect((await userLink(page, 'Toni Tech'))).toBeVisible();
    await expect(page.getByText('Blake Admin')).toHaveCount(0);
  });

  await step(page, 'Roles', 'Baseline roles come with every organization; administrators can add custom roles from the permission catalog.', async () => {
    await page.getByRole('link', { name: 'Roles' }).first().click();
    await expect(page.getByRole('link', { name: 'Supervisor/Approver', exact: true })).toBeVisible();
  });

  await step(page, 'Permission matrix', 'Each role is a matrix of areas by actions; sign and approve are separate from edit.', async () => {
    await page.getByRole('link', { name: 'Technician', exact: true }).click();
    await expect(page.getByRole('table', { name: /Permission matrix/ })).toBeVisible();
    await expect(page.getByRole('checkbox', { name: 'View Assets' })).toBeChecked();
    await expect(page.getByRole('checkbox', { name: 'Approve Transfers' })).not.toBeChecked();
  });

  await step(page, 'Audit trail', 'Every change is an append-only audit event with who, role at the time, when, old and new values; no control can edit it.', async () => {
    await page.getByRole('link', { name: 'Audit trail', exact: true }).click();
    await expect(page.getByRole('heading', { name: 'Audit trail', level: 1 })).toBeVisible();
    await expect(page.getByRole('table', { name: 'Audit events' }).getByRole('row').nth(1)).toBeVisible();
  });

  await step(page, 'Audit chain', 'The per-organization hash chain is recomputed and checked against the daily seals; the result is quoted on every export.', async () => {
    await page.getByRole('link', { name: 'Audit chain' }).click();
    await page.getByRole('button', { name: 'Verify chain now' }).first().click();
    await expect(page.getByRole('status').filter({ hasText: 'Verification complete and recorded' })).toContainText('all seals intact');
  });

  await step(page, 'Retention', 'Retention periods are rule data. A record type with no approved policy is kept and never offered for deletion.', async () => {
    await page.getByRole('link', { name: 'Retention policies' }).click();
    await expect(page.getByText('No policy set: records are kept and not stamped').first()).toBeVisible();
  });

  await step(page, 'Sites', 'Sites carry their own address and time zone; times are shown in the site zone with the zone named. Sites are closed, never deleted.', async () => {
    await page.getByRole('link', { name: 'Sites', exact: true }).first().click();
    await expect(page.getByRole('heading', { name: 'Sites', level: 1 })).toBeVisible();
    await expect(page.getByRole('link', { name: /North Plant/ }).first()).toBeVisible();
  });

  await step(page, 'Location tree', 'Each site holds its own tree of buildings, floors and rooms. Moving a branch moves everything under it in one audited action; a move that would make a cycle is refused.', async () => {
    await page.getByRole('navigation', { name: 'Main navigation' }).getByRole('link', { name: 'Locations', exact: true }).click();
    const tree = page.getByRole('list', { name: 'Location tree' });
    await tree.getByRole('button', { name: 'Expand North Plant (NP)' }).click();
    await expect(tree.getByRole('link', { name: 'Building A', exact: true })).toBeVisible();
  });

  await step(page, 'Asset classes and criticality', 'Classes carry default fields, a naming convention, a default criticality and a downtime cost rate. Classes are retired, never deleted.', async () => {
    await page.getByRole('navigation', { name: 'Main navigation' }).getByRole('link', { name: 'Asset classes', exact: true }).click();
    await expect(page.getByRole('link', { name: 'Pumps', exact: true })).toBeVisible();
    await expect(page.getByText('PMP-{site}-{nnn}').first()).toBeVisible();
  });

  await step(page, 'Asset browser', 'Assets are found by location or search. Each has a permanent system id and an editable tag whose history is kept; old tags still find the asset.', async () => {
    await page.getByRole('navigation', { name: 'Main navigation' }).getByRole('link', { name: 'Assets', exact: true }).click();
    await expect(page.getByRole('heading', { name: 'Assets', level: 1 })).toBeVisible();
    await page.getByLabel(/^Search/).fill('AHU-02');
    await page.getByLabel(/^Search/).press('Enter');
    await expect(page.getByRole('link', { name: /AHU-02/ }).first()).toBeVisible();
  });

  await step(page, 'Asset status with a reason', 'An out-of-service status needs a reason and an effective time; downtime is derived from the status history. Assets are retired, never deleted.', async () => {
    await page.getByRole('link', { name: /AHU-02/ }).first().click();
    await expect(page.getByTestId('oos-banner')).toContainText('Out of service');
    await expect(page.getByTestId('status')).toHaveText('Out of service');
  });

  await step(page, 'Transfers with approval', 'A planner asked to move the forklift to the plant. The asset stays where it is until another person approves and the transfer is completed.', async () => {
    await page.getByRole('navigation', { name: 'Main navigation' }).getByRole('link', { name: 'Transfers', exact: true }).click();
    await expect(page.getByRole('heading', { name: 'Transfers', level: 1 })).toBeVisible();
    await expect(page.getByRole('table', { name: 'Transfers' }).getByText(/Forklift 1/).first()).toBeVisible();
  });

  await step(page, 'CSV import', 'Locations, classes, assets and hierarchy load from CSV templates. A dry run runs the same code as the commit and rolls back; a bad file returns the same CSV with an error column; a batch can be undone only while unused.', async () => {
    await page.goto('/imports');
    await expect(page.getByRole('heading', { name: 'Imports', level: 1 })).toBeVisible();
    await expect(page.getByText('IMP-000001').first()).toBeVisible();
  });

  await step(page, 'Scan a label', 'A phone scans the QR label with the camera; the typed code always works too. The label carries the permanent short code, so it still opens the asset after a tag change.', async () => {
    await page.goto('/assets/scan');
    await expect(page.getByRole('heading', { name: 'Scan label', level: 1 })).toBeVisible();
    await page.getByLabel(/^Enter code by typing/).fill('CWP-01');
    await page.getByRole('button', { name: 'Open asset' }).click();
    await expect(page.getByRole('heading', { level: 1 })).toContainText('CWP-01');
  });

  await step(page, 'Documents, parts list and meters', 'The pump manual keeps every revision; the parts list holds placeholder lines until the parts catalog arrives; running hours come in by hand, API or CSV, with idempotency keys and rollover handling.', async () => {
    await expect(page.getByRole('heading', { name: 'Documents', level: 2 })).toBeVisible();
    await expect(page.getByText('Pump manual').first()).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Meters', level: 2 })).toBeVisible();
    await expect(page.getByText('Running hours').first()).toBeVisible();
  });

  await step(page, 'Print labels', 'Label sheets print at the exact page size with the organization branding; label printers get ZPL. Every print and reprint is recorded, and a reprint needs a reason.', async () => {
    await page.goto('/assets/labels');
    await expect(page.getByRole('heading', { name: 'Print labels', level: 1 })).toBeVisible();
  });

  await step(page, 'Service accounts and API keys', 'Machines such as a meter gateway use a service account with a scoped API key. The key is shown once, stored only as a hash, sent in a header, and every use is audited. Service accounts never approve, sign or administer.', async () => {
    await page.goto('/admin/service-accounts');
    await expect(page.getByRole('heading', { name: 'Service accounts', level: 1 })).toBeVisible();
    await expect(page.getByText('Meter gateway').first()).toBeVisible();
  });

  await step(page, 'Teams and qualifications', 'Teams carry roles for their members only while they are members; qualifications have expiry dates and show as valid, expiring or expired. Nothing is deleted.', async () => {
    await page.goto('/admin/teams');
    await expect(page.getByRole('heading', { name: 'Teams', level: 1 })).toBeVisible();
    await expect(page.getByText('North Plant crew').first()).toBeVisible();
  });

  await step(page, 'About', 'The installation identity: version, build, licensee and deployment mode. There is no licence key and nothing phones home.', async () => {
    await page.goto('/about');
    await expect(page.getByRole('heading', { name: 'About', level: 1 })).toBeVisible();
    await expect(page.getByText('There is no licence key, expiry or activation field')).toBeVisible();
    await expect(page.getByRole('textbox', { name: /licen[cs]e/i })).toHaveCount(0);
  });

  const other = await browser.newContext();
  const b = await other.newPage();
  await step(b, 'Another organization', 'Blake signs in to Birch Fleet Services on the same installation and sees only Birch people.', async () => {
    await signIn(b, 'birch', 'admin@birch.test', 'Blake Admin');
    await b.getByRole('link', { name: 'Users' }).first().click();
    await expect((await userLink(b, 'Sam Supervisor'))).toBeVisible();
    await expect(b.getByText('Toni Tech')).toHaveCount(0);
  });
  await other.close();

  const fleet = 'The Fleet steps (demo steps 1 to 8: vehicle record, DVIR with a defect and hold, certification lifting the hold, periodic inspection and valid-through, inspector qualification warning, out-of-service order, vehicle file packet, fleet board) are in the @demo chained tests of run13-r1 to run13-r4.';
  if (demoOn()) demoNote(`## Fleet\n\n${fleet}`);
  else appendFileSync(join(outDir(), 'narration.md'), `${fleet}\n`);
});
