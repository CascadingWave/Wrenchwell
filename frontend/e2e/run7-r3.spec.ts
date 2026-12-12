import { readFileSync } from 'node:fs';
import { Browser, Page, expect, test } from '@playwright/test';
import { signInOnce } from './support';
import { apiJson } from './support-r2a';
import { fitsWidth, items } from './support-r2b';
import { as } from './support-r4b';
import { ADMIN, asPerson, esc, main, secondAdmin } from './support-run5a';

// Run 7 round R3 onboarding chain on the live stack (QA qa12), seeded organization acme, desktop then @phone 320 px. Contract:
// e2e/run7-r3-contract.md. API truth -> screen visible; creates go through the UI (class library add, users import); data set-up and
// tidy-up through the product API with a signed-in session, never SQL; all data synthetic (names and emails carry the run stamp).
// One serial chain (the RV watch-run drives it headed, single worker, slowed by the shared pacing in playwright.config):
//   1. Home: the First steps card shows "<n> of 9 done" where n is the API's done count (absent when the API says all nine are done).
//   2. Asset classes: "Add from library" -> three available entries ticked -> "Add selected classes" -> "Classes added" names them and the
//      class list (API) holds them. Classes persist (soft-delete only; disclosed): later runs pick the next available entries.
//   3. Locations: two tree nodes selected -> "Print labels" -> /locations/labels?ids=... -> "Print preview" shows both names (the API's tree
//      names). Preview only: nothing printed, no audit row.
//   4. Assets: "Export CSV" downloads a CSV whose header is the import template's and which holds a tag the API lists.
//   5. Users: "Import people" -> the wizard with People chosen -> a differently headed 2-row file -> the mapping step (three selects) ->
//      dry run (2 to create) -> Commit batch -> the two people are listed as invited (API and screen). A 409 mail_not_configured on a stack
//      without mail is recorded not-demonstrable (owed live RV), never faked.
//   6. Queued report export: reporting.export queue_rows lowered to 1 through the rules API (draft by Avery, approval by a second
//      Administrator: separate approver), a catalog report with 2+ rows -> "Download CSV" -> "Export queued" -> "Check status" until
//      Ready -> "Download export" saves a file; queue_rows restored to 10000 the same way. A refusal of the rules API is not-demonstrable.
//   7. @phone 320 px: the class library panel, the location labels page and the First steps card, no sideways scroll.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const signInAvery = (page: Page) => signInOnce(page, 'acme', ADMIN.email, ADMIN.name);
const today = () => new Date().toISOString().slice(0, 10);

type FirstSteps = { steps: { id: string; state: string; count: number; link: string | null; needs: string | null }[] };
type Library = { version: number; groups: { name: string; entries: { code: string; name: string; state: string }[] }[] };
type TreeLevel = { items: { id: string; name: string; shortCode: string | null }[] };

async function firstSteps(page: Page): Promise<FirstSteps | null> {
  const r = await apiJson<FirstSteps>(page, 'GET', '/api/v1/onboarding/first-steps');
  return r.status === 200 ? r.body : null;
}

async function setQueueRows(author: Page, approver: Page, queueRows: number): Promise<boolean> {
  const draft = await apiJson<{ id: string }>(author, 'POST', '/api/v1/rules/drafts', {
    name: 'reporting.export', effectiveFrom: today(), sourceCitation: `E2E Run 7 R3 ${stamp}: queue_rows ${queueRows} for the queued export walk`,
    values: [
      { key: 'max_rows', number: 50000, bool: null, text: null, date: null, json: null, unit: 'rows', citation: null },
      { key: 'queue_rows', number: queueRows, bool: null, text: null, date: null, json: null, unit: 'rows', citation: null },
      { key: 'export_retention_days', number: 30, bool: null, text: null, date: null, json: null, unit: 'days', citation: null },
    ],
  });
  if (draft.status !== 200) {
    test.info().annotations.push({ type: 'not-demonstrable', description: `rules draft answered ${draft.status}: ${JSON.stringify(draft.body)}` });
    return false;
  }
  const ok = await apiJson<unknown>(approver, 'POST', `/api/v1/rules/versions/${draft.body.id}/approve`, {});
  if (ok.status !== 204 && ok.status !== 200) {
    test.info().annotations.push({ type: 'not-demonstrable', description: `rules approve answered ${ok.status}: ${JSON.stringify(ok.body)}` });
    return false;
  }
  return true;
}

// ================================================================================================ 1-6. the chained onboarding flow

