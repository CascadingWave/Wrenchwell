import { existsSync, writeFileSync } from 'node:fs';
import { Browser, Locator, Page, expect, test } from '@playwright/test';
import { stateFile, totp } from './support';
import { apiJson } from './support-r2a';
import { completeViaCloseout } from './support-r4a';
import { main } from './support-r4b';
import { startViaApi } from './support-r5a';
import { Person, woView } from './support-r6a';

// Run 3 R6b E2E support (QA): API set-up and out-of-band reads around the sealed order (scr-wom-detail Closed state with the Addenda list,
// scr-wom-closeout addendum mode at /work-orders/:id/addendum and reopen mode at /work-orders/:id/reopen, scr-wom-print at
// /work-orders/:id/print). Seeded organization acme: Avery Admin creates and closes orders, Toni Tech works them; the Planner/Scheduler and
// the Supervisor/Approver are invited through the API and set up through the invitation wizard once per run (support-r6a pattern). API
// shapes: backend Run3/R6bQa.cs H1-H10 (QA assumptions; the Developer rules at Gate 3 if they differ).

export const ADDENDUM_LABEL = 'Addendum';
export const COMMENT_LABEL = 'Comment (not an addendum)';
export const COMMENTS_AFTER_CLOSING = 'Comments after closing - not a correction';
export const REGULATED_ADDENDA_ONLY = 'Regulated records take addenda only';

export type Order = { id: string; number: string; title: string };

/** Items of a list answer (a bare array or {items}). */
export function items<T>(body: unknown): T[] {
  return (Array.isArray(body) ? body : ((body as { items?: T[] } | null)?.items ?? [])) as T[];
}

/**
 * A Closed order: created by the administrator (type by code, no asset, so no verification by a second person is needed), approved,
 * assigned to the technician, started and completed by them through the APIs (optionally with their own time), closed by the administrator.
 */
export async function closedOrder(admin: Page, tech: Page, techId: string, title: string, opts: { typeCode?: string; hours?: number } = {}): Promise<Order> {
  const lk = await apiJson<{ types: { valueId: string; code: string }[]; priorities: { valueId: string; code: string }[]; locations: { id: string }[] }>(admin, 'GET', '/api/v1/work-orders/lookups');
  const type = lk.body.types.find((x) => x.code === (opts.typeCode ?? 'routine_pm')) ?? lk.body.types[0];
  const priority = lk.body.priorities.find((p) => p.code === 'routine') ?? lk.body.priorities[0];
  const made = await apiJson<{ id: string; number: string; rowVersion: number }>(admin, 'POST', '/api/v1/work-orders',
    { title, description: 'Belt slipping on the conveyor drive', typeId: type.valueId, priorityId: priority.valueId, locationId: lk.body.locations[0].id });
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  const approved = await apiJson(admin, 'POST', `/api/v1/work-orders/${made.body.id}/transitions`, { transition: 'approve', rowVersion: made.body.rowVersion });
  expect(approved.status, JSON.stringify(approved.body)).toBe(200);
  const assigned = await apiJson(admin, 'POST', `/api/v1/work-orders/${made.body.id}/assignments`, { userIds: [techId], teamId: null, acknowledgeWarnings: true, reason: 'E2E set-up' });
  expect(assigned.status, JSON.stringify(assigned.body)).toBe(200);
  await startViaApi(tech, made.body.id);
  if (opts.hours) {
    const t = await apiJson(tech, 'POST', `/api/v1/work-orders/${made.body.id}/time`, { userId: null, occurredAt: new Date().toISOString(), hours: opts.hours, note: 'Fitted the belt', lateReason: null });
    expect(t.status, JSON.stringify(t.body)).toBeLessThan(300);
  }
  await completeViaCloseout(tech, made.body.id);
  if ((await woView(admin, made.body.id)).status !== 'closed') {
    const v = await woView(admin, made.body.id);
    const closed = await apiJson(admin, 'POST', `/api/v1/work-orders/${made.body.id}/close`, { rowVersion: v.rowVersion });
    expect(closed.status, JSON.stringify(closed.body)).toBe(200);
  }
  expect((await woView(admin, made.body.id)).status).toBe('closed');
  return { id: made.body.id, number: made.body.number, title };
}

/** An In progress order assigned to and started by the technician (routine type, no asset). */
// Run 16 regression finding (F1883, disclosed test edit): an optional siteId places the order at a location of that site (lookups.locations[0]
// can be at a site an earlier spec created, so an issue from a bin of the given site was refused with storeroom-other-site)
export async function inProgressOrder(admin: Page, tech: Page, techId: string, title: string, siteId?: string): Promise<Order> {
  const lk = await apiJson<{ types: { valueId: string; code: string }[]; priorities: { valueId: string; code: string }[]; locations: { id: string; siteId: string }[] }>(admin, 'GET', '/api/v1/work-orders/lookups');
  const location = siteId ? lk.body.locations.find((l) => l.siteId === siteId) : lk.body.locations[0];
  expect(location, `a work order location${siteId ? ' at the given site' : ''}`).toBeTruthy();
  const type = lk.body.types.find((x) => x.code === 'routine_pm') ?? lk.body.types[0];
  const made = await apiJson<{ id: string; number: string; rowVersion: number }>(admin, 'POST', '/api/v1/work-orders',
    { title, description: 'Belt slipping on the conveyor drive', typeId: type.valueId, priorityId: lk.body.priorities[0].valueId, locationId: location!.id });
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  const approved = await apiJson(admin, 'POST', `/api/v1/work-orders/${made.body.id}/transitions`, { transition: 'approve', rowVersion: made.body.rowVersion });
  expect(approved.status).toBe(200);
  const assigned = await apiJson(admin, 'POST', `/api/v1/work-orders/${made.body.id}/assignments`, { userIds: [techId], teamId: null, acknowledgeWarnings: true, reason: 'E2E set-up' });
  expect(assigned.status).toBe(200);
  await startViaApi(tech, made.body.id);
  return { id: made.body.id, number: made.body.number, title };
}

