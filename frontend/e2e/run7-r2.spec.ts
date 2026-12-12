import { existsSync, writeFileSync } from 'node:fs';
import { Browser, Page, Request, Response, expect, test } from '@playwright/test';
import { signInOnce, stateFile, totp } from './support';
import { apiJson } from './support-r2a';
import { fitsWidth, items } from './support-r2b';
import { as } from './support-r4b';
import { ADMIN, Person, asPerson, main, secondAdmin, sidebar } from './support-run5a';

// Run 7 round R2 screen changes on the live stack (QA qa8), seeded organization acme. API truth -> screen visible; selectors read from the
// markup of the screens named below. Data set-up and tidy-up through the product API with a signed-in session, never SQL; all data synthetic.
//   1. CO-R7-10 (features/config/settings.ts, Mail tab): the hint names the signed-in administrator's own address; "Send test email" posts
//      { to: <own address> } and the result banner shows the server's outcome (sent / suppressed with the server's reason / failed: reason).
//      The dev stack's mail may point at a closed port: any outcome the server answers is accepted, the banner must equal it.
//   2. CO-R7-17 Budgets (features/reports/budgets.ts): "All sites" is the first option of the Site filter; choosing it reloads both reads
//      without siteId and the caption shows the server's roll-up label ("All sites" or "Your sites (n of m)"); the lines show their site.
//   3. CO-R7-17 calibration list (features/parts/cal-list.ts): the cap notice. The cap is 2,000 rows (rule data); seeding more than 2,000
//      measuring instruments is not cheap, so the over-cap case is not set up here (covered by the unit spec cal-list-r7-r2b). The test
//      asserts the list renders the API's rows and that the notice follows the API's X-Truncated / X-Row-Cap headers.
//   4. CO-R7-19 (core/i18n.ts policyDetail.approveBody): the Approve override dialog of a pending retention policy proposal states the
//      engine's limits. A pending proposal of another person is used when one exists; otherwise Avery proposes one through the UI and the
//      second administrator opens the dialog (cancelled; the proposal is withdrawn through the API afterwards).
//   5. CO-R7-16 D2 (shell/menu.ts, scheduling.routes.ts): a person holding scheduling.view and no board verb sees no "Schedule board" or
//      "Backlog" menu item, and /scheduling/board and /scheduling/backlog go to the no-access page; the backlog API refuses them (403).
//   6. CO-R7-18 row 8: a person holding records.view at ONE site is refused the legal holds (API 403, the no-access message on
//      /records/holds); the all-sites administrator sees the list.
//   7. @phone 320 px: Budgets with "All sites", the server's roll-up caption, no sideways scroll.
// People: Avery Admin (seeded Administrator, all sites); a second Administrator (support-run5a secondAdmin); two people with custom roles
// made for this run through POST /roles (scheduling.view only; records.view only, limited to one site) invited through the API and set up
// through the invitation wizard.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const DENIED = 'You do not have permission to do this';
const APPROVE_BODY =
  'The new version applies to records whose event falls on or after its effective date. Records with no retention date yet, whose date comes from when they were created (or when a user was deactivated), are stamped now under the policy in force on their own date; older records that no policy covered stay unstamped and are kept. Records already stamped keep their date; it is never shortened.';

type Site = { id: string; name: string };
type BudgetVs = { siteId: string | null; siteName: string | null; periodStart: string; periodEnd: string; rows: unknown[] };
type Budget = { id: string; siteId: string; siteName?: string | null; retiredAt: string | null };
type Proposal = { id: string; recordTypeId: string; recordTypeName: string; proposedBy: string; proposedByName: string; status: string; sourceCitation?: string | null };
type RecordType = { id: string; code: string; name: string };

const signInAvery = (page: Page) => signInOnce(page, 'acme', ADMIN.email, ADMIN.name);

async function sites(page: Page): Promise<Site[]> {
  const r = await apiJson<unknown>(page, 'GET', '/api/v1/sites');
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items<Site>(r.body);
}

async function meId(page: Page): Promise<string> {
  const r = await apiJson<{ user: { id: string } }>(page, 'GET', '/api/v1/auth/me');
  expect(r.status).toBe(200);
  return r.body.user.id;
}

/** A custom role of acme for this run (POST /roles) with exactly these permissions. */
async function customRole(admin: Page, name: string, permissions: string[]): Promise<string> {
  const r = await apiJson<{ id: string }>(admin, 'POST', '/api/v1/roles', { name, description: 'E2E Run 7 R2', sessionTimeoutOverrideMinutes: null, permissions, rowVersion: null });
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body.id;
}