test('Run 7 R3 onboarding chain: first steps, class library, location labels, assets CSV, people import with mapping, queued export', async ({ page, browser }) => {
  test.setTimeout(900_000);
  await signInAvery(page);

  // ---- 1. Home: the First steps card follows the API
  const fs = await firstSteps(page);
  expect(fs, 'the all-sites administrator reads GET /onboarding/first-steps').not.toBeNull();
  await page.goto('/');
  await expect(main(page).getByRole('heading', { name: 'Acme Facilities', level: 1 })).toBeVisible();
  const done = fs!.steps.filter((s) => s.state === 'done').length;
  const card = main(page).locator('section').filter({ has: page.getByRole('heading', { name: 'First steps', level: 2 }) });
  if (done === 9) {
    await expect(card).toHaveCount(0);
  } else {
    await expect(card).toBeVisible();
    await expect(card).toContainText(`${done} of 9 done`);
    await expect(card.locator('ol > li')).toHaveCount(9);
  }

  // ---- 2. Asset classes: three starter classes added through the panel
  await page.goto('/assets/classes');
  await expect(main(page).getByRole('heading', { name: 'Asset classes', level: 1 })).toBeVisible();
  const lib = await apiJson<Library>(page, 'GET', '/api/v1/asset-classes/library');
  expect(lib.status, JSON.stringify(lib.body)).toBe(200);
  const available = lib.body.groups.flatMap((g) => g.entries).filter((e) => e.state.toLowerCase() === 'available').slice(0, 3);
  expect(available.length, 'three library entries still available in acme').toBe(3);
  await main(page).getByRole('button', { name: 'Add from library' }).click();
  const panel = main(page).locator('#cls-lib');
  await expect(panel.getByRole('heading', { name: 'Starter class library', level: 2 })).toBeVisible();
  for (const e of available) await panel.getByRole('checkbox', { name: e.name, exact: true }).check();
  await panel.getByRole('button', { name: 'Add selected classes' }).click();
  const added = main(page).getByRole('status').filter({ hasText: 'Classes added' });
  await expect(added).toBeVisible();
  for (const e of available) await expect(added).toContainText(e.name);
  for (const e of available) {
    const r = await apiJson<unknown>(page, 'GET', `/api/v1/asset-classes?q=${encodeURIComponent(e.name)}&page=1&pageSize=25`);
    expect(items<{ name: string }>(r.body).some((c) => c.name === e.name), `class ${e.name} persisted`).toBe(true);
    await expect(main(page).getByRole('link', { name: e.name, exact: true }).first()).toBeVisible();
  }

  // ---- 3. Locations: two nodes -> Print labels -> location mode preview
  const tree = await apiJson<TreeLevel>(page, 'GET', '/api/v1/locations/tree');
  expect(tree.status).toBe(200);
  const two = tree.body.items.slice(0, 2);
  expect(two.length, 'two top-level locations in acme').toBe(2);
  await page.goto('/locations');
  await expect(main(page).getByRole('heading', { name: 'Locations', level: 1 })).toBeVisible();
  for (const n of two) await main(page).getByRole('checkbox', { name: new RegExp(`^Select ${esc(n.name)}`) }).check();
  await main(page).getByRole('button', { name: 'Print labels', exact: true }).click();
  await expect(page).toHaveURL(new RegExp(`/locations/labels\\?ids=${two.map((n) => esc(n.id)).join('(,|%2C)')}`));
  await expect(main(page).getByRole('heading', { name: 'Print location labels', level: 1 })).toBeVisible();
  const preview = page.waitForResponse((r) => r.request().method() === 'POST' && new URL(r.url()).pathname === '/api/v1/labels/locations/preview');
  await main(page).getByRole('button', { name: 'Print preview' }).click();
  const pv = await (await preview).json() as { labels: { name: string }[]; skipped: { name: string; reason: string }[] };
  for (const l of pv.labels) await expect(main(page)).toContainText(l.name);
  for (const s of pv.skipped ?? []) await expect(main(page)).toContainText(`${s.name}: ${s.reason}`);
  expect(pv.labels.length + (pv.skipped ?? []).length).toBe(2);

  // ---- 4. Assets: Export all (CSV) (relabelled in review fix round 2, item 37; Developer, disclosed)
  const assets = await apiJson<unknown>(page, 'GET', '/api/v1/assets?page=1&pageSize=25');
  const tag = items<{ tag: string }>(assets.body)[0]?.tag;
  await page.goto('/assets');
  await expect(main(page).getByRole('heading', { name: 'Assets', level: 1 })).toBeVisible();
  const [dl] = await Promise.all([page.waitForEvent('download'), main(page).getByRole('button', { name: 'Export all (CSV)', exact: true }).click()]);
  const csv = readFileSync((await dl.path())!, 'utf8').replace(/^﻿/, '');
  expect(csv.split(/\r?\n/)[0]).toContain('external_key');
  expect(csv.split(/\r?\n/)[0], 'no cost column (K369)').not.toMatch(/purchase_cost|replacement_value/);
  if (tag) expect(csv).toContain(tag);

  // ---- 5. Users: Import people with a column mapping step
  const people = [
    { key: `P-${stamp}-1`, name: `Iris Import ${stamp}`, email: `e2e.imp1.run7r3.${stamp}@acme.test` },
    { key: `P-${stamp}-2`, name: `Omar Import ${stamp}`, email: `e2e.imp2.run7r3.${stamp}@acme.test` },
  ];
  await page.goto('/admin/users');
  await main(page).getByRole('link', { name: 'Import people' }).click();
  await expect(page).toHaveURL(/\/imports\/new.*kind=users/);
  await expect(main(page).locator('#w1-tpl')).toHaveValue('users');
  await main(page).locator('.ww-formfoot').getByRole('button', { name: 'Next', exact: true }).click();
  const file = `Staff code,Person,Work address,Notes\r\n${people.map((p) => `${p.key},${p.name},${p.email},E2E`).join('\r\n')}\r\n`;
  await main(page).locator('#w2-file').setInputFiles({ name: `people-${stamp}.csv`, mimeType: 'text/csv', buffer: Buffer.from(file, 'utf8') });
  const mapping = main(page).getByRole('table', { name: 'Column mapping' });
  await expect(mapping).toBeVisible();
  await main(page).getByRole('combobox', { name: 'Template column for Staff code' }).selectOption('external_key');
  await main(page).getByRole('combobox', { name: 'Template column for Person' }).selectOption('full_name');
  await main(page).getByRole('combobox', { name: 'Template column for Work address' }).selectOption('email');
  await expect(main(page).getByRole('combobox', { name: 'Template column for Notes' })).toHaveValue('');
  const upload = page.waitForRequest((r) => r.method() === 'POST' && new URL(r.url()).pathname === '/api/v1/imports');
  await main(page).locator('.ww-formfoot').getByRole('button', { name: 'Next', exact: true }).click();
  expect(((await upload).postDataJSON() as { columnMap: Record<string, string> }).columnMap).toEqual({ 'Staff code': 'external_key', Person: 'full_name', 'Work address': 'email' });
  await expect(main(page).locator('#wz-step-h')).toHaveText('Step 3: Choose mode');
  await main(page).locator('.ww-formfoot').getByRole('button', { name: 'Next', exact: true }).click();
  await main(page).getByRole('button', { name: 'Run dry run' }).click();
  await expect(main(page).getByRole('status').filter({ hasText: 'Dry run: 2 to create' }).first()).toBeVisible();
  await main(page).locator('.ww-formfoot').getByRole('button', { name: 'Next', exact: true }).click();
  const commit = page.waitForResponse((r) => r.request().method() === 'POST' && /\/api\/v1\/imports\/[^/]+\/commit$/.test(new URL(r.url()).pathname));
  await main(page).locator('.ww-formfoot').getByRole('button', { name: 'Commit batch' }).click();
  const committed = await commit;
  if (committed.status() === 409) {
    const body = await committed.json() as { code?: string; detail?: string };
    expect(body.code).toBe('mail_not_configured');
    await expect(main(page)).toContainText(/mail/i);
    test.info().annotations.push({ type: 'not-demonstrable', description: 'ONB-R7-1 commit: the dev stack has no mail server (409 mail_not_configured); owed live RV.' });
  } else {
    expect(committed.status()).toBe(200);
    for (const p of people) {
      const r = await apiJson<unknown>(page, 'GET', `/api/v1/users?search=${encodeURIComponent(p.email)}&page=1&pageSize=25`);
      const u = items<{ email: string; status: string }>(r.body).find((x) => x.email === p.email);
      expect(u?.status, `${p.email} invited`).toBe('invited');
    }
    await page.goto('/admin/users');
    await main(page).getByLabel(/^Search/).fill(stamp);
    await main(page).getByRole('button', { name: 'Apply' }).click();
    for (const p of people) await expect(main(page).getByRole('row').filter({ hasText: p.name })).toContainText(/Invited/i);
  }

  // ---- 6. Queued report export
  await queuedExportWalk(page, browser);
});

