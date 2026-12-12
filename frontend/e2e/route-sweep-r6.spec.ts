import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { Page, Response, expect, test } from '@playwright/test';
import { operatorSignIn, required, signIn } from './support';

// R6i route sweep on the live stack: every route of the app's router config is opened in turn, collecting uncaught page
// errors (page.on('pageerror')) and responses with status >= 400 per route. The route list is read from the router
// files themselves (app.routes.ts and features/*/*.routes.ts), so a route added later is swept without editing this
// file. ":id"-style parameters are filled from list APIs (the first row) or from the seeded asset CWP-01; a route whose
// parameter cannot be filled is listed as skipped. The test asserts zero page errors; failed responses are reported
// (written to WW_E2E_STATE_DIR/route-sweep-*.md) and cross-checked against the static server's per-page log.
// The staff sweep signs in as WW_E2E_SWEEP_EMAIL / WW_E2E_SWEEP_NAME in WW_E2E_SWEEP_ORG (default: the acme
// administrator); the operator console sweep signs in as the bootstrap operator (WW_E2E_OPERATOR_EMAIL).

test.describe.configure({ mode: 'serial' });

const APP = () => resolve(test.info().project.testDir, '..', 'src', 'app');
const NOT_STAFF = new Set(['', '**', 'sign-in', 'invitation', 'invitation/:token', 'password-reset', ':token', 'badge']);

/** Run 14 R1 (F1314): feature routes files whose paths are children of one lazy parent (folder -> the parent's path in app.routes). */
const LAZY_PARENT: Record<string, string> = { refrigerant: 'refrigerant' };

/** Every `path: '...'` in a router file, in file order. */
function pathsIn(file: string): string[] {
  return [...readFileSync(file, 'utf8').matchAll(/path: '([^']*)'/g)].map((m) => m[1]);
}

/** Staff routes: app.routes.ts plus every staff feature routes file (operator console excluded, public routes dropped). */
function staffRoutes(): string[] {
  const app = APP();
  // Run 14 R1 (disclosed, F1314): + refrigerant, whose children sit under the ONE lazy parent 'refrigerant' (LAZY_PARENT prefixes them)
  const files = ['app.routes.ts', ...['assets', 'config', 'identity', 'imports', 'labels', 'locations', 'meters', 'notifications', 'refrigerant'].map((f) => join('features', f, `${f}.routes.ts`))];
  const out: string[] = [];
  for (const f of files) {
    let text = readFileSync(join(app, f), 'utf8');
    if (f.includes('identity')) {
      // CO-R7-18 row 30 (lead E8): the marker must exist; a rename must fail loudly instead of silently widening the sweep
      const marker = text.indexOf('identityPublicRoutes');
      if (marker < 0) throw new Error(`route sweep: marker 'identityPublicRoutes' not found in ${f}; update the sweep`);
      text = text.slice(0, marker); // public reset pages are not staff
    }
    const parent = Object.entries(LAZY_PARENT).find(([dir]) => f.includes(join('features', dir)))?.[1];
    for (const raw of [...text.matchAll(/path: '([^']*)'/g)].map((m) => m[1])) {
      const p = parent ? (raw ? `${parent}/${raw}` : parent) : raw;
      if (!NOT_STAFF.has(p) && !p.startsWith('operator') && !out.includes(p)) out.push(p);
    }
  }
  return out;
}

/** Operator console routes: children of 'operator' in operator.routes.ts (sign-in excluded). */
function operatorRoutes(): string[] {
  return pathsIn(join(APP(), 'features', 'operator', 'operator.routes.ts')).filter((p) => p && p !== 'operator' && p !== 'operator/sign-in').map((p) => `operator/${p}`);
}

/** The first object with a string id anywhere near the top of a list response (array, {items}, {rows}, {meters} ...). */
function firstId(body: unknown): string | null {
  if (Array.isArray(body)) {
    for (const x of body) if (x && typeof x === 'object' && typeof (x as { id?: unknown }).id === 'string') return (x as { id: string }).id;
    return null;
  }
  if (body && typeof body === 'object') {
    for (const v of Object.values(body)) if (Array.isArray(v)) { const id = firstId(v); if (id) return id; }
  }
  return null;
}

const skipWhy = new Map<string, string>();

async function idFrom(page: Page, route: string, api: string): Promise<string | null> {
  const r = await page.request.get(api);
  const id = r.ok() ? firstId(await r.json()) : null;
  if (!id) skipWhy.set(route, r.ok() ? `${api} has no rows` : `${api} answered ${r.status()}`);
  return id;
}

/** Route -> list API giving a real id for its ":id" (the first row). */
const LIST_FOR: Record<string, string> = {
  'admin/users/:id': '/api/v1/users', 'admin/roles/:id': '/api/v1/roles', 'audit/events/:id': '/api/v1/audit/events',
  'records/retention/:id': '/api/v1/records/record-types', // the detail route takes a record type id
  'records/holds/:id': '/api/v1/records/holds', 'records/purge/:id': '/api/v1/records/purge-policies',
  'imports/:id': '/api/v1/imports', 'admin/service-accounts/:id': '/api/v1/service-accounts', 'admin/teams/:id': '/api/v1/teams',
  'admin/delegations/:id': '/api/v1/delegations', 'assets/transfers/:id': '/api/v1/transfers', 'admin/sites/:id': '/api/v1/sites',
  'assets/classes/:id': '/api/v1/asset-classes',
  'refrigerant/appliances/:id': '/api/v1/refrigerant/appliances', // Run 14 R1 (F1314)
  'operator/tenants/:id': '/api/v1/operator/tenants', 'operator/accounts/:id': '/api/v1/operator/accounts', 'operator/templates/:id': '/api/v1/operator/templates',
};