/**
 * Fix round 2 item 24: tidy-up of the people and roles this spec makes (their names and emails are already run-stamped, so a failed tidy-up
 * leaves only uniquely named rows). Best effort: the person is found by the stamped email and deactivated, then the role is retired; a
 * refusal is logged, never hidden, and does not fail the test (the assertions above it are the test).
 */
async function tidyUp(admin: Page, email: string | null, roleId: string | null, what: string): Promise<void> {
  if (email) {
    const list = await apiJson<{ items: { id: string; email: string; status: string }[] }>(admin, 'GET', `/api/v1/users?pageSize=50&search=${encodeURIComponent(email)}`);
    const u = (list.body?.items ?? []).find((x) => x.email.toLowerCase() === email.toLowerCase());
    if (!u) console.log(`${what}: ${email} not found for tidy-up`);
    else if (u.status !== 'deactivated') {
      const d = await apiJson<{ rowVersion: number }>(admin, 'GET', `/api/v1/users/${u.id}`);
      const w = await apiJson(admin, 'POST', `/api/v1/users/${u.id}/deactivate`, { reason: `E2E Run 7 R2 tidy up ${stamp}`, rowVersion: d.body?.rowVersion ?? 0 });
      if (w.status >= 300) console.log(`${what}: deactivate ${email} answered ${w.status} ${JSON.stringify(w.body)}`);
    }
  }
  if (roleId) {
    const r = await apiJson(admin, 'POST', `/api/v1/roles/${roleId}/retire`, { reason: `E2E Run 7 R2 tidy up ${stamp}` });
    if (r.status >= 300) console.log(`${what}: retire role ${roleId} answered ${r.status} ${JSON.stringify(r.body)}`);
  }
}

/**
 * A person with a role (optionally limited to some sites), invited through the API by the administrator; the account is set up through the
 * invitation wizard in a fresh context (the authenticator is enrolled there when the wizard asks, otherwise at the first sign-in).
 */
async function invite(admin: Page, browser: Browser, roleId: string, tag: string, first: string, siteIds: string[] | null): Promise<Person> {
  const email = `e2e.${tag}.run7r2.${stamp}@acme.test`;
  const name = `${first} ${stamp}`;
  const password = `E2e-${stamp}-Run7-${tag}-Ok`;
  const allSites = siteIds === null;
  const r = await apiJson<{ acceptPath: string }>(admin, 'POST', '/api/v1/users', {
    fullName: name, email, employeeNumber: null, roleId, allSites, siteIds: siteIds ?? [], reason: `E2E Run 7 R2 ${tag}`, primarySiteId: allSites ? null : siteIds![0],
  });
  expect(r.status, JSON.stringify(r.body)).toBe(201);
  const guest = await browser.newContext({ baseURL: test.info().project.use.baseURL });
  const g = await guest.newPage();
  await g.goto(r.body.acceptPath);
  await expect(g.getByRole('heading', { name: 'Set up your account', level: 1 })).toBeVisible();
  const full = g.getByLabel(/^Full name/);
  if (await full.count()) await full.fill(name);
  await g.getByLabel(/^New password/).fill(password);
  await g.getByLabel(/^Confirm new password/).fill(password);
  await g.locator('.wz-frame, .ww-formfoot').getByRole('button', { name: 'Next', exact: true }).first().click();
  const key = g.getByTestId('manual-key');
  await expect(key.or(g.getByText('Your password is set.')).first()).toBeVisible(); // Developer: both can show at once (strict mode)
  if (await key.isVisible()) {
    const manual = (await key.textContent())!.trim();
    const file = stateFile('acme', email);
    writeFileSync(file, manual);
    const step = Math.floor(Date.now() / 30000);
    writeFileSync(`${file}.step`, String(step)); // the next sign-in waits for a fresh step (support.freshCode)
    await g.getByLabel('Verification code').fill(totp(manual, step));
    await g.getByRole('button', { name: 'Verify code' }).click();
    await expect(g.getByTestId('recovery-codes').locator('li')).toHaveCount(10);
    expect(existsSync(file)).toBe(true);
  }
  await guest.close();
  return { email, name, password };
}

const isPath = (path: string, method = 'GET') => (r: Request | Response) => {
  const req = 'request' in r ? r.request() : r;
  return req.method() === method && new URL(req.url()).pathname === path;
};

