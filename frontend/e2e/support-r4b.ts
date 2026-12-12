import { existsSync, readFileSync, writeFileSync } from 'node:fs';
import { Browser, BrowserContext, Locator, Page, expect, test } from '@playwright/test';
import { devPassword, freshCode, signIn, stateFile } from './support';
import { apiJson } from './support-r2a';
import { TEMPLATES, StepDef, barUnit, cwp01, step, steps } from './support-r4a';

// Run 3 R4b E2E support (QA): API set-up around the technician screens (scr-wom-my-work at /work/my, scr-wom-execute at /work/:id,
// scr-sig-dialog), seeded organization acme: Avery Admin (admin@acme.test) builds the permit template, a published checklist with a
// safety panel (hazard, PPE, a permit item) and check/number/photo/signature steps, and an Approved order on CWP-01; Toni Tech
// (ops@x.test, technician at North Plant) works it. API shapes: backend Run3/R4bQa.cs D1-D13 (QA assumptions) on top of R4aQa C1-C14.

export const ADMIN = { email: 'admin@acme.test', name: 'Avery Admin' };
export const TECH = { email: 'ops@x.test', name: 'Toni Tech' };
export const PHOTO_MESSAGE = 'Photos must be JPEG or PNG. Set the phone camera to Most Compatible.';
export const PROBLEM = 'Seal leaking at drive end';

export const STEP_CHECK = 'Guard refitted';
export const STEP_NUMBER = 'Discharge pressure';
export const STEP_PHOTO = 'Photo of fitted seal';
export const STEP_SIGN = 'Technician sign-off';

export const main = (page: Page) => page.getByRole('main');

/** A browser context signed in as a person (optionally at a phone width; height 640 so "first screen" means something). */
export async function as(browser: Browser, who: { email: string; name: string }, width?: number): Promise<{ ctx: BrowserContext; page: Page }> {
  const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL, ...(width ? { viewport: { width, height: 640 } } : {}) });
  const page = await ctx.newPage();
  await signIn(page, 'acme', who.email, who.name);
  return { ctx, page };
}

/**
 * Sign-in with "This is a shared device" ticked (contract F62; the sign-in page's other labels unchanged). Same steps as
 * support.signIn otherwise (the authenticator key is in the state file from earlier runs).
 */
export async function signInShared(page: Page, who: { email: string; name: string }): Promise<void> {
  await page.goto('/sign-in?org=acme');
  await page.getByLabel('Email').fill(who.email);
  await page.getByLabel('Password').fill(devPassword());
  await page.getByRole('checkbox', { name: /shared device/i }).check();
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  const file = stateFile('acme', who.email);
  const enrol = page.getByRole('heading', { name: 'Set up multi-factor sign-in' });
  const code = page.getByRole('heading', { name: 'Enter authenticator code' });
  await expect(enrol.or(code)).toBeVisible();
  if (await enrol.isVisible()) {
    const key = (await page.getByTestId('manual-key').textContent())!.trim();
    writeFileSync(file, key);
    await page.getByLabel('Verification code').fill(await freshCode(page, file, key));
    await page.getByRole('button', { name: 'Verify code' }).click();
    await page.getByRole('button', { name: 'I have saved them' }).click();
  } else {
    if (!existsSync(file)) throw new Error(`No stored authenticator key for ${who.email}; reset the dev database (db-reset.ps1).`);
    await page.getByLabel('Authenticator code').fill(await freshCode(page, file, readFileSync(file, 'utf8').trim()));
    await page.getByRole('button', { name: 'Sign in' }).click();
  }
  await expect(page.getByRole('banner').getByRole('link', { name: `My account: ${who.name}` })).toBeVisible();
}

export async function userId(admin: Page, fullName: string): Promise<string> {
  const users = await apiJson<{ items: { id: string; fullName: string }[] }>(admin, 'GET', '/api/v1/users?pageSize=200');
  const u = users.body.items.find((x) => x.fullName === fullName);
  expect(u, fullName).toBeTruthy();
  return u!.id;
}

/** A permit template (R4a C12) made by the administrator; returns its id. */
export async function permitTemplate(admin: Page, name: string, legallyRequired: boolean): Promise<string> {
  const made = await apiJson<{ id: string }>(admin, 'POST', '/api/v1/checklists/permit-templates', { name, legallyRequired, validityHours: 8, requiresNumber: true, active: true });
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  return made.body.id;
}

type TemplateView = { id: string; versions: { id: string; state: string }[] };

