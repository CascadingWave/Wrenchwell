import { randomUUID } from 'node:crypto';
import { existsSync, writeFileSync } from 'node:fs';
import { Browser, BrowserContext, Locator, Page, expect, test } from '@playwright/test';
import { signIn, stateFile, totp, answeredOk } from './support';
import { apiJson, xsrf } from './support-r2a';
import { items, selectByText } from './support-r2b';

// Run 5 R1b E2E support (QA): people, API set-up and out-of-band reads around the parts and stock screens (scr-prt-list, scr-prt-form,
// scr-prt-detail, scr-prt-label, scr-stk-rooms, scr-stk-ledger, scr-stk-adjust, /parts/p/:code). Seeded organization acme: Avery Admin
// (admin@acme.test, Administrator, all sites, work_orders.view_costs) and Toni Tech (ops@x.test, Technician). The Storeroom user (North Plant
// only), a second Administrator, a Read-only/Auditor and a Requester (no inventory.view) are invited through the API by Avery and set up
// through the invitation wizard once per run (support-r6b pattern). Data is set up through the product API with a signed-in session, never SQL.
// Named support-run5a.ts because support-r5a.ts is the Run 3 R5a support file (imported by eight specs; left unchanged).
// API shapes: backend/src/Wrenchwell.Api/Endpoints/InventoryEndpoints.cs and the records in backend/src/Wrenchwell.Modules.Inventory/*.cs.

export const ADMIN = { email: 'admin@acme.test', name: 'Avery Admin' };
export const TECH = { email: 'ops@x.test', name: 'Toni Tech' };

export type Person = { email: string; name: string; password: string };

export const main = (page: Page) => page.getByRole('main');
export const sidebar = (page: Page) => page.getByRole('navigation', { name: 'Main navigation' });
export const esc = (s: string) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

// ------------------------------------------------------------------------------------------------ people

const people = new Map<string, Person>();

/**
 * A person of a baseline role of acme for this run: invited through the API by the administrator (optionally restricted to some sites),
 * account set up through the invitation wizard in a fresh context (name, password, authenticator; key kept in the state file).
 * Cached per key for the run (one invitation per role and site scope).
 */
export async function invitedPerson(admin: Page, browser: Browser, roleName: string, stamp: string, first: string, siteIds: string[] | null = null, cacheKey = ''): Promise<Person> {
  // Developer fix after live e2e run R4-1: an optional cacheKey asks for a person of its own (run13-r4 step 5 needs a Supervisor/Approver who is
  // not the qualified inspector cached by run13-r3); the email carries it so the invitation is new. Without it nothing changes.
  const key = `${roleName}|${(siteIds ?? []).join(',')}${cacheKey ? `|${cacheKey}` : ''}`;
  const hit = people.get(key);
  if (hit) return hit;
  const roles = await apiJson<unknown>(admin, 'GET', '/api/v1/roles');
  const role = items<{ id: string; name: string }>(roles.body).find((r) => r.name === roleName);
  expect(role, `the baseline role ${roleName}`).toBeTruthy();
  const tag = roleName.split('/')[0].replace(/\s+/g, '').toLowerCase();
  const email = `e2e.${tag}${cacheKey ? `.${cacheKey.toLowerCase()}` : ''}.run5r1.${stamp.toLowerCase()}@acme.test`;
  const name = `${first} ${stamp}`;
  const password = `E2e-${stamp}-Run5-${tag}-Ok`;
  const allSites = siteIds === null;
  const invite = await apiJson<{ acceptPath: string }>(admin, 'POST', '/api/v1/users', {
    fullName: name, email, employeeNumber: null, roleId: role!.id, allSites, siteIds: siteIds ?? [], reason: `E2E Run 5 R1 ${roleName}`,
    primarySiteId: allSites ? null : siteIds![0],
  });
  expect(invite.status, JSON.stringify(invite.body)).toBe(201);
  const guest = await browser.newContext({ baseURL: test.info().project.use.baseURL });
  const g = await guest.newPage();
  await g.goto(invite.body.acceptPath);
  await expect(g.getByRole('heading', { name: 'Set up your account', level: 1 })).toBeVisible();
  await g.getByLabel(/^Full name/).fill(name);
  await g.getByLabel(/^New password/).fill(password);
  await g.getByLabel(/^Confirm new password/).fill(password);
  await g.locator('.wz-frame, .ww-formfoot').getByRole('button', { name: 'Next', exact: true }).first().click();
  const manual = (await g.getByTestId('manual-key').textContent())!.trim();
  const file = stateFile('acme', email);
  writeFileSync(file, manual);
  const step = Math.floor(Date.now() / 30000);
  writeFileSync(`${file}.step`, String(step)); // the next sign-in waits for a fresh step (support.freshCode)
  await g.getByLabel('Verification code').fill(totp(manual, step));
  await g.getByRole('button', { name: 'Verify code' }).click();
  await expect(g.getByTestId('recovery-codes').locator('li')).toHaveCount(10);
  await guest.close();
  expect(existsSync(file)).toBe(true);
  const person = { email, name, password };
  people.set(key, person);
  return person;
}

