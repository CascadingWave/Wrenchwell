import { createHmac } from 'node:crypto';
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { BrowserContext, Page, chromium, expect, test } from '@playwright/test';

export function required(name: string): string {
  const v = process.env[name];
  if (!v) throw new Error(`${name} is required for the E2E suite.`);
  return v;
}

export const devPassword = () => readFileSync(required('WW_E2E_PASSWORD_FILE'), 'utf8').trim();

function base32Decode(input: string): Buffer {
  const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
  const clean = input.replace(/[\s=]/g, '').toUpperCase();
  let bits = 0;
  let value = 0;
  const out: number[] = [];
  for (const ch of clean) {
    value = (value << 5) | alphabet.indexOf(ch);
    bits += 5;
    if (bits >= 8) {
      out.push((value >>> (bits - 8)) & 0xff);
      bits -= 8;
    }
  }
  return Buffer.from(out);
}

/** RFC 6238 code for a 30-second step, from the base32 manual key shown at enrolment. */
export function totp(manualKey: string, step = Math.floor(Date.now() / 30000)): string {
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(step));
  const hash = createHmac('sha1', base32Decode(manualKey)).update(counter).digest();
  const offset = hash[hash.length - 1] & 0x0f;
  const bin = ((hash[offset] & 0x7f) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
  return String(bin % 1_000_000).padStart(6, '0');
}

export function stateFile(org: string, email: string): string {
  const dir = required('WW_E2E_STATE_DIR');
  mkdirSync(dir, { recursive: true });
  return join(dir, `totp_${org}_${email.replace(/[^a-z0-9]/gi, '_')}.txt`);
}

/**
 * The server refuses a code from a step it has already accepted (no replay), so a fresh step is needed for each
 * sign-in of the same user. The last used step per key is kept next to the key.
 */
export async function freshCode(page: Page, file: string, key: string): Promise<string> {
  const usedFile = `${file}.step`;
  const last = existsSync(usedFile) ? Number(readFileSync(usedFile, 'utf8')) : -1;
  let step = Math.floor(Date.now() / 30000);
  if (step <= last) {
    const wait = (last + 1) * 30000 - Date.now() + 750;
    console.log(`freshCode: waited ${wait} ms for a fresh TOTP step`); // Run 7 CO-R7-6 B: the sign-in wait is measured, not guessed
    await page.waitForTimeout(wait);
    step = Math.floor(Date.now() / 30000);
  }
  writeFileSync(usedFile, String(step));
  return totp(key, step);
}

/**
 * Run 7 CO-R7-6 B, review fix round 1 item 11 (qa10): fills a fresh code and submits it, never a code from a step that already ended.
 * A code is not made in the last EDGE_MS of its 30 s step (the helper waits for the next step, logged like freshCode's wait); after the
 * fill the step is checked again immediately before the submit click, and when it changed the code is made again; a second miss throws
 * (a stale code is never sent silently). The step file records the step actually sent. Used by signIn; its signature is unchanged.
 */
const EDGE_MS = 2000;
async function fillFreshCode(page: Page, label: string, file: string, key: string, submit: () => Promise<void>): Promise<void> {
  for (let attempt = 1; attempt <= 2; attempt++) {
    const left = 30000 - (Date.now() % 30000);
    if (left < EDGE_MS) {
      console.log(`freshCode: waited ${left + 250} ms for a fresh TOTP step (window edge)`);
      await page.waitForTimeout(left + 250);
    }
    const code = await freshCode(page, file, key);
    const step = Number(readFileSync(`${file}.step`, 'utf8'));
    await page.getByLabel(label).fill(code);
    if (Math.floor(Date.now() / 30000) === step) {
      await submit();
      return;
    }
    console.log(`fillFreshCode: the 30 s step changed between making the code and the submit (attempt ${attempt}); making a new code`);
  }
  throw new Error(`fillFreshCode: the TOTP step changed before the submit twice for ${label}; no stale code was sent.`);
}

/**
 * Run 17 R1 (FX17-2, F1901, RS identity): the stored signed-in state (Playwright storage state) of one org and user, kept in
 * WW_E2E_STATE_DIR beside the authenticator key of the same user (dev databases only; never in the repo or the E2E results;
 * db-reset.ps1 -E2EStateDir clears it; the results scrubber removes any copy). Written after every interactive sign-in.
 */