/** Budgets: the page has loaded its first site (the caption of the table is shown) and the network is quiet. */
async function openBudgets(page: Page): Promise<void> {
  await page.goto('/reports/budgets');
  await expect(page.getByRole('heading', { name: 'Budgets', level: 1 })).toBeVisible();
  await expect(main(page).locator('table caption').filter({ hasText: /^Budget against actual, / })).toBeVisible();
  await page.waitForLoadState('networkidle');
}

/** Chooses "All sites" (the first option) and checks both reads go without siteId and the caption is the server's roll-up label. */
async function chooseAllSites(page: Page): Promise<BudgetVs> {
  const select = page.locator('#bud-f-site');
  await expect(select.locator('option').first(), 'All sites is the first option').toHaveText('All sites');
  await expect(select.locator('option').first()).toHaveAttribute('value', '');
  const vsReq = page.waitForRequest(isPath('/api/v1/reports/budgets/vs-actual'));
  const vsRes = page.waitForResponse(isPath('/api/v1/reports/budgets/vs-actual'));
  const linesReq = page.waitForRequest(isPath('/api/v1/reports/budgets'));
  const linesRes = page.waitForResponse(isPath('/api/v1/reports/budgets'));
  await select.selectOption({ label: 'All sites' });
  expect(new URL((await vsReq).url()).searchParams.has('siteId'), 'vs-actual without siteId').toBe(false);
  expect(new URL((await linesReq).url()).searchParams.has('siteId'), 'budget lines without siteId').toBe(false);
  const res = await vsRes;
  expect(res.status(), await res.text()).toBe(200);
  const v = (await res.json()) as BudgetVs;
  expect(v.siteId, 'the roll-up has no site').toBeNull();
  expect(v.siteName ?? '', 'the server roll-up label').toMatch(/^(All sites|Your sites \(\d+ of \d+\))$/);
  await expect(main(page).locator('table caption').filter({ hasText: /^Budget against actual, / })).toHaveText(`Budget against actual, ${v.siteName}, ${v.periodStart} to ${v.periodEnd}`);
  const lr = await linesRes;
  expect(lr.status()).toBe(200);
  const lines = items<Budget>(await lr.json()).filter((b) => !b.retiredAt);
  const section = main(page).locator('section[aria-labelledby="bud-lines-h"]');
  await expect(section).toBeVisible();
  // retiring stays per site: no Retire button in the roll-up; each line names its site instead
  await expect(section.getByRole('button', { name: /^Retire/ })).toHaveCount(0);
  // fix round 2 item 24: every line (in the API order the page keeps) names its site, not only the first
  if (lines.length > 0) {
    const rows = section.locator('tbody tr');
    await expect(rows).toHaveCount(lines.length);
    for (let i = 0; i < lines.length; i++) {
      const name = lines[i].siteName;
      if (name) await expect(rows.nth(i), `line ${i + 1} names its site`).toContainText(name);
    }
  }
  return v;
}

// ================================================================================================ 1. CO-R7-10 mail test send

