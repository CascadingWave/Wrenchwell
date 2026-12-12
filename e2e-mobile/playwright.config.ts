// Run 8 R3b (QA Engineer, tests first, RED): the Playwright PHONE project against the STATIC WEB EXPORT of the
// technician app - the rounds-file close suite "Playwright phone project on the web export (my day, offline entry,
// closeout taps, scan fallback)". These specs are the round's e2e deliverable: they go green in the R3b build's
// runtime validation, NOT under Jest.
//
// Serve the export first. DISCLOSED EDIT, R5a QA (K8-67 3, supersedes K8-36): the mobile web export is served on
// 8082 (R8-54 lists 8082 for the static mobile web; Metro and the static server never run together) with the API
// proxied to the Developer API 5422 - the R3b port is retired. Only the port changed; no spec assertion was edited.
//
//   npx expo export --platform web            (in mobile/, writes mobile/dist)
//   node scripts/serve-static.mjs --port 8082 --api http://127.0.0.1:5422 --root mobile/dist
//
// webServer is COMMENTED OUT on purpose: the memory rule (trigger spec O4) says one heavy process at a time, so
// the server is started by hand (or by the stack script) and the specs SKIP WITH A REASON when it is absent
// (support.ts reachability check) - never green-faked.
//
// Install once (this folder owns its runner): npm install   then: npx playwright test
import { defineConfig } from '@playwright/test';

export const MobileWebPort = 8082; // K8-67(3): the ONE canonical value - support.ts and ports.spec.ts read it
export const MobileApiPort = 5422;
export const MobileBaseUrl = process.env['WW_MOBILE_E2E_BASE_URL'] ?? `http://127.0.0.1:${MobileWebPort}`;

export default defineConfig({
  testDir: '.',
  workers: 1,
  fullyParallel: false,
  retries: 0,
  timeout: 60_000,
  reporter: [['list']],
  use: {
    baseURL: MobileBaseUrl,
    trace: 'off', // K8-94: a trace records filled field values, so the dev password would be stored in plain text - off; failure screenshots and the masked run logs remain
    // WOM-36-AC4 floor: technician screens work at 320 px with no two-dimensional scrolling
    viewport: { width: 320, height: 690 },
    isMobile: true,
    hasTouch: true,
  },
  projects: [{ name: 'phone' }],
  // webServer: {
  //   command: 'node ../scripts/serve-static.mjs --port 8082 --api http://127.0.0.1:5422 --root ../mobile/dist',
  //   url: 'http://127.0.0.1:8082/healthz',
  //   reuseExistingServer: true,
  // },
});