export function storageFile(org: string, email: string): string {
  const dir = required('WW_E2E_STATE_DIR');
  mkdirSync(dir, { recursive: true });
  return join(dir, `storage_${org}_${email.replace(/[^a-z0-9]/gi, '_')}.json`);
}

/** True when an interactive sign-in with this key would have to wait for the next 30 s step (the server refuses a used step). */
function wouldWaitForStep(file: string): boolean {
  const usedFile = `${file}.step`;
  const last = existsSync(usedFile) ? Number(readFileSync(usedFile, 'utf8')) : -1;
  const now = Date.now();
  return Math.floor(now / 30000) <= last || 30000 - (now % 30000) < EDGE_MS;
}

/**
 * Run 17 R1 (FX17-2): instead of waiting up to 30 s for a fresh step, reuse the user's stored session when it is still valid (the
 * signed-in banner names the user). Nothing in the product changes: the server's replay rule and session limits still apply (a
 * revoked or expired session fails the check and the caller signs in through the screens). Returns true when reused.
 */
async function reuseStoredSession(page: Page, org: string, email: string, name: string): Promise<boolean> {
  const sf = storageFile(org, email);
  if (!existsSync(sf)) return false;
  const state = JSON.parse(readFileSync(sf, 'utf8')) as Awaited<ReturnType<BrowserContext['storageState']>>;
  await page.context().clearCookies();
  await page.context().addCookies(state.cookies);
  await page.goto('/');
  const me = page.getByRole('banner').getByRole('link', { name: `My account: ${name}` });
  await expect(me.or(page.getByLabel('Email'))).toBeVisible();
  if (await me.isVisible()) {
    console.log(`signIn: reused the stored session of ${org}/${name} instead of waiting for a fresh TOTP step`);
    return true;
  }
  await page.context().clearCookies();
  return false;
}

/**
 * Signs in through the UI. The first sign-in enrols the authenticator (the key is kept outside the repo so later runs
 * can produce codes); later sign-ins enter a code. Asserts the signed-in shell shows the user's name.
 */
export async function signIn(page: Page, org: string, email: string, name: string, password = devPassword(),
                             opts: { from?: string; interactive?: boolean } = {}): Promise<void> {
  // FX17-2: a spec that tests the sign-in itself, or a redirect from a protected URL, passes interactive or from and keeps the screens
  if (!opts.from && !opts.interactive && wouldWaitForStep(stateFile(org, email)) && await reuseStoredSession(page, org, email, name)) return;
  if (opts.from) {
    // a protected URL opened signed out: the guard sends the user to sign-in with the target kept (installation default org)
    await page.goto(opts.from);
    await expect(page).toHaveURL(/\/sign-in\?.*return=/);
  } else {
    await page.goto(`/sign-in?org=${org}`);
  }
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password').fill(password);
  await page.getByRole('button', { name: 'Sign in', exact: true }).click(); // exact: an enabled provider adds "Sign in with company account" (C-01)
  const file = stateFile(org, email);
  const enrol = page.getByRole('heading', { name: 'Set up multi-factor sign-in' });
  const code = page.getByRole('heading', { name: 'Enter authenticator code' });
  await expect(enrol.or(code)).toBeVisible();
  if (await enrol.isVisible()) {
    const key = (await page.getByTestId('manual-key').textContent())!.trim();
    writeFileSync(file, key);
    await fillFreshCode(page, 'Verification code', file, key, () => page.getByRole('button', { name: 'Verify code' }).click());
    await expect(page.getByTestId('recovery-codes').locator('li')).toHaveCount(10);
    await page.getByRole('button', { name: 'I have saved them' }).click();
  } else {
    if (!existsSync(file)) throw new Error(`No stored authenticator key for ${email}; reset the dev database (db-reset.ps1).`);
    await fillFreshCode(page, 'Authenticator code', file, readFileSync(file, 'utf8').trim(), () => page.getByRole('button', { name: 'Sign in' }).click());
  }
  if (!opts.from) {
    await expect(page.getByRole('banner').getByRole('link', { name: `My account: ${name}` })).toBeVisible();
    writeFileSync(storageFile(org, email), JSON.stringify(await page.context().storageState())); // FX17-2: kept for a later reuse
  }
}

