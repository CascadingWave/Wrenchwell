// Run 8 WIRING ROUND W1 (QA Engineer, tests first, RED): the live harness for the w1-*.spec.ts files.
//
// Owner's ruling (K8-87): wiring is proved ONLY by a live check or an end-to-end test through the REAL screens. These
// helpers therefore drive the REAL mobile screens (sign-in, MFA, PIN set-up, notes, closeout, settings) on the web export
// (8082, /api proxied to the Run 8 API 5422) and use the REAL web app (4430) only for what the phone cannot do: the
// one-time authenticator enrolment (frontend/e2e convention: support.ts totp + stateFile, support-r6b invited()) and the
// administrator's out-of-band set-up and assertions (API-truth through the admin's own cookie session + XSRF).
//
// Secrets: the dev password comes from WW_MOBILE_E2E_PASSWORD (or the file WW_E2E_PASSWORD_FILE); the authenticator keys
// live in WW_E2E_STATE_DIR (outside the repo). Nothing here prints either.
import { createHmac, randomUUID } from 'node:crypto';
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { type Browser, type BrowserContext, type Page, expect, test } from '@playwright/test';

export const WebBase = process.env['WW_WEB_BASE_URL'] ?? 'http://127.0.0.1:4430';
export const Org = process.env['WW_MOBILE_E2E_ORG'] ?? 'acme';
export const TechEmail = process.env['WW_MOBILE_E2E_EMAIL'] ?? 'ops@x.test';
export const AdminEmail = process.env['WW_MOBILE_E2E_ADMIN_EMAIL'] ?? 'admin@acme.test';
/** The app PIN the harness chooses on scr-mob-pin-setup (synthetic, test-only). */
export const AppPin = '246813';

export function devPassword(): string {
  const direct = process.env['WW_MOBILE_E2E_PASSWORD'];
  if (direct) return direct;
  const file = process.env['WW_E2E_PASSWORD_FILE'];
  test.skip(!file, 'WW_MOBILE_E2E_PASSWORD (or WW_E2E_PASSWORD_FILE) is not set');
  return readFileSync(file as string, 'utf8').trim();
}

function stateDir(): string {
  const dir = process.env['WW_E2E_STATE_DIR'];
  test.skip(!dir, 'WW_E2E_STATE_DIR is not set (the authenticator keys live there, outside the repo)');
  mkdirSync(dir as string, { recursive: true });
  return dir as string;
}

/** Same file naming as frontend/e2e/support.ts stateFile, so the two suites share one key per user. */
export function stateFile(email: string): string {
  return join(stateDir(), `totp_${Org}_${email.replace(/[^a-z0-9]/gi, '_')}.txt`);
}

function base32Decode(input: string): Buffer {
  const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
  let bits = 0;
  let value = 0;
  const out: number[] = [];
  for (const ch of input.replace(/[\s=]/g, '').toUpperCase()) {
    value = (value << 5) | alphabet.indexOf(ch);
    bits += 5;
    if (bits >= 8) { out.push((value >>> (bits - 8)) & 0xff); bits -= 8; }
  }
  return Buffer.from(out);
}

/** RFC 6238 (copy of frontend/e2e/support.ts totp; this folder owns its own runner and node_modules). */
export function totp(manualKey: string, step = Math.floor(Date.now() / 30000)): string {
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(step));
  const hash = createHmac('sha1', base32Decode(manualKey)).update(counter).digest();
  const offset = hash[hash.length - 1] & 0x0f;
  const bin = ((hash[offset] & 0x7f) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
  return String(bin % 1_000_000).padStart(6, '0');
}

