// Run 8 WIRING ROUND W5b (QA Engineer, tests first, RED): helpers for the w5b-*.spec.ts files (K8-100 W5b list; K8-88,
// K8-89 (3), K8-93, K8-99 (1)(2), K8-39/K8-41; audit items 11-13 and 16). Every hop after sign-in is a TAP on the real
// screens (W2 shell, K8-89); the administrator's API (web 4430 cookie session) is only set-up and server truth.
//
// THE W5b CONTRACT (design/ui-spec/scr-mob-*.html is the sole UI source; texts copied exactly where a mockup shows them):
//   - scr-mob-asset (route /(app)/asset/[id]): h1 = the asset CODE ("AST-000142"), sub "Asset"; section "Details" with the
//     asset's name, location, class and status; history "History as of HH:MM" + rows, or - when the history was not
//     downloaded - "Not available offline" / "This asset history was not downloaded. Connect to see it, or use Download
//     more in Settings."; section "Documents". Reached by TAPPING the work order detail's asset line (K8-89 (3)) - the line
//     is a button/link whose name starts with the asset code - and by a Scan of the asset's code (MOB-12-AC1).
//   - scr-mob-scan (route /scan): h1 "Scan"; camera surface "Point the camera at a QR code or barcode" (a live camera view
//     when the camera is allowed); "Or type the code" (typed field testID ww-scan-code) + "Look up"; "Works offline against
//     the downloaded data."; camera refused: "Camera is off" + "Allow the camera in your phone settings to scan. You can
//     type the code now."; an asset code resolves to the Asset screen (K8-89 (3): "Scan resolves to Asset").
//   - scr-mob-closeout s2 "Blocked": "Cannot close yet" + the open required step named + "Fix checklist" - and NOTHING of
//     the quick closeout ("Use usual result", "Sign and close") while a required step is open (K8-99 (1)). The mockup's
//     "Failure code | Required" row is the failure-code picker's way in (MOB-24-R8-AC2).
//   - Failure-code picker (MOB-24-R8-AC2; no mockup of the open picker - testIDs are this contract, ruling asked): after
//     "Use usual result" on an order whose failure code the SERVER requires (closeoutRules.failureCodeRequired), BEFORE
//     Send, the screen says why - domain/closeoutPlan threeTapPlan's words "This work order type requires a failure code
//     before it closes." - and offers one picker per REQUIRED failure kind (server FailureRules.RequiredKinds and labels):
//     a tappable row testID ww-failure-<kind> (observed_failure, cause, failed_component, how_detected, remedy) whose
//     options are buttons testID ww-failure-option (the server's offered codes, GET /work-orders/failure-codes, downloaded).
//     Send is offered once every required kind is picked; the closeout op carries assetFailures for the order's asset line.
//   - scr-mob-request-new s3 "Created offline": "Saved as Draft A7F3" (K8-99 (2): the mockup wording, exactly).
//   - scr-mob-camera s4 "Upload queue": one card per photo with its state in words; a request photo whose request was
//     REFUSED by the server is HELD on the device with the server's reason - never deleted, never sent (K8-100).
//   - scr-mob-wipe s3 "Wiped": after an administrator's wipe the app shows only the removed screen (R8-41/K8-63 5 text
//     "This device was removed by your administrator"; the mockup's "Data on this device was removed" is accepted too).
import { randomBytes } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { expect, type Page } from '@playwright/test';
import { items, type Api, type Order } from './support-w1';
import { vis } from './support-w2';
import { lookupsAsync } from './support-w4b';

export const W5bScratch = '<WW_PRIVATE_WORK_DIR>/Runs/Run8/work/dev_scratch';

export function uuidV7(): string {
  const b = randomBytes(16);
  const ms = BigInt(Date.now());
  for (let i = 0; i < 6; i++) b[i] = Number((ms >> BigInt(8 * (5 - i))) & 0xffn);
  b[6] = (b[6] & 0x0f) | 0x70;
  b[8] = (b[8] & 0x3f) | 0x80;
  const h = b.toString('hex');
  return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
}

export function localDate(tz: string, days = 0): string {
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone: tz, year: 'numeric', month: '2-digit', day: '2-digit' }).formatToParts(new Date(Date.now() + days * 86_400_000));
  const v = (t: string) => parts.find(p => p.type === t)!.value;
  return `${v('year')}-${v('month')}-${v('day')}`;
}

/**
 * An Approved order of the given type CODE assigned to `userIds`, due two days ago (My day lists it), on `assetId`.
 * Used for the failure-code picker: the server's closeout level follows the type (corrective -> breakdown -> failure required).
 */
