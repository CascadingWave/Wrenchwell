import { defineConfig, devices } from '@playwright/test';

// E2E runs against the live local stack (scripts/dev/stack.ps1): the production build on the static server, /api
// proxied to the API. It never starts a framework dev server. Required environment (no committed defaults):
//   WW_E2E_BASE_URL       e.g. http://127.0.0.1:4400
//   WW_E2E_PASSWORD_FILE  file holding the development users' password (seed-dev)
//   WW_E2E_STATE_DIR      folder outside the repo where enrolled TOTP keys and results are kept
// Watch run: set WW_E2E_SLOWMO=400 and run npx playwright test --headed --workers=1
const baseURL = process.env['WW_E2E_BASE_URL'];
if (!baseURL) throw new Error('WW_E2E_BASE_URL is required (for example http://127.0.0.1:4400).');
const slowMo = Number(process.env['WW_E2E_SLOWMO'] ?? 0);

export default defineConfig({
  testDir: './e2e',
  workers: 1,
  fullyParallel: false,
  retries: 0,
  timeout: 120_000,
  reporter: [['list']],
  outputDir: process.env['WW_E2E_STATE_DIR'] ? `${process.env['WW_E2E_STATE_DIR']}/results` : 'test-results',
  // Run 16 R3 (FX16-6, RS-R16-6): traces are off by default (a trace can hold a typed password); WW_E2E_TRACE=1 turns them on for a debug run
  use: { baseURL, trace: process.env['WW_E2E_TRACE'] === '1' ? 'retain-on-failure' : 'off', launchOptions: { slowMo } },
  projects: [
    { name: 'desktop', use: { ...devices['Desktop Chrome'] }, grepInvert: /@phone|@demo/ },
    { name: 'phone', use: { ...devices['Pixel 7'] }, grep: /@phone/ },
    { name: 'demo', use: { ...devices['Desktop Chrome'] }, grep: /@demo/ },
  ],
});
