
import { Browser, BrowserContext, Locator, Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { ensureSiteQueue } from './support-r2b';
import { Sink, apiJson, enabledLinkViaApi, mailToSink, raiseLinkLimits, restoreMail } from './support-r2a';

// Run 3 round R2a on the live stack (scripts/dev/stack.ps1 with the Worker), signed in as the seeded acme administrator.
// Requests core and public intake: WRQ-01, WRQ-02, WRQ-03, WRQ-04, WRQ-12, MOB-03 (+ MOB-02-AC2 for the public pages).
//   1. chained happy path (RV watch-run): the admin opens Public request link, creates a link through the form, tries Enable
//      first and sees the missing list, sets the designated and fallback reviewers and the emergency notice, enables it and
//      copies the link -> an anonymous visitor (fresh context, no session) opens /r/<token>, fills the form and sends ->
//      the sent page shows the reference code and the notice -> the confirmation link from the email opens /r/confirm ->
//      the status link shows the report -> a wrong token on /r/status shows the generic sentence; each step asserted on screen
//      and against the API (the admin's GET /api/v1/requests).
//   2. staff add: /requests/new creates a request through the form; My requests (/requests/mine) lists it.
//   @phone (320 px): public form, sent page and status page - no sideways scroll, tap targets >= 44 px, the honeypot is not
//   visible or focusable, no cookie beyond XSRF-TOKEN, the transferred bytes of the form page are printed (MOB-03-AC4).
// Negative (second category, excluded from the RV watch-run): a phone number alone is refused on the public form with nothing
// stored; the staff form without a description is refused at the field with nothing stored.
//
// How the confirmation token is read (contract section 5: "QA picks a legitimate way and states it"): this spec runs a tiny
// SMTP sink inside the Playwright process (node:net, 127.0.0.1, an OS-chosen port), points acme's mail settings at it through
// the normal mail settings API (PUT /api/v1/settings/mail + a test send, the same steps an administrator takes), and reads the
// links from the delivered messages. No test-only endpoint. The Worker delivers the outbox (waits up to 150 s). Afterwards the
// previous mail settings are put back when acme had some; when acme had none, the settings stay pointed at the closed sink port
// (stated; the delivery log then shows failed deliveries for later mail).
// Selectors come from design/ui-spec/scr-wrq-public-form.html, scr-wrq-public-confirm.html, scr-wrq-public-status.html,
// scr-wrq-staff-add.html, scr-wrq-intake-admin.html. Where the contract replaced a mockup word or route (location picker for
// "Where is it?", /r/:token/sent, /settings/requests/intake, reference XXXX-XXXX), the selector accepts the contract's word.
// Assumption: acme's reviewers are Avery Admin (designated) and Pat Planner (fallback): the dev seed has no Supervisor in acme.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const NAME = 'Avery Admin';
const REF = /[2-9A-HJKMNP-TV-Z]{4}-[2-9A-HJKMNP-TV-Z]{4}/;
const NOTICE = `This form is not for emergencies. Call 555-0100 for anything dangerous. ${stamp}`;
const GENERIC = 'We could not find that report. Check the link in your email.';

const sink = new Sink();
let previousMail: Record<string, unknown> | null = null;
let linkToken = '';
let reference = '';

/** The admin's request list (requests.triage sees all in scope): the request with this reference, or undefined. */
async function requestByRef(page: Page, ref: string): Promise<{ id: string; status: string; source: string } | undefined> {
  // R2b (disclosed test edit): the list is now the triage queue with tabs (default Needs triage; Held is its own tab) and
  // oldest first, so the reference is searched (q) on both tabs a confirmed request can be on
  for (const tab of ['needs_triage', 'held']) {
    const res = await apiJson<{ items: { id: string; referenceCode: string; status: string; source: string }[] }>(
      page, 'GET', `/api/v1/requests?tab=${tab}&q=${encodeURIComponent(ref)}&pageSize=200`);
    expect(res.status).toBe(200);
    const hit = res.body.items.find((i) => i.referenceCode === ref);
    if (hit) return hit;
  }
  return undefined;
}

async function anonymous(browser: Browser): Promise<{ ctx: BrowserContext; page: Page }> {
  const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL });
  return { ctx, page: await ctx.newPage() };
}

/** Picks the first real option of a location select (or types into a search field and picks the first suggestion). */
async function chooseLocation(field: Locator): Promise<void> {
  if ((await field.evaluate((el) => el.tagName)) === 'SELECT') {
    const values = await field.locator('option').evaluateAll((os) => os.map((o) => (o as HTMLOptionElement).value).filter((v) => v));
    expect(values.length, 'in-scope locations are offered').toBeGreaterThan(0);
    await field.selectOption(values[0]);
  } else {
    await field.fill('Pump');
    await field.page().getByRole('option').first().click();
  }
}