async function queuedExportWalk(page: Page, browser: Browser): Promise<void> {
  const cat = await apiJson<{ families: { items: { code: string; available: boolean; canExport: boolean }[] }[] }>(page, 'GET', '/api/v1/reports/catalog');
  let code: string | null = null;
  for (const it of cat.body.families.flatMap((f) => f.items).filter((x) => x.available && x.canExport)) {
    const run = await apiJson<{ total: number }>(page, 'GET', `/api/v1/reports/catalog/${it.code}/run`);
    if (run.status === 200 && run.body.total >= 2) { code = it.code; break; }
  }
  if (!code) {
    test.info().annotations.push({ type: 'not-demonstrable', description: 'ONB-R7-8: no exportable catalog report with 2 or more rows in acme; owed live RV.' });
    return;
  }
  const { ctx, page: approver } = await asPerson(browser, await secondAdmin(page, browser, stamp)); // Developer fix: an invited person signs in with their own password
  try {
    if (!(await setQueueRows(page, approver, 1))) return;
    try {
      await page.goto(`/reports/catalog/${code}`);
      await main(page).getByRole('button', { name: 'Download CSV' }).click();
      const queued = main(page).getByRole('status').filter({ has: page.getByRole('heading', { name: 'Export queued' }) });
      await expect(queued).toBeVisible();
      await expect(queued).toContainText('so it is prepared in the background');
      const download = main(page).getByRole('button', { name: 'Download export' });
      for (let i = 0; i < 30 && !(await download.isVisible()); i++) {
        await page.waitForTimeout(2000);
        await main(page).getByRole('button', { name: 'Check status' }).click();
      }
      await expect(main(page)).toContainText('Ready');
      const [dl] = await Promise.all([page.waitForEvent('download'), download.click()]);
      expect(readFileSync((await dl.path())!, 'utf8').length).toBeGreaterThan(0);
      await page.goto('/reports/catalog');
      await expect(main(page).getByRole('heading', { name: 'My exports', level: 2 })).toBeVisible();
    } finally {
      await setQueueRows(page, approver, 10000);
    }
  } finally {
    await ctx.close();
  }
}