/** A checklist template with steps AND safety items, published (R4a C1-C3); returns its id. */
export async function publishedWithSafety(admin: Page, name: string, defs: StepDef[], safetyItems: Record<string, unknown>[]): Promise<string> {
  const made = await apiJson<TemplateView>(admin, 'POST', TEMPLATES, { name, kind: 'checklist', description: 'E2E R4b template', producesInspectionRecord: false, attachments: [] });
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  const t = await apiJson<TemplateView>(admin, 'GET', `${TEMPLATES}/${made.body.id}`);
  const versionId = t.body.versions.find((v) => v.state === 'draft')!.id;
  const v = await apiJson<{ rowVersion: number }>(admin, 'GET', `${TEMPLATES}/${made.body.id}/versions/${versionId}`);
  const put = await apiJson<{ rowVersion: number }>(admin, 'PUT', `${TEMPLATES}/${made.body.id}/versions/${versionId}`,
    { changeNote: 'E2E R4b', steps: defs.map((s, i) => ({ ...s, sequence: i + 1 })), safetyItems, rowVersion: v.body.rowVersion });
  expect(put.status, JSON.stringify(put.body)).toBe(200);
  const pub = await apiJson(admin, 'POST', `${TEMPLATES}/${made.body.id}/versions/${versionId}/publish`, { rowVersion: put.body.rowVersion });
  expect(pub.status, JSON.stringify(pub.body)).toBe(200);
  return made.body.id;
}

export type Job = { id: string; number: string; title: string; permitName: string };

/**
 * The round's job: a legally required permit template, a published checklist (hazard, PPE, the permit; check, number in bar 0-10,
 * photo, signature steps) and an Approved order on CWP-01 with it (unassigned: Toni takes it from the queue unless assignTo is given).
 */
export async function job(admin: Page, stamp: string, title: string, opts: { assignTo?: string; stepsOnly?: StepDef[]; permit?: boolean } = {}): Promise<Job> {
  const permitName = `E2E R4b hot work permit ${stamp}`;
  const safety: Record<string, unknown>[] = [
    { kind: 'hazard', text: 'Stored pressure, hot surface', ppeValueId: null, permitTemplateId: null, documentRevisionId: null, required: true },
    { kind: 'ppe', text: 'Gloves, face shield, safety boots', ppeValueId: null, permitTemplateId: null, documentRevisionId: null, required: true },
  ];
  if (opts.permit !== false) {
    const pt = await permitTemplate(admin, permitName, true);
    safety.push({ kind: 'permit', text: permitName, ppeValueId: null, permitTemplateId: pt, documentRevisionId: null, required: true });
  }
  const bar = await barUnit(admin);
  const defs = opts.stepsOnly ?? [
    step('check', STEP_CHECK),
    step('number', STEP_NUMBER, { unitValueId: bar, minValue: 0, maxValue: 10 }),
    step('photo', STEP_PHOTO, { minCount: 1 }),
    step('signature', STEP_SIGN, { meaning: 'Completed' }),
  ];
  const template = await publishedWithSafety(admin, `E2E R4b seal job ${stamp} ${title.slice(0, 12)}`, defs, safety);
  const asset = await cwp01(admin);
  const lk = await apiJson<{ types: { valueId: string; code: string }[]; priorities: { valueId: string; code: string }[] }>(admin, 'GET', '/api/v1/work-orders/lookups');
  const type = lk.body.types.find((x) => x.code === 'routine_pm') ?? lk.body.types[0];
  const priority = lk.body.priorities.find((p) => p.code === 'urgent') ?? lk.body.priorities[0];
  const made = await apiJson<{ id: string; number: string; rowVersion: number }>(admin, 'POST', '/api/v1/work-orders', {
    title, description: PROBLEM, typeId: type.valueId, priorityId: priority.valueId, locationId: asset.locationId, assetIds: [asset.id], checklistTemplateIds: [template],
  });
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  const approved = await apiJson(admin, 'POST', `/api/v1/work-orders/${made.body.id}/transitions`, { transition: 'approve', rowVersion: made.body.rowVersion });
  expect(approved.status, JSON.stringify(approved.body)).toBe(200);
  if (opts.assignTo) {
    const assigned = await apiJson(admin, 'POST', `/api/v1/work-orders/${made.body.id}/assignments`, { userIds: [opts.assignTo], teamId: null, acknowledgeWarnings: true, reason: 'E2E set-up' });
    expect(assigned.status, JSON.stringify(assigned.body)).toBe(200);
  }
  return { id: made.body.id, number: made.body.number, title, permitName };
}

export type WoView = Record<string, unknown> & { status: string; rowVersion: number; safety?: { acknowledged?: boolean; permits?: { status: string }[] } };