async function fillPublicForm(page: Page, email: string | null, phone?: string): Promise<void> {
  const form = page.locator('form[data-ww-form="wrq-public-form"]');
  await expect(form).toBeVisible();
  await form.getByLabel(/^What is wrong\?/).fill(`E2E grinding noise from the hand dryer ${stamp}`);
  await chooseLocation(form.getByLabel(/^(Where is it\?|Location)/));
  await form.getByRole('radio', { name: 'Soon' }).check();
  await form.getByLabel(/^Your name/).fill('Rory Reporter');
  if (email !== null) await form.getByLabel(/^Your email/).fill(email);
  if (phone) await form.getByLabel(/phone/i).fill(phone);
}

const sidebar = (page: Page) => page.getByRole('navigation', { name: 'Main navigation' });

// ================================================================================================ 1. chained happy path

test('WRQ-02/12, MOB-03 happy path: admin enables a link (blocked first), a visitor reports, confirms by email and checks status', async ({ page, browser }) => {
  test.setTimeout(420_000);
  await sink.start();
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  try {
    previousMail = await mailToSink(page, sink);

    // ---- admin: Public request link (menu item under Requests) ----
    const group = sidebar(page).getByRole('button', { name: /^Requests/ }).first();
    if ((await group.getAttribute('aria-expanded')) === 'false') await group.click();
    await sidebar(page).getByRole('link', { name: 'Public request link' }).click();
    await expect(page).toHaveURL(/\/settings\/requests\/intake/);
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
    const main = page.getByRole('main');

    await main.getByRole('button', { name: /^Create link/ }).click();
    const label = `E2E lobby poster ${stamp}`;
    await main.getByLabel(/^(Label|Name)/).first().fill(label);
    // the seeded site North Plant by name (earlier specs add sites without places; disclosed test edit R2b close)
    await main.getByLabel(/^Site/).selectOption({ label: 'North Plant' });
    await main.getByRole('button', { name: /^(Create|Save)/ }).last().click();
    await expect(main.getByText(label).first()).toBeVisible();

    // Enable before the reviewers and notice exist: refused, with what is missing stated
    const enable = main.getByRole('button', { name: /^Enable/ }).or(main.getByLabel(/Accept requests from the public link/));
    await enable.first().click();
    await expect(main.getByText(/fallback reviewer/i).first()).toBeVisible();
    await expect(main.getByText(/emergency notice/i).first()).toBeVisible();

    // reviewers and notice, then Save settings
    await main.getByRole('group', { name: /Designated reviewers/ }).getByRole('checkbox', { name: NAME }).check();
    await main.getByLabel(/^Fallback reviewer/).selectOption({ label: 'Pat Planner' });
    await main.getByLabel(/Emergency notice/).fill(NOTICE);
    await main.getByRole('button', { name: /^Save/ }).first().click();
    await expect(page.getByRole('status').first()).toBeVisible();

    // the link's site needs a default request queue since R2b (routing_queue); earlier specs may add sites, so set it for
    // whichever site the form chose (disclosed test edit R2b close)
    const links = await apiJson<{ items: { id: string; label: string; siteId: string }[] }>(page, 'GET', '/api/v1/admin/requests/intake-links');
    await ensureSiteQueue(page, links.body.items.find((l) => l.label === label)!.siteId);
    // wait for the enable call itself (the status text can match before the POST answers; an API change raced it - R3 close)
    await Promise.all([
      page.waitForResponse((r) => r.request().method() === 'POST' && /\/intake-links\/[^/]+\/enable$/.test(new URL(r.url()).pathname)),
      enable.first().click(),
    ]);
    await expect(main.getByText(/^(Enabled|On|Accepting requests)$/).first().or(main.getByLabel(/Accept requests from the public link/))).toBeVisible();
    // R3 close (disclosed test edit): AFTER the UI enabled it (an API change first would leave the page's row version stale), the
    // link gets the E2E per-address/per-link limits through the API (link settings)
    await raiseLinkLimits(page, links.body.items.find((l) => l.label === label)!.id);

    // copy the link (shown once at create; the page keeps it on screen until left)
    const linkText = (await main.innerText()).match(/\/r\/([A-Za-z0-9_-]{16,})/);
    expect(linkText, 'the link {PublicBaseUrl}/r/<token> is shown').not.toBeNull();
    linkToken = linkText![1];

    // ---- anonymous visitor: the form (no session, no app) ----
    const visitor = await anonymous(browser);
    try {
      const v = visitor.page;
      await v.goto(`/r/${linkToken}`);
      await expect(v.getByRole('heading', { name: 'Report a problem', level: 1 })).toBeVisible();
      await expect(v.getByText(NOTICE)).toBeVisible();
      await expect(v.getByText('Acme Facilities')).toHaveCount(0); // no tenant name before submit
      const email = `e2e.${stamp}@example.test`;
      await fillPublicForm(v, email);
      await v.waitForTimeout(4500); // the minimum fill time (intake.min_fill_seconds)
      await v.getByRole('button', { name: /^Send report$/ }).click();

      // sent page: reference and notice
      await expect(v).toHaveURL(new RegExp(`/r/${linkToken}/sent`));
      await expect(v.getByRole('heading', { name: /We have your report/ })).toBeVisible();
      const shown = (await v.getByRole('main').innerText()).match(REF);
      expect(shown, 'the reference code is shown').not.toBeNull();
      reference = shown![0];
      await expect(v.getByText(NOTICE)).toBeVisible();
      // R-13: an unconfirmed request is invisible to triage (not in the admin list) until confirmed (disclosed test edit R2a)
      expect(await requestByRef(page, reference)).toBeUndefined();

      // confirmation email -> /r/confirm#t=<token>
      const confirm = await sink.waitFor(/\/r\/confirm#t=([A-Za-z0-9_-]+)/, page);
      await v.goto(`/r/confirm#t=${confirm[1]}`);
      await expect(v.getByText(new RegExp(reference))).toBeVisible();
      await expect(v.getByText(/confirmed|received|under review|held/i).first()).toBeVisible();
      const after = await requestByRef(page, reference);
      expect(['new', 'held']).toContain(after?.status);

      // the same link again: already confirmed, nothing new
      await v.goto(`/r/confirm#t=${confirm[1]}`);
      await expect(v.getByText(/already confirmed/i)).toBeVisible();

      // status link -> /r/status?c=<code>#t=<token> shows the report; a wrong token shows the generic sentence
      const status = await sink.waitFor(/\/r\/status\?c=([A-Za-z0-9-]+)#t=([A-Za-z0-9_-]+)/, page);
      await v.goto(`/r/status?c=${status[1]}#t=${status[2]}`);
      await expect(v.getByText(new RegExp(reference)).first()).toBeVisible();
      await expect(v.getByText(/Received|Under review|Held/).first()).toBeVisible();
      await v.goto(`/r/status?c=${status[1]}#t=wrong${status[2].slice(5)}`);
      await expect(v.getByText(GENERIC)).toBeVisible();
      await expect(v.getByText(new RegExp(reference))).toHaveCount(0);
    } finally {
      await visitor.ctx.close();
    }
  } finally {
    await restoreMail(page, previousMail);
    await sink.stop();
  }
});

// ================================================================================================ 2. staff add + My requests

test('WRQ-01 staff add: a request created through New request appears in My requests with its reference', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const group = sidebar(page).getByRole('button', { name: /^Requests/ }).first();
  if ((await group.getAttribute('aria-expanded')) === 'false') await group.click();
  await sidebar(page).getByRole('link', { name: 'New request' }).click();
  await expect(page).toHaveURL(/\/requests\/new/);
  const form = page.locator('form[data-ww-form="wrq-staff-add"]');
  const what = `E2E staff request ${stamp}`;
  await form.getByLabel(/^What is wrong\?/).fill(what);
  await chooseLocation(form.getByLabel(/^Location/));
  await form.getByRole('radio', { name: 'Soon' }).check();
  await form.getByRole('button', { name: /^Submit request$/ }).click();
  // the new request's reference code is shown (detail or confirmation), read from the screen
  await expect.poll(async () => (await page.getByRole('main').innerText()).match(REF)?.[0] ?? '').toMatch(REF);
  const code = (await page.getByRole('main').innerText()).match(REF)![0];
  await expect(page.getByText(what).first()).toBeVisible();
  const stored = await requestByRef(page, code);
  expect(stored?.status).toBe('new');
  expect(stored?.source).toBe('signed_in');

  await sidebar(page).getByRole('link', { name: 'My requests' }).click();
  await expect(page).toHaveURL(/\/requests\/mine/);
  await expect(page.getByRole('row').filter({ hasText: code })).toBeVisible();
  await expect(page.getByRole('row').filter({ hasText: code })).toContainText(/Received|New|Under review/);
});

// ================================================================================================ negative (second category)

test('negative WRQ-02-AC2: a phone number alone is refused on the public form and nothing is stored', async ({ page, browser }) => {
  test.setTimeout(240_000);
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  expect(linkToken, 'the happy path created and enabled a link (serial order)').not.toBe('');
  const before = (await apiJson<{ total: number }>(page, 'GET', '/api/v1/requests?pageSize=1')).body.total;
  const visitor = await anonymous(browser);
  try {
    const v = visitor.page;
    await v.goto(`/r/${linkToken}`);
    await fillPublicForm(v, null, '+1 555 0100');
    await v.waitForTimeout(4500);
    await v.getByRole('button', { name: /^Send report$/ }).click();
    await expect(v.getByText(/enter an email address/i).first()).toBeVisible();
    await expect(v.getByLabel(/^What is wrong\?/)).toHaveValue(new RegExp(stamp)); // the typed text is kept
    await expect(v).toHaveURL(new RegExp(`/r/${linkToken}$`));
  } finally {
    await visitor.ctx.close();
  }
  expect((await apiJson<{ total: number }>(page, 'GET', '/api/v1/requests?pageSize=1')).body.total).toBe(before);
});

test('negative WRQ-01: the staff form without a description is refused at the field and nothing is stored', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const before = (await apiJson<{ total: number }>(page, 'GET', '/api/v1/requests?pageSize=1')).body.total;
  await page.goto('/requests/new');
  const form = page.locator('form[data-ww-form="wrq-staff-add"]');
  await chooseLocation(form.getByLabel(/^Location/));
  await form.getByRole('button', { name: /^Submit request$/ }).click();
  await expect(form.getByLabel(/^What is wrong\?/)).toHaveAttribute('aria-invalid', 'true');
  await expect(page).toHaveURL(/\/requests\/new/);
  expect((await apiJson<{ total: number }>(page, 'GET', '/api/v1/requests?pageSize=1')).body.total).toBe(before);
});

