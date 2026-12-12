import { Browser, BrowserContext, Locator, Page, expect, test } from '@playwright/test';
import { Sink, apiJson } from './support-r2a';

// Run 3 R3a E2E support (QA): request set-up through the API (a staff request at the seeded North Plant site, by name), the
// reference lookup over every queue tab, waiting for a NEW message in the SMTP sink (the R2a waitFor returns the first match
// ever delivered), and the anonymous public form. Used by run3-r3a.spec.ts.
// API shapes are the R3a contract's; QA assumptions are listed in backend Run3/TriageQa.cs (A1-A10).

export const REF = /[2-9A-HJKMNP-TV-Z]{4}-[2-9A-HJKMNP-TV-Z]{4}/;
export const CONFIRM_LINK = /\/r\/confirm#t=([A-Za-z0-9_-]+)/;
export const STATUS_LINK = /\/r\/status\?c=([A-Za-z0-9-]+)#t=([A-Za-z0-9_-]+)/;

export type RequestItem = { id: string; referenceCode: string; status: string };

/** A request by reference code on any queue tab (the admin sees every tab). */
export async function requestByRef(page: Page, ref: string): Promise<RequestItem | undefined> {
  for (const tab of ['needs_triage', 'held', 'needs_information', 'closed', 'spam']) {
    const res = await apiJson<{ items: RequestItem[] }>(page, 'GET', `/api/v1/requests?tab=${tab}&q=${encodeURIComponent(ref)}&pageSize=200`);
    if (res.status !== 200) continue;
    const hit = res.body.items.find((i) => i.referenceCode === ref);
    if (hit) return hit;
  }
  return undefined;
}

export async function requestView(page: Page, id: string): Promise<Record<string, unknown>> {
  const res = await apiJson<Record<string, unknown>>(page, 'GET', `/api/v1/requests/${id}`);
  expect(res.status, JSON.stringify(res.body)).toBe(200);
  return res.body;
}

/** A staff request (signed-in admin) at a location of the seeded North Plant site; returns id and reference. */
export async function staffRequest(page: Page, description: string, safetyConcern = false): Promise<{ id: string; ref: string }> {
  const lk = await apiJson<{ sites: { id: string; name: string }[]; locations: { id: string; siteId: string; label: string }[] }>(page, 'GET', '/api/v1/requests/lookups');
  expect(lk.status).toBe(200);
  const site = lk.body.sites.find((s) => s.name === 'North Plant');
  expect(site, 'the seeded site North Plant is offered').toBeTruthy();
  const location = lk.body.locations.find((l) => l.siteId === site!.id);
  expect(location, 'a location of North Plant').toBeTruthy();
  const made = await apiJson<{ id: string; referenceCode: string }>(page, 'POST', '/api/v1/requests', {
    siteId: site!.id, locationId: location!.id, description, suggestedUrgency: 'normal', safetyConcern,
  });
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  return { id: made.body.id, ref: made.body.referenceCode };
}

/** Waits for a message delivered AFTER index <from> that matches; returns the match. */
export async function waitForNew(sink: Sink, re: RegExp, page: Page, from: number, timeoutMs = 150_000, to?: string): Promise<RegExpMatchArray> {
  const until = Date.now() + timeoutMs;
  while (Date.now() < until) {
    // R3 close (disclosed test edit): only mail to this test's address counts - the Worker may deliver an older request's
    // queued mail (outbox retry) while this test waits
    for (const m of sink.messages.slice(from).filter((x) => !to || x.toLowerCase().includes(to.toLowerCase()))) {
      const hit = m.match(re);
      if (hit) return hit;
    }
    await page.waitForTimeout(2000);
  }
  throw new Error(`no new delivered message matched ${re} within ${timeoutMs / 1000} s (is the Worker running the contact mail job?)`);
}

export async function anonymous(browser: Browser, width?: number): Promise<{ ctx: BrowserContext; page: Page }> {
  const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL, ...(width ? { viewport: { width, height: 720 } } : {}) });
  return { ctx, page: await ctx.newPage() };
}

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

/**
 * The visitor reports through the public form (the R2a markup), confirms through the emailed link and reads the emailed status
 * link. Returns the reference, the status path (/r/status?c=..#t=..) and the sink index after the status mail.
 */
export async function reportAndConfirm(v: Page, adminPage: Page, sink: Sink, token: string, what: string, email: string): Promise<{ ref: string; statusPath: string }> {
  const from = sink.messages.length;
  await v.goto(`/r/${token}`);
  const form = v.locator('form[data-ww-form="wrq-public-form"]');
  await expect(form).toBeVisible();
  await form.getByLabel(/^What is wrong\?/).fill(what);
  await chooseLocation(form.getByLabel(/^(Where is it\?|Location)/));
  await form.getByRole('radio', { name: 'Soon' }).check();
  await form.getByLabel(/^Your name/).fill('Rory Reporter');
  await form.getByLabel(/^Your email/).fill(email);
  await v.waitForTimeout(4500); // intake.min_fill_seconds
  await v.getByRole('button', { name: /^Send report$/ }).click();
  await expect(v).toHaveURL(new RegExp(`/r/${token}/sent`));
  const ref = (await v.getByRole('main').innerText()).match(REF)![0];
  const confirm = await waitForNew(sink, new RegExp(`/r/confirm#t=([A-Za-z0-9_-]+)`), adminPage, from, 150_000, email);
  await v.goto(`/r/confirm#t=${confirm[1]}`);
  await expect(v.getByText(new RegExp(ref)).first()).toBeVisible();
  const status = await waitForNew(sink, new RegExp(`/r/status\\?c=(${ref.replace('-', '-?')})#t=([A-Za-z0-9_-]+)`), adminPage, from, 150_000, email);
  return { ref, statusPath: `/r/status?c=${status[1]}#t=${status[2]}` };
}

/** The status label shown on a request detail page (the header badge), read loosely. */
export function statusText(page: Page, label: RegExp): Locator {
  return page.getByRole('main').getByText(label).first();
}

/** Opens an action dialog by its button name and returns the dialog. */
export async function openAction(page: Page, name: RegExp): Promise<Locator> {
  await page.getByRole('main').getByRole('button', { name }).first().click();
  const dialog = page.getByRole('dialog');
  await expect(dialog).toBeVisible();
  return dialog;
}

/** The first real option (non-empty value) of a select. */
export async function firstOption(select: Locator): Promise<void> {
  // Run 13b (carried E2E fix, disclosed): the options load asynchronously when the dialog opens; wait for the first real one before reading
  // Run 15 K FX15-15: the read and the select are retried as ONE step (the list can re-render between them, leaving the read value stale);
  // no sleeps; with no real option at all it fails after the timeout on "options are offered".
  await expect(async () => {
    const values = await select.locator('option').evaluateAll((os) => os.map((o) => (o as HTMLOptionElement).value).filter((v) => v));
    expect(values.length, 'options are offered').toBeGreaterThan(0);
    await select.selectOption(values[0], { timeout: 2_000 });
    expect(await select.inputValue(), 'a real option is selected').toBe(values[0]);
  }).toPass({ timeout: 10_000 });
  expect(await select.inputValue(), 'a real option is selected').not.toBe('');
}