/** A code from a step the server has not yet accepted for this key (no replay), never within 2 s of the step edge. */
export async function freshCodeAsync(page: Page, email: string): Promise<string> {
  const file = stateFile(email);
  if (!existsSync(file)) throw new Error(`No stored authenticator key for ${email}; enrol it first (ensureEnrolledAsync).`);
  const key = readFileSync(file, 'utf8').trim();
  const usedFile = `${file}.step`;
  const last = existsSync(usedFile) ? Number(readFileSync(usedFile, 'utf8')) : -1;
  let step = Math.floor(Date.now() / 30000);
  const left = 30000 - (Date.now() % 30000);
  if (step <= last || left < 2000) {
    const target = Math.max(last + 1, step + (left < 2000 ? 1 : 0));
    await page.waitForTimeout(Math.max(0, target * 30000 - Date.now() + 750));
    step = Math.floor(Date.now() / 30000);
  }
  writeFileSync(usedFile, String(step));
  return totp(key, step);
}

// ------------------------------------------------------------------------------------------------ web (4430): enrolment + admin

/**
 * Signs in on the REAL web app; on the first sign-in enrols the authenticator (key kept in the state dir) - the
 * frontend/e2e support.signIn convention. Returns the signed-in web context (cookie session).
 */
export async function webSignInAsync(browser: Browser, email: string, password = devPassword()): Promise<{ ctx: BrowserContext; page: Page }> {
  const ctx = await browser.newContext({ baseURL: WebBase, viewport: { width: 1280, height: 900 }, isMobile: false, hasTouch: false });
  const page = await ctx.newPage();
  await page.goto(`/sign-in?org=${Org}`);
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password').fill(password);
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  const enrol = page.getByRole('heading', { name: 'Set up multi-factor sign-in' });
  const code = page.getByRole('heading', { name: 'Enter authenticator code' });
  // W4b (K8-95): 20 s, not the 5 s default - the cold web app just after a stack restart missed 5 s once (harness only)
  await expect(enrol.or(code)).toBeVisible({ timeout: 20_000 });
  if (await enrol.isVisible()) {
    const key = (await page.getByTestId('manual-key').textContent())!.trim();
    writeFileSync(stateFile(email), key);
    await page.getByLabel('Verification code').fill(await freshCodeAsync(page, email));
    await page.getByRole('button', { name: 'Verify code' }).click();
    await expect(page.getByTestId('recovery-codes').locator('li')).toHaveCount(10);
    await page.getByRole('button', { name: 'I have saved them' }).click();
  } else {
    await page.getByLabel('Authenticator code').fill(await freshCodeAsync(page, email));
    await page.getByRole('button', { name: 'Sign in' }).click();
  }
  await expect(page).not.toHaveURL(/\/sign-in/, { timeout: 20_000 });
  return { ctx, page };
}

/** Enrols the user's authenticator once (through the real web flow) when the state dir holds no key yet. */
export async function ensureEnrolledAsync(browser: Browser, email: string): Promise<void> {
  if (existsSync(stateFile(email))) return;
  const { ctx } = await webSignInAsync(browser, email);
  await ctx.close();
}

export type Api = <T = unknown>(method: 'GET' | 'POST' | 'PUT' | 'DELETE', url: string, data?: unknown, headers?: Record<string, string>) => Promise<{ status: number; body: T }>;

/** An API caller riding a signed-in web context (cookie + XSRF), the frontend/e2e apiJson convention. */
export function apiOf(page: Page): Api {
  return async <T,>(method: string, url: string, data?: unknown, headers: Record<string, string> = {}) => {
    const xsrf = (await page.context().cookies()).find(c => c.name === 'XSRF-TOKEN')?.value ?? '';
    const res = await page.request.fetch(url, { method, data, headers: method === 'GET' ? headers : { 'X-XSRF-TOKEN': xsrf, ...headers } });
    const text = await res.text();
    let body: unknown = null;
    try { body = text ? JSON.parse(text) : null; } catch { body = text; }
    return { status: res.status(), body: body as T };
  };
}

export function items<T>(body: unknown): T[] {
  return (Array.isArray(body) ? body : ((body as { items?: T[] } | null)?.items ?? [])) as T[];
}

export async function adminAsync(browser: Browser): Promise<{ ctx: BrowserContext; api: Api }> {
  const { ctx, page } = await webSignInAsync(browser, AdminEmail);
  return { ctx, api: apiOf(page) };
}

