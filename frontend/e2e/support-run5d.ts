import { Page, expect } from '@playwright/test';
import { daysFromSiteToday } from './support-dates';
import { apiJson } from './support-r2a';
import { items } from './support-r2b';
import { cwp01 } from './support-r4a';
import { apiWrite, esc, opId } from './support-run5a';

// Run 5 R4b E2E support (QA): API set-up and out-of-band reads around counts (scr-cnt-list, scr-wiz-cycle-count, scr-cnt-review),
// calibration (scr-cal-list, scr-cal-record, the instrument flag on the asset), the stock_levels import, exports, Reorder off and vendor
// contact edit. Builds on support-run5a/5b/5c. Contract: Runs/Run5/work/dev_scratch/r4_design.md sections 0 (K227-K241), 4 (screens and
// copy) and 5 (API, fixed so tests are written first); JSON as the backend tests read it (Tests.Integration/Run5/R5R4Support.cs Q24-Q27).
// Every mutating call carries X-Client-Operation-Id. Set-up through the product API, never SQL; all data is synthetic.

export const BLIND_COPY = 'Blind count: the expected quantity is hidden.';
export const EMPTY_BIN_COPY = 'Enter 0 if the bin is empty.';
export const COUNT_STEPS = ['Step 1 of 4: Choose the count', 'Step 2 of 4: Count by scan', 'Step 3 of 4: Review variances', 'Step 4 of 4: Submit for approval'] as const;
/** Words the calibration screens never use (r4_design.md section 4). */
export const FORBIDDEN_CAL_WORDS = /\b(compliant|certified)\b/i;
/** Fixed past calibration date and a later next-due (no clock dependence beyond "not in the future"). */
export const PERFORMED_ON = '2026-11-02'; // r17-date-ok: a fixed date in the past (history), never compared with today
export const NEXT_DUE = daysFromSiteToday(180); // FX17-6: a future next-due relative to the site date (was a fixed day of May of the next year)
/** The labels a calibration status shows (asset calibrationStatus). */
export const CAL_STATUS_TEXT: Record<string, RegExp> = { current: /Current/, due_soon: /Due soon/, overdue: /Overdue/, never: /Never calibrated/ };

/** A bare quantity on screen that is not part of a longer token (digits, letters, dot): for "the counter never sees 137". */
export const bare = (n: number) => new RegExp(`(?<![\\w.])${esc(String(n))}(\\.0{1,4})?(?![\\w.])`);

/** Keys of a JSON value that name a system quantity (as R5R4Support.SystemQuantityKeys). */
export function systemQuantityKeys(value: unknown): string[] {
  const words = ['snapshot', 'expected', 'variance', 'systemquantity', 'systemqty'];
  const found = new Set<string>();
  const walk = (v: unknown) => {
    if (Array.isArray(v)) v.forEach(walk);
    else if (v && typeof v === 'object') for (const [k, x] of Object.entries(v)) { if (words.some((w) => k.toLowerCase().includes(w))) found.add(k); walk(x); }
  };
  walk(value);
  return [...found];
}

// ------------------------------------------------------------------------------------------------ counts

export type CountLine = { id: string; partId: string; partNumber?: string; binId: string; round: number; countedQuantity: number | null };
export type CountSheet = { id: string; number: string; state: string; blind: boolean; lines: CountLine[] };