export async function typedOrderAsync(api: Api, userIds: string[], title: string, typeCode: string, assetId: string, locationId?: string): Promise<Order> {
  const lk = await lookupsAsync(api);
  const type = lk.types.find(x => x.code === typeCode);
  expect(type, `precondition: a work order type with code ${typeCode}: ${JSON.stringify(lk.types.map(t => t.code))}`).toBeDefined();
  const priority = lk.priorities.find(p => p.code === 'routine') ?? lk.priorities[0];
  const due = new Date(Date.now() - 2 * 86_400_000).toISOString().slice(0, 10);
  const made = await api<{ id: string; number: string; rowVersion: number }>('POST', '/api/v1/work-orders', {
    title, description: 'W5b wiring e2e (synthetic)', typeId: type!.valueId, priorityId: priority.valueId,
    locationId: locationId ?? lk.locations[0].id, dueDate: due, assetIds: [assetId],
  });
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  const approved = await api('POST', `/api/v1/work-orders/${made.body.id}/transitions`, { transition: 'approve', rowVersion: made.body.rowVersion });
  expect(approved.status, JSON.stringify(approved.body)).toBe(200);
  const assigned = await api('POST', `/api/v1/work-orders/${made.body.id}/assignments`, { userIds, teamId: null, acknowledgeWarnings: true, reason: 'E2E W5b set-up' });
  expect(assigned.status, JSON.stringify(assigned.body)).toBe(200);
  return { id: made.body.id, number: made.body.number, title };
}

export type CloseoutTruth = {
  status: string; level: string; failureRequired: boolean; requiredFailureKinds: string[];
  current: { finding: string; assetFailures?: { lineId?: string; observedFailureId?: string | null; causeId?: string | null }[] | null } | null;
};

export async function closeoutOf(api: Api, id: string): Promise<CloseoutTruth> {
  const r = await api<CloseoutTruth>('GET', `/api/v1/work-orders/${id}/closeout`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

/** The asset line on the work order detail, as a tappable control (K8-89 (3)). */
export function assetLine(page: Page, code: string) {
  const re = new RegExp(`^${code}\\b`);
  return vis(page.getByRole('button', { name: re }).or(page.getByRole('link', { name: re })));
}

/** The Asset screen (scr-mob-asset) is on screen for `code`: h1 = the code. */
export async function expectAssetScreenAsync(page: Page, code: string, name: string): Promise<void> {
  await expect(vis(page.getByRole('heading', { name: new RegExp(`^${code}\\b`) })), `scr-mob-asset h1 "${code}"`).toBeVisible({ timeout: 20_000 });
  await expect(vis(page.getByText('Details', { exact: true })), 'scr-mob-asset section "Details"').toBeVisible();
  await expect(vis(page.getByText(name, { exact: true })), `scr-mob-asset names the asset "${name}"`).toBeVisible();
  const history = vis(page.getByText(/^History as of \d{2}:\d{2}\.?$/).or(page.getByText('Not available offline', { exact: true })));
  await expect(history, 'scr-mob-asset history: "History as of HH:MM" or "Not available offline" - missing is shown as missing').toBeVisible();
}

export type QItem = { id: string; path: string; status: string; reasonCode: string; authorUserId?: string | null; userId?: string | null; recordLabel?: string | null };
export async function quarantineAsync(api: Api): Promise<QItem[]> {
  const q = await api<unknown>('GET', '/api/v1/devices/quarantine');
  expect(q.status, JSON.stringify(q.body)).toBe(200);
  return items<QItem>(q.body);
}

/** Dana Driver's badge (Operator and Driver; synthetic seed) from the dev scratch file - never printed. */
export function devBadge(): { code: string; pin: string } {
  const text = readFileSync(`${W5bScratch}/pw/dev_badge.txt`, 'utf8');
  const code = /^code:\s*(\S+)/m.exec(text)?.[1];
  const pin = /^pin:\s*(\S+)/m.exec(text)?.[1];
  expect(code && pin, 'precondition: the dev badge file holds a code and a pin').toBeTruthy();
  return { code: code!, pin: pin! };
}

/** Counts per web store partition (IndexedDB "wrenchwell-web-store[-<userId>]"): records and queued ops; -2 = could not be opened (deletion pending). */
export async function webPartitionsAsync(page: Page): Promise<{ name: string; records: number; ops: number }[]> {
  return page.evaluate(async () => {
    const dbs = (await indexedDB.databases()).map(d => d.name ?? '').filter(n => n.startsWith('wrenchwell-web-store'));
    const out: { name: string; records: number; ops: number }[] = [];
    for (const name of dbs) {
      // a database whose deletion is pending (blocked by an open connection) never opens: answered as -2 after 3 s, never a hang
      const db = await new Promise<IDBDatabase | null>(res => {
        const r = indexedDB.open(name);
        const t = setTimeout(() => res(null), 3_000);
        r.onsuccess = () => { clearTimeout(t); res(r.result); };
        r.onerror = () => { clearTimeout(t); res(null); };
      });
      if (db === null) { out.push({ name, records: -2, ops: -2 }); continue; }
      const count = (store: string) => new Promise<number>(res => {
        if (!db.objectStoreNames.contains(store)) { res(0); return; }
        const r = db.transaction(store, 'readonly').objectStore(store).count();
        r.onsuccess = () => res(r.result);
        r.onerror = () => res(-1);
      });
      out.push({ name, records: await count('record'), ops: await count('queue_op') });
      db.close();
    }
    return out;
  });
}