/** Run 7 CO-R7-6 B: the signed-in session (Playwright storage state) per spec file and user, kept in memory for this run only. */
const sessions = new Map<string, Awaited<ReturnType<BrowserContext['storageState']>>>();

/**
 * Run 7 CO-R7-6 B: signs in once per user per spec file and reuses that session in later tests of the same file (the cookies of the
 * first sign-in are added to the test's own context), so consecutive tests of one user do not wait for a fresh TOTP step (signIn waits up
 * to 30 s for each sign-in of the same user inside one step). The reused session is checked (the banner names the user); when it is no
 * longer valid (signed out, expired) the helper signs in again through the UI. In memory only, never written to disk (session cookies are
 * credentials). A test that exercises the sign-in itself keeps using signIn.
 */
export async function signInOnce(page: Page, org: string, email: string, name: string, password = devPassword()): Promise<void> {
  const key = `${test.info().file}|${org}|${email}`;
  const me = page.getByRole('banner').getByRole('link', { name: `My account: ${name}` });
  const state = sessions.get(key);
  if (state) {
    await page.context().addCookies(state.cookies);
    await page.goto('/');
    await expect(me.or(page.getByLabel('Email'))).toBeVisible();
    if (await me.isVisible()) return;
    await page.context().clearCookies();
    sessions.delete(key);
  }
  await signIn(page, org, email, name, password);
  sessions.set(key, await page.context().storageState());
}

export const operatorKeyFile = (): string => {
  const dir = required('WW_E2E_STATE_DIR');
  mkdirSync(dir, { recursive: true });
  return join(dir, `totp_operator_${required('WW_E2E_OPERATOR_EMAIL').replace(/[^a-z0-9]/gi, '_')}.txt`);
};

/**
 * Operator console sign-in (the same steps and key file as operator-r3's local helper, shared for later specs): the
 * bootstrap operator WW_E2E_OPERATOR_EMAIL with the password in WW_E2E_OPERATOR_PASSWORD_FILE; the first sign-in
 * enrols the authenticator and keeps the key in WW_E2E_STATE_DIR. Ends on the Tenants page.
 */
export async function operatorSignIn(page: Page): Promise<void> {
  await page.goto('/operator/sign-in');
  await expect(page.getByRole('heading', { name: 'Operator sign-in', level: 1 })).toBeVisible();
  await page.getByLabel('Email').fill(required('WW_E2E_OPERATOR_EMAIL'));
  await page.getByLabel('Password').fill(readFileSync(required('WW_E2E_OPERATOR_PASSWORD_FILE'), 'utf8').trim());
  await page.getByRole('button', { name: 'Sign in' }).click();
  const file = operatorKeyFile();
  const enrol = page.getByRole('heading', { name: 'Set up multi-factor sign-in' });
  const code = page.getByRole('heading', { name: 'Enter authenticator code' });
  await expect(enrol.or(code)).toBeVisible();
  if (await enrol.isVisible()) {
    const key = (await page.getByTestId('manual-key').textContent())!.trim();
    writeFileSync(file, key);
    await page.getByLabel('Verification code').fill(await freshCode(page, file, key));
    await page.getByRole('button', { name: 'Verify code' }).click();
    await expect(page.getByTestId('recovery-codes').locator('li')).toHaveCount(10);
    await page.getByRole('button', { name: 'I have saved them' }).click();
  } else {
    // CO-R7-18 row 28 (lead E6): the same clear message signIn gives when the stored key file is missing
    if (!existsSync(file)) throw new Error(`No stored authenticator key for the operator ${required('WW_E2E_OPERATOR_EMAIL')}; reset the dev database (db-reset.ps1).`);
    await page.getByLabel('Authenticator code').fill(await freshCode(page, file, readFileSync(file, 'utf8').trim()));
    await page.getByRole('button', { name: 'Sign in' }).click();
  }
  await expect(page.getByRole('heading', { name: 'Tenants', level: 1 })).toBeVisible();
}

/**
 * Run 17 R1 (FX17-7, F1933): the users table is paged, so a seeded person (Pat Planner, Toni Tech, Sam Supervisor) drops off the first page
 * once other specs have invited people; the name is typed into the page's search first (and Apply pressed when the page has one), then the
 * person's link is matched exactly.
 */
