import { existsSync, writeFileSync } from 'node:fs';
import { Browser, BrowserContext, Locator, Page, expect, test } from '@playwright/test';
import { signIn, stateFile, totp } from './support';
import { apiJson } from './support-r2a';
import { StepDef, cwp01, publishedTemplate, step } from './support-r4a';
import { main } from './support-r4b';

// Run 3 R6a E2E support (QA): API set-up and out-of-band reads around the closeout (scr-wom-closeout at /work/:id/closeout and
// /work-orders/:id/closeout), verify (scr-wom-verify at /work-orders/:id/verify) and the detail's cost panel. Seeded organization acme:
// Avery Admin (admin@acme.test) creates every order (so the creator rule excludes Avery from verifying), Toni Tech (ops@x.test) works it.
// acme has no Supervisor in the dev seed, so the independent verifier is a Supervisor/Approver invited through the API and set up through
// the invitation wizard once per run (flows-ux1 pattern). API shapes: backend Run3/R6aQa.cs H1-H13 (QA assumptions; the Developer rules at
// Gate 3 if they differ).

export const NOT_AVAILABLE = 'Not available';
export const PARTS_NOT_INCLUDED = 'Parts not included';
export const SIGNATURE_NEEDED = 'Signature needed';
export const VERIFICATION_NEEDED = 'Verification by a different person';

export type Person = { email: string; name: string; password: string };
export type Order = { id: string; number: string; title: string };

/** An Approved order on CWP-01 of a type (by code), assigned to the person (user id); optional planned flag and checklist template. */
export async function orderOn(admin: Page, title: string, assignTo: string, opts: { typeCode: string; plannedWork?: boolean | null; template?: string } = { typeCode: 'corrective' }): Promise<Order> {
  const asset = await cwp01(admin);
  const lk = await apiJson<{ types: { valueId: string; code: string }[]; priorities: { valueId: string; code: string }[] }>(admin, 'GET', '/api/v1/work-orders/lookups');
  const type = lk.body.types.find((x) => x.code === opts.typeCode);
  expect(type, `type ${opts.typeCode}`).toBeTruthy();
  const priority = lk.body.priorities.find((p) => p.code === 'routine') ?? lk.body.priorities[0];
  const made = await apiJson<{ id: string; number: string; rowVersion: number }>(admin, 'POST', '/api/v1/work-orders', {
    title, description: 'Seal leaking at drive end', typeId: type!.valueId, priorityId: priority.valueId, locationId: asset.locationId, assetIds: [asset.id],
    plannedWork: opts.plannedWork ?? null, ...(opts.template ? { checklistTemplateIds: [opts.template] } : {}),
  });
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  const approved = await apiJson(admin, 'POST', `/api/v1/work-orders/${made.body.id}/transitions`, { transition: 'approve', rowVersion: made.body.rowVersion });
  expect(approved.status, JSON.stringify(approved.body)).toBe(200);
  const assigned = await apiJson(admin, 'POST', `/api/v1/work-orders/${made.body.id}/assignments`, { userIds: [assignTo], teamId: null, acknowledgeWarnings: true, reason: 'E2E set-up' });
  expect(assigned.status, JSON.stringify(assigned.body)).toBe(200);
  return { id: made.body.id, number: made.body.number, title };
}

/** A published checklist of check steps only (a routine template with nothing to measure, photograph or sign). */
export async function checkOnlyTemplate(admin: Page, name: string, labels: string[]): Promise<string> {
  const defs: StepDef[] = labels.map((label) => step('check', label));
  return (await publishedTemplate(admin, name, 'checklist', defs)).id;
}

/** The person's own time on the order through the API (R5a E3). */
export async function addTimeViaApi(page: Page, id: string, hours: number): Promise<void> {
  const res = await apiJson(page, 'POST', `/api/v1/work-orders/${id}/time`, { userId: null, occurredAt: new Date().toISOString(), hours, note: 'Helped on the repair', lateReason: null });
  expect(res.status, JSON.stringify(res.body)).toBeLessThan(300);
}

export async function woView(page: Page, id: string): Promise<{ status: string; rowVersion: number; number: string }> {
  const res = await apiJson<{ status: string; rowVersion: number; number: string }>(page, 'GET', `/api/v1/work-orders/${id}`);
  expect(res.status, JSON.stringify(res.body)).toBe(200);
  return res.body;
}

export type CloseoutView = { current?: { finding?: string; state?: string; verificationMode?: string } | null; missing?: { code?: string; message?: string }[]; threeTap?: boolean };

export async function closeoutView(page: Page, id: string): Promise<CloseoutView> {
  const res = await apiJson<CloseoutView>(page, 'GET', `/api/v1/work-orders/${id}/closeout`);
  expect(res.status, JSON.stringify(res.body)).toBe(200);
  return res.body;
}

export type CostView = Record<string, unknown> & { laborCost?: number | null; partsCost?: number | null; totalCost?: number | null; entriesWithoutRate?: number };

export async function cost(page: Page, id: string): Promise<CostView> {
  const res = await apiJson<CostView>(page, 'GET', `/api/v1/work-orders/${id}/cost`);
  expect(res.status, JSON.stringify(res.body)).toBe(200);
  return res.body;
}

export async function assetDetail(page: Page, id: string): Promise<{ status: string }> {
  const res = await apiJson<{ status: string }>(page, 'GET', `/api/v1/assets/${id}`);
  expect(res.status).toBe(200);
  return res.body;
}