test('CO-R7-10: Mail tab names the administrator\'s own address; Send test email posts { to: own address } and the banner shows the server outcome', async ({ page }) => {
  await signInAvery(page);
  const me = await apiJson<{ user: { email: string } }>(page, 'GET', '/api/v1/auth/me');
  const email = me.body.user.email;
  expect(email.toLowerCase()).toBe(ADMIN.email);
  const mail = await apiJson<unknown>(page, 'GET', '/api/v1/settings/mail');
  test.skip(mail.status === 404, 'mail settings are not set up on this stack (the Mail tab shows its missing state and no Send test email)');
  expect(mail.status).toBe(200);

  await page.goto('/admin/settings?tab=mail');
  await expect(page.getByRole('navigation', { name: 'Sections' }).getByRole('link', { name: 'Mail' })).toHaveAttribute('aria-current', 'page');
  await expect(page.getByTestId('mail-test-to')).toHaveText(`The test email goes to your own address, ${email}.`);

  const reqP = page.waitForRequest(isPath('/api/v1/settings/mail/test', 'POST'));
  const resP = page.waitForResponse(isPath('/api/v1/settings/mail/test', 'POST'));
  await main(page).getByRole('button', { name: 'Send test email' }).click();
  expect((await reqP).postDataJSON(), 'the test goes to the signed-in person').toEqual({ to: email });
  const res = await resP;
  const body = (await res.json().catch(() => null)) as { outcome?: string; reason?: string | null; detail?: string } | null;
  if (res.status() === 200) {
    if (body!.outcome === 'suppressed' && !body!.reason) {
      // fix round 2 item 24: no reason from the server: never a filter on empty text (it matches any banner); the info banner itself shows
      await expect(main(page).locator('div.ww-banner.ww-banner--info[role="status"]:not([data-testid="mail-missing"])').filter({ has: page.locator('p') }).first(), 'the suppressed banner').toBeVisible();
    } else {
      const expected = body!.outcome === 'sent' ? 'Test email sent.' : body!.outcome === 'suppressed' ? body!.reason! : `The test email failed: ${body!.reason ?? ''}`;
      const banner = main(page).locator('div.ww-banner[role="status"] > p').filter({ hasText: expected.trim() });
      await expect(banner, `the banner of outcome ${body!.outcome}`).toHaveText(expected);
      if (body!.outcome === 'suppressed') await expect(banner.locator('..')).toHaveClass(/ww-banner--info/);
    }
  } else {
    // a refusal (not configured 409, rate limit 429): the page shows the server's own words, never a silent no-op
    expect(res.status(), JSON.stringify(body)).not.toBe(400); // the old screen posted {} and always got 400
    // fix round 2 item 24: a visible error banner always, with the server's detail in it when it sent one
    const refusal = main(page).locator('div.ww-banner[role="alert"]').first();
    await expect(refusal, `the refusal ${res.status()} is shown`).toBeVisible();
    if (body?.detail) await expect(refusal).toContainText(body.detail);
  }
});

// ================================================================================================ 2. CO-R7-17 budgets roll-up

test('CO-R7-17: Budgets offers All sites first; choosing it reloads without siteId and the caption shows the server roll-up label', async ({ page }) => {
  await signInAvery(page);
  await openBudgets(page);
  await chooseAllSites(page);
  // back to one site: the reads carry the site again and the caption names it (the per-site view is unchanged)
  const site = (await sites(page))[0];
  const vsReq = page.waitForRequest(isPath('/api/v1/reports/budgets/vs-actual'));
  const vsRes = page.waitForResponse(isPath('/api/v1/reports/budgets/vs-actual'));
  await page.locator('#bud-f-site').selectOption(site.id);
  expect(new URL((await vsReq).url()).searchParams.get('siteId')).toBe(site.id);
  const v = (await (await vsRes).json()) as BudgetVs;
  await expect(main(page).locator('table caption').filter({ hasText: /^Budget against actual, / })).toHaveText(`Budget against actual, ${v.siteName}, ${v.periodStart} to ${v.periodEnd}`);
});

// ================================================================================================ 3. CO-R7-17 calibration cap notice

test('CO-R7-17: the calibration list renders the API rows and its cap notice follows the server headers (over-cap seed not set up)', async ({ page }) => {
  // The over-cap case needs more than 2,000 measuring instruments in scope; that is not cheap to seed on the shared dev stack, so it is
  // not set up here (the notice wording with and without X-Row-Cap is covered by the unit spec cal-list-r7-r2b.spec.ts).
  await signInAvery(page);
  const resP = page.waitForResponse(isPath('/api/v1/inventory/calibration'));
  await page.goto('/parts/calibration');
  await expect(page.getByRole('heading', { name: 'Calibration', level: 1 })).toBeVisible();
  const res = await resP;
  expect(res.status()).toBe(200);
  const rows = items<{ assetTag: string }>(await res.json());
  const truncated = res.headers()['x-truncated'] === 'true';
  if (rows.length) {
    const table = main(page).getByRole('table', { name: 'Instruments' });
    await expect(table.locator('tbody tr')).toHaveCount(rows.length);
    await expect(table.locator('tbody tr').first()).toContainText(rows[0].assetTag);
  } else {
    await expect(main(page).getByRole('heading', { name: 'No measuring instruments' })).toBeVisible();
  }
  const notice = main(page).getByRole('status').filter({ hasText: 'the list shows the first' });
  if (!truncated) {
    await expect(notice, 'no cap notice when the server did not cut the list').toHaveCount(0);
  } else {
    const n = new Intl.NumberFormat('en-US');
    const cap = Number(res.headers()['x-row-cap']);
    const total = Number(res.headers()['x-total-rows']);
    const totalText = Number.isFinite(total) && total > 0 ? n.format(total) : '-';
    const expected = Number.isFinite(cap) && cap > 0
      ? `More than ${n.format(cap)} rows match (${totalText} in total); the list shows the first ${n.format(rows.length)} in the server order. Narrow the filters or export CSV.`
      : `More rows match than the list shows (${totalText} in total); the list shows the first ${n.format(rows.length)} in the server order. Narrow the filters or export CSV.`;
    await expect(notice).toHaveText(expected);
  }
});

