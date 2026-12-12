// Run 8 K8-130 / K8-134 (QA Engineer rules; Developer evidence round): MOB-21-AC3 LIVE on the REAL screens of the web export.
// Ruling (Owner, K8-130): the server signs the offline grant (ES256); the device verifies it and REFUSES a tampered grant,
// including iat and exp edited together.
//   G-1 (a) online sign-in pins the key from GET /api/v1/mobile/config; offline, the PIN unlocks on the GENUINE grant;
//       (b) the stored grant's iat AND exp are moved +2 days together (signature kept), the app idles into the lock, and
//       the PIN is REFUSED with the expired wording; (c) the config answer carries grantKey (EC P-256 ES256, kid, x, y)
//       with NO private member 'd', and the pinned key is that key.
//   G-2 the same, but iat AND exp moved -1 day together: the K8-117 device bound (span, issue time ahead of server time)
//       would let this grant through, so only the SIGNATURE check can refuse it - this isolates the K8-130 verifier.
// HARNESS DISCLOSURES (no product code is changed by this spec):
//   1. The web keystore is memory only (auth/session.ts `webSecrets`, a module-private Map; never localStorage). An init
//      script records WHICH Map instance receives the 'ww.auth.*' keys (Map.prototype.set wrapped, behaviour unchanged), so
//      page.evaluate can read and edit the stored 'ww.auth.offline_grant' in place - no reload (a reload is a new install).
//   2. The grant is consulted only when the app holds no bearer (appLock unlockWithPinAsync: !hasAccess()). On a phone that
//      is a cold start (the access token is memory only); the web target cannot restart without losing its keystore, so the
//      harness answers ONE refresh with 401 (standing in for the server refusing it, after one API call is answered 401):
//      the app drops its bearer exactly as on a refused refresh, keeps the grant and the PIN, and its own entry ('/')
//      routes to /unlock. Then the browser goes offline (context.setOffline) for the rest of the test.
//   3. DISCLOSED HARNESS FIX, K8-134 (diagnosed live, dev_scratch/k8127/k8130-debug1.log): run 1 stayed on '/' with a BLANK
//      body because the web export loads each route's code on first visit and the entry route ('/') and /unlock had never
//      been opened online in this page - offline the chunk load failed (AsyncRequireError, index-*.js
//      ERR_INTERNET_DISCONNECTED). The keystore held the grant, the pinned key and the PIN state, so the product entry was
//      never reached. A web-target-only effect (support-w1 warmRoutesAsync note; a native bundle holds every screen). The
//      harness now opens /unlock and then '/' ONLINE before dropping the bearer ('/' signed in redirects to /my-day, which
//      proves the entry route ran). No assertion is changed or removed.
import { expect, test, type Page } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, softNavigateAsync, submitMobileSignInAsync, freshCodeAsync } from './support-w1';
import { expectMyDayAsync, vis } from './support-w2';
import { setUpAsync } from './support-w6e1';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

const Pin = '482915';
const Expired = 'Your offline period has ended. Sign in online to continue. Your saved entries are safe and will send after you sign in.';

async function captureKeystoreAsync(page: Page): Promise<void> {
  await page.addInitScript(() => {
    const original = Map.prototype.set;
    Map.prototype.set = function (this: Map<unknown, unknown>, k: unknown, v: unknown) {
      if (typeof k === 'string' && k.startsWith('ww.auth.')) (window as unknown as { __wwKeystore?: Map<string, string> }).__wwKeystore = this as Map<string, string>;
      return original.call(this, k, v);
    } as typeof Map.prototype.set;
  });
}

async function keystoreGetAsync(page: Page, key: string): Promise<string | null> {
  return page.evaluate(k => (window as unknown as { __wwKeystore?: Map<string, string> }).__wwKeystore?.get(k) ?? null, key);
}

