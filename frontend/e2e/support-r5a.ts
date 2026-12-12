import { Locator, Page, expect } from '@playwright/test';
import { apiJson } from './support-r2a';
import { firstSite } from './support-r2b';
import { cwp01 } from './support-r4a';
import { main } from './support-r4b';

// Run 3 R5a E2E support (QA): API set-up and out-of-band reads around the execute screen's new sections (time, downtime, parts,
// photos, asset history) and the planner's detail views. Seeded organization acme: Avery Admin (admin@acme.test) builds an Approved
// order on CWP-01 (North Plant, found by name) assigned to Toni Tech (ops@x.test). API shapes: backend Run3/R5aQa.cs E1-E15 (QA
// assumptions; the Developer rules at Gate 3 if they differ).

export const PARTS_NOTICE = 'Parts are listed here for the record. Stock is not tracked yet.';
export const NOT_TRACKED = 'Not tracked';

export type Order = { id: string; number: string; title: string };

/** An Approved order on CWP-01 at North Plant (estimate in hours), assigned to the person (by user id). No checklist, no safety panel. */
export async function order(admin: Page, title: string, assignTo: string, estimatedHours = 4): Promise<Order> {
  const north = await firstSite(admin);
  const asset = await cwp01(admin);
  const lk = await apiJson<{ types: { valueId: string; code: string }[]; priorities: { valueId: string; code: string }[] }>(admin, 'GET', '/api/v1/work-orders/lookups');
  const type = lk.body.types.find((x) => x.code === 'corrective') ?? lk.body.types[0];
  const priority = lk.body.priorities.find((p) => p.code === 'routine') ?? lk.body.priorities[0];
  const made = await apiJson<{ id: string; number: string; rowVersion: number; siteId: string }>(admin, 'POST', '/api/v1/work-orders', {
    title, description: 'Seal leaking at drive end', typeId: type.valueId, priorityId: priority.valueId, locationId: asset.locationId, assetIds: [asset.id], estimatedHours,
  });
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  expect(made.body.siteId, 'the order is at the seeded North Plant').toBe(north.id);
  const approved = await apiJson(admin, 'POST', `/api/v1/work-orders/${made.body.id}/transitions`, { transition: 'approve', rowVersion: made.body.rowVersion });
  expect(approved.status, JSON.stringify(approved.body)).toBe(200);
  const assigned = await apiJson(admin, 'POST', `/api/v1/work-orders/${made.body.id}/assignments`, { userIds: [assignTo], teamId: null, acknowledgeWarnings: true, reason: 'E2E set-up' });
  expect(assigned.status, JSON.stringify(assigned.body)).toBe(200);
  return { id: made.body.id, number: made.body.number, title };
}

/** Starts the order through the API as the technician (for specs that begin In progress). */
export async function startViaApi(tech: Page, id: string): Promise<void> {
  await apiJson(tech, 'POST', `/api/v1/work-orders/${id}/safety-ack`, { occurredAt: null }); // harmless when there is no panel
  const v = await apiJson<{ rowVersion: number }>(tech, 'GET', `/api/v1/work-orders/${id}`);
  const started = await apiJson(tech, 'POST', `/api/v1/work-orders/${id}/transitions`, { transition: 'start', rowVersion: v.body.rowVersion, gateReason: null });
  expect(started.status, JSON.stringify(started.body)).toBe(200);
}

export type TimeEntry = { id: string; userId: string; state: string; hours: number | null; lateEntry: boolean; corrections?: { newValues: Record<string, unknown>; reason: string }[] };
export type TimeView = { entries: TimeEntry[]; estimateHours?: number; actualHours?: number; varianceHours?: number; totals?: { estimateHours: number; actualHours: number; varianceHours: number } };

export async function time(page: Page, id: string): Promise<TimeView> {
  const res = await apiJson<TimeView | TimeEntry[]>(page, 'GET', `/api/v1/work-orders/${id}/time`);
  expect(res.status, JSON.stringify(res.body)).toBe(200);
  return Array.isArray(res.body) ? { entries: res.body } : { ...res.body, entries: res.body.entries ?? (res.body as unknown as { items: TimeEntry[] }).items ?? [] };
}

export type Interval = { startedAt: string; endedAt: string | null; sources: string[] };

export async function downtime(page: Page, id: string, assetId: string): Promise<Interval[]> {
  const res = await apiJson<unknown>(page, 'GET', `/api/v1/work-orders/${id}/downtime`);
  expect(res.status, JSON.stringify(res.body)).toBe(200);
  const b = res.body as { assets?: unknown[]; items?: unknown[] } | unknown[];
  const rows = (Array.isArray(b) ? b : b.assets ?? b.items ?? []) as { assetId: string; intervals: Interval[] }[];
  return rows.find((r) => r.assetId === assetId)?.intervals ?? [];
}

export async function partLines(page: Page, id: string): Promise<{ id: string; description: string; quantity: number; reviewFlag: boolean }[]> {
  const res = await apiJson<unknown>(page, 'GET', `/api/v1/work-orders/${id}/part-lines`);
  expect(res.status, JSON.stringify(res.body)).toBe(200);
  return (Array.isArray(res.body) ? res.body : (res.body as { items: unknown[] }).items) as { id: string; description: string; quantity: number; reviewFlag: boolean }[];
}

export async function attachments(page: Page, id: string): Promise<{ id: string; label: string; fileName: string }[]> {
  const res = await apiJson<unknown>(page, 'GET', `/api/v1/work-orders/${id}/attachments`);
  expect(res.status, JSON.stringify(res.body)).toBe(200);
  return (Array.isArray(res.body) ? res.body : (res.body as { items: unknown[] }).items) as { id: string; label: string; fileName: string }[];
}

/** A section of the execute or detail screen: a region (section with a heading) or a tab panel reached through its tab. */
export async function section(page: Page, name: RegExp): Promise<Locator> {
  const tabs = main(page).getByRole('tab', { name });
  const named0 = main(page).getByRole('region', { name });
  // wait for the screen to load: a matching tab or region exists (counting before the load picked the wrong panel)
  await expect.poll(async () => (await tabs.count()) + (await named0.count()), { timeout: 15_000 }).toBeGreaterThan(0);
  if (await tabs.count()) {
    await tabs.first().click();
    await expect(tabs.first()).toHaveAttribute('aria-selected', 'true');
  }
  // a named region wins; the open tab panel only when no region carries the name (never whichever comes first in the page)
  const named = main(page).getByRole('region', { name });
  const region = (await named.count()) ? named.first() : main(page).getByRole('tabpanel').first();
  await expect(region).toBeVisible();
  return region;
}

/** The dialog holding the form with this data-ww-form key. */
export function dialogForm(page: Page, key: string): Locator {
  return page.getByRole('dialog').filter({ has: page.locator(`form[data-ww-form="${key}"]`) }).first();
}

/** yyyy-mm-dd of a date some days back (local), for date inputs. */
export function daysAgo(n: number): string {
  const d = new Date(Date.now() - n * 86_400_000);
  const pad = (v: number) => String(v).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
}