// ================================================================================================ 4. CO-R7-19 approve dialog wording

test('CO-R7-19: the Approve override dialog of a pending retention proposal states the engine limits', async ({ page, browser }) => {
  test.setTimeout(300_000);
  await signInAvery(page);
  const other = await secondAdmin(page, browser, stamp);
  const { ctx, page: p2 } = await asPerson(browser, other);
  const otherId = await meId(p2);
  // fix round 2 item 24: a proposal this spec makes carries this run-stamped citation; the tidy-up finds it by that, not by a variable
  const citation = `E2E Run 7 R2 ${stamp}`;
  try {
    const list = await apiJson<unknown>(page, 'GET', '/api/v1/records/proposals');
    expect(list.status).toBe(200);
    let target = items<Proposal>(list.body).find((x) => x.status === 'pending' && x.proposedBy !== otherId) ?? null;
    if (!target) {
      // none in the seed: Avery proposes a longer company-policy period through the UI
      const types = await apiJson<unknown>(page, 'GET', '/api/v1/records/record-types');
      expect(types.status).toBe(200);
      const type = items<RecordType>(types.body)[0];
      expect(type, 'a record type').toBeTruthy();
      await page.goto(`/records/retention/${type.id}`);
      const form = page.locator('form[data-ww-form="retention-propose"]');
      await form.getByLabel(/^Set period \(value\)/).fill('60');
      await form.getByLabel(/^Period unit/).selectOption({ label: 'Years' });
      await form.getByLabel(/^Basis/).selectOption({ label: 'Company policy' });
      await form.getByLabel(/^Cite basis/).fill(citation);
      await form.getByRole('button', { name: 'Create new version' }).click();
      await expect(page.getByText('Version proposed. Another administrator must approve it before it applies.')).toBeVisible();
      const after = await apiJson<unknown>(page, 'GET', '/api/v1/records/proposals');
      const avery = await meId(page);
      const created = items<Proposal>(after.body).find((x) => x.status === 'pending' && x.recordTypeId === type.id && x.proposedBy === avery && x.sourceCitation === citation) ?? null;
      expect(created, 'the proposal persisted (API), with the stamped citation').toBeTruthy();
      target = created;
    }
    await p2.goto(`/records/retention/${target!.recordTypeId}`);
    const approve = main(p2).getByRole('row').filter({ hasText: target!.proposedByName }).getByRole('button', { name: 'Approve override' }).first();
    await expect(approve).toBeEnabled();
    await approve.click();
    const dialog = p2.getByRole('dialog');
    await expect(dialog.getByRole('heading', { name: `Approve override for ${target!.recordTypeName}?` })).toBeVisible();
    await expect(dialog.locator('mat-dialog-content > p, .mat-mdc-dialog-content > p').first()).toHaveText(APPROVE_BODY);
    // the engine's limits in words: event on or after the effective date, unstamped older records kept, stamped dates never shortened
    await expect(dialog).toContainText('on or after its effective date');
    await expect(dialog).toContainText('stay unstamped and are kept');
    await expect(dialog).toContainText('it is never shortened');
    await dialog.getByRole('button', { name: 'Cancel' }).click();
    await expect(dialog).toHaveCount(0);
    const still = await apiJson<unknown>(p2, 'GET', '/api/v1/records/proposals');
    expect(items<Proposal>(still.body).some((x) => x.id === target!.id && x.status === 'pending'), 'cancel approves nothing').toBe(true);
  } finally {
    // every pending proposal with this run's stamped citation, looked up again (none when a seeded proposal was used)
    const now = await apiJson<unknown>(page, 'GET', '/api/v1/records/proposals');
    for (const mine of items<Proposal>(now.body).filter((x) => x.status === 'pending' && x.sourceCitation === citation)) {
      const w = await apiJson(page, 'POST', `/api/v1/records/proposals/${mine.id}/withdraw`, { reason: `E2E Run 7 R2 tidy up ${stamp}` });
      expect(w.status, JSON.stringify(w.body)).toBeLessThan(300);
    }
    await ctx.close();
  }
});