export async function userIdAsync(api: Api, email: string): Promise<string> {
  const users = await api<unknown>('GET', '/api/v1/users?pageSize=500');
  const u = items<{ id: string; email: string }>(users.body).find(x => x.email?.toLowerCase() === email.toLowerCase());
  expect(u, `user ${email}`).toBeTruthy();
  return u!.id;
}

/**
 * A synthetic person of a baseline role, invited through the admin API. With `setUp` the invitation is accepted on the
 * real web wizard (password + authenticator enrolment, key kept in the state dir - support-r6b invited() pattern); without
 * it the account is left for the user to finish (enrolment pending).
 */
export async function invitePersonAsync(browser: Browser, api: Api, roleName: string, tag: string, setUp: boolean): Promise<{ email: string; name: string; password: string; acceptPath: string }> {
  const roles = await api<unknown>('GET', '/api/v1/roles');
  const role = items<{ id: string; name: string }>(roles.body).find(r => r.name === roleName);
  expect(role, `the baseline role ${roleName}`).toBeTruthy();
  const stamp = `${Date.now().toString(36)}${Math.floor(Math.random() * 1e4)}`;
  const email = `e2e.w1.${tag}.${stamp}@acme.test`;
  const name = `W1 ${tag} ${stamp}`;
  const password = `E2e-${stamp}-W1-Ok!`;
  const invite = await api<{ acceptPath: string }>('POST', '/api/v1/users',
    { fullName: name, email, employeeNumber: null, roleId: role!.id, allSites: true, siteIds: [], reason: `E2E W1 ${tag}`, primarySiteId: null });
  expect(invite.status, JSON.stringify(invite.body)).toBe(201);
  if (setUp) {
    const guest = await browser.newContext({ baseURL: WebBase, viewport: { width: 1280, height: 900 }, isMobile: false, hasTouch: false });
    const g = await guest.newPage();
    await g.goto(invite.body.acceptPath);
    await expect(g.getByRole('heading', { name: 'Set up your account', level: 1 })).toBeVisible();
    await g.getByLabel(/^Full name/).fill(name);
    await g.getByLabel(/^New password/).fill(password);
    await g.getByLabel(/^Confirm new password/).fill(password);
    await g.locator('.wz-frame, .ww-formfoot').getByRole('button', { name: 'Next', exact: true }).first().click();
    const key = (await g.getByTestId('manual-key').textContent())!.trim();
    writeFileSync(stateFile(email), key);
    await g.getByLabel('Verification code').fill(await freshCodeAsync(g, email));
    await g.getByRole('button', { name: 'Verify code' }).click();
    await expect(g.getByTestId('recovery-codes').locator('li')).toHaveCount(10);
    await guest.close();
  }
  return { email, name, password, acceptPath: invite.body.acceptPath };
}

export type Order = { id: string; number: string; title: string };

/** An Approved order (routine type, no asset) assigned to `userIds`, made by the administrator. */
export async function assignedOrderAsync(api: Api, userIds: string[], title: string): Promise<Order> {
  const lk = await api<{ types: { valueId: string; code: string }[]; priorities: { valueId: string; code: string }[]; locations: { id: string }[] }>('GET', '/api/v1/work-orders/lookups');
  expect(lk.status, JSON.stringify(lk.body)).toBe(200);
  const type = lk.body.types.find(x => x.code === 'routine_pm') ?? lk.body.types[0];
  const priority = lk.body.priorities.find(p => p.code === 'routine') ?? lk.body.priorities[0];
  const made = await api<{ id: string; number: string; rowVersion: number }>('POST', '/api/v1/work-orders',
    { title, description: 'W1 wiring e2e (synthetic)', typeId: type.valueId, priorityId: priority.valueId, locationId: lk.body.locations[0].id });
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  const approved = await api('POST', `/api/v1/work-orders/${made.body.id}/transitions`, { transition: 'approve', rowVersion: made.body.rowVersion });
  expect(approved.status, JSON.stringify(approved.body)).toBe(200);
  const assigned = await api('POST', `/api/v1/work-orders/${made.body.id}/assignments`, { userIds, teamId: null, acknowledgeWarnings: true, reason: 'E2E W1 set-up' });
  expect(assigned.status, JSON.stringify(assigned.body)).toBe(200);
  return { id: made.body.id, number: made.body.number, title };
}