export async function userLink(page: Page, name: string) {
  // Run 18 Gate 4 (F2023, disclosed edit): a search that finds nobody shows the "no results" state INSTEAD of the table, so the list is
  // either the table or that state; and the lookup waits for the list's answer to THIS search before matching, so a later call never
  // reads the previous search's table (the race that failed foundation-r1 PLT-09 in the Run 18 regression)
  const main = page.getByRole('main');
  const table = main.getByRole('table', { name: 'Users' });
  const listShown = table.or(main.locator('ww-empty-state'));
  await expect(listShown).toBeVisible();
  const search = main.getByLabel(/^Search/).first();
  if (await search.count()) {
    await search.fill(name);
    const answered = page.waitForResponse((r) => r.request().method() === 'GET' && /\/users\?/.test(r.url()) && new URL(r.url()).searchParams.get('search') === name);
    const apply = main.getByRole('button', { name: 'Apply', exact: true });
    if (await apply.count()) await apply.first().click();
    else await search.press('Enter');
    await answered;
    await expect(main.getByRole('status').filter({ hasText: /Loading/ })).toHaveCount(0);
    await expect(listShown).toBeVisible();
  }
  return table.getByRole('link', { name, exact: true });
}

/**
 * Run 17 (F1951): with the API's Cache-Control: no-store (H1), Chrome sometimes completes a fetch so that DevTools keeps no body ("Protocol
 * error (Network.getResponseBody): No data found for resource") and reports the request as cancelled (F1950), although the app read the full
 * answer. Measured on the Developer stack: without this, 6 to 8 of 204 bodies missing and 20 to 26 cancels per 4 rounds; with it, 0 and 0.
 * The cure is in the browser of the TEST only: an init script makes every fetch of the page also drain a clone of its answer, so Chrome
 * completes the load normally and DevTools keeps the body. It is added to EVERY browser context of the worker (the runner's page and context
 * fixtures and every browser.newContext()) through the Playwright client's instrumentation listener, the same hook the runner uses for
 * tracing; installed once per worker when this module loads (every spec loads it). The product, its headers and the app are unchanged.
 */
const drainScript = () => {
  const w = window as unknown as { fetch: typeof fetch; __wwFetchDrain?: boolean };
  if (w.__wwFetchDrain) return;
  w.__wwFetchDrain = true;
  const original = w.fetch.bind(window);
  w.fetch = (input: RequestInfo | URL, init?: RequestInit) => {
    const answer = original(input, init);
    answer.then((r) => { try { void r.clone().arrayBuffer().catch(() => undefined); } catch { /* a body already used is left alone */ } }, () => undefined);
    return answer;
  };
};
type Instrumentation = { addListener(l: { runAfterCreateBrowserContext?: (c: BrowserContext) => Promise<void> }): void };
const instrumentation = (chromium as unknown as { _playwright?: { _instrumentation?: Instrumentation } })._playwright?._instrumentation;
if (!instrumentation) throw new Error('F1951: the Playwright client instrumentation is not reachable; the fetch drain cannot be installed');
instrumentation.addListener({ runAfterCreateBrowserContext: async (context) => { await context.addInitScript(drainScript); } });

/**
 * Run 17 (F1950): a request Chrome reports cancelled AFTER a successful answer (an observation artifact of no-store fetches) is not a failed request.
 * Since the API answers with Cache-Control: no-store (Run 17 H1), Chrome's DevTools protocol sometimes reports a fetch that was answered
 * (status below 400) and read to the end by the app as requestfailed net::ERR_ABORTED; the server logged 200 and the screen shows the data.
 * The set holds every request of the page that received such an answer; a failed-request watcher skips them. Still counted as failures:
 * a request that failed with NO answer (network error, cancel before any answer) and every answer of 400 or more. One set per page, created
 * on the first call, so call it when the watcher is set up (before the page navigates).
 */
const answeredByPage = new WeakMap<Page, WeakSet<object>>();
export function answeredOk(page: Page): WeakSet<object> {
  let set = answeredByPage.get(page);
  if (!set) {
    const made = new WeakSet<object>();
    // F1951 (review of F1950): GETs only; a watcher also requires the errorText net::ERR_ABORTED before it skips one
    page.on('response', (r) => { if (r.status() < 400 && r.request().method() === 'GET') made.add(r.request()); });
    answeredByPage.set(page, made);
    set = made;
  }
  return set;
}
