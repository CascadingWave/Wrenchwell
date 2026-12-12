import { existsSync, readFileSync } from 'node:fs';
import { Browser, BrowserContext, Locator, Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';

// Run 3 R2b E2E support (QA): API set-up steps an administrator takes (teams, the site default queue, a work order custom field
// and its requirement) and the badge sign-in of the seeded Operator and Driver (Dana Driver). Used by run3-r2b.spec.ts.
// API shapes are the R2b contract's (QA assumptions in backend Run3/RoutingQa.cs: lists may be an array or {items}).

export type Item = Record<string, unknown> & { id: string };

export function items<T = Item>(body: unknown): T[] {
  if (Array.isArray(body)) return body as T[];
  const o = body as { items?: T[]; requirements?: T[] } | null;
  return o?.items ?? o?.requirements ?? [];
}

/** The seeded acme site North Plant (by name). */
export async function firstSite(page: Page): Promise<{ id: string; name: string }> {
  const sites = await apiJson<{ id: string; name: string }[] | { items: { id: string; name: string }[] }>(page, 'GET', '/api/v1/sites');
  expect(sites.status).toBe(200);
  // the seeded site North Plant by name, never the first site (earlier specs add sites without places; disclosed test edit R2b close)
  const all = Array.isArray(sites.body) ? sites.body : sites.body.items;
  const site = all.find((s) => s.name === 'North Plant');
  expect(site, 'the seeded site North Plant exists').toBeTruthy();
  return site!;
}

/** A team by exact name, created (on the site) when missing; returns its id. */
export async function teamNamed(page: Page, name: string, siteId: string | null): Promise<string> {
  const list = await apiJson<unknown>(page, 'GET', `/api/v1/teams?pageSize=100&search=${encodeURIComponent(name)}`);
  const hit = items<{ id: string; name: string }>(list.body).find((t) => t.name === name);
  if (hit) return hit.id;
  const made = await apiJson<{ id: string }>(page, 'POST', '/api/v1/teams', { name, description: null, siteId, rowVersion: null });
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  return made.body.id;
}

/**
 * Makes sure the site has a default request queue (the R2b enable precondition routing_queue). Uses the given team, or keeps the
 * existing queue when one is set and no team is given. Also usable by support-r2a's enabledLinkViaApi (see the QA report).
 */
export async function ensureSiteQueue(page: Page, siteId: string, teamId?: string): Promise<string> {
  const current = await apiJson<{ teamId?: string | null }>(page, 'GET', `/api/v1/admin/requests/site-queues/${siteId}`);
  if (!teamId && current.status === 200 && current.body?.teamId) return current.body.teamId;
  // a team OF THIS SITE (a team of another site is refused, routing_scope_mismatch; earlier specs add sites) - disclosed test edit R2b close
  const team = teamId ?? (await teamNamed(page, `E2E queue ${siteId.slice(0, 8)}`, siteId));
  const put = await apiJson(page, 'PUT', `/api/v1/admin/requests/site-queues/${siteId}`, { teamId: team });
  expect(put.status, JSON.stringify(put.body)).toBe(200);
  return team;
}

/** A work order custom field (appliesTo work_order) by stable label, created when missing (labels are reused across runs: the field-count limit). */
export async function woField(page: Page, label: string, dataKind: string): Promise<string> {
  const list = await apiJson<{ id: string; label: string; appliesTo: string; active: boolean }[]>(page, 'GET', '/api/v1/config/custom-fields');
  expect(list.status).toBe(200);
  const hit = list.body.find((f) => f.label === label && f.appliesTo === 'work_order');
  if (hit) return hit.id;
  const made = await apiJson<{ id: string }>(page, 'POST', '/api/v1/config/custom-fields', {
    appliesTo: 'work_order', assetClassId: null, label, dataKind, choices: null, required: false, helpText: null, sortOrder: null, rowVersion: null, note: 'E2E',
  });
  expect(made.status, JSON.stringify(made.body)).toBe(200);
  return made.body.id;
}

export type Requirement = { definitionId: string; typeId: string; requiredAt: string | null };

export async function requirements(page: Page): Promise<Requirement[]> {
  const res = await apiJson<unknown>(page, 'GET', '/api/v1/work-orders/settings/custom-field-requirements');
  expect(res.status).toBe(200);
  return items<Requirement>(res.body).map((r) => ({ definitionId: r.definitionId, typeId: r.typeId, requiredAt: r.requiredAt }));
}

export async function putRequirements(page: Page, list: Requirement[]): Promise<void> {
  const res = await apiJson(page, 'PUT', '/api/v1/work-orders/settings/custom-field-requirements', { requirements: list });
  expect(res.status, JSON.stringify(res.body)).toBe(200);
}

/** The seeded work order type value id whose label matches. */
export async function woType(page: Page, label: RegExp): Promise<string> {
  const lk = await apiJson<{ types: { valueId: string; label: string }[] }>(page, 'GET', '/api/v1/work-orders/lookups');
  expect(lk.status).toBe(200);
  const t = lk.body.types.find((x) => label.test(x.label));
  expect(t, `a work order type matching ${label}`).toBeTruthy();
  return t!.valueId;
}

/** Page width check: the document never scrolls sideways at the current viewport. */
export async function fitsWidth(page: Page, what: string, width = 320): Promise<void> {
  expect(await page.evaluate(() => document.documentElement.scrollWidth), `${what}: no sideways scroll`).toBeLessThanOrEqual(width);
}

/** Selects the first option whose text matches. */
export async function selectByText(select: Locator, text: RegExp): Promise<string> {
  const option = select.locator('option').filter({ hasText: text }).first();
  const label = ((await option.textContent()) ?? '').trim();
  expect(label, `an option matching ${text}`).not.toBe('');
  await select.selectOption({ label });
  return label;
}

/**
 * The badge of Dana Driver (Operator and Driver): the seeded one (WW_E2E_BADGE_FILE, lines "code: ..." and "pin: ...", never
 * printed) or one issued here by the acme administrator through the user screen (as role-pages-r6 does).
 */
async function badgeFor(page: Page): Promise<{ code: string; pin: string }> {
  const file = process.env['WW_E2E_BADGE_FILE'];
  if (file && existsSync(file)) {
    const text = readFileSync(file, 'utf8');
    const code = /^code:\s*(\S+)/m.exec(text)?.[1];
    const pin = /^pin:\s*(\S+)/m.exec(text)?.[1];
    if (code && pin) return { code, pin };
  }
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  await page.goto('/admin/users');
  await page.getByRole('link', { name: 'Dana Driver' }).click();
  await page.locator('#t-badge').getByRole('button', { name: /^Issue (a new )?badge$/ }).click();
  const pinDialog = page.getByRole('dialog');
  await pinDialog.getByLabel(/^New PIN/).fill('2580');
  await pinDialog.getByLabel(/^Confirm PIN/).fill('2580');
  await pinDialog.getByRole('button', { name: 'Issue badge' }).click();
  return { code: (await page.getByTestId('badge-issued').locator('dd.ww-mono').textContent())!.trim(), pin: '2580' };
}

/** A fresh browser context signed in as Dana Driver by badge and PIN. */
export async function operatorByBadge(page: Page, browser: Browser): Promise<{ ctx: BrowserContext; op: Page }> {
  const b = await badgeFor(page);
  const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL });
  const op = await ctx.newPage();
  await op.goto('/badge?org=acme');
  await op.getByLabel(/^Enter badge code by typing/).fill(b.code);
  await op.getByRole('button', { name: 'Next' }).click();
  await op.getByLabel(/^PIN/).fill(b.pin);
  await op.getByRole('button', { name: 'Sign in' }).click();
  await expect(op.getByRole('heading', { name: 'Signed in as Dana Driver' })).toBeVisible();
  return { ctx, op };
}