/** The Storeroom user of this run: baseline role Storeroom, North Plant only (no inventory.administer, override or work_orders.view_costs). */
export const storeroomUser = (admin: Page, browser: Browser, stamp: string, northId: string) => invitedPerson(admin, browser, 'Storeroom', stamp, 'Sam Storeroom', [northId]);
/** A second Administrator (all sites): approves a setting the first one drafted. */
export const secondAdmin = (admin: Page, browser: Browser, stamp: string) => invitedPerson(admin, browser, 'Administrator', stamp, 'Ada Admin2');
/** A Read-only/Auditor (inventory.view and inventory.export). */
export const auditor = (admin: Page, browser: Browser, stamp: string) => invitedPerson(admin, browser, 'Read-only/Auditor', stamp, 'Aud Auditor');
/** A Requester: holds no inventory.view (the role without the Parts menu group). */
export const requester = (admin: Page, browser: Browser, stamp: string) => invitedPerson(admin, browser, 'Requester', stamp, 'Rey Requester');

/** A context signed in as an invited person (optionally at a viewport size). */
export async function asPerson(browser: Browser, who: Person, viewport?: { width: number; height: number }): Promise<{ ctx: BrowserContext; page: Page }> {
  const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL, ...(viewport ? { viewport } : {}) });
  const page = await ctx.newPage();
  await signIn(page, 'acme', who.email, who.name, who.password);
  return { ctx, page };
}

// ------------------------------------------------------------------------------------------------ API with the client operation id

/** A fresh client operation id (the API keys idempotency on it; any printable text up to 200 characters). */
export const opId = () => `e2e-run5-${randomUUID()}`;

/** A write through the product API with the session cookie, the XSRF header and (for stock routes) X-Client-Operation-Id. */
export async function apiWrite<T>(page: Page, method: 'POST' | 'PUT', url: string, data: unknown, operationId?: string): Promise<{ status: number; body: T }> {
  const headers: Record<string, string> = { ...(await xsrf(page)) };
  if (operationId) headers['X-Client-Operation-Id'] = operationId;
  const res = await page.request.fetch(url, { method, data, headers });
  const text = await res.text();
  return { status: res.status(), body: (text ? JSON.parse(text) : null) as T };
}

// ------------------------------------------------------------------------------------------------ inventory shapes (camelCase of the records)

