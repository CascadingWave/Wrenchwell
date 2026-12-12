// Run 8 WIRING ROUND W4b (QA Engineer, tests first, RED): helpers for the w4b-*.spec.ts files (K8-85 audit items 10 and 16,
// K8-94 (4), K8-95 OPEN, K8-89 (4)). Every hop after sign-in is a TAP on the real screens (W2 shell, K8-89); the
// administrator's API (web 4430 cookie session) is only set-up and server truth.
//
// THE W4b CONTRACT (design/ui-spec/scr-mob-*.html is the sole UI source; texts copied exactly where a mockup shows them):
//   - Sync strip (scr-mob-myday s1, scr-mob-sync s1, every mm-sync): nothing waiting and online reads "All synced, 2 min ago"
//     -> /^All synced, (just now|\d+ min ago)$/ - never a raw ISO time ("Synced 2026-11-13T10:22:33.000Z") nor a clock time.
//   - My day offline (WOM-36-AC1): rows in scheduled (due) order; with nothing waiting the indicator reads "All sent".
//   - Draft label (scr-mob-request-new s3 "Saved as Draft A7F3", scr-mob-myday "Draft A7F3 ... Number assigned when sent",
//     MOB-08-R8-AC1): offline "Draft XXXX"; once the create op is APPLIED the same screen shows the server's number
//     (work order "WO-nnnnnn" / request referenceCode) and the Draft label is gone.
//   - MOB-08-R8-AC3: while a work order is a draft, an action that needs the server id (label / QR / print) is not offered
//     and the screen reads "Available when sent" (no mockup shows this text - the AC's words).
//   - MR8-19-AC4: an asset code not in the downloaded index offers a tappable "Pick from list" (button) listing the
//     downloaded assets ("<code> <name>"); tapping one fills the asset.
//   - scr-mob-closeout s2 "Blocked": "Cannot close yet", the open required step named, button "Fix checklist" -> Checklist.
//   - scr-mob-checklist s4 "Required step open": "<n> required steps are open" (1: "1 required step is open"), the open
//     steps named, button "Go to step <N>" (N = the first open required step's 1-based position) -> that step's result sheet.
import { expect, type Page } from '@playwright/test';
import { items, type Api, type Order } from './support-w1';
import { vis } from './support-w2';

export const AssetCode = 'AST-000005'; // seeded "Air handling unit 1", North Plant / Building A / Roof (synthetic seed)

export type Asset = { id: string; shortCode: string; name: string; locationId?: string };

export async function seededAssetAsync(api: Api, code = AssetCode): Promise<Asset> {
  const found = await api<{ items: Asset[] }>('GET', `/api/v1/assets?search=${code}&pageSize=5`);
  const asset = found.body.items.find(x => x.shortCode === code);
  expect(asset, `precondition: seeded asset ${code}: ${JSON.stringify(found.body)}`).toBeDefined();
  if (asset!.locationId === undefined) {
    const detail = await api<{ locationId: string }>('GET', `/api/v1/assets/${asset!.id}`);
    asset!.locationId = detail.body.locationId;
  }
  return asset!;
}

export type Lookups = {
  types: { valueId: string; code: string; label: string }[];
  priorities: { valueId: string; code: string; label: string }[];
  locations: { id: string; siteId: string; name: string }[];
};

export async function lookupsAsync(api: Api): Promise<Lookups> {
  const lk = await api<Lookups>('GET', '/api/v1/work-orders/lookups');
  expect(lk.status, JSON.stringify(lk.body)).toBe(200);
  return lk.body;
}

/**
 * An Approved order assigned to `userIds` that My day LISTS (due `dueDaysAgo` days ago, within the 30-day overdue window),
 * optionally carrying an asset (so the device downloads it, K8-67 2) and checklists (published template ids).
 */
