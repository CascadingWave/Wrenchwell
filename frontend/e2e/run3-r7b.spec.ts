import { BrowserContext, Locator, Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { Sink, apiJson, enabledLinkViaApi, mailToSink, restoreMail } from './support-r2a';
import { fitsWidth, selectByText } from './support-r2b';
import { anonymous, staffRequest } from './support-r3a';
import { ADMIN, TECH, as, main, userId } from './support-r4b';
import { checkOnlyTemplate, closeoutForm, orderOn, woView } from './support-r6a';
import { closedOrder, commentViaApi } from './support-r6b';

// Run 3 round R7b on the live stack (scripts/dev/stack.ps1), seeded organization acme: Avery Admin plans, Toni Tech works.
// Items: MOB-25 (slow links, draft, retry, restore; contract F134, F135), MOB-02 close-out (F138), F137 small gaps (after-close
// comments once on the Closed detail), WOM-52 AC2 (no pack content with every pack off).
//   1. chained happy path (RV watch-run): Avery fills the Add work order form (title, description, Unplanned work) without saving and
//      reloads -> the same route opens with "Draft restored", the values and the radio are back (MOB-25-AC3, AC6) -> Discard empties the
//      form; nothing was created (out-of-band) -> Toni opens a routine order on the execute screen, taps Nothing found, opens Mark
//      complete; the connection drops (context.setOffline) -> the banner says the changes are kept here; Confirm shows "Not saved, no
//      connection" with Retry and nothing completes (out-of-band) -> the link returns, one Retry -> Completed, exactly one completion in
//      the order's history (MOB-25-AC1, AC2).
//   2. F135 elsewhere: on My work (no form keeping a draft) the banner says only "You are offline".
//   3. privacy (MOB-25-AC4, R-5): a visitor types name, email and phone on the public form and reloads: the form is empty and no
//      browser storage holds the typed values.
//   4. F137: a Closed detail with two comments added after close shows each of them once.
//   5. WOM-52-AC2: with every pack off, the work order add form and detail show no lockout/tagout, food, fleet or HVAC content.
//   @phone (F138, MOB-02-AC2): the five S2 screens at 320 px (scr-wom-list, scr-wom-my-work, scr-wom-execute, scr-wrq-queue,
//      scr-wrq-public-form): no sideways scroll, the primary action at least 44 px tall and inside the width.
//   MOB-02-AC5 (F138): the request queue at 768 px keeps the status and Add request legible (not truncated, inside the width).
// Negative (second category, excluded from the RV watch-run): the offline Confirm above is the blocked path (nothing completes).
// Selectors: design/ui-spec/scr-wom-add.html (form "wom-add", Title, Description, "Unplanned work"), scr-wom-closeout.html (form
// "wom-closeout", Confirm), scr-wrq-public-form.html, scr-wrq-queue.html ("Requests", "Add request"); contract F134/F135 for the banner
// and notice texts the mockups do not draw. QA assumptions: the restore notice contains "Draft restored" with a "Discard" button;
// the failed save says "Not saved, no connection" with a button "Retry" (or "Try again"); the banner texts are exactly the F135
// sentences; Chromium raises a beforeunload prompt for an unsaved form on reload, which the test accepts.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const LONG_BANNER = 'You are offline - changes will be kept here and sent when you reconnect';
const SHORT_BANNER = /^You are offline\.?$/;
const DRAFT_RESTORED = /Draft restored/i;
const NOT_SAVED = /Not saved, no connection/;
const NOTICE = 'This form is not for emergencies. Call 555-0100 for anything dangerous.';

/** Reload as a person would: an unsaved form makes Chromium ask before leaving; the person leaves. */
async function reloadLeaving(page: Page): Promise<void> {
  const accept = (d: { type(): string; accept(): Promise<void> }) => (d.type() === 'beforeunload' ? d.accept() : Promise.resolve());
  page.on('dialog', accept);
  try {
    await page.reload();
  } finally {
    page.off('dialog', accept);
  }
}

/** Every value in sessionStorage and localStorage of the page, as one text. */
async function storageText(page: Page): Promise<string> {
  return page.evaluate(() => {
    const out: string[] = [];
    for (const s of [sessionStorage, localStorage]) for (let i = 0; i < s.length; i++) out.push(`${s.key(i)}=${s.getItem(s.key(i)!)}`);
    return out.join('\n');
  });
}

/** The shell's connection banner (a status region whose text starts "You are offline"). */
function banner(page: Page): Locator {
  return page.getByRole('status').filter({ hasText: /^\s*You are offline/ }).or(page.getByRole('alert').filter({ hasText: /^\s*You are offline/ })).first();
}

/** Completions in the order's history (status events to completed). */
async function completions(page: Page, id: string): Promise<number> {
  const h = await apiJson<{ toStatus: string }[] | { items: { toStatus: string }[] }>(page, 'GET', `/api/v1/work-orders/${id}/history`);
  expect(h.status).toBe(200);
  const list = Array.isArray(h.body) ? h.body : h.body.items;
  return list.filter((e) => e.toStatus === 'completed').length;
}

/** The primary action is reachable by thumb at the width: visible, at least 44 px tall, inside the width. */
async function reachable(target: Locator, what: string, width: number): Promise<void> {
  await target.scrollIntoViewIfNeeded();
  await expect(target, what).toBeVisible();
  const box = await target.boundingBox();
  expect(box, `${what}: has a box`).not.toBeNull();
  expect(box!.height, `${what}: at least 44 px tall`).toBeGreaterThanOrEqual(44);
  expect(box!.x + box!.width, `${what}: inside ${width} px`).toBeLessThanOrEqual(width + 0.5);
}

async function notTruncated(locator: Locator, what: string, width: number): Promise<void> {
  await expect(locator, what).toBeVisible();
  expect(await locator.evaluate((el) => el.scrollWidth > el.clientWidth + 1), `${what} is not truncated`).toBe(false);
  const box = await locator.boundingBox();
  expect(box!.x + box!.width, `${what}: inside the ${width} px viewport, no scrolling needed to read it`).toBeLessThanOrEqual(width + 0.5);
}

// ================================================================================================ 1. chained happy path

test('MOB-25 chain: the add form draft survives a reload (Draft restored, Discard) -> offline closeout is kept and sent once on Retry', async ({ page, browser }) => {
  test.setTimeout(420_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);

  // ---- MOB-25-AC3/AC6: the Add work order draft survives a reload ----
  const title = `E2E R7b draft ${stamp}`;
  await page.goto('/work-orders/new');
  await expect(page.getByRole('heading', { name: 'Add work order', level: 1 })).toBeVisible();
  const add = page.locator('form[data-ww-form="wom-add"]');
  await add.getByLabel(/^Title/).fill(title);
  await add.getByLabel(/^Description/).fill('Bearing noise at the drive end, louder at start-up');
  await selectByText(add.getByLabel(/^Type/), /Corrective/);
  await add.getByRole('radio', { name: 'Unplanned work' }).check();
  await reloadLeaving(page);

  await expect(page).toHaveURL(/\/work-orders\/new$/);
  const restored = page.locator('form[data-ww-form="wom-add"]');
  await expect(restored.getByText(DRAFT_RESTORED).first()).toBeVisible();
  await expect(restored.getByLabel(/^Title/)).toHaveValue(title);
  await expect(restored.getByLabel(/^Description/)).toHaveValue('Bearing noise at the drive end, louder at start-up');
  await expect(restored.getByRole('radio', { name: 'Unplanned work' })).toBeChecked();
  await expect(restored.getByRole('radio', { name: 'Planned work', exact: true })).not.toBeChecked();
  await restored.getByRole('button', { name: /^Discard$/ }).click();
  await expect(restored.getByLabel(/^Title/)).toHaveValue('');
  await expect(restored.getByText(DRAFT_RESTORED)).toHaveCount(0);
  const found = await apiJson<{ total: number }>(page, 'GET', `/api/v1/work-orders?q=${encodeURIComponent(title)}`);
  expect(found.body.total, 'nothing was created by a draft').toBe(0);

  // ---- MOB-25-AC1/AC2: offline closeout, banner, Not saved, one Retry, one completion ----
  const toniId = await userId(page, TECH.name);
  const template = await checkOnlyTemplate(page, `E2E R7b pump check ${stamp}`, ['Coupling guard in place', 'No leaks at the seal']);
  const o = await orderOn(page, `E2E R7b offline closeout ${stamp}`, toniId, { typeCode: 'routine_pm', template });
  const toni = await as(browser, TECH);
  try {
    const t = toni.page;
    await t.goto(`/work/${o.id}`);
    await main(t).getByRole('button', { name: /^Nothing found/ }).first().click();
    await expect.poll(async () => (await woView(page, o.id)).status).toBe('in_progress');
    await main(t).getByRole('button', { name: /^Mark complete(d)?$/i }).last().click();
    const sheet = closeoutForm(t);
    await expect(sheet).toBeVisible();

    await toni.ctx.setOffline(true);
    await expect(banner(t)).toContainText(LONG_BANNER); // a form here keeps the draft
    await sheet.getByRole('button', { name: /^Confirm$/ }).last().click();
    await expect(t.getByText(NOT_SAVED).first()).toBeVisible();
    // Run 7 CO-R7-6 C (QA, disclosed edit): Retry is the one inside the closeout's own "Not saved, no connection" alert. The page-wide
    // .first() of "Retry|Try again" could resolve, at click time, to another panel's "Try again" (a load that failed while offline), so the
    // tap sent nothing and the status poll timed out.
    const retry = t.getByRole('alert').filter({ hasText: NOT_SAVED }).getByRole('button', { name: /^(Retry|Try again)$/ });
    await expect(retry).toBeVisible();
    await expect(retry).toHaveCount(1);
    await expect(t.getByRole('status').filter({ hasText: /\bCompleted\b|\bSaved\b/ }).filter({ hasNotText: /not saved/i })).toHaveCount(0); // never a success on failure
    expect((await woView(page, o.id)).status, 'nothing completes while offline').toBe('in_progress');

    await toni.ctx.setOffline(false);
    await expect(banner(t)).toHaveCount(0);
    await expect(retry, 'Retry is enabled before the tap').toBeEnabled();
    const sent = t.waitForResponse((r) => r.request().method() === 'POST' && new URL(r.url()).pathname === `/api/v1/work-orders/${o.id}/closeout`);
    await retry.click({ timeout: 15_000 }); // one tap after the link returns
    expect((await sent).ok(), 'the Retry POST answered 2xx').toBe(true);
    await expect.poll(async () => (await woView(page, o.id)).status, { timeout: 30_000 }).toBe('completed');
    await expect(main(t).getByText(/Completed/).first()).toBeVisible();
    expect(await completions(page, o.id), 'exactly one completion (same client operation id)').toBe(1);
  } finally {
    await toni.ctx.setOffline(false).catch(() => undefined);
    await toni.ctx.close();
  }
});

// ================================================================================================ 2. F135 elsewhere

test('F135: on a page with no form keeping a draft the banner says only "You are offline", and goes when the link returns', async ({ browser }) => {
  test.setTimeout(180_000);
  const toni = await as(browser, TECH);
  try {
    const t = toni.page;
    await t.goto('/work/my');
    await expect(t.getByRole('heading', { level: 1, name: 'My work' })).toBeVisible();
    await toni.ctx.setOffline(true);
    await expect(banner(t)).toBeVisible();
    expect(((await banner(t).textContent()) ?? '').trim()).toMatch(SHORT_BANNER);
    await expect(t.getByText(LONG_BANNER)).toHaveCount(0);
    await toni.ctx.setOffline(false);
    await expect(banner(t)).toHaveCount(0);
  } finally {
    await toni.ctx.setOffline(false).catch(() => undefined);
    await toni.ctx.close();
  }
});

// ================================================================================================ 3. public form privacy

test('MOB-25-AC4 / R-5: the public form keeps nothing after a reload and stores no personal data in the browser', async ({ page, browser }) => {
  test.setTimeout(240_000);
  const sink = new Sink();
  await sink.start();
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  let previous: Record<string, unknown> | null = null;
  let visitor: { ctx: BrowserContext; page: Page } | null = null;
  try {
    previous = await mailToSink(page, sink);
    const token = await enabledLinkViaApi(page, `E2E R7b privacy ${stamp}`, NOTICE);
    visitor = await anonymous(browser);
    const v = visitor.page;
    await v.goto(`/r/${token}`);
    const form = v.locator('form[data-ww-form="wrq-public-form"]');
    await expect(form).toBeVisible();
    const pii = { what: `E2E R7b dryer grinding ${stamp}`, name: `Rory R7b ${stamp}`, email: `rory.${stamp}@example.test`, phone: '+1 555 0177' };
    await form.getByLabel(/^What is wrong\?/).fill(pii.what);
    await form.getByLabel(/^Your name/).fill(pii.name);
    await form.getByLabel(/^Your email/).fill(pii.email);
    await form.getByLabel(/phone/i).fill(pii.phone);
    await v.waitForTimeout(3000); // past any capture debounce
    for (const value of Object.values(pii)) expect(await storageText(v), 'nothing typed is in storage while the page lives').not.toContain(value);

    await reloadLeaving(v);
    const again = v.locator('form[data-ww-form="wrq-public-form"]');
    await expect(again).toBeVisible();
    await expect(again.getByLabel(/^What is wrong\?/)).toHaveValue('');
    await expect(again.getByLabel(/^Your name/)).toHaveValue('');
    await expect(again.getByLabel(/^Your email/)).toHaveValue('');
    await expect(again.getByLabel(/phone/i)).toHaveValue('');
    await expect(v.getByText(DRAFT_RESTORED)).toHaveCount(0);
    const stored = await storageText(v);
    expect(stored).not.toMatch(/ww\.draft\./);
    for (const value of Object.values(pii)) expect(stored).not.toContain(value);
  } finally {
    await visitor?.ctx.close();
    await restoreMail(page, previous);
    await sink.stop();
  }
});

// ================================================================================================ 4. F137 after-close comments once

test('F137: a Closed detail shows each comment added after close once', async ({ page, browser }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const toniId = await userId(page, TECH.name);
  const toni = await as(browser, TECH);
  try {
    const o = await closedOrder(page, toni.page, toniId, `E2E R7b after-close comments ${stamp}`);
    const first = `R7b belt rechecked the next morning ${stamp}`;
    const second = `R7b guard bolt torque confirmed ${stamp}`;
    await commentViaApi(page, o.id, first);
    await commentViaApi(page, o.id, second);
    await page.goto(`/work-orders/${o.id}`);
    await expect(main(page).getByText(first).first()).toBeVisible();
    await expect(main(page).getByText(second).first()).toBeVisible();
    await expect(main(page).getByText(first), 'the first after-close comment once').toHaveCount(1);
    await expect(main(page).getByText(second), 'the second after-close comment once').toHaveCount(1);
  } finally {
    await toni.ctx.close();
  }
});

// ================================================================================================ 5. WOM-52-AC2

test('WOM-52-AC2: with every pack off, work order screens show no pack content', async ({ page }) => {
  test.setTimeout(180_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const packs = await apiJson<{ code: string; organizationState: string; sites?: { effective: boolean }[] }[]>(page, 'GET', '/api/v1/packs/switches');
  expect(packs.status).toBe(200);
  const on = packs.body.filter((p) => p.organizationState === 'on' || (p.sites ?? []).some((s) => s.effective));
  if (on.length > 0) {
    // recorded, never silently skipped: the dev organization has a pack on, so AC2's precondition does not hold here
    test.info().annotations.push({ type: 'not-demonstrable', description: `WOM-52-AC2: packs on in acme: ${on.map((p) => p.code).join(', ')}` });
    console.log(`WOM-52-AC2 not demonstrable on this stack: packs on (${on.map((p) => p.code).join(', ')})`);
    return;
  }
  const PACK_WORDS = /lockout|tagout|\bLOTO\b|food safety|HACCP|\bfleet\b|\bHVAC\b|refrigerant/i;
  await page.goto('/work-orders/new');
  await expect(page.getByRole('heading', { name: 'Add work order', level: 1 })).toBeVisible();
  await expect(main(page).getByText(PACK_WORDS).filter({ hasNotText: /\bE2E\b/ })).toHaveCount(0);
  const list = await apiJson<{ items: { id: string }[] }>(page, 'GET', '/api/v1/work-orders?pageSize=1');
  if (list.body.items.length) {
    await page.goto(`/work-orders/${list.body.items[0].id}`);
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
    await expect(main(page).getByText(PACK_WORDS).filter({ hasNotText: /\bE2E\b/ })).toHaveCount(0);
  }
});

// ================================================================================================ @phone MOB-02-AC2 sweep

test('@phone MOB-02-AC2 / F138: the five S2 screens at 320 px have no sideways scroll and a primary action reachable by thumb', async ({ page, browser }) => {
  test.setTimeout(420_000);
  const sink = new Sink();
  await sink.start();
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  let previous: Record<string, unknown> | null = null;
  const contexts: BrowserContext[] = [];
  try {
    previous = await mailToSink(page, sink);
    const token = await enabledLinkViaApi(page, `E2E R7b phone sweep ${stamp}`, NOTICE);
    const toniId = await userId(page, TECH.name);
    const o = await orderOn(page, `E2E R7b phone sweep ${stamp}`, toniId, { typeCode: 'corrective' });
    await staffRequest(page, `E2E R7b phone queue ${stamp}`);

    const admin = await browser.newContext({ baseURL: test.info().project.use.baseURL, viewport: { width: 320, height: 640 }, hasTouch: true, isMobile: true });
    contexts.push(admin);
    const a = await admin.newPage();
    await signIn(a, 'acme', ADMIN.email, ADMIN.name);

    // scr-wom-list
    await a.goto('/work-orders');
    await expect(a.getByRole('heading', { name: 'Work orders', level: 1 })).toBeVisible();
    await fitsWidth(a, 'scr-wom-list at 320');
    await reachable(main(a).getByRole('link', { name: /Add work order/ }).or(main(a).getByRole('button', { name: /Add work order/ })).first(), 'scr-wom-list Add work order', 320);

    // scr-wrq-queue
    await a.goto('/requests');
    await expect(a.getByRole('heading', { name: 'Requests', level: 1 })).toBeVisible();
    await fitsWidth(a, 'scr-wrq-queue at 320');
    await reachable(main(a).getByRole('link', { name: /^Add request$/ }), 'scr-wrq-queue Add request', 320);

    // scr-wom-my-work and scr-wom-execute (Toni)
    const toni = await as(browser, TECH, 320);
    contexts.push(toni.ctx);
    const t = toni.page;
    await t.goto('/work/my');
    await expect(t.getByRole('heading', { level: 1, name: 'My work' })).toBeVisible();
    await fitsWidth(t, 'scr-wom-my-work at 320');
    const job = main(t).getByRole('link', { name: new RegExp(o.number) }).or(main(t).getByRole('link', { name: new RegExp(o.title) })).first();
    await reachable(job, 'scr-wom-my-work the assigned job', 320);
    await t.goto(`/work/${o.id}`);
    await expect(main(t).getByText(o.title).first()).toBeVisible();
    await fitsWidth(t, 'scr-wom-execute at 320');
    await reachable(main(t).getByRole('button', { name: /^(Start work|Start|Nothing found|Mark complete(d)?)/i }).first(), 'scr-wom-execute primary action', 320);

    // scr-wrq-public-form (a visitor)
    const visitor = await anonymous(browser, 320);
    contexts.push(visitor.ctx);
    const v = visitor.page;
    await v.setViewportSize({ width: 320, height: 640 });
    await v.goto(`/r/${token}`);
    await expect(v.getByRole('heading', { name: 'Report a problem', level: 1 })).toBeVisible();
    await fitsWidth(v, 'scr-wrq-public-form at 320');
    await reachable(v.getByRole('button', { name: /^Send report$/ }), 'scr-wrq-public-form Send report', 320);
  } finally {
    for (const c of contexts) await c.close().catch(() => undefined);
    await restoreMail(page, previous);
    await sink.stop();
  }
});

// ================================================================================================ MOB-02-AC5 the queue at 768 px

test('MOB-02-AC5 / F138: at 768 px the request queue keeps the status and Add request legible', async ({ page }) => {
  test.setTimeout(180_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const r = await staffRequest(page, `E2E R7b tablet queue ${stamp}`);
  await page.setViewportSize({ width: 768, height: 1024 });
  await page.goto('/requests');
  await expect(page.getByRole('heading', { name: 'Requests', level: 1 })).toBeVisible();
  await main(page).getByLabel(/^Search/).fill(r.ref);
  await main(page).getByRole('button', { name: 'Apply filters' }).click();
  const row = main(page).getByRole('row').filter({ hasText: r.ref });
  await expect(row).toBeVisible();
  const status = row.getByRole('cell').last();
  await notTruncated(status, 'the status column', 768);
  await notTruncated(main(page).getByRole('link', { name: /^Add request$/ }), 'the primary action Add request', 768);
  await notTruncated(row.getByText(r.ref).first(), 'the reference', 768);
  await fitsWidth(page, 'scr-wrq-queue at 768', 768);
});
