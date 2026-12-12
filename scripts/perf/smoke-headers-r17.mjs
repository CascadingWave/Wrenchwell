#!/usr/bin/env node
// Run 17 Gate 4 (package Stage 7 order, Podium2_Orchestrator_Launch.md steps 2 and 3; Podium2_Role_QA_Engineer.md "Security headers and
// status codes"): HTTP smoke, security headers and status codes on the LIVE stack (production build served by scripts/serve-static.mjs,
// /api proxied), plus a browser pass that counts failed requests on every page this run changed. Not shipped in the product.
// Usage:
//   node scripts/perf/smoke-headers-r17.mjs --base http://127.0.0.1:4471 --state <WW_E2E_STATE_DIR>/storage_acme_admin_acme_test.json --out <file.json>
// The storage state is a signed-in administrator session of a dev database (FX17-2): read, never printed or copied. Exit 1 on any miss.
import { createRequire } from 'node:module';
import path from 'node:path';
import fs from 'node:fs';
import { fileURLToPath } from 'node:url';
const { chromium } = createRequire(path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..', 'frontend', 'package.json'))('@playwright/test');

const arg = (n, d) => { const i = process.argv.indexOf(`--${n}`); return i > 0 ? process.argv[i + 1] : d; };
const base = arg('base', 'http://127.0.0.1:4471').replace(/\/$/, '');
const statePath = arg('state');
const out = arg('out', 'smoke-headers-r17.json');
if (!statePath || !fs.existsSync(statePath)) { console.error('smoke: --state <storage state file> is required'); process.exit(2); }
const state = JSON.parse(fs.readFileSync(statePath, 'utf8'));
const host = new URL(base).hostname;
const cookie = state.cookies.filter(c => c.domain.replace(/^\./, '') === host).map(c => `${c.name}=${c.value}`).join('; ');

// Pages this run changed (Run 17 diff a0c78fe7..head) plus the entry URL; each must answer 200 by HTTP and render in the browser
// on its own path with no failed API request.
const pages = [
  '/', '/parts', '/parts/counts', '/parts/stock/ledger', '/reports/kpi', '/reports/schedules', '/reports/schedules/new',
  '/reports/alerts', '/reports/exec-summary', '/work-orders', '/work-orders/new', '/admin/teams', '/admin/users', '/assets',
];
// API routes behind the changed services (authenticated GET must be 200; unauthenticated 401)
const apis = [
  '/api/v1/inventory/transactions?page=1&pageSize=25', '/api/v1/inventory/review', '/api/v1/inventory/settings',
  '/api/v1/inventory/costing/cutovers', '/api/v1/reports/kpis', '/api/v1/reports/kpis/inv.stock_value/live',
  '/api/v1/users?page=1&pageSize=25&search=a', '/api/v1/sites', '/api/v1/assets?page=1&pageSize=25&q=pump',
  '/api/v1/parts?page=1&pageSize=25&q=seal', '/api/v1/scheduling/my-day', '/api/v1/config-changes?search=a',
];
// Status codes the API standard names, each on a real route
const codes = [
  { name: 'validation error is 422', path: '/api/v1/scheduling/my-day?order=sideways', status: 422 },
  { name: 'unknown record is 404', path: '/api/v1/parts/00000000-0000-7000-8000-000000000001', status: 404 },
];

const results = { base, at: new Date().toISOString(), http: [], api: [], codes: [], browser: [], misses: [] };
const miss = (where, what) => { results.misses.push(`${where}: ${what}`); };

function checkCommonHeaders(where, h) {
  if (!h.get('x-content-type-options')?.toLowerCase().includes('nosniff')) miss(where, 'X-Content-Type-Options nosniff missing');
  const server = h.get('server');
  if (server && /\d/.test(server)) miss(where, `Server header reveals a version (${server})`);
}

for (const p of pages) {
  const res = await fetch(base + p, { redirect: 'manual' });
  const h = res.headers;
  const csp = h.get('content-security-policy') ?? '';
  const row = { path: p, status: res.status, csp: csp.length > 0, frame: /frame-ancestors/.test(csp) || !!h.get('x-frame-options'), nosniff: (h.get('x-content-type-options') ?? '').includes('nosniff') };
  results.http.push(row);
  if (res.status !== 200) miss(`GET ${p}`, `status ${res.status}`);
  if (!row.csp) miss(`GET ${p}`, 'Content-Security-Policy missing');
  if (!row.frame) miss(`GET ${p}`, 'no frame-ancestors or X-Frame-Options');
  checkCommonHeaders(`GET ${p}`, h);
}

for (const a of apis) {
  const anon = await fetch(base + a, { redirect: 'manual' });
  const res = await fetch(base + a, { headers: { cookie }, redirect: 'manual' });
  const cc = res.headers.get('cache-control') ?? '';
  results.api.push({ path: a, status: res.status, anonStatus: anon.status, cacheControl: cc });
  if (res.status !== 200) miss(`GET ${a}`, `status ${res.status} (signed in)`);
  if (anon.status !== 401) miss(`GET ${a}`, `status ${anon.status} without a session (401 expected)`);
  if (!/no-store/.test(cc)) miss(`GET ${a}`, `Cache-Control "${cc}" on an authenticated answer (no-store expected)`);
  checkCommonHeaders(`GET ${a}`, res.headers);
}

for (const c of codes) {
  const res = await fetch(base + c.path, { headers: { cookie }, redirect: 'manual' });
  results.codes.push({ ...c, got: res.status });
  if (res.status !== c.status) miss(c.name, `got ${res.status}`);
}

const browser = await chromium.launch();
try {
  for (const p of pages) {
    const ctx = await browser.newContext({ baseURL: base, storageState: statePath });
    const page = await ctx.newPage();
    const failed = [];
    let measuring = true; // requests still in flight when the context closes are aborted by the close itself, not failures of the page
    page.on('response', (r) => { const u = new URL(r.url()); if (r.status() >= 400 && u.pathname.startsWith('/api/')) failed.push(`${r.request().method()} ${u.pathname} ${r.status()}`); });
    // F1950: a request Chrome reports cancelled AFTER an answer below 400 (an observation artifact of no-store fetches) is not a failure; an
    // answer of 400 or more is counted by the response handler, and a failure with no answer is still counted here
    const answered = new WeakSet();
    page.on('response', (r) => { if (r.status() < 400) answered.add(r.request()); });
    page.on('requestfailed', (r) => { const u = new URL(r.url()); if (measuring && !answered.has(r) && u.pathname.startsWith('/api/')) failed.push(`${r.method()} ${u.pathname} failed (${r.failure()?.errorText ?? 'no reason'})`); });
    // the static server sends the edge's Content-Security-Policy (H2): a refused script, style, image or connection is a failure of the page
    page.on('console', (m) => { if (m.type() === 'error' && /Content Security Policy/i.test(m.text())) failed.push(`CSP: ${m.text().slice(0, 160)}`); });
    await page.goto(p, { waitUntil: 'load' });
    let heading = '';
    try {
      const h1 = page.getByRole('heading', { level: 1 }).first();
      await h1.waitFor({ state: 'visible', timeout: 30_000 });
      await page.waitForLoadState('networkidle', { timeout: 30_000 });
      heading = (await h1.textContent())?.trim() ?? '';
    } catch { miss(`page ${p}`, 'no visible first-level heading within 30 s'); }
    const landed = new URL(page.url()).pathname;
    results.browser.push({ path: p, landed, heading, failedRequests: failed.length, failed });
    if (landed !== p) miss(`page ${p}`, `landed on ${landed}`);
    if (failed.length) miss(`page ${p}`, `failed requests: ${failed.join(', ')}`);
    measuring = false;
    await ctx.close();
  }
} finally {
  await browser.close();
}

fs.writeFileSync(out, JSON.stringify(results, null, 2));
for (const b of results.browser) console.log(`page ${b.path}: "${b.heading}" failed requests ${b.failedRequests}`);
console.log(`http ${results.http.length} pages, api ${results.api.length} routes, codes ${results.codes.length}; misses ${results.misses.length}`);
for (const m of results.misses) console.log(`MISS ${m}`);
process.exit(results.misses.length ? 1 : 0);