// ================================================================================================ 7. @phone 320 px, the new screens

test('@phone ONB-R7-2 at 320 px: the starter class library panel has no sideways scroll', async ({ browser }) => {
  test.setTimeout(300_000);
  const { ctx, page } = await as(browser, ADMIN, 320);
  try {
    await page.goto('/assets/classes');
    await main(page).getByRole('button', { name: 'Add from library' }).click();
    await expect(main(page).getByRole('heading', { name: 'Starter class library', level: 2 })).toBeVisible();
    await fitsWidth(page, 'Asset classes, library panel');
  } finally {
    await ctx.close();
  }
});

test('@phone ONB-R7-3 at 320 px: the location labels page has no sideways scroll', async ({ browser }) => {
  test.setTimeout(300_000);
  const { ctx, page } = await as(browser, ADMIN, 320);
  try {
    const tree = await apiJson<TreeLevel>(page, 'GET', '/api/v1/locations/tree');
    const ids = tree.body.items.slice(0, 2).map((n) => n.id).join(',');
    await page.goto(`/locations/labels?ids=${ids}`);
    await expect(main(page).getByRole('heading', { name: 'Print location labels', level: 1 })).toBeVisible();
    await main(page).getByRole('button', { name: 'Print preview' }).click();
    await expect(main(page).getByRole('heading', { name: /Print preview/ }).first()).toBeVisible();
    await fitsWidth(page, 'Location labels');
  } finally {
    await ctx.close();
  }
});

test('@phone ONB-R7-4 at 320 px: Home with the First steps card has no sideways scroll', async ({ browser }) => {
  test.setTimeout(300_000);
  const { ctx, page } = await as(browser, ADMIN, 320);
  try {
    const fs = await firstSteps(page);
    await page.goto('/');
    await expect(main(page).getByRole('heading', { name: 'Acme Facilities', level: 1 })).toBeVisible();
    if (fs && fs.steps.some((s) => s.state !== 'done')) await expect(main(page).getByRole('heading', { name: 'First steps', level: 2 })).toBeVisible();
    await fitsWidth(page, 'Home, First steps');
  } finally {
    await ctx.close();
  }
});