/** The supervisor (admin) completes the order through the closeout API and closes it - the order is now SEALED. */
export async function supervisorClosesAsync(api: Api, id: string): Promise<void> {
  const before = await api<{ status: string; rowVersion: number }>('GET', `/api/v1/work-orders/${id}`);
  if (before.body.status !== 'in_progress') {
    // the server refuses a completion on an order not started (409 wo_invalid_transition): the supervisor starts it first
    const started = await api('POST', `/api/v1/work-orders/${id}/transitions`, { transition: 'start', rowVersion: before.body.rowVersion, gateReason: null });
    expect(started.status, `supervisor start: ${JSON.stringify(started.body)}`).toBe(200);
  }
  const cv = await api<{ level?: string; signatureRequired?: boolean; failureRequired?: boolean }>('GET', `/api/v1/work-orders/${id}/closeout`);
  expect(cv.status, JSON.stringify(cv.body)).toBe(200);
  const done = await api('POST', `/api/v1/work-orders/${id}/closeout`, {
    finding: 'nothing_found', whatWasDone: !cv.body.level || cv.body.level === 'routine' ? null : 'Work done as planned', completionNote: null,
    assetFailures: [], selfCertReason: null, signature: cv.body.signatureRequired === false ? null : { meaning: 'Completed' }, occurredAt: null, lateReason: null,
  }, { 'X-Client-Operation-Id': randomUUID() });
  expect(done.status, `supervisor complete: ${JSON.stringify(done.body)}`).toBeLessThan(300);
  const v = await api<{ status: string; rowVersion: number }>('GET', `/api/v1/work-orders/${id}`);
  if (v.body.status !== 'closed') {
    const closed = await api('POST', `/api/v1/work-orders/${id}/close`, { rowVersion: v.body.rowVersion });
    expect(closed.status, `supervisor close: ${JSON.stringify(closed.body)}`).toBe(200);
  }
  expect((await api<{ status: string }>('GET', `/api/v1/work-orders/${id}`)).body.status).toBe('closed');
}

// ------------------------------------------------------------------------------------------------ the phone (8082): real screens

/**
 * Reaches the REAL scr-mob-signin form WITHOUT reloading a running app. HARNESS FIX, W5 close-out QA (K8-104 OPEN): this
 * helper used to page.goto('/sign-in') whenever the address was not yet /sign-in - on the web target that reload drops
 * the memory-only keystore (a NEW install, a signed-out app), so a spec could never observe what an in-app tap really
 * leads to (e.g. Switch user on a workstation). Now: the app is loaded by URL ONLY when nothing is loaded yet (a fresh
 * page, about:blank = the first launch); a running app is driven in-app - the sign-in form if it is already showing,
 * else a visible "Sign in with email" (scr-mob-workstation) is tapped - and the form is awaited. Never a reload.
 */
export async function openMobileSignInAsync(page: Page): Promise<void> {
  if (!/^https?:/.test(page.url())) { await page.goto('/sign-in'); return; } // first launch of the app in this context
  const form = page.getByTestId('ww-sign-in').filter({ visible: true });
  if (await form.count() > 0) return;
  const email = page.getByRole('button', { name: 'Sign in with email', exact: true }).filter({ visible: true });
  if (await email.count() > 0) await email.first().click();
  await expect(form.first(), `in-app: the sign-in form shows (never a reload - the web keystore is memory-only); at ${page.url()}`)
    .toBeVisible({ timeout: 20_000 });
}

/** Fills the REAL scr-mob-signin form (testIDs ww-org / ww-email / ww-password / ww-sign-in) and submits it. */
export async function submitMobileSignInAsync(page: Page, email: string, password = devPassword()): Promise<void> {
  await openMobileSignInAsync(page);
  // the web stack keeps earlier screens mounted (hidden): fill only the visible form
  await page.getByTestId('ww-org').filter({ visible: true }).first().fill(Org);
  await page.getByTestId('ww-email').filter({ visible: true }).first().fill(email);
  await page.getByTestId('ww-password').filter({ visible: true }).first().fill(password);
  await page.getByTestId('ww-sign-in').filter({ visible: true }).first().click();
}

