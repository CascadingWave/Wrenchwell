import { Browser, Locator, Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { fitsWidth } from './support-r2b';
import { as } from './support-r4b';
import { ADMIN, Person, asPerson, main, secondAdmin, sidebar, watch } from './support-run5a';
import { control } from './support-run5c';

// Run 7 round R1b, CO-R7-3 (F114) screen part: closeout settings take effect only after a SECOND administrator approves. Live stack, seeded
// organization acme. Written by QA BEFORE the screen exists (red), against the Developer's R1b screen contract for
// features/work-orders/wo-closeout-settings.ts and the built API (f41d5fa): GET/PUT /api/v1/work-orders/settings/closeout answer the values in
// force plus pendingDraft { id, version, reopenWindowDays, verifierMayBeCreator, failureFieldsMax, lowRiskExcludedRankMax, effectiveFrom,
// draftedById, draftedByName, draftedAt, draftedByYou }; POST .../closeout/{draftId}/approve {} by another administrator (drafter 403);
// POST .../closeout/{draftId}/reject { reason } (drafter withdraws, another administrator rejects).
// People: Avery Admin (seeded Administrator) drafts; a second Administrator invited through the API for this run (support-run5a secondAdmin,
// the Run 6 R1 pattern) approves or rejects. Data set-up and tidy-up through the product API, never SQL; all data synthetic.
//   1. chained happy path (RV watch-run): Admin > Work order types > Closeout settings -> Avery changes the reopen window and the creator
//      exception and saves -> toast "Change sent for approval.", the draft region with the hint, the inputs keep the values in force (API: in
//      force unchanged, draft carries the new values) -> Avery sees no Approve -> the second administrator signs in, sees the draft (Avery's name,
//      proposed values), approves -> toast "Change approved.", region gone, the new values in the inputs (API-truth -> screen).
//   2. second administrator rejects with a reason -> toast "Change withdrawn.", region gone, values in force unchanged (API and screen).
//   3. negative (not in the RV watch-run): an empty reason is refused at the field ("Give a reason.") and the draft stays open (API).
//   4. @phone 320 px: the chain of 1 at 320 px wide (both people), no sideways scroll with the draft region shown.
// Isolation: every test starts with no open draft (an earlier run's draft is withdrawn through the API) and ends with the values that were in
// force at its start (re-drafted by Avery and approved by the second administrator through the API when they changed), so the creator rule
// other specs rely on (Avery may not verify an order Avery created) is restored.
// Selectors (screen contract): the region section[aria-labelledby="cs-draft-h"] (role region "Change waiting for approval") inside the
// "Organization settings" card; dl with dt = field labels; buttons "Approve change", "Reject change", "Withdraw change"; the inline form
// form[data-ww-form="wom-closeout-draft-reject"] with textarea "Reason", submit of the opener's name, "Cancel".

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const SETTINGS = '/api/v1/work-orders/settings/closeout';
const L = {
  rank: 'Low-risk criticality rank',
  creator: 'The creator of a work order may verify it',
  reopen: 'Reopen window (days)',
  fields: 'Failure fields shown (at most)',
};
const HINT = 'Another administrator must approve this change before it takes effect.';

type Draft = {
  id: string; version: number; reopenWindowDays: number | null; verifierMayBeCreator: boolean | null; failureFieldsMax: number | null;
  lowRiskExcludedRankMax: number | null; effectiveFrom: string; draftedById: string; draftedByName: string | null; draftedAt: string; draftedByYou: boolean;
};
type Settings = {
  reopenWindowDays: number; verifierMayBeCreator: boolean; failureFieldsMax: number; lowRiskExcludedRankMax: number; version: number | null;
  effectiveFrom: string; rowVersion: number; pendingDraft: Draft | null;
};

async function settingsOf(page: Page): Promise<Settings> {
  const r = await apiJson<Settings>(page, 'GET', SETTINGS);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

/** Withdraws an open draft of an earlier run (one open draft per organization). */
async function noOpenDraft(page: Page): Promise<void> {
  const s = await settingsOf(page);
  if (!s.pendingDraft) return;
  const r = await apiJson(page, 'POST', `${SETTINGS}/${s.pendingDraft.id}/reject`, { reason: `E2E Run 7 R1 tidy up ${stamp}` });
  expect(r.status, JSON.stringify(r.body)).toBe(200);
}

const valuesOf = (s: Pick<Settings, 'reopenWindowDays' | 'verifierMayBeCreator' | 'failureFieldsMax' | 'lowRiskExcludedRankMax'>) => ({
  reopenWindowDays: s.reopenWindowDays, verifierMayBeCreator: s.verifierMayBeCreator, failureFieldsMax: s.failureFieldsMax, lowRiskExcludedRankMax: s.lowRiskExcludedRankMax,
});

/** Puts the values in force back (Avery drafts through the API, the second administrator approves) when they differ. */
async function restore(avery: Page, other: Page, original: Settings): Promise<void> {
  await noOpenDraft(avery);
  const now = await settingsOf(avery);
  if (JSON.stringify(valuesOf(now)) === JSON.stringify(valuesOf(original))) return;
  const put = await apiJson<Settings>(avery, 'PUT', SETTINGS, { ...valuesOf(original), rowVersion: now.rowVersion });
  expect(put.status, JSON.stringify(put.body)).toBe(200);
  expect(put.body.pendingDraft, 'restore draft').toBeTruthy();
  const ok = await apiJson(other, 'POST', `${SETTINGS}/${put.body.pendingDraft!.id}/approve`, {});
  expect(ok.status, JSON.stringify(ok.body)).toBe(200);
  expect(valuesOf(await settingsOf(avery)), 'values restored (API)').toEqual(valuesOf(original));
}

/** A reopen window different from the one in force (1..365). */
const otherReopen = (n: number) => (n >= 365 ? n - 1 : n + 1);

const orgCard = (page: Page) => main(page).locator('section[aria-labelledby="cs-org-h"]');
const draftRegion = (page: Page) => orgCard(page).locator('section[aria-labelledby="cs-draft-h"]');
const rejectForm = (page: Page) => page.locator('form[data-ww-form="wom-closeout-draft-reject"]');
const dd = (region: Locator, term: string) => region.locator('dt').filter({ hasText: new RegExp(`^\\s*${term.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}\\s*$`) }).locator('xpath=following-sibling::dd[1]');
const yesNo = (b: boolean | null) => (b ? 'Yes' : 'No');

/** Admin > Work order types > Closeout settings (desktop by the menu, phone by the address: the menu is a drawer there). */
async function openCloseoutSettings(page: Page, byMenu: boolean): Promise<void> {
  if (byMenu) {
    await page.goto('/');
    const group = sidebar(page).getByRole('button', { name: 'Admin', exact: true });
    await expect(group, 'the Admin menu group').toBeVisible();
    if ((await group.getAttribute('aria-expanded')) === 'false') await group.click();
    await sidebar(page).getByRole('link', { name: 'Work order types', exact: true }).click();
  } else {
    await page.goto('/admin/work-order-types');
  }
  await expect(page).toHaveURL(/\/admin\/work-order-types$/);
  await expect(page.getByRole('heading', { name: 'Work order types', level: 1 })).toBeVisible();
  await page.getByRole('tab', { name: 'Closeout settings' }).click();
  await expect(orgCard(page).getByRole('heading', { name: 'Organization settings' })).toBeVisible();
  await expect(orgCard(page).getByLabel(/^Reopen window \(days\)/)).toBeVisible();
}

/** The proposed values on screen equal the API's draft. */
async function expectDraftShown(page: Page, d: Draft): Promise<void> {
  const r = draftRegion(page);
  await expect(r, 'the draft region').toBeVisible();
  await expect(r.getByRole('heading', { name: 'Change waiting for approval', level: 3 })).toBeVisible();
  await expect(r).toContainText(d.draftedByName ?? ADMIN.name);
  await expect(r).toContainText(`takes effect from ${d.effectiveFrom}`);
  await expect(dd(r, L.rank)).toHaveText(String(d.lowRiskExcludedRankMax));
  await expect(dd(r, L.creator)).toHaveText(yesNo(d.verifierMayBeCreator));
  await expect(dd(r, L.reopen)).toHaveText(String(d.reopenWindowDays));
  await expect(dd(r, L.fields)).toHaveText(String(d.failureFieldsMax));
}

/** The inputs show the values in force of the API. */
async function expectInForceShown(page: Page, s: Settings): Promise<void> {
  const card = orgCard(page);
  await expect(card.getByLabel(/^Reopen window \(days\)/)).toHaveValue(String(s.reopenWindowDays));
  await expect(card.getByLabel(/^Failure fields shown/)).toHaveValue(String(s.failureFieldsMax));
  await expect(card.getByLabel(/^Low-risk criticality rank/)).toHaveValue(String(s.lowRiskExcludedRankMax));
  if (s.verifierMayBeCreator) await expect(card.getByLabel(L.creator)).toBeChecked();
  else await expect(card.getByLabel(L.creator)).not.toBeChecked();
}

/** Avery drafts through the screen: a new reopen window and the creator exception flipped; returns the API's draft. */
async function draftThroughScreen(page: Page, before: Settings, phone: boolean): Promise<Draft> {
  const reopen = otherReopen(before.reopenWindowDays);
  const card = orgCard(page);
  await card.getByLabel(/^Reopen window \(days\)/).fill(String(reopen));
  await card.getByLabel(L.creator).setChecked(!before.verifierMayBeCreator);
  await card.getByRole('button', { name: 'Save settings', exact: true }).click();
  await expect(page.getByText('Change sent for approval.', { exact: true }), 'the toast').toBeVisible();
  await expect.poll(async () => (await settingsOf(page)).pendingDraft?.reopenWindowDays, { message: 'draft persisted (API)' }).toBe(reopen);
  const after = await settingsOf(page);
  const d = after.pendingDraft!;
  expect(d.verifierMayBeCreator, 'draft creator value (API)').toBe(!before.verifierMayBeCreator);
  expect(d.draftedByYou).toBe(true);
  expect(valuesOf(after), 'nothing takes effect before approval (API)').toEqual(valuesOf(before));
  await expectDraftShown(page, d);
  await expect(draftRegion(page).getByText(HINT, { exact: true }), 'the second-administrator hint').toBeVisible();
  await expect(draftRegion(page).getByRole('button', { name: 'Withdraw change' })).toBeVisible();
  await expect(main(page).getByRole('button', { name: 'Approve change' }), 'no Approve for the drafter').toHaveCount(0);
  await expect(main(page).getByRole('button', { name: 'Reject change' })).toHaveCount(0);
  await expectInForceShown(page, after);
  if (phone) await fitsWidth(page, 'Closeout settings with the draft at 320 px');
  return d;
}

async function chain(browser: Browser, page: Page | null, width?: number): Promise<void> {
  const phone = width !== undefined;
  const avery = page ? { page, ctx: null } : await as(browser, ADMIN, width);
  if (page) await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  let other: { ctx: import('@playwright/test').BrowserContext; page: Page } | null = null;
  const original = await settingsOf(avery.page);
  try {
    const net = watch(avery.page);
    await noOpenDraft(avery.page);
    const before = await settingsOf(avery.page);

    // ---- Admin > Work order types > Closeout settings; Avery drafts ----
    await openCloseoutSettings(avery.page, !phone);
    await expect(draftRegion(avery.page)).toHaveCount(0);
    await expectInForceShown(avery.page, before);
    const d = await draftThroughScreen(avery.page, before, phone);
    const self = await apiJson(avery.page, 'POST', `${SETTINGS}/${d.id}/approve`, {});
    expect(self.status, 'API: the drafter cannot approve').toBe(403);
    await net.check('Closeout settings (Avery drafts)');

    // ---- the second administrator approves ----
    const ada: Person = await secondAdmin(avery.page, browser, stamp);
    other = await asPerson(browser, ada, phone ? { width: width!, height: 640 } : undefined);
    const ns = watch(other.page);
    await openCloseoutSettings(other.page, !phone);
    await expectDraftShown(other.page, d);
    await expect(draftRegion(other.page)).toContainText(ADMIN.name);
    await expect(draftRegion(other.page).getByRole('button', { name: 'Withdraw change' })).toHaveCount(0);
    await expect(draftRegion(other.page).getByRole('button', { name: 'Reject change' })).toBeVisible();
    await expectInForceShown(other.page, before);
    if (phone) await fitsWidth(other.page, 'Closeout settings (second administrator) at 320 px');
    await draftRegion(other.page).getByRole('button', { name: 'Approve change' }).click();
    await expect(other.page.getByText('Change approved.', { exact: true }), 'the toast').toBeVisible();
    await expect.poll(async () => (await settingsOf(other!.page)).reopenWindowDays, { message: 'approved values in force (API)' }).toBe(d.reopenWindowDays);
    const now = await settingsOf(other.page);
    expect(now.verifierMayBeCreator).toBe(d.verifierMayBeCreator);
    expect(now.pendingDraft).toBeNull();
    await expect(draftRegion(other.page), 'the draft region is gone').toHaveCount(0);
    await expectInForceShown(other.page, now);
    await ns.check('Closeout settings (second administrator approves)');

    // ---- Avery sees the values in force after a reload ----
    await avery.page.reload();
    await avery.page.getByRole('tab', { name: 'Closeout settings' }).click();
    await expect(draftRegion(avery.page)).toHaveCount(0);
    await expectInForceShown(avery.page, now);
    await net.check('Closeout settings (Avery after approval)');
  } finally {
    if (!other) {
      const ada = await secondAdmin(avery.page, browser, stamp);
      other = await asPerson(browser, ada);
    }
    await restore(avery.page, other.page, original);
    await other.ctx.close();
    if (avery.ctx) await avery.ctx.close();
  }
}

// ================================================================================================ 1. chained happy path

test('CO-R7-3-AC1 CO-R7-3-AC2 CO-R7-3-AC7 chain: Admin > Work order types > Closeout settings -> Avery saves a change -> draft waiting for approval with the hint, values in force unchanged, no Approve -> second administrator approves -> new values in force on screen', async ({ page, browser }) => {
  test.setTimeout(600_000);
  await chain(browser, page);
});

// ================================================================================================ 2. second administrator rejects

test('CO-R7-3-AC3 a second administrator rejects the draft with a reason: region gone, values in force unchanged', async ({ page, browser }) => {
  test.setTimeout(600_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const ada = await secondAdmin(page, browser, stamp);
  const other = await asPerson(browser, ada);
  const original = await settingsOf(page);
  try {
    await noOpenDraft(page);
    const before = await settingsOf(page);
    await openCloseoutSettings(page, true);
    const d = await draftThroughScreen(page, before, false);

    const ns = watch(other.page);
    await openCloseoutSettings(other.page, true);
    await expectDraftShown(other.page, d);
    await draftRegion(other.page).getByRole('button', { name: 'Reject change' }).click();
    const rf = rejectForm(other.page);
    await expect(rf, 'the inline reject form').toBeVisible();
    await rf.getByLabel(/^Reason/).fill(`E2E Run 7 R1 keep the window (${stamp})`);
    await rf.getByRole('button', { name: 'Reject change' }).click();
    await expect(other.page.getByText('Change withdrawn.', { exact: true }), 'the toast').toBeVisible();
    await expect.poll(async () => (await settingsOf(other.page)).pendingDraft, { message: 'draft withdrawn (API)' }).toBeNull();
    const now = await settingsOf(other.page);
    expect(valuesOf(now), 'values in force unchanged (API)').toEqual(valuesOf(before));
    await expect(draftRegion(other.page)).toHaveCount(0);
    await expect(rejectForm(other.page)).toHaveCount(0);
    await expectInForceShown(other.page, now);
    await ns.check('Closeout settings (second administrator rejects)');
  } finally {
    await restore(page, other.page, original);
    await other.ctx.close();
  }
});

// ================================================================================================ 3. negative (not in the RV watch-run)

test('negative CO-R7-3-AC3 an empty reason is refused at the field and the draft stays open; Cancel closes the form', async ({ page, browser }) => {
  test.setTimeout(600_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const original = await settingsOf(page);
  let other: { ctx: import('@playwright/test').BrowserContext; page: Page } | null = null;
  try {
    const net = watch(page);
    await noOpenDraft(page);
    const before = await settingsOf(page);
    await openCloseoutSettings(page, true);
    const d = await draftThroughScreen(page, before, false);
    let posts = 0;
    page.on('request', (r) => { if (r.method() === 'POST' && /\/settings\/closeout\/[^/]+\/reject$/.test(new URL(r.url()).pathname)) posts++; });
    await draftRegion(page).getByRole('button', { name: 'Withdraw change' }).click();
    const rf = rejectForm(page);
    await expect(rf).toBeVisible();
    await rf.getByRole('button', { name: 'Withdraw change' }).click();
    await expect(rf.getByText('Give a reason.', { exact: true }), 'refused at the field').toBeVisible();
    await rf.getByLabel(/^Reason/).fill('   ');
    await rf.getByRole('button', { name: 'Withdraw change' }).click();
    await expect(rf.getByText('Give a reason.', { exact: true }), 'whitespace refused').toBeVisible();
    expect(posts, 'nothing sent').toBe(0);
    expect((await settingsOf(page)).pendingDraft?.id, 'the draft stays open (API)').toBe(d.id);
    await control(rf, /^Cancel$/).click();
    await expect(rejectForm(page)).toHaveCount(0);
    await expect(draftRegion(page)).toBeVisible();
    await net.check('Closeout settings (empty reason refused)');
  } finally {
    const ada = await secondAdmin(page, browser, stamp);
    other = await asPerson(browser, ada);
    await restore(page, other.page, original);
    await other.ctx.close();
  }
});

// ================================================================================================ 4. @phone (320 px)

test('@phone CO-R7-3-AC1 CO-R7-3-AC2 at 320 px: draft, hint, second administrator approves, values in force on screen, no sideways scroll', async ({ browser }) => {
  test.setTimeout(600_000);
  await chain(browser, null, 320);
});
