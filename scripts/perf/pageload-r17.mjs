#!/usr/bin/env node
// Run 17 R4 (workstream E, F1908): page load of the main screens against the PRODUCTION build served by scripts/serve-static.mjs (never
// ng serve), measured with Playwright's Chromium and the browser's own navigation timing (Lighthouse is not installed; no egress).
// Not shipped in the product. Usage:
//   node scripts/perf/pageload-r17.mjs --base http://127.0.0.1:4471 --state <WW_E2E_STATE_DIR>/storage_acme_admin_acme_test.json --runs 5 --out <file.json>
// The storage state is a signed-in session of a dev database (FX17-2): it is read, never printed or copied. Each page is opened --runs times
// in a fresh context; per page: DOMContentLoaded and load from PerformanceNavigationTiming, and "ready": the page's first-level heading is
// visible AND the network is idle (the screen's data calls have answered). A run that lands on sign-in, or any API answer of 400 or more,
// is counted as a failed request and fails the page (a rejected session must not look fast). Answers p50 and p95 (nearest rank) per page
// and exits 1 when any p95 ready exceeds its budget or any page had a failed request.
import { createRequire } from 'node:module';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
// Playwright comes from the frontend's own install (scripts/perf has no node_modules)
const { chromium } = createRequire(path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..', 'frontend', 'package.json'))('@playwright/test');
import fs from 'node:fs';

const arg = (n, d) => { const i = process.argv.indexOf(`--${n}`); return i > 0 ? process.argv[i + 1] : d; };
const base = arg('base', 'http://127.0.0.1:4471');
const statePath = arg('state');
const runs = Number(arg('runs', '5'));
const out = arg('out', 'pageload-r17.json');
if (!statePath || !fs.existsSync(statePath)) { console.error('pageload: --state <storage state file> is required'); process.exit(2); }

// the main screens (route, budget ms for p95 "ready"); budgets in docs/release/performance-budgets.md
const pages = [
  ['/', 2500], ['/work-orders', 2500], ['/assets', 2500], ['/parts', 2500], ['/parts/stock/ledger', 2500], ['/purchasing/orders', 2500],
  ['/reports/catalog/RW-PT-01', 3000], ['/reports/kpi', 3000], ['/scheduling/pm', 2500], ['/requests', 2500],
];
const pct = (xs, p) => { const s = [...xs].sort((a, b) => a - b); return s[Math.max(0, Math.ceil((p / 100) * s.length) - 1)]; };

const browser = await chromium.launch();
const results = [];
let over = 0;
try {
  for (const [route, budget] of pages) {
    const dcl = [], load = [], ready = [];
    let failed = 0, heading = '';
    for (let i = 0; i < runs; i++) {
      const ctx = await browser.newContext({ baseURL: base, storageState: statePath });
      const page = await ctx.newPage();
      page.on('response', (res) => { if (res.status() >= 400 && new URL(res.url()).pathname.startsWith('/api/')) failed++; });
      const t0 = Date.now();
      await page.goto(route, { waitUntil: 'load' });
      const h1 = page.getByRole('heading', { level: 1 }).first();
      await h1.waitFor({ state: 'visible', timeout: 30_000 });
      await page.waitForLoadState('networkidle', { timeout: 30_000 });
      ready.push(Date.now() - t0);
      // a redirect (sign-in, a guard sending the user home, an unknown route) is a failure: the measured screen was not the one asked for
      if (new URL(page.url()).pathname !== route) failed++;
      heading = (await h1.textContent())?.trim() ?? '';
      const nav = await page.evaluate(() => { const n = performance.getEntriesByType('navigation')[0]; return n ? { dcl: n.domContentLoadedEventEnd, load: n.loadEventEnd } : null; });
      if (nav) { dcl.push(Math.round(nav.dcl)); load.push(Math.round(nav.load)); }
      await ctx.close();
    }
    const r = { route, runs, budgetMs: budget, dclP50: pct(dcl, 50), loadP50: pct(load, 50), readyP50: pct(ready, 50), readyP95: pct(ready, 95), failedRequests: failed, heading };
    if (r.readyP95 > budget || failed > 0) over++;
    results.push(r);
    console.log(`${route}: ready p50 ${r.readyP50} ms, p95 ${r.readyP95} ms (budget ${budget}); failed requests ${failed}; heading "${heading}"; DCL p50 ${r.dclP50}; load p50 ${r.loadP50}`);
  }
} finally {
  await browser.close();
}
fs.writeFileSync(out, JSON.stringify({ base, measuredAt: new Date().toISOString(), runs, results }, null, 2));
process.exit(over > 0 ? 1 : 0);