export async function w4bOrderAsync(api: Api, userIds: string[], title: string,
  o: { dueDaysAgo?: number; assetId?: string; locationId?: string; checklistTemplateIds?: string[] } = {}): Promise<Order> {
  const lk = await lookupsAsync(api);
  const type = lk.types.find(x => x.code === 'routine_pm') ?? lk.types[0];
  const priority = lk.priorities.find(p => p.code === 'routine') ?? lk.priorities[0];
  const due = new Date(Date.now() - (o.dueDaysAgo ?? 2) * 86_400_000).toISOString().slice(0, 10);
  const made = await api<{ id: string; number: string; rowVersion: number }>('POST', '/api/v1/work-orders', {
    title, description: 'W4b wiring e2e (synthetic)', typeId: type.valueId, priorityId: priority.valueId,
    locationId: o.locationId ?? lk.locations[0].id, dueDate: due,
    ...(o.assetId !== undefined ? { assetIds: [o.assetId] } : {}),
    ...(o.checklistTemplateIds !== undefined ? { checklistTemplateIds: o.checklistTemplateIds } : {}),
  });
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  const approved = await api('POST', `/api/v1/work-orders/${made.body.id}/transitions`, { transition: 'approve', rowVersion: made.body.rowVersion });
  expect(approved.status, JSON.stringify(approved.body)).toBe(200);
  const assigned = await api('POST', `/api/v1/work-orders/${made.body.id}/assignments`, { userIds, teamId: null, acknowledgeWarnings: true, reason: 'E2E W4b set-up' });
  expect(assigned.status, JSON.stringify(assigned.body)).toBe(200);
  return { id: made.body.id, number: made.body.number, title };
}

/** A published checklist template whose steps are all REQUIRED 'check' steps (the frontend/e2e support-r4a shape). */
export async function publishedChecklistAsync(api: Api, name: string, labels: string[]): Promise<string> {
  type TemplateView = { id: string; versions: { id: string; state: string }[] };
  const T = '/api/v1/checklists/templates';
  const made = await api<TemplateView>('POST', T, { name, kind: 'checklist', description: 'E2E W4b template (synthetic)', producesInspectionRecord: false, attachments: [] });
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  const t = await api<TemplateView>('GET', `${T}/${made.body.id}`);
  const versionId = t.body.versions.find(v => v.state === 'draft')!.id;
  const v = await api<{ rowVersion: number }>('GET', `${T}/${made.body.id}/versions/${versionId}`);
  const steps = labels.map((label, i) => ({
    stepType: 'check', label, required: true, beforeStart: false, blockMode: null, repeatPerAsset: false, onFail: 'none',
    notifyRoleIds: [], notifyUserIds: [], sequence: i + 1,
  }));
  const put = await api<{ rowVersion: number }>('PUT', `${T}/${made.body.id}/versions/${versionId}`,
    { changeNote: 'E2E W4b', steps, safetyItems: [], rowVersion: v.body.rowVersion });
  expect(put.status, JSON.stringify(put.body)).toBe(200);
  const pub = await api('POST', `${T}/${made.body.id}/versions/${versionId}/publish`, { rowVersion: put.body.rowVersion });
  expect(pub.status, JSON.stringify(pub.body)).toBe(200);
  return made.body.id;
}

/** The visible sync strip's words (testID ww-sync-strip), without its "Details"/"Review" link. */
export async function stripTextAsync(page: Page): Promise<string> {
  const strip = vis(page.getByTestId('ww-sync-strip'));
  await expect(strip, 'the sync strip (mockup mm-sync) is on screen').toBeVisible({ timeout: 20_000 });
  const text = (await strip.innerText()).replace(/\s*(Details|Review)\s*$/, '').trim();
  return text;
}

/** The mockup wording of a synced strip ("All synced, 2 min ago"); under a minute "just now" (ruling asked). */
export const SyncedWords = /^All synced, (just now|\d+ min ago)$/;

/** The order's row titles on My day, in screen order (testID ww-myday-row). */
export async function myDayNumbersAsync(page: Page): Promise<string[]> {
  const rows = page.getByTestId('ww-myday-row').filter({ visible: true });
  const texts = await rows.allInnerTexts();
  return texts.map(t => /\bWO-\d+\b/.exec(t)?.[0] ?? '').filter(n => n.length > 0);
}

export async function requestOf(api: Api, id: string): Promise<{ status: number; referenceCode?: string }> {
  const r = await api<{ referenceCode?: string }>('GET', `/api/v1/requests/${id}`);
  return { status: r.status, referenceCode: r.body?.referenceCode };
}

export function itemsOf<T>(body: unknown): T[] { return items<T>(body); }