/** '$80.00' as the cost panel shows a USD amount (models-r6a usd). */
export function usd(v: number): string {
  return `$${v.toFixed(2)}`;
}

// ------------------------------------------------------------------------------------------------ the invited supervisor

let invited: Person | null = null;

/**
 * A Supervisor/Approver of acme for this run (invited through the API by the administrator, account set up through the invitation
 * wizard in a fresh context: name and password, authenticator enrolment with the key kept in the state file). Made once per run.
 */
export async function supervisor(admin: Page, browser: Browser, stamp: string): Promise<Person> {
  if (invited) return invited;
  const roles = await apiJson<unknown>(admin, 'GET', '/api/v1/roles');
  const list = (Array.isArray(roles.body) ? roles.body : (roles.body as { items: unknown[] }).items) as { id: string; name: string }[];
  const role = list.find((r) => r.name === 'Supervisor/Approver');
  expect(role, 'the baseline Supervisor/Approver role').toBeTruthy();
  const email = `e2e.sup.${stamp.toLowerCase()}@acme.test`;
  const name = `Sid Supervisor ${stamp}`;
  const password = `E2e-${stamp}-Verify-Ok`;
  const invite = await apiJson<{ acceptPath: string }>(admin, 'POST', '/api/v1/users',
    { fullName: name, email, employeeNumber: null, roleId: role!.id, allSites: true, siteIds: [], reason: 'E2E R6a independent verifier', primarySiteId: null });
  expect(invite.status, JSON.stringify(invite.body)).toBe(201);

  const guest = await browser.newContext({ baseURL: test.info().project.use.baseURL });
  const g = await guest.newPage();
  await g.goto(invite.body.acceptPath);
  await expect(g.getByRole('heading', { name: 'Set up your account', level: 1 })).toBeVisible();
  await g.getByLabel(/^Full name/).fill(name);
  await g.getByLabel(/^New password/).fill(password);
  await g.getByLabel(/^Confirm new password/).fill(password);
  await g.locator('.wz-frame, .ww-formfoot').getByRole('button', { name: 'Next', exact: true }).first().click();
  const key = (await g.getByTestId('manual-key').textContent())!.trim();
  const file = stateFile('acme', email);
  writeFileSync(file, key);
  const step = Math.floor(Date.now() / 30000);
  writeFileSync(`${file}.step`, String(step)); // the next sign-in waits for a fresh step (support.freshCode)
  await g.getByLabel('Verification code').fill(totp(key, step));
  await g.getByRole('button', { name: 'Verify code' }).click();
  await expect(g.getByTestId('recovery-codes').locator('li')).toHaveCount(10);
  await guest.close();
  expect(existsSync(file)).toBe(true);
  invited = { email, name, password };
  return invited;
}

/** A context signed in as the person (optionally at a phone size). */
export async function asPerson(browser: Browser, who: Person, viewport?: { width: number; height: number }): Promise<{ ctx: BrowserContext; page: Page }> {
  const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL, ...(viewport ? { viewport } : {}) });
  const page = await ctx.newPage();
  await signIn(page, 'acme', who.email, who.name, who.password);
  return { ctx, page };
}

// ------------------------------------------------------------------------------------------------ screens

/** The closeout form (page or bottom sheet) by its data-ww-form key. */
export function closeoutForm(page: Page): Locator {
  return page.locator('form[data-ww-form="wom-closeout"]').first();
}

/** The signature dialog (R4b scr-sig-dialog). */
export function sigDialog(page: Page): Locator {
  return page.getByRole('dialog').filter({ has: page.locator('form[data-ww-form="sig-dialog"]') }).first();
}

/** Chooses the first real option of a select (not the placeholder, not "Other"); returns its label. */
export async function pickFirst(select: Locator): Promise<string> {
  // the list loads when its dialog opens: wait for the real options before choosing (disclosed edit, R6a E2E race)
  await expect.poll(async () => await select.locator('option').evaluateAll((os) => os.filter((o) => (o as HTMLOptionElement).value !== '').length), { timeout: 15_000 }).toBeGreaterThan(0);
  const options = await select.locator('option').evaluateAll((os) => os.map((o) => ({ value: (o as HTMLOptionElement).value, label: (o.textContent ?? '').trim() })));
  const hit = options.find((o) => o.value !== '' && !/^other$/i.test(o.label) && !/^choose/i.test(o.label));
  expect(hit, `a real option in ${await select.getAttribute('id')}`).toBeTruthy();
  await select.selectOption(hit!.value);
  return hit!.label;
}

/** The "What is missing" list (an alert or a region named for it). */
export function missingList(page: Page): Locator {
  return main(page).getByRole('alert').or(main(page).getByRole('region', { name: /What is missing/i })).first();
}

/** Counts pointer-down events the page receives (installed before load; read with pointerDowns). */
export async function countPointers(page: Page): Promise<void> {
  await page.addInitScript(() => {
    const w = window as unknown as { __wwPointers: number };
    w.__wwPointers = 0;
    window.addEventListener('pointerdown', () => { w.__wwPointers += 1; }, true);
  });
}

export async function pointerDowns(page: Page): Promise<number> {
  return page.evaluate(() => (window as unknown as { __wwPointers?: number }).__wwPointers ?? 0);
}