export type Unit = { id: string; code: string; name: string; active: boolean };
export type PartView = {
  id: string; partNumber: string; description: string; baseUnitId: string; baseUnitCode: string; shortCode: string; status: string;
  onHand: number; reserved: number; available: number; averageUnitCostUsd?: number; allowedTransitions: string[]; rowVersion: number;
};
export type PartRow = { id: string; partNumber: string; shortCode: string; status: string; onHand: number; available: number; averageUnitCostUsd?: number };
export type Location = { id: string; kind: string; siteId: string; parentId: string | null; code: string; name: string | null; isDefault: boolean; shortCode: string | null; status: string };
export type BinStock = { storeroomId: string; storeroomCode: string; binId: string; binCode: string; siteId: string; onHand: number; reserved: number; available: number };
export type LedgerRow = { id: string; kind: string; partId: string; partNumber: string; binId: string; binCode: string; quantityBase: number; reversesTransactionId: string | null; reversedById: string | null };
export type Settings = { allowNegativeStock: boolean; pendingDraft: { draftId: string; allowNegativeStock: boolean; draftedBy: string; draftedByName: string | null } | null };

/** A seeded unit of measure by code (default "each", scale 0). */
export async function unit(page: Page, code = 'each'): Promise<Unit> {
  const r = await apiJson<Unit[]>(page, 'GET', '/api/v1/inventory/units');
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  const u = items<Unit>(r.body).find((x) => x.code.toLowerCase() === code.toLowerCase());
  expect(u, `the seeded unit ${code}`).toBeTruthy();
  return u!;
}

/** A part through POST /parts (inventory.create on all sites: the administrator). */
export async function createPart(page: Page, partNumber: string, description: string, opts: { hazardous?: boolean; unitCode?: string } = {}): Promise<PartView> {
  const base = await unit(page, opts.unitCode ?? 'each');
  const r = await apiJson<PartView>(page, 'POST', '/api/v1/parts', {
    partNumber, description, manufacturer: null, manufacturerPartNumber: null, categoryId: null, baseUnitId: base.id, hazardous: opts.hazardous ?? false,
    shelfLifeDays: null, countTier: null, rowVersion: null,
  });
  expect(r.status, JSON.stringify(r.body)).toBe(201);
  return r.body;
}

