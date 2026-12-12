// Run 8 R5a MR8-25-AC1 / AC4 phone e2e (QA Engineer, tests first; SKIPPED WITH A REASON without the live stack - never
// green-faked). Ports as RULED by K8-67(3): the mobile web export on 8082 with the API proxied (same origin) to 5422.
// SPEC-ACCURACY NOTE: MR8-25-AC4 text names 4420/5420/8082 (R8-54); K8-67(3) moved the run's API to 5422 and the
// export to 8082 - this spec asserts the ruling. Every request the page makes goes to the export's own origin (the
// /api calls ride the proxy: no CORS, no direct API port, no Run 7 port, no third-party host - PLT-04).
// HARNESS FIX, W6-E1 QA (K8-107, disclosed): signInAsync now completes the real sign-in and ends on My day; every page.goto
// after sign-in (a reload = a signed-out app on the web target) is replaced by TAPS on the W2 shell; 300 s per test (TOTP
// waits); the harness order signInAsync makes is retired after each test. No product assertion was changed.
import { expect, test, type Request } from '@playwright/test';
import { MobileApiPort, MobileBaseUrl, MobileWebPort } from './playwright.config';
import { retireHarnessOrdersAsync, signInAsync, skipUnlessServedAsync } from './support';


const Run7Ports = [4400, 5400, 5401, 5402, 5403, 5404, 5405, 5406, 5407, 5408, 5409, 5435];
const RetiredPorts = [4431, 4430, 4420, 5420];

function portOf(u: URL): number {
  return u.port !== '' ? Number(u.port) : (u.protocol === 'https:' ? 443 : 80);
}

// config check: runs WITHOUT the live stack
test('the harness is pointed at 8082 (the one canonical value) unless the environment overrides it', () => {
  expect(MobileWebPort).toBe(8082);
  expect(MobileApiPort).toBe(5422);
  if (process.env['WW_MOBILE_E2E_BASE_URL'] === undefined) expect(portOf(new URL(MobileBaseUrl))).toBe(8082);
});

test.describe('live', () => {
test.beforeEach(async () => { await skipUnlessServedAsync(); test.setTimeout(300_000); });
test.afterEach(async ({ page }) => { await retireHarnessOrdersAsync(page); });

test('sign-in and my day: every request is same-origin on 8082 - the API rides the proxy, no other port or host', async ({ page }) => {
  const seen: URL[] = [];
  page.on('request', (r: Request) => {
    const u = new URL(r.url());
    if (u.protocol === 'http:' || u.protocol === 'https:') seen.push(u);
  });

  await signInAsync(page);
  await expect(page.getByText(/WO-\d{6}|Nothing assigned|No work/).filter({ visible: true }).first()).toBeVisible();

  expect(seen.length).toBeGreaterThan(0);
  expect(seen.some(u => u.pathname.startsWith('/api/'))).toBe(true); // the API was really called (through the proxy)
  const origin = new URL(MobileBaseUrl).origin;
  const foreign = seen.filter(u => u.origin !== origin).map(u => u.href);
  expect(foreign).toEqual([]); // same origin only: no direct 5422, no CORS hop, no third party
  const ports = [...new Set(seen.map(portOf))];
  for (const p of ports) {
    expect(Run7Ports).not.toContain(p);
    expect(RetiredPorts).not.toContain(p);
  }
  expect(ports).toEqual([portOf(new URL(MobileBaseUrl))]);
});
});