export async function addenda(page: Page, id: string): Promise<{ id: string; seq: number; reason: string; attachments?: unknown[]; correctionRequestId?: string | null }[]> {
  const res = await apiJson<unknown>(page, 'GET', `/api/v1/work-orders/${id}/addenda`);
  expect(res.status, JSON.stringify(res.body)).toBe(200);
  return items(res.body);
}

export async function correctionRequests(page: Page, id: string): Promise<{ id: string; status: string; reason: string }[]> {
  const res = await apiJson<unknown>(page, 'GET', `/api/v1/work-orders/${id}/correction-requests`);
  expect(res.status, JSON.stringify(res.body)).toBe(200);
  return items(res.body);
}

export async function followUps(page: Page, id: string): Promise<{ id: string; source?: string; title?: string }[]> {
  const res = await apiJson<unknown>(page, 'GET', `/api/v1/work-orders/${id}/follow-ups`);
  expect(res.status, JSON.stringify(res.body)).toBe(200);
  return items(res.body);
}

/** Sets the regulated flag of a type setting (PUT /work-orders/settings/types/{id}, the rest copied); returns the previous value. */
export async function setTypeRegulated(admin: Page, code: string, regulated: boolean): Promise<boolean> {
  const types = await apiJson<unknown>(admin, 'GET', '/api/v1/work-orders/settings/types');
  const t = items<Record<string, unknown>>(types.body).find((x) => x['code'] === code);
  expect(t, `type ${code}`).toBeTruthy();
  const previous = Boolean(t!['regulated']);
  const res = await apiJson(admin, 'PUT', `/api/v1/work-orders/settings/types/${t!['valueId']}`, {
    label: t!['label'], closeoutLevel: t!['closeoutLevel'], verificationRequired: t!['verificationRequired'], approvalRequired: t!['approvalRequired'],
    plannedDefault: t!['plannedDefault'], regulated, active: t!['active'], rowVersion: t!['rowVersion'],
  });
  expect(res.status, JSON.stringify(res.body)).toBe(200);
  return previous;
}

/** A comment on the order through the API (R5b). */
export async function commentViaApi(page: Page, id: string, body: string): Promise<void> {
  const res = await apiJson(page, 'POST', `/api/v1/work-orders/${id}/comments`, { body, visibility: 'internal', mentions: [], attachmentIds: [] });
  expect(res.status, JSON.stringify(res.body)).toBe(201);
}

// ------------------------------------------------------------------------------------------------ invited people (one per role per run)

const people = new Map<string, Person>();

/** A person of a baseline role of acme for this run, invited through the API and set up through the invitation wizard (support-r6a pattern). */
export async function invited(admin: Page, browser: Browser, roleName: string, stamp: string, first: string): Promise<Person> {
  const hit = people.get(roleName);
  if (hit) return hit;
  const roles = await apiJson<unknown>(admin, 'GET', '/api/v1/roles');
  const role = items<{ id: string; name: string }>(roles.body).find((r) => r.name === roleName);
  expect(role, `the baseline role ${roleName}`).toBeTruthy();
  const tag = roleName.split('/')[0].toLowerCase();
  const email = `e2e.${tag}.r6b.${stamp.toLowerCase()}@acme.test`;
  const name = `${first} ${stamp}`;
  const password = `E2e-${stamp}-R6b-${tag}-Ok`;
  const invite = await apiJson<{ acceptPath: string }>(admin, 'POST', '/api/v1/users',
    { fullName: name, email, employeeNumber: null, roleId: role!.id, allSites: true, siteIds: [], reason: `E2E R6b ${roleName}`, primarySiteId: null });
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
  writeFileSync(`${file}.step`, String(step));
  await g.getByLabel('Verification code').fill(totp(key, step));
  await g.getByRole('button', { name: 'Verify code' }).click();
  await expect(g.getByTestId('recovery-codes').locator('li')).toHaveCount(10);
  await guest.close();
  expect(existsSync(file)).toBe(true);
  const person = { email, name, password };
  people.set(roleName, person);
  return person;
}

// ------------------------------------------------------------------------------------------------ screens

/** The addendum form (scr-wom-closeout addendum mode) by its data-ww-form key (QA assumption: a key containing "addend"). */
export function addendumForm(page: Page): Locator {
  return page.locator('form[data-ww-form*="addend"]').first();
}

/** The reopen form (scr-wom-verify draws data-ww-form "wom-reopen"). */
export function reopenForm(page: Page): Locator {
  return page.locator('form[data-ww-form="wom-reopen"]').first();
}

/** A section of the detail or print view named by its heading (a region labelled by its h2, or the card holding the h2). */
export function card(page: Page, heading: string | RegExp): Locator {
  const name = typeof heading === 'string' ? new RegExp(`^${heading.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}`) : heading;
  return main(page).getByRole('region', { name }).or(main(page).locator('.ww-card, section').filter({ has: page.getByRole('heading', { name }) })).first();
}

/** A small JPEG (the R4b fixture bytes). */
export { jpeg } from './support-r4b';