// ================================================================================================ 5. CO-R7-16 D2 board verbs

test('CO-R7-16 D2: scheduling.view without a board verb shows no Schedule board or Backlog item and the routes go to the no-access page', async ({ page, browser }) => {
  test.setTimeout(300_000);
  await signInAvery(page);
  // positive control: the administrator (board verbs) sees both items
  const avGroup = sidebar(page).getByRole('button', { name: 'Scheduling', exact: true });
  if ((await avGroup.getAttribute('aria-expanded')) === 'false') await avGroup.click();
  await expect(sidebar(page).getByRole('link', { name: 'Schedule board' })).toBeVisible();
  await expect(sidebar(page).getByRole('link', { name: 'Backlog' })).toBeVisible();

  const roleId = await customRole(page, `E2E R7 schedule viewer ${stamp}`, ['scheduling.view']);
  const viewer = await invite(page, browser, roleId, 'schedview', 'Sky Viewer', null);
  const { ctx, page: v } = await asPerson(browser, viewer);
  try {
    const group = sidebar(v).getByRole('button', { name: 'Scheduling', exact: true });
    await expect(group, 'the Scheduling group (scheduling.view items)').toBeVisible();
    if ((await group.getAttribute('aria-expanded')) === 'false') await group.click();
    await expect(sidebar(v).getByRole('link', { name: 'Frozen week' }), 'a scheduling.view item stays').toBeVisible();
    await expect(sidebar(v).getByRole('link', { name: 'Schedule board' })).toHaveCount(0);
    await expect(sidebar(v).getByRole('link', { name: 'Backlog' })).toHaveCount(0);
    // the API's own rule, which the menu and the guard follow
    const api = await apiJson(v, 'GET', '/api/v1/scheduling/backlog');
    expect(api.status, JSON.stringify(api.body)).toBe(403);
    for (const path of ['/scheduling/board', '/scheduling/backlog']) {
      await v.goto(path);
      await expect(v).toHaveURL(/\/denied$/);
      await expect(v.getByRole('heading', { name: DENIED, level: 1 })).toBeVisible();
    }
  } finally {
    await ctx.close();
    await tidyUp(page, viewer.email, roleId, 'CO-R7-16 D2');
  }
});

// ================================================================================================ 6. CO-R7-18 row 8 legal holds all sites

test('CO-R7-18 row 8: a site-limited records.view holder is refused the legal holds; the all-sites administrator sees them', async ({ page, browser }) => {
  test.setTimeout(300_000);
  await signInAvery(page);
  const admin = await apiJson<unknown>(page, 'GET', '/api/v1/records/holds');
  expect(admin.status, 'all-sites administrator (API)').toBe(200);
  await page.goto('/records/holds');
  await expect(page.getByRole('heading', { name: 'Legal holds', level: 1 })).toBeVisible();
  await expect(main(page).getByRole('search').first(), 'the holds list loaded (its filter form)').toBeVisible();
  await expect(page.getByText(DENIED)).toHaveCount(0);

  const site = (await sites(page))[0];
  const roleId = await customRole(page, `E2E R7 records viewer ${stamp}`, ['records.view']);
  const holder = await invite(page, browser, roleId, 'recview', 'Rae Records', [site.id]);
  const { ctx, page: h } = await asPerson(browser, holder);
  try {
    const api = await apiJson(h, 'GET', '/api/v1/records/holds');
    expect(api.status, `site-limited holder at ${site.name} (API)`).toBe(403);
    await h.goto('/records/holds');
    // the no-access message (the /denied page, or the page's own refusal of the API's 403); never the list
    await expect(h.getByText(DENIED).first()).toBeVisible();
    await expect(main(h).getByRole('table')).toHaveCount(0);
    await expect(main(h).getByRole('search')).toHaveCount(0);
  } finally {
    await ctx.close();
    await tidyUp(page, holder.email, roleId, 'CO-R7-18 row 8');
  }
});

// ================================================================================================ 7. @phone budgets roll-up

test('@phone CO-R7-17 at 320 px: Budgets with All sites shows the server roll-up caption and no sideways scroll', async ({ browser }) => {
  test.setTimeout(300_000);
  const { ctx, page } = await as(browser, ADMIN, 320);
  try {
    await openBudgets(page);
    await chooseAllSites(page);
    await fitsWidth(page, 'Budgets, All sites');
  } finally {
    await ctx.close();
  }
});