/** Moves the stored grant's iat and exp together by `deltaSec`, keeping the server's signature; returns the old and new pair. */
async function shiftGrantAsync(page: Page, deltaSec: number): Promise<{ before: [number, number]; after: [number, number] }> {
  return page.evaluate(d => {
    const ks = (window as unknown as { __wwKeystore?: Map<string, string> }).__wwKeystore;
    const grant = ks?.get('ww.auth.offline_grant');
    if (!ks || !grant) throw new Error('no offline grant in the web keystore');
    const [seg, sig] = grant.split('.');
    const b64 = seg.replace(/-/g, '+').replace(/_/g, '/') + '='.repeat((4 - (seg.length % 4)) % 4);
    const p = JSON.parse(atob(b64)) as { iat: number; exp: number };
    const before: [number, number] = [p.iat, p.exp];
    p.iat += d; p.exp += d;
    const edited = btoa(JSON.stringify(p)).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
    ks.set('ww.auth.offline_grant', `${edited}.${sig}`);
    return { before, after: [p.iat, p.exp] };
  }, deltaSec);
}

async function unlockAsync(page: Page): Promise<void> {
  const field = vis(page.getByTestId('ww-unlock-pin'));
  await expect(field, 'the PIN field on the lock screen').toBeVisible({ timeout: 20_000 });
  await field.fill(Pin);
  await vis(page.getByRole('button', { name: 'Unlock', exact: true })).click();
}

/** Signs in online on the real screens (password, MFA, PIN set-up); returns the GET /mobile/config body the app received. */
async function signInCapturingConfigAsync(page: Page): Promise<Record<string, unknown>> {
  const config = page.waitForResponse(r => new URL(r.url()).pathname === '/api/v1/mobile/config' && r.request().method() === 'GET', { timeout: 60_000 });
  await submitMobileSignInAsync(page, TechEmail);
  const mfa = vis(page.getByTestId('ww-mfa-code'));
  await expect(mfa, 'the MFA step').toBeVisible({ timeout: 20_000 });
  await mfa.fill(await freshCodeAsync(page, TechEmail));
  await vis(page.getByTestId('ww-mfa-submit')).click();
  const setup = vis(page.getByTestId('ww-pin-setup-pin'));
  await expect(setup, 'first run: the PIN set-up').toBeVisible({ timeout: 20_000 });
  await setup.fill(Pin);
  await vis(page.getByTestId('ww-pin-setup-save')).click();
  await expectMyDayAsync(page);
  const res = await config;
  expect(res.status(), 'GET /api/v1/mobile/config answered').toBe(200);
  return await res.json() as Record<string, unknown>;
}

/** Disclosure 2: the app loses its in-memory bearer (one 401, then a refused refresh), the browser goes offline, and the app's own entry routes to /unlock. */
async function offlineWithoutBearerAsync(page: Page): Promise<void> {
  // disclosure 3: load the entry and lock routes' code online (web export lazy chunks)
  await softNavigateAsync(page, '/unlock');
  await page.waitForLoadState('networkidle').catch(() => undefined);
  await page.evaluate(() => { window.history.pushState({}, '', '/'); window.dispatchEvent(new PopStateEvent('popstate', { state: {} })); });
  await page.waitForURL(u => u.pathname === '/my-day', { timeout: 20_000 });
  await page.waitForLoadState('networkidle').catch(() => undefined);
  let refreshes = 0;
  let armed = true;
  await page.route('**/api/v1/mobile/auth/refresh', async r => {
    refreshes += 1;
    await r.fulfill({ status: 401, contentType: 'application/problem+json', body: JSON.stringify({ status: 401, title: 'Unauthorized' }) });
  });
  await page.route(u => u.pathname.startsWith('/api/v1/') && !u.pathname.startsWith('/api/v1/mobile/auth/'), async r => {
    if (armed) { armed = false; await r.fulfill({ status: 401, contentType: 'application/problem+json', body: JSON.stringify({ status: 401, title: 'Unauthorized' }) }); }
    else await r.continue();
  });
  await softNavigateAsync(page, '/settings');
  await expect.poll(() => refreshes, { timeout: 30_000, message: 'one refresh was asked for and refused' }).toBeGreaterThan(0);
  await page.unroute('**/api/v1/mobile/auth/refresh');
  await page.context().setOffline(true);
  await softNavigateAsync(page, '/');
  await expect(page, 'no bearer, an enrolled PIN and a stored grant: the entry opens the lock screen').toHaveURL(/\/unlock/, { timeout: 20_000 });
}