// ================================================================================================ @phone

test('@phone MOB-03-AC4/AC5, MOB-02-AC2: at 320 px the public form, sent and status pages fit, targets are large, no cookie but XSRF, payload printed', async ({ page, browser }) => {
  test.setTimeout(300_000);
  await sink.start();
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  try {
    previousMail = await mailToSink(page, sink);
    // a link of its own through the API (the phone project runs apart from the desktop chain)
    const token = await enabledLinkViaApi(page, `E2E phone ${stamp}`, NOTICE);

    const visitor = await anonymous(browser);
    try {
      const v = visitor.page;
      await v.setViewportSize({ width: 320, height: 640 });
      let bytes = 0;
      const hosts = new Set<string>();
      v.on('response', async (r) => {
        hosts.add(new URL(r.url()).host);
        const sizes = await r.request().sizes().catch(() => null);
        bytes += sizes ? sizes.responseBodySize + sizes.responseHeadersSize : 0;
      });
      await v.goto(`/r/${token}`);
      await expect(v.getByRole('heading', { name: 'Report a problem', level: 1 })).toBeVisible();
      await v.waitForLoadState('networkidle');
      console.log(`MOB-03-AC4 public form transferred ${bytes} bytes (${Math.round(bytes / 1024)} KiB) from ${[...hosts].join(', ')}`);
      expect([...hosts].every((h) => h === new URL(v.url()).host), `only the own origin is contacted: ${[...hosts].join(', ')}`).toBe(true);

      const fits = async (what: string) =>
        expect(await v.evaluate(() => document.documentElement.scrollWidth), `${what}: no sideways scroll`).toBeLessThanOrEqual(320);
      await fits('public form');
      for (const target of [v.getByRole('button', { name: /^Send report$/ }), v.getByLabel(/^Your email/), v.getByRole('radio', { name: 'Soon' }).locator('xpath=..')]) {
        const box = await target.boundingBox();
        expect(box?.height ?? 0, 'tap target at least 44 px high').toBeGreaterThanOrEqual(44);
      }
      // honeypot: present for bots, not visible and not focusable for people (WRQ-12-AC5)
      const honeypot = v.getByLabel(/Leave this (field )?empty/);
      await expect(honeypot).toHaveCount(1);
      await expect(honeypot).toHaveAttribute('tabindex', '-1');
      expect(await honeypot.isVisible()).toBe(false);

      await fillPublicForm(v, `e2e.phone.${stamp}@example.test`);
      await v.waitForTimeout(4500);
      await v.getByRole('button', { name: /^Send report$/ }).click();
      await expect(v.getByRole('heading', { name: /We have your report/ })).toBeVisible();
      await fits('sent page');
      const ref = (await v.getByRole('main').innerText()).match(REF)![0];
      const refBox = await v.getByText(ref).first().boundingBox();
      expect(refBox?.height ?? 0, 'the reference code is large').toBeGreaterThanOrEqual(24);

      await v.goto(`/r/status?c=${ref}#t=not-the-token`);
      await expect(v.getByText(GENERIC)).toBeVisible();
      await fits('status page');

      const names = (await visitor.ctx.cookies()).map((c) => c.name);
      expect(names.every((n) => n === 'XSRF-TOKEN'), `cookies set on the public pages: ${names.join(', ')}`).toBe(true);
      expect(await v.evaluate(() => localStorage.length)).toBe(0); // no PII stored on the device (R-5)
    } finally {
      await visitor.ctx.close();
    }
  } finally {
    await restoreMail(page, previousMail);
    await sink.stop();
  }
});