export async function part(page: Page, id: string): Promise<PartView> {
  const r = await apiJson<PartView>(page, 'GET', `/api/v1/parts/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

/** GET /parts?q= (rows of every status). */
export async function partRows(page: Page, q: string): Promise<PartRow[]> {
  const r = await apiJson<unknown>(page, 'GET', `/api/v1/parts?q=${encodeURIComponent(q)}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items<PartRow>(r.body);
}

export async function partStock(page: Page, id: string): Promise<BinStock[]> {
  const r = await apiJson<unknown>(page, 'GET', `/api/v1/parts/${id}/stock`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items<BinStock>(r.body);
}

export async function ledger(page: Page, partId: string): Promise<LedgerRow[]> {
  const r = await apiJson<unknown>(page, 'GET', `/api/v1/inventory/transactions?partId=${partId}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items<LedgerRow>(r.body);
}

export async function locations(page: Page, query: string): Promise<Location[]> {
  const r = await apiJson<unknown>(page, 'GET', `/api/v1/inventory/locations?${query}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items<Location>(r.body);
}

/** The bins of a storeroom (the auto-created MAIN among them). */
export const binsOf = (page: Page, storeroomId: string) => locations(page, `parentId=${storeroomId}&kind=bin`);

/** A storeroom at the site through POST /inventory/locations; the server creates its bin MAIN. Returns the storeroom and MAIN. */
export async function createStoreroom(page: Page, siteId: string, code: string, name: string): Promise<{ room: Location; main: Location }> {
  const r = await apiJson<Location>(page, 'POST', '/api/v1/inventory/locations', { kind: 'storeroom', siteId, parentId: null, code, name, description: null, rowVersion: null });
  expect(r.status, JSON.stringify(r.body)).toBe(201);
  const bins = await binsOf(page, r.body.id);
  const mainBin = bins.find((b) => b.code === 'MAIN');
  expect(mainBin, 'a new storeroom gets bin MAIN').toBeTruthy();
  return { room: r.body, main: mainBin! };
}

/** Receive without PO through POST /inventory/stock/receive (X-Client-Operation-Id; reason as text). */
export async function receive(page: Page, partId: string, binId: string, quantity: number, opts: { unitCostUsd?: number; unitId?: string } = {}): Promise<{ transaction?: { transactionId?: string }; transactionId?: string }> {
  const r = await apiWrite<{ transaction?: { transactionId?: string }; transactionId?: string }>(page, 'POST', '/api/v1/inventory/stock/receive', {
    partId, binId, quantity, unitId: opts.unitId ?? null, unitCostUsd: opts.unitCostUsd ?? null, expiresOn: null, reasonCodeId: null,
    reasonText: 'E2E found stock', override: null,
  }, opId());
  expect(r.status, JSON.stringify(r.body)).toBe(201);
  return r.body;
}

export async function settings(page: Page): Promise<Settings> {
  const r = await apiJson<Settings>(page, 'GET', '/api/v1/inventory/settings');
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

/** Puts the negative-stock rule to a value: drafted by one administrator, approved by another (PUT -> 202 draft; POST approve). */
export async function setNegativeStock(drafter: Page, approver: Page, allow: boolean): Promise<void> {
  if ((await settings(drafter)).allowNegativeStock === allow && !(await settings(drafter)).pendingDraft) return;
  const d = await apiJson<{ draftId: string }>(drafter, 'PUT', '/api/v1/inventory/settings', { allowNegativeStock: allow, reason: 'E2E Run 5 R1 restore' });
  expect(d.status, JSON.stringify(d.body)).toBe(202);
  const a = await apiWrite(approver, 'POST', `/api/v1/inventory/settings/drafts/${d.body.draftId}/approve`, {});
  expect(a.status, JSON.stringify(a.body)).toBe(200);
  expect((await settings(drafter)).allowNegativeStock, 'the rule is back').toBe(allow);
}

// ------------------------------------------------------------------------------------------------ failed-request counter

type Failure = { url: string; status: number; method: string };

/**
 * Counts failed requests on a page (response >= 400 and requestfailed). Deliberate refusals are allow-listed by method, path and
 * status; check() attaches the counts to the test and expects zero unexpected failures.
 */
export function watch(page: Page) {
  const failures: Failure[] = [];
  let allowedSeen = 0;
  const allowed: { method: string; path: RegExp; status: number[] }[] = [];
  page.on('response', (r) => {
    if (r.status() < 400) return;
    const url = r.url();
    const method = r.request().method();
    if (allowed.some((a) => a.method === method && a.path.test(new URL(url).pathname) && a.status.includes(r.status()))) {
      allowedSeen += 1;
      return;
    }
    failures.push({ url, status: r.status(), method });
  });
  const answered = answeredOk(page); // Run 17 (F1950): a request Chrome reports cancelled AFTER a successful answer (an observation artifact of no-store fetches) is not a failed request
  page.on('requestfailed', (r) => {
    if (answered.has(r) && r.failure()?.errorText === 'net::ERR_ABORTED') return;
    if (/favicon/.test(r.url()) || r.url().startsWith('blob:') || r.url().startsWith('data:')) return;
    // Run 6 K334: a request a spec explicitly allow-listed with status 0 (a proven browser-side observation artifact) is counted as refused,
    // never silently: nothing is allowed unless a spec lists it
    if (allowed.some((a) => a.method === r.method() && a.path.test(new URL(r.url()).pathname) && a.status.includes(0))) {
      allowedSeen++;
      return;
    }
    failures.push({ url: r.url(), status: 0, method: r.method() });
  });
  return {
    allow: (method: string, path: RegExp, status: number[]) => allowed.push({ method, path, status }),
    check: async (where: string) => {
      const list = failures.splice(0);
      const refused = allowedSeen;
      allowedSeen = 0;
      console.log(`${where}: ${list.length} failed requests (${refused} allow-listed refusals)`);
      await test.info().attach(`failed requests: ${where}`, { body: JSON.stringify({ where, failed: list.length, allowListedRefusals: refused, list }, null, 2), contentType: 'application/json' });
      expect(list, `${where}: failed requests`).toEqual([]);
    },
  };
}

// ------------------------------------------------------------------------------------------------ screens (labels: r1_design.md section 10)

/** A button, link or tab by its visible name inside a scope. */
export const action = (scope: Locator, name: RegExp) =>
  scope.getByRole('button', { name }).or(scope.getByRole('link', { name })).or(scope.getByRole('tab', { name })).first();

export const partForm = (page: Page) => page.locator('form[data-ww-form="prt-form"]');
export const roomForm = (page: Page) => page.locator('form[data-ww-form="stk-room"]').first();

/** The adjust dialog (scr-stk-adjust, form stk-adjust): the dialog holding the form, else the form itself. */
export function adjustDialog(page: Page): Locator {
  const f = page.locator('form[data-ww-form="stk-adjust"]');
  return page.getByRole('dialog').filter({ has: f }).or(f).first();
}

/** The reverse dialog (form stk-reverse). */
export function reverseDialog(page: Page): Locator {
  const f = page.locator('form[data-ww-form="stk-reverse"]');
  return page.getByRole('dialog').filter({ has: f }).or(f).first();
}

/** The negative-stock settings panel on the ledger page (form stk-settings, or the region around it). */
export function settingsPanel(page: Page): Locator {
  const f = page.locator('form[data-ww-form="stk-settings"]');
  return main(page).locator('section, .ww-card, [role="region"]').filter({ has: f }).last()
    .or(main(page).getByRole('region', { name: /^Settings\b/ }))
    .or(f).first();
}

/** Opens a tab by its exact contract name (Overview, Stock by bin, Ledger, Used on, All movements, Negative stock overrides). */
export async function openTab(page: Page, name: string): Promise<void> {
  const re = new RegExp(`^${esc(name)}( \\(\\d+\\))?$`);
  await main(page).getByRole('tab', { name: re }).or(main(page).getByRole('link', { name: re })).or(main(page).getByRole('button', { name: re })).first().click();
  await page.waitForLoadState('networkidle');
}

/** Opens the Parts menu group when it is collapsed (groups are remembered per person). */
export async function openPartsGroup(page: Page): Promise<Locator> {
  const group = sidebar(page).getByRole('button', { name: 'Parts', exact: true });
  await expect(group, 'the Parts menu group').toBeVisible();
  if ((await group.getAttribute('aria-expanded')) === 'false') await group.click();
  await expect(group).toHaveAttribute('aria-expanded', 'true');
  return group;
}

/** Fills a field that is a select (first real option that is not Other) or a text box (the text). */
async function fillSelectOrText(field: Locator, text: string): Promise<void> {
  const tag = await field.evaluate((e) => e.tagName);
  if (tag === 'SELECT') {
    await expect.poll(async () => field.locator('option').evaluateAll((os) => os.filter((o) => (o as HTMLOptionElement).value !== '').length), { timeout: 15_000 }).toBeGreaterThan(0);
    const options = await field.locator('option').evaluateAll((os) => os.map((o) => ({ value: (o as HTMLOptionElement).value, label: (o.textContent ?? '').trim() })));
    const hit = options.find((o) => o.value !== '' && !/^other$/i.test(o.label) && !/^choose/i.test(o.label));
    expect(hit, 'a real reason option').toBeTruthy();
    await field.selectOption(hit!.value);
  } else {
    await field.fill(text);
  }
}

/** The movement reason ("Reason"; the mockup's receive variant "PO or reason" and scrap variant "Scrap reason" also match). */
export async function fillReason(scope: Locator, text = 'E2E Run 5 R1 reason'): Promise<void> {
  const field = scope.getByLabel(/^(PO or |Scrap )?reason\b/i).first();
  await expect(field).toBeVisible();
  // Run 5 R3 disclosed edit (K226): the dialog shows a free-text Reason until the reason list arrives, then a select; give the list
  // a few seconds before reading the field type (an organization without reason codes keeps the text box)
  await expect.poll(async () => field.evaluate((e) => e.tagName), { timeout: 5_000 }).toBe('SELECT').catch(() => undefined);
  await fillSelectOrText(field, text);
  // a reason list may leave a free-text note beside it; filling it is harmless
  const note = scope.getByLabel(/^Note\b/).first();
  if ((await note.count()) && (await note.isVisible())) await note.fill(text);
}

/** Chooses the movement mode (radio "Receive without PO" / "Adjust" / "Scrap", or a select labelled Action/Mode/Movement). */
export async function chooseMode(dialog: Locator, mode: 'receive' | 'adjust' | 'scrap'): Promise<void> {
  const name = mode === 'receive' ? /^Receive( without PO)?$/ : mode === 'adjust' ? /^Adjust$/ : /^Scrap$/;
  const radio = dialog.getByRole('radio', { name });
  if (await radio.count()) {
    await radio.first().check();
    return;
  }
  const tab = dialog.getByRole('tab', { name });
  if (await tab.count()) {
    await tab.first().click();
    return;
  }
  await selectByText(dialog.getByLabel(/^(Action|Mode|Movement|Type)\b/).first(), name);
}

/** Chooses the bin (select: the option naming the storeroom code and the bin code; typed picker: the bin code). */
export async function chooseBin(dialog: Locator, roomCode: string, binCode: string): Promise<void> {
  const field = dialog.getByLabel(/^Bin\b/).first();
  await expect(field).toBeVisible();
  if ((await field.evaluate((e) => e.tagName)) === 'SELECT') {
    await expect.poll(async () => field.locator('option').filter({ hasText: new RegExp(esc(roomCode)) }).count(), { timeout: 15_000 }).toBeGreaterThan(0);
    await selectByText(field, new RegExp(`${esc(roomCode)}.*\\b${esc(binCode)}\\b|\\b${esc(binCode)}\\b.*${esc(roomCode)}`));
  } else {
    await field.fill(`${roomCode} ${binCode}`);
    await dialog.page().getByRole('option', { name: new RegExp(esc(roomCode)) }).first().click();
  }
}

/**
 * Rows of main: table rows, or (phone/card layouts) the innermost list item or card. A card or list item that wraps a table or other
 * cards/items is never a row, so an assertion on a row reads that row's cells only.
 */
export const rows = (page: Page) =>
  main(page).locator('tbody tr, [role="row"]:not(thead *), li:not(:has(li, table, .ww-card)), .ww-card:not(:has(table, .ww-card, li))');

/** The list/table row (or card) holding a text. */
export const rowWith = (page: Page, text: string | RegExp) => rows(page).filter({ hasText: text }).first();

/**
 * The cell of a table row under a column header (desktop tables): finds the header index by name, then the row's cell at that index.
 * Falls back to the whole row text when the list is not a table.
 */
export async function cellUnder(page: Page, rowText: string, header: RegExp): Promise<string> {
  const table = main(page).locator('table').filter({ hasText: rowText }).first();
  if (await table.count()) {
    const headers = await table.locator('thead th, thead [role="columnheader"]').allTextContents();
    const i = headers.findIndex((h) => header.test(h.trim()));
    expect(i, `a column ${header}`).toBeGreaterThanOrEqual(0);
    return ((await table.locator('tbody tr').filter({ hasText: rowText }).first().locator('td, th').nth(i).textContent()) ?? '').trim();
  }
  return ((await rowWith(page, rowText).textContent()) ?? '').trim();
}

/** A quantity as the screen may draw it (12, 12.0, 12.0000; optional unit after it). */
export const qty = (n: number) => new RegExp(`(^|[^\\d.])${esc(String(n))}(\\.0{1,4})?(?![\\d.])`);

/** Searches the parts list when it offers a search box (q is sent to GET /parts). */
export async function searchParts(page: Page, text: string): Promise<void> {
  const box = main(page).getByRole('searchbox').or(main(page).getByLabel(/^Search\b/)).first();
  if (await box.count()) {
    await box.fill(text);
    await box.press('Enter').catch(() => undefined);
    await page.waitForLoadState('networkidle');
  }
}