async function refusedAfterTamperAsync(page: Page, deltaSec: number, what: string): Promise<void> {
  const { admin } = await setUpAsync(page.context().browser()!);
  try {
    await captureKeystoreAsync(page);
    const config = await signInCapturingConfigAsync(page);
    const key = config['grantKey'] as Record<string, unknown> | undefined;
    // (c) the key the device pins is public only
    expect(key, '(c) GET /mobile/config carries grantKey').toBeTruthy();
    expect(Object.keys(key!).sort(), '(c) grantKey members: kty, crv, alg, kid, x, y - no d').toEqual(['alg', 'crv', 'kid', 'kty', 'x', 'y']);
    expect('d' in key!, '(c) no private member d').toBe(false);
    expect([key!['kty'], key!['crv'], key!['alg']], '(c) EC P-256 ES256').toEqual(['EC', 'P-256', 'ES256']);
    const pinned = JSON.parse((await keystoreGetAsync(page, 'ww.auth.grant_key')) ?? 'null') as Record<string, unknown> | null;
    expect(pinned?.['kid'], 'the device pinned the config key at the online sign-in').toBe(key!['kid']);
    expect(pinned?.['x'], 'pinned x').toBe(key!['x']);
    const grant = await keystoreGetAsync(page, 'ww.auth.offline_grant');
    expect(grant, 'the offline grant is in the web keystore').toMatch(/^[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+$/);

    await offlineWithoutBearerAsync(page);
    // (a) the genuine grant: the PIN unlocks offline
    await unlockAsync(page);
    await expectMyDayAsync(page);
    await expect(page, '(a) the genuine grant unlocks offline').not.toHaveURL(/\/unlock/);

    // (b) tamper iat and exp together, keep the signature, idle into the lock, the PIN is refused as expired
    const shifted = await shiftGrantAsync(page, deltaSec);
    expect(shifted.after[0] - shifted.before[0], `${what}: iat moved`).toBe(deltaSec);
    expect(shifted.after[1] - shifted.after[0], `${what}: the span (exp - iat) is unchanged`).toBe(shifted.before[1] - shifted.before[0]);
    await page.waitForTimeout(125_000); // auto-lock 120 s (no touches)
    await expect(page, 'idle: the lock screen').toHaveURL(/\/unlock/, { timeout: 15_000 });
    await unlockAsync(page);
    await expect(vis(page.getByText(Expired)), `${what}: the PIN is refused - the offline period reads ended`).toBeVisible({ timeout: 15_000 });
    await expect(page, `${what}: still locked`).toHaveURL(/\/unlock/);
    await expect(page.getByTestId('ww-unlock-pin').filter({ visible: true }), `${what}: no PIN entry is offered any more`).toHaveCount(0);
  } finally {
    await page.context().setOffline(false).catch(() => undefined);
    await admin.ctx.close();
  }
}

test('G-1 MOB-21-AC3: genuine grant unlocks offline; iat and exp moved +2 days together are refused; grantKey has no d', async ({ page }) => {
  test.setTimeout(600_000);
  await refusedAfterTamperAsync(page, 2 * 86_400, '+2 days');
});

test('G-2 MOB-21-AC3: iat and exp moved -1 day together (passes the K8-117 bound) are refused by the signature alone', async ({ page }) => {
  test.setTimeout(600_000);
  await refusedAfterTamperAsync(page, -86_400, '-1 day');
});
