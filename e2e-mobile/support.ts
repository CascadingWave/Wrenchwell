// Reachability gate for the phone project: the static web export must be served on 8082 (K8-67 3) before these specs mean
// anything. Absent server => SKIPPED WITH THE REASON (visible in the report), never a green fake; present server
// => the specs RUN and stay red until the R3b screens exist. The sign-in helper drives the dev seed user the
// runtime-validation stack provides (same convention as frontend/e2e).
import { test, type Page } from '@playwright/test';
import { MobileApiPort, MobileBaseUrl, MobileWebPort } from './playwright.config';

export async function skipUnlessServedAsync(): Promise<void> {
  let up = false;
  try {
    const res = await fetch(`${MobileBaseUrl}/healthz`, { signal: AbortSignal.timeout(2_000) });
    up = res.ok;
  } catch {
    up = false;
  }
  test.skip(!up,
    `static web export not served on ${MobileBaseUrl} - run: npx expo export --platform web (in mobile/), then ` +
    `node scripts/serve-static.mjs --port ${MobileWebPort} --api http://127.0.0.1:${MobileApiPort} --root mobile/dist`);
}

/** Signs in as the seeded technician on the REAL sign-in screen (src/app/sign-in.tsx testIDs ww-org/ww-email/
 *  ww-password/ww-sign-in). Credentials come from the environment, never from the repo.
 *  HARNESS FIX, W6-E1 QA (K8-107, disclosed): this helper stopped at the password step, so every pre-wiring spec stood on
 *  the MFA screen and its next page.goto reloaded a signed-out app (the web keystore is memory only). It now completes the
 *  REAL sign-in (MFA with the stored authenticator key, PIN set-up with the harness PIN - support-w1 mobileSignInAsync)
 *  after retiring the technician's earlier web installs (device cap), and ends on My day. No assertion was changed. */
export async function signInAsync(page: Page): Promise<void> {
  const org = process.env['WW_MOBILE_E2E_ORG'];
  const email = process.env['WW_MOBILE_E2E_EMAIL'];
  const password = process.env['WW_MOBILE_E2E_PASSWORD'];
  test.skip(org === undefined || email === undefined || password === undefined,
    'WW_MOBILE_E2E_ORG / WW_MOBILE_E2E_EMAIL / WW_MOBILE_E2E_PASSWORD are not set (the runtime-validation stack exports them)');
  const w1 = await import('./support-w1');
  const w4b = await import('./support-w4b');
  const browser = page.context().browser();
  if (browser !== null) {
    const admin = await w1.adminAsync(browser);
    try {
      await w1.ensureEnrolledAsync(browser, email as string);
      const techId = await w1.userIdAsync(admin.api, email as string);
      await w1.revokeWebInstallsAsync(admin.api, [techId]);
      // harness set-up (disclosed): the dev seed gives this technician no routine work of his own on My day, so ONE Approved
      // routine order on the seeded asset AST-000005, due two days ago (My day lists it), is assigned to him; retired after
      const asset = await w4b.seededAssetAsync(admin.api);
      const order = await w4b.w4bOrderAsync(admin.api, [techId], `W6 harness Routine PM ${Date.now()}`, { assetId: asset.id, locationId: asset.locationId });
      harnessOrders.push(order.id);
    } finally {
      await admin.ctx.close();
    }
  }
  await w1.mobileSignInAsync(page, email as string, password as string);
}

const harnessOrders: string[] = [];

/** Retires the harness orders signInAsync made (the supervisor completes and closes them); never fails the test. */
export async function retireHarnessOrdersAsync(page: Page): Promise<void> {
  const browser = page.context().browser();
  if (browser === null || harnessOrders.length === 0) return;
  const w1 = await import('./support-w1');
  const w2 = await import('./support-w2');
  const admin = await w1.adminAsync(browser).catch(() => null);
  if (admin === null) return;
  for (const id of harnessOrders.splice(0)) await w2.retireOrderAsync(admin.api, id);
  await admin.ctx.close();
}