export async function countsOf(page: Page, storeroomId: string): Promise<{ id: string; number: string; state: string }[]> {
  const r = await apiJson<unknown>(page, 'GET', `/api/v1/inventory/counts?storeroomId=${storeroomId}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items(r.body);
}

/** The raw counter view (GET /inventory/counts/{id}). */
export async function countRaw(page: Page, id: string): Promise<{ status: number; body: unknown }> {
  return apiJson<unknown>(page, 'GET', `/api/v1/inventory/counts/${id}`);
}

export async function countSheet(page: Page, id: string): Promise<CountSheet> {
  const r = await apiJson<CountSheet>(page, 'GET', `/api/v1/inventory/counts/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

export async function countReviewRaw(page: Page, id: string): Promise<{ status: number; body: unknown }> {
  return apiJson<unknown>(page, 'GET', `/api/v1/inventory/counts/${id}/review`);
}

export async function cancelCount(page: Page, id: string): Promise<void> {
  const r = await apiWrite(page, 'POST', `/api/v1/inventory/counts/${id}/cancel`, { reason: 'E2E Run 5 R4 tidy up' }, opId());
  expect(r.status, JSON.stringify(r.body)).toBe(200);
}

// ------------------------------------------------------------------------------------------------ calibration

export type CalRecord = { id: string; number: string; state: string; result: string; followUpWorkOrderId: string | null; rowVersion?: number };

/** A new asset of CWP-01's class at CWP-01's location (an instrument candidate; CWP-01 itself is left alone). */
export async function newAsset(admin: Page, tag: string, name: string): Promise<{ id: string; tag: string }> {
  const ref = await cwp01(admin);
  const d = await apiJson<{ classId: string; locationId: string }>(admin, 'GET', `/api/v1/assets/${ref.id}`);
  const r = await apiJson<{ id: string }>(admin, 'POST', '/api/v1/assets', {
    id: null, name, classId: d.body.classId, locationId: d.body.locationId, parentAssetId: null, tag, description: 'E2E Run 5 R4 synthetic instrument',
    manufacturer: 'E2E Gauges', model: 'PG-300', serialNumber: `SN-${tag}`, criticalityLevelId: null, safetyCritical: false, installDate: null, purchaseDate: null,
    purchaseCost: null, replacementValue: null, supplierName: null, catchAll: false, quickCreate: false, acknowledgedWarnings: ['naming_convention'], // Developer (K247): the synthetic name trips the naming convention warning
    clientTime: null, deviceId: null,
  });
  expect(r.status, JSON.stringify(r.body)).toBeLessThan(300);
  return { id: r.body.id, tag };
}

export async function asset(page: Page, id: string): Promise<{ id: string; tag: string; measuringInstrument?: boolean; calibrationStatus?: string }> {
  const r = await apiJson<{ id: string; tag: string; measuringInstrument?: boolean; calibrationStatus?: string }>(page, 'GET', `/api/v1/assets/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

/** PUT /assets/{id}/measuring-instrument (set-up only; the chain flags through the asset screen). */
export async function setInstrument(admin: Page, assetId: string, on = true): Promise<void> {
  const r = await apiWrite(admin, 'PUT', `/api/v1/assets/${assetId}/measuring-instrument`, { measuringInstrument: on }, opId());
  expect(r.status, JSON.stringify(r.body)).toBe(200);
}

export async function calRecord(page: Page, id: string): Promise<CalRecord> {
  const r = await apiJson<CalRecord>(page, 'GET', `/api/v1/inventory/calibration/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

export async function calibrationRows(page: Page): Promise<{ id?: string; assetId?: string; number?: string; status?: string }[]> {
  const r = await apiJson<unknown>(page, 'GET', '/api/v1/inventory/calibration');
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items(r.body);
}

/** A draft record through the API: provider (no performer user), one point in tolerance. */
export async function draftCalibration(admin: Page, assetId: string): Promise<CalRecord> {
  const r = await apiWrite<CalRecord>(admin, 'POST', '/api/v1/inventory/calibration', {
    assetId, performedOn: PERFORMED_ON, performedByUserId: null, provider: 'E2E Metrology (synthetic)', standardUsed: 'Dead-weight tester DW-7 (synthetic)',
    standardCertificateRef: 'STD-7781', certificateFileId: null, nextDue: NEXT_DUE, note: null, correctsRecordId: null,
    points: [{ nominalValue: 10, unit: 'bar', asFoundValue: 10.01, asLeftValue: null, tolerancePlus: 0.05, toleranceMinus: 0.05 }],
  }, opId());
  expect(r.status, JSON.stringify(r.body)).toBe(201);
  return r.body;
}

// ------------------------------------------------------------------------------------------------ reorder off, contacts, imports

export async function addContact(admin: Page, vendorId: string, name: string, role: string): Promise<void> {
  const r = await apiWrite(admin, 'POST', `/api/v1/purchasing/vendors/${vendorId}/contacts`, { name, role, email: null, phone: null, isPrimary: true, notes: null }, opId());
  expect(r.status, JSON.stringify(r.body)).toBe(201);
}

export async function importBatches(page: Page): Promise<{ id: string; fileName: string; status: string }[]> {
  const r = await apiJson<unknown>(page, 'GET', '/api/v1/imports?pageSize=200');
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items(r.body);
}

/** One CSV line in the template's column order (cells by column name; the rest empty; quotes when needed). */
export function csvLine(header: string[], cells: Record<string, string>): string {
  const q = (v: string) => (/[",\r\n]/.test(v) ? `"${v.replace(/"/g, '""')}"` : v);
  return header.map((h) => q(cells[h] ?? '')).join(',');
}