export async function view(page: Page, id: string): Promise<WoView> {
  const res = await apiJson<WoView>(page, 'GET', `/api/v1/work-orders/${id}`);
  expect(res.status, JSON.stringify(res.body)).toBe(200);
  return res.body;
}

/** The step's result (and whether it carries a signature) as the API reports it - the out-of-band check after a UI action. */
export async function stepState(page: Page, id: string, label: string): Promise<{ result: string; signed: boolean; value: string | null }> {
  const s = (await steps(page, id)).all.find((x) => x.label === label) as (Record<string, unknown> & { result: string }) | undefined;
  expect(s, `step ${label}`).toBeTruthy();
  return { result: s!.result, signed: Boolean(s!['signatureId'] ?? s!['signature']), value: (s!['valueText'] as string | null) ?? null };
}

/** Acknowledges and adds a current permit through the API as the technician, then starts (for the screens that begin In progress). */
export async function startViaApi(tech: Page, j: Job): Promise<void> {
  const ack = await apiJson(tech, 'POST', `/api/v1/work-orders/${j.id}/safety-ack`, { occurredAt: null });
  expect(ack.status, JSON.stringify(ack.body)).toBeLessThan(300);
  const v = await view(tech, j.id);
  const items = ((v['safety'] as { items?: { kind: string; permitTemplateId: string | null }[] } | undefined)?.items ?? []).filter((i) => i.kind === 'permit');
  for (const p of items) {
    const now = Date.now();
    const added = await apiJson(tech, 'POST', `/api/v1/work-orders/${j.id}/permits`,
      { permitTemplateId: p.permitTemplateId, permitNumber: 'HW-0098', issuedAt: new Date(now - 60_000).toISOString(), expiresAt: new Date(now + 8 * 3_600_000).toISOString() });
    expect(added.status, JSON.stringify(added.body)).toBe(201);
  }
  const started = await apiJson(tech, 'POST', `/api/v1/work-orders/${j.id}/transitions`, { transition: 'start', rowVersion: (await view(tech, j.id)).rowVersion, gateReason: null });
  expect(started.status, JSON.stringify(started.body)).toBe(200);
}

/** The step's block on scr-wom-execute: a fieldset (or group) whose legend/label carries the step label. */
export function stepBlock(page: Page, label: string): Locator {
  return main(page).locator('fieldset, [role="group"]').filter({ hasText: label }).first();
}

/** Each step result is its own save (F56): click the block's Save button when the screen offers one (some inputs save on change). */
export async function saveIfOffered(block: Locator): Promise<void> {
  const save = block.getByRole('button', { name: /^Save( step)?$/ });
  if (await save.count()) await save.first().click();
}

/** Every visible button and link-button in main is at least 44 px tall (MOB-26-AC3, WOM-16-AC5). */
export async function tapTargets(page: Page, what: string): Promise<void> {
  const controls = main(page).locator('button:visible, a.ww-btn:visible, [role="tab"]:visible');
  const n = await controls.count();
  expect(n, `${what}: controls to measure`).toBeGreaterThan(0);
  for (let i = 0; i < n; i++) {
    const box = await controls.nth(i).boundingBox();
    if (!box) continue;
    expect(box.height, `${what}: control ${i} (${(await controls.nth(i).textContent())?.trim()}) at least 44 px`).toBeGreaterThanOrEqual(44);
  }
}

// ------------------------------------------------------------------------------------------------ image bytes (mirror of backend Images)

function segment(marker: number, payload: number[]): number[] {
  const len = payload.length + 2;
  return [0xff, marker, len >> 8, len & 0xff, ...payload];
}

const ascii = (s: string) => [...Buffer.from(s, 'ascii')];

/** A small JPEG the server's sniffer accepts (SOI, APP0 JFIF, DQT, SOF0, SOS, EOI), as backend Integration Images.Jpeg builds it. */
export function jpeg(): Buffer {
  return Buffer.from([
    0xff, 0xd8,
    ...segment(0xe0, [...ascii('JFIF\0'), 1, 1, 0, 0, 1, 0, 1, 0, 0]),
    ...segment(0xdb, [0, ...new Array(64).fill(1)]),
    ...segment(0xc0, [8, 0, 8, 0, 8, 1, 1, 0x11, 0]),
    ...segment(0xda, [1, 1, 0, 0, 0x3f, 0]),
    0x12, 0x34, 0x56, 0x78, 0x9a,
    0xff, 0xd9,
  ]);
}

/** A HEIC header (ftyp heic), as backend Images.Heic. */
export function heic(): Buffer {
  return Buffer.from([0, 0, 0, 0x18, ...ascii('ftypheic'), 0, 0, 0, 0, ...ascii('mif1heic'), 0, 0, 0, 0]);
}