/**
 * Signs in on the phone's REAL screens: sign-in -> scr-mob-mfa (ww-mfa-code / ww-mfa-submit, fresh TOTP from the state
 * dir) -> scr-mob-pin-setup on a fresh install (ww-pin-setup-pin / ww-pin-setup-save) or scr-mob-unlock (ww-unlock-pin).
 * Ends on /my-day.
 */
export async function mobileSignInAsync(page: Page, email: string, password = devPassword()): Promise<void> {
  await submitMobileSignInAsync(page, email, password);
  await completeMobileSignInAsync(page, email);
}

export async function completeMobileSignInAsync(page: Page, email: string): Promise<void> {
  const mfa = page.getByTestId('ww-mfa-code').filter({ visible: true }).first();
  await expect(mfa, 'the MFA screen follows the password step').toBeVisible({ timeout: 20_000 });
  await mfa.fill(await freshCodeAsync(page, email));
  await page.getByTestId('ww-mfa-submit').filter({ visible: true }).first().click();
  const pinSetup = page.getByTestId('ww-pin-setup-pin').filter({ visible: true }).first();
  const unlock = page.getByTestId('ww-unlock-pin').filter({ visible: true }).first();
  await expect(pinSetup.or(unlock).or(page.getByText(/My day/i).first())).toBeVisible({ timeout: 20_000 });
  if (await pinSetup.isVisible()) {
    await pinSetup.fill(AppPin);
    await page.getByTestId('ww-pin-setup-save').filter({ visible: true }).first().click();
  } else if (await unlock.isVisible()) {
    await unlock.fill(AppPin);
    await page.getByRole('button', { name: 'Unlock' }).click();
  }
  await expect(page).toHaveURL(/\/my-day/, { timeout: 20_000 });
}

/** Opens a route by URL inside the SPA without a full reload (expo-router listens to history), so offline state survives. */
export async function softNavigateAsync(page: Page, path: string): Promise<void> {
  await page.evaluate(p => {
    window.history.pushState({}, '', p);
    window.dispatchEvent(new PopStateEvent('popstate', { state: {} }));
  }, path);
  await page.waitForURL(u => u.pathname === path.split('?')[0], { timeout: 10_000 });
}

/**
 * The web export loads a route's code on first visit, so a route never opened ONLINE renders blank offline (observed
 * live at W1; a web-target-only effect - a native bundle holds every screen). Visits each route online in-app, then
 * returns to `back`, so the later offline in-app navigation exercises the screens rather than the chunk loader.
 */
export async function warmRoutesAsync(page: Page, routes: string[], back: string): Promise<void> {
  for (const r of routes) {
    await softNavigateAsync(page, r);
    await page.waitForLoadState('networkidle').catch(() => undefined);
  }
  await softNavigateAsync(page, back);
}

/**
 * The web target's keystore is MEMORY ONLY (auth/session.ts secretGet on web), so every fresh page load is a NEW install
 * id and a signed-out app. The server caps a person's active personal installs (MobileAuth UpsertDeviceAsync
 * device_cap -> generic "failed" at MFA verify), so earlier runs' web installs of the harness users are revoked before a
 * test signs in. Only platform 'web' installs of the named users are touched (synthetic harness devices).
 */
export async function revokeWebInstallsAsync(api: Api, userIds: string[]): Promise<void> {
  const list = await api<unknown>('GET', '/api/v1/devices?status=active&pageSize=200');
  expect(list.status, JSON.stringify(list.body)).toBe(200);
  for (const d of items<{ id: string; userId: string; platform: string | null; status: string }>(list.body)) {
    if (!userIds.includes(d.userId) || d.platform !== 'web' || d.status !== 'active') continue;
    const r = await api('POST', `/api/v1/devices/${d.id}/revoke`, { reason: 'E2E W1 harness: retire an earlier test install' });
    expect(r.status, JSON.stringify(r.body)).toBeLessThan(300);
  }
}