/** Fills the route's parameters with real ids, or returns null (listed as skipped). */
async function fill(page: Page, route: string, cwp: Record<string, string> | null): Promise<string | null> {
  if (!route.includes(':')) return `/${route}`;
  if (LIST_FOR[route]) {
    const id = await idFrom(page, route, LIST_FOR[route]);
    return id ? `/${route.replace(':id', id)}` : null;
  }
  if (!cwp) {
    skipWhy.set(route, 'CWP-01 could not be resolved');
    return null;
  }
  if (route === 'a/:code') return `/a/${encodeURIComponent(cwp['shortCode'])}`;
  if (route.startsWith('assets/:id/meters/:meterId')) {
    if (!cwp['meterId']) skipWhy.set(route, 'CWP-01 has no meter');
    return cwp['meterId'] ? `/assets/${cwp['id']}/meters/${cwp['meterId']}` : null;
  }
  if (route.startsWith('assets/:id')) return `/${route.replace(':id', cwp['id'])}`;
  if (route.startsWith('locations/:id')) return `/${route.replace(':id', cwp['locationId'])}`;
  return null;
}

async function cwpFacts(page: Page): Promise<Record<string, string> | null> {
  const r = await page.request.get('/api/v1/scan/resolve?code=CWP-01');
  if (!r.ok()) return null;
  const id = (await r.json()).assetId as string;
  const d = await (await page.request.get(`/api/v1/assets/${id}`)).json();
  const m = await page.request.get(`/api/v1/assets/${id}/meters`);
  const meterId = m.ok() ? firstId(await m.json()) : null;
  return { id, shortCode: d.shortCode, locationId: d.locationId, ...(meterId ? { meterId } : {}) };
}

interface Visit { route: string; url: string | null; landed: string; errors: string[]; failed: string[] }

/** Opens each route, attributing page errors and failed responses to the route being visited. */
async function sweep(page: Page, routes: string[], cwp: Record<string, string> | null): Promise<Visit[]> {
  let current: Visit | null = null;
  page.on('pageerror', (e) => current?.errors.push(e.message));
  page.on('response', (r: Response) => {
    if (r.status() >= 400 && current) current.failed.push(`${r.status()} ${r.request().method()} ${new URL(r.url()).pathname}`);
  });
  const visits: Visit[] = [];
  for (const route of routes) {
    const url = await fill(page, route, cwp);
    const v: Visit = { route, url, landed: '', errors: [], failed: [] };
    visits.push(v);
    if (!url) continue;
    current = v;
    await page.goto(url);
    await page.waitForLoadState('networkidle', { timeout: 15_000 }).catch(() => undefined);
    await page.waitForTimeout(300);
    v.landed = new URL(page.url()).pathname;
    current = null;
  }
  return visits;
}

function report(who: string, visits: Visit[]): string {
  const visited = visits.filter((v) => v.url);
  const lines = [
    `# Route sweep (${who}) ${new Date().toISOString()}`, '',
    `Routes in the router config: ${visits.length}; visited: ${visited.length}; skipped (parameter not fillable): ${visits.length - visited.length}`,
    `Page errors: ${visited.reduce((n, v) => n + v.errors.length, 0)}; failed responses (>= 400): ${visited.reduce((n, v) => n + v.failed.length, 0)}`, '',
    '| Route | Opened | Landed on | Page errors | Failed responses |', '|---|---|---|---|---|',
    ...visits.map((v) => `| ${v.route} | ${v.url ?? `skipped: ${skipWhy.get(v.route) ?? 'parameter not fillable'}`} | ${v.landed || '-'} | ${v.errors.join('; ') || 0} | ${v.failed.join('; ') || 0} |`),
  ];
  return lines.join('\n') + '\n';
}

function save(name: string, text: string): void {
  const dir = required('WW_E2E_STATE_DIR');
  mkdirSync(dir, { recursive: true });
  writeFileSync(join(dir, `route-sweep-${name}-${Date.now()}.md`), text);
  console.log(text);
}

test('route sweep: every staff route opens without a page error (failed responses reported)', async ({ page }) => {
  test.setTimeout(900_000);
  const org = process.env['WW_E2E_SWEEP_ORG'] ?? 'acme';
  const email = process.env['WW_E2E_SWEEP_EMAIL'] ?? 'admin@acme.test';
  const name = process.env['WW_E2E_SWEEP_NAME'] ?? 'Avery Admin';
  await signIn(page, org, email, name);
  const routes = staffRoutes();
  expect(routes.length).toBeGreaterThan(50);
  const visits = await sweep(page, routes, await cwpFacts(page));
  save(`staff-${email.replace(/[^a-z0-9]/gi, '_')}`, report(`${email} in ${org}`, visits));
  expect(visits.filter((v) => v.errors.length).map((v) => `${v.route}: ${v.errors.join('; ')}`), 'page errors').toEqual([]);
});

test('route sweep: every operator console route opens without a page error (failed responses reported)', async ({ page }) => {
  test.setTimeout(300_000);
  await operatorSignIn(page);
  const visits = await sweep(page, operatorRoutes(), null);
  save('operator', report(`operator ${required('WW_E2E_OPERATOR_EMAIL')}`, visits));
  expect(visits.filter((v) => v.errors.length).map((v) => `${v.route}: ${v.errors.join('; ')}`), 'page errors').toEqual([]);
});
