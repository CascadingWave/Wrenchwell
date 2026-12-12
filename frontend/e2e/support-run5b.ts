import { randomBytes } from 'node:crypto';
import { Locator, Page, expect } from '@playwright/test';
import { apiJson, xsrf } from './support-r2a';
import { firstSite, items, selectByText } from './support-r2b';
import { cwp01, publishedTemplate, step } from './support-r4a';
import { userId } from './support-r4b';
import { order, startViaApi } from './support-r5a';
import { Location, TECH, apiWrite, binsOf, createPart, createStoreroom, esc, locations, main, opId, receive } from './support-run5a';

// Run 5 R2b E2E support (QA): API set-up and out-of-band reads around the work order parts panel (scr-wo-parts-panel), Parts to review
// (scr-prt-review), stock transfers (scr-stk-transfer-form), the PM form parts fieldset, the asset parts list and the readiness panel.
// Builds on support-run5a.ts (people, apiWrite with X-Client-Operation-Id, parts, storerooms, receive, watch). Contract: Runs/Run5/work/
// dev_scratch/r2_design.md (binding; section 9 holds the visible labels). API shapes as built: ExecutionEndpoints.cs (part-lines),
// InventoryEndpoints.cs (review), InventoryCatalogEndpoints.cs (alternates, attachments, transfers), PartLineContracts.cs, TransferService.cs,
// PartReviewService.cs. Data is set up through the product API with a signed-in session, never SQL. All data is synthetic.

// ------------------------------------------------------------------------------------------------ shapes (camelCase of the records)

export type LineStock = { state: string; available: number | null; short: number | null; text: string };
export type PartLine = {
  id: string; workOrderId: string; description: string; quantity: number; unit: string | null; state: string; nonCatalogue: boolean; reviewFlag: boolean;
  partId: string | null; partNumber: string | null; shortCode: string | null; hazardous: boolean; sdsFileId: string | null; storeroomId: string | null;
  binId: string | null; reservedQuantity: number; backorderQuantity: number; issuedQuantity: number; returnedQuantity: number; stock: LineStock | null;
  allowedActions: string[] | null; reviewState: string | null;
};
export type ReviewRow = { lineId: string; workOrderId: string; number: string; description: string; quantity: number; reviewState: string; partId: string | null; critical: boolean };
export type TransferLine = { id: string; partId: string; partNumber: string; fromBinId: string; toBinId: string; quantityShipped: number; quantityReceived: number | null; shortfall: number | null; shortfallReason: string | null };
export type Transfer = { id: string; number: string; state: string; fromStoreroomId: string; toStoreroomId: string; lines: TransferLine[]; allowedActions: string[]; receiveBlockedReason: string | null };
export type Readiness = { overall: string; forced?: boolean; components?: { key: string; state: string; reason?: string | null }[] };

/** The exact server texts the screens show (TransferService.NeedsDestination, ReservationService readiness reasons). */
export const NEEDS_DESTINATION = 'Needs transfer permission at the destination site';
export const PARTS_SHORT_ONE = 'Parts short: 1 line';

// ------------------------------------------------------------------------------------------------ stock in the site's default storeroom

/**
 * The storeroom a line without its own storeroom reserves from (ReservationService.DefaultStoreroomAsync: the default storeroom of the
 * site, else the lowest code), and its bin MAIN (else its first active bin). A UI-added line has no storeroom, so the panel tests put
 * their stock here and nothing depends on which storeroom earlier runs made default. Creates one when the site has none.
 */
export async function defaultRoom(admin: Page, siteId: string, stamp: string): Promise<{ room: Location; bin: Location }> {
  const rooms = (await locations(admin, `siteId=${siteId}&kind=storeroom`)).filter((r) => r.status === 'active');
  let room = rooms.find((r) => r.isDefault) ?? [...rooms].sort((a, b) => a.code.toLowerCase().localeCompare(b.code.toLowerCase()))[0];
  if (!room) room = (await createStoreroom(admin, siteId, `R5D${stamp.toUpperCase()}`.slice(0, 24), `E2E default store ${stamp}`)).room;
  const bins = (await binsOf(admin, room.id)).filter((b) => b.status === 'active');
  const bin = bins.find((b) => b.code === 'MAIN') ?? bins[0];
  expect(bin, `an active bin in the default storeroom ${room.code}`).toBeTruthy();
  return { room, bin: bin! };
}

/** A new part (optionally hazardous) with `quantity` on hand in the North Plant default storeroom (receive without PO, 4.00 USD). */
export async function stockedDefault(admin: Page, number: string, description: string, quantity: number, stamp: string, opts: { hazardous?: boolean } = {}) {
  const site = await firstSite(admin);
  const p = await createPart(admin, number, description, { hazardous: opts.hazardous });
  const { room, bin } = await defaultRoom(admin, site.id, stamp);
  if (quantity > 0) await receive(admin, p.id, bin.id, quantity, { unitCostUsd: 4 });
  return { p, room, bin, site };
}

/** A minimal PDF (synthetic text). */
export const pdf = (text: string) => Buffer.from(`%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\n% ${text}\ntrailer << /Root 1 0 R >>\n%%EOF\n`, 'ascii');

/** Uploads a safety data sheet to the part (POST /parts/{id}/attachments, multipart: file, kind sds, title). */
export async function uploadSds(admin: Page, partId: string, title: string): Promise<void> {
  const res = await admin.request.post(`/api/v1/parts/${partId}/attachments`, {
    headers: await xsrf(admin),
    multipart: { file: { name: 'sds.pdf', mimeType: 'application/pdf', buffer: pdf(title) }, kind: 'sds', title, isPrimary: 'false' },
  });
  expect(res.status(), await res.text()).toBe(201);
}

/** An alternate pair added by the administrator (POST /parts/{id}/alternates); not approved. */
export async function addAlternate(admin: Page, partId: string, alternatePartId: string): Promise<void> {
  const r = await apiWrite(admin, 'POST', `/api/v1/parts/${partId}/alternates`, { alternatePartId, direction: 'both', note: 'E2E Run 5 R2 alternate' });
  expect(r.status, JSON.stringify(r.body)).toBe(201);
}

// ------------------------------------------------------------------------------------------------ work orders and part lines

/** An Approved order on CWP-01 (North Plant) assigned to Toni Tech, created by the administrator (support-r5a.order). */
export async function techOrder(admin: Page, title: string) {
  return order(admin, title, await userId(admin, TECH.name));
}

/** The same, started by Toni Tech through the API (In progress; the parts panel takes lines). */
export async function startedOrder(admin: Page, tech: Page, title: string) {
  const o = await techOrder(admin, title);
  await startViaApi(tech, o.id);
  return o;
}

export async function partLines(page: Page, workOrderId: string): Promise<PartLine[]> {
  const r = await apiJson<unknown>(page, 'GET', `/api/v1/work-orders/${workOrderId}/part-lines`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items<PartLine>(r.body);
}

export async function lineOf(page: Page, workOrderId: string, lineId: string): Promise<PartLine> {
  const l = (await partLines(page, workOrderId)).find((x) => x.id === lineId);
  expect(l, `the part line ${lineId}`).toBeTruthy();
  return l!;
}

/** A catalogue line through POST /work-orders/{id}/part-lines (storeroom explicit when given; reserve at once when asked). */
export async function catalogueLine(page: Page, workOrderId: string, partId: string, quantity: number, opts: { storeroomId?: string; reserve?: boolean } = {}): Promise<PartLine> {
  const r = await apiWrite<PartLine>(page, 'POST', `/api/v1/work-orders/${workOrderId}/part-lines`, {
    workOrderAssetId: null, itemRef: null, description: null, quantity, unit: null, unitCostUsd: null, nonCatalogue: false,
    partId, unitId: null, storeroomId: opts.storeroomId ?? null, reserve: opts.reserve ?? false,
  }, opId());
  expect(r.status, JSON.stringify(r.body)).toBe(201);
  return r.body;
}

/** A non-catalogue (text) line: flagged for review (Parts to review). */
export async function textLine(page: Page, workOrderId: string, description: string, quantity = 1): Promise<PartLine> {
  const r = await apiWrite<PartLine>(page, 'POST', `/api/v1/work-orders/${workOrderId}/part-lines`, {
    workOrderAssetId: null, itemRef: null, description, quantity, unit: 'each', unitCostUsd: null, nonCatalogue: true,
  });
  expect(r.status, JSON.stringify(r.body)).toBe(201);
  return r.body;
}

/** Cancels the order through POST /work-orders/{id}/transitions (the first cancel reason of the lookups). */
export async function cancelOrder(admin: Page, workOrderId: string): Promise<void> {
  const lk = await apiJson<{ cancelReasons: { valueId: string }[] }>(admin, 'GET', '/api/v1/work-orders/lookups');
  expect(lk.body.cancelReasons.length, 'a cancel reason').toBeGreaterThan(0);
  const v = await apiJson<{ rowVersion: number }>(admin, 'GET', `/api/v1/work-orders/${workOrderId}`);
  const r = await apiJson(admin, 'POST', `/api/v1/work-orders/${workOrderId}/transitions`, {
    transition: 'cancel', rowVersion: v.body.rowVersion, reasonId: lk.body.cancelReasons[0].valueId, reasonText: 'E2E Run 5 R2 raised twice',
  });
  expect(r.status, JSON.stringify(r.body)).toBe(200);
}

export async function readiness(page: Page, workOrderId: string): Promise<Readiness> {
  const r = await apiJson<Readiness>(page, 'GET', `/api/v1/scheduling/work-orders/${workOrderId}/readiness`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

// ------------------------------------------------------------------------------------------------ parts to review

export async function reviewRows(page: Page, state: 'open' | 'decided'): Promise<ReviewRow[]> {
  const r = await apiJson<unknown>(page, 'GET', `/api/v1/inventory/review?state=${state}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items<ReviewRow>(r.body);
}

// ------------------------------------------------------------------------------------------------ transfers

export async function transfer(page: Page, id: string): Promise<Transfer> {
  const r = await apiJson<Transfer>(page, 'GET', `/api/v1/inventory/transfers/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

export async function transfersOfPart(page: Page, partId: string): Promise<{ id: string; number: string; state: string }[]> {
  const r = await apiJson<unknown>(page, 'GET', `/api/v1/inventory/transfers?partId=${partId}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items<{ id: string; number: string; state: string }>(r.body);
}

/** A draft transfer of one line through POST /inventory/transfers, then shipped (X-Client-Operation-Id). */
export async function shippedTransfer(admin: Page, from: { room: Location; bin: Location }, to: { room: Location; bin: Location }, partId: string, quantity: number): Promise<Transfer> {
  const made = await apiWrite<Transfer>(admin, 'POST', '/api/v1/inventory/transfers', {
    fromStoreroomId: from.room.id, toStoreroomId: to.room.id, reference: 'E2E Run 5 R2', note: null, rowVersion: null,
    lines: [{ lineId: null, partId, fromBinId: from.bin.id, toBinId: to.bin.id, quantity }],
  });
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  const shipped = await apiWrite<Transfer>(admin, 'POST', `/api/v1/inventory/transfers/${made.body.id}/ship`, {}, opId());
  expect(shipped.status, JSON.stringify(shipped.body)).toBe(200);
  expect(shipped.body.state).toBe('in_transit');
  return shipped.body;
}

/** Cancels an in-transit transfer (compensating rows at the source); used to tidy up. */
export async function cancelTransfer(admin: Page, id: string): Promise<void> {
  const r = await apiWrite(admin, 'POST', `/api/v1/inventory/transfers/${id}/cancel`, { reason: 'E2E Run 5 R2 tidy up' }, opId());
  expect(r.status, JSON.stringify(r.body)).toBe(200);
}

/**
 * A second acme site for the cross-site cases, found by its fixed name or created once (POST /sites, 200 {id}); reused across runs so
 * the site list does not grow per run.
 */
export async function siteB(admin: Page): Promise<{ id: string; name: string }> {
  const name = 'E2E Run 5 Site B';
  const list = await apiJson<unknown>(admin, 'GET', `/api/v1/sites?search=${encodeURIComponent(name)}`);
  const hit = items<{ id: string; name: string; status?: string }>(list.body).find((s) => s.name === name);
  if (hit) return { id: hit.id, name };
  const r = await apiJson<{ id: string }>(admin, 'POST', '/api/v1/sites', {
    name, shortCode: 'E2E-R5-B', addressLine1: '1 Synthetic Way', addressLine2: null, city: 'Testville', region: null, postalCode: null, country: 'US',
    timeZone: 'America/Chicago', contactName: null, contactDetails: null,
  });
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return { id: r.body.id, name };
}

// ------------------------------------------------------------------------------------------------ PM and asset parts list

export function uuidV7(): string {
  const b = randomBytes(16);
  const ms = BigInt(Date.now());
  for (let i = 0; i < 6; i++) b[i] = Number((ms >> BigInt(8 * (5 - i))) & 0xffn);
  b[6] = (b[6] & 0x0f) | 0x70;
  b[8] = (b[8] & 0x3f) | 0x80;
  const h = b.toString('hex');
  return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
}

export type PmView = { id: string; name: string; state: string; rowVersion: number; partLines?: { itemCode: string | null; description: string; quantity: number; partId?: string | null }[] };

export async function pmView(page: Page, id: string): Promise<PmView> {
  const r = await apiJson<PmView>(page, 'GET', `/api/v1/scheduling/pm/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

/** A draft PM on CWP-01 with a meter trigger on "Running hours" and no part lines (the Run 4 R4 API body). */
export async function draftPm(admin: Page, name: string): Promise<string> {
  const asset = await cwp01(admin);
  const meters = await apiJson<{ meters: { id: string; name: string }[] }>(admin, 'GET', `/api/v1/assets/${asset.id}/meters`);
  const meter = meters.body.meters.find((m) => m.name === 'Running hours');
  expect(meter, 'the seeded meter "Running hours" on CWP-01').toBeTruthy();
  const plan = await publishedTemplate(admin, `${name} plan`, 'checklist', [step('check', 'Bearing temperature normal')]);
  const lk = await apiJson<{ types: { valueId: string; label: string }[]; priorities: { valueId: string; code: string }[] }>(admin, 'GET', '/api/v1/work-orders/lookups');
  const detail = await apiJson<{ siteId: string }>(admin, 'GET', `/api/v1/assets/${asset.id}`);
  const schedule = {
    name, description: 'E2E synthetic PM (Run 5 R2)', kind: 'maintenance',
    workOrderTypeId: (lk.body.types.find((t) => /Routine PM/.test(t.label)) ?? lk.body.types[0]).valueId,
    priorityId: (lk.body.priorities.find((p) => p.code === 'routine') ?? lk.body.priorities[0]).valueId, checklistTemplateId: plan.id, workOrderTemplateId: null,
    procedureRevision: 'Rev A', estimatedHours: 1, assigneeTeamId: null, leadTimeDays: 7, autoApprove: null, openOrderPolicy: 'create_new', seasonMonths: null,
    activeFrom: null, activeTo: null, regulated: false, hardMaxValue: null, hardMaxUnit: null, earliestAllowedValue: null, earliestAllowedUnit: null, sourceCitation: null,
    intervalEffectiveDate: null, hardMaxAction: null, earlyCompletionRule: null,
    targets: [{ targetType: 'asset', assetId: asset.id, assetClassId: null, locationId: null, siteId: detail.body.siteId }],
    triggers: [{ id: null, kind: 'meter', calendar: null, params: { meterId: meter!.id, intervalValue: 500, countFrom: 'actual_reading', leadValue: 7, suppressWhileOpen: true }, active: true }],
    parentPmScheduleId: null, exclusionRoll: 'forward', partLines: [],
  };
  const made = await apiJson<{ id: string }>(admin, 'POST', '/api/v1/scheduling/pm', { id: uuidV7(), schedule });
  expect(made.status, JSON.stringify(made.body)).toBeLessThan(300);
  return made.body.id;
}

export type BomRow = { id: string; partDescription: string; quantity: number; partId: string | null };

export async function bom(page: Page, assetId: string): Promise<BomRow[]> {
  const r = await apiJson<unknown>(page, 'GET', `/api/v1/assets/${assetId}/bom`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items<BomRow>(r.body);
}

/** A free-text parts list line on the asset (POST /assets/{id}/bom). */
export async function bomLine(admin: Page, assetId: string, partDescription: string): Promise<BomRow> {
  const r = await apiJson<BomRow>(admin, 'POST', `/api/v1/assets/${assetId}/bom`, { partDescription, quantity: 2, note: 'E2E Run 5 R2' });
  expect(r.status, JSON.stringify(r.body)).toBe(201);
  return r.body;
}

// ------------------------------------------------------------------------------------------------ screens (labels: r2_design.md section 9)

/** The dialog holding the form with this data-ww-form key, else the form itself (inline layouts). */
export function formScope(page: Page, key: string): Locator {
  const f = page.locator(`form[data-ww-form="${key}"]`);
  return page.getByRole('dialog').filter({ has: f }).or(f).first();
}

export const addPartDialog = (page: Page) => formScope(page, 'wom-part-line');
export const issueDialog = (page: Page) => formScope(page, 'wo-part-issue');
export const returnDialog = (page: Page) => formScope(page, 'wo-part-return');
export const substituteDialog = (page: Page) => formScope(page, 'wo-part-substitute');
export const transferForm = (page: Page) => page.locator('form[data-ww-form="stk-transfer"]').first();

/** The panel row of a part line: the innermost list item or table row holding the text (part number or description). */
export const lineRow = (scope: Locator, text: string | RegExp) => scope.locator('tbody tr, li:not(:has(li))').filter({ hasText: text }).first();

/** A button of a line by its visible name (the accessible name may add the part, e.g. "Reserve: E2E-..."). */
export const lineButton = (row: Locator, name: string) => row.getByRole('button', { name: new RegExp(`^${esc(name)}(\\b|:|$)`) }).first();

/**
 * Picks a catalogue part in a typeahead or select: a select chooses the option naming the part number; a text box (combobox) is filled
 * with the query (part number or P- code), then the listed option naming the part number is chosen, or Enter is pressed when the field
 * lists no option (datalist or exact code). The scope must show the part number afterwards.
 */
export async function pickPart(scope: Locator, label: RegExp, query: string, partNumber: string): Promise<void> {
  const page = scope.page();
  const field = scope.getByLabel(label).first();
  await expect(field, `the part picker ${label}`).toBeVisible();
  if ((await field.evaluate((e) => e.tagName)) === 'SELECT') {
    await expect.poll(async () => field.locator('option').filter({ hasText: new RegExp(esc(partNumber)) }).count(), { timeout: 15_000 }).toBeGreaterThan(0);
    await selectByText(field, new RegExp(esc(partNumber)));
    return;
  }
  await field.fill(query);
  const option = page.getByRole('option', { name: new RegExp(esc(partNumber)) }).first();
  const listed = await option.waitFor({ state: 'visible', timeout: 10_000 }).then(() => true).catch(() => false);
  if (listed) await option.click();
  else await field.press('Enter');
  await expect(scope, 'the chosen part').toContainText(partNumber);
}

/** The catalogue field of the Add part dialog ("Catalogue part", or a field naming the scan/typed code). */
export const CATALOGUE_FIELD = /^(Catalogue part|Part from catalogue|Find a part|Scan or type)/i;
/** The part picker of a row or dialog (Parts to review, asset parts list, PM line, transfer line, substitute). */
export const PART_FIELD = /^(Choose a part|Catalogue part|Pick from catalogue|Part|Alternate part)\b/i; // Developer: + the PM line picker label

/** Chooses a bin in a select whose options name the storeroom code and the bin code, under a label (Bin, From bin, To bin). */
export async function chooseBinIn(scope: Locator, label: RegExp, roomCode: string, binCode: string): Promise<void> {
  const field = scope.getByLabel(label).first();
  await expect(field).toBeVisible();
  if ((await field.evaluate((e) => e.tagName)) === 'SELECT') {
    const re = new RegExp(`${esc(roomCode)}.*\\b${esc(binCode)}\\b|\\b${esc(binCode)}\\b.*${esc(roomCode)}|^\\s*${esc(binCode)}\\b`);
    await expect.poll(async () => field.locator('option').filter({ hasText: re }).count(), { timeout: 15_000 }).toBeGreaterThan(0);
    await selectByText(field, re);
  } else {
    await field.fill(`${roomCode} ${binCode}`);
    await scope.page().getByRole('option', { name: new RegExp(esc(binCode)) }).first().click();
  }
}

/** Selects a storeroom by its code in a select labelled From storeroom / To storeroom. */
export async function chooseRoom(scope: Locator, label: RegExp, roomCode: string): Promise<void> {
  const field = scope.getByLabel(label).first();
  await expect(field).toBeVisible();
  await expect.poll(async () => field.locator('option').filter({ hasText: new RegExp(esc(roomCode)) }).count(), { timeout: 15_000 }).toBeGreaterThan(0);
  await selectByText(field, new RegExp(esc(roomCode)));
}

/** The Parts section of the execute screen or the detail (a tab or region named Parts). */
export async function partsPanel(page: Page): Promise<Locator> {
  const tabs = main(page).getByRole('tab', { name: /^Parts\b/ });
  const regions = main(page).getByRole('region', { name: /^Parts\b/ });
  await expect.poll(async () => (await tabs.count()) + (await regions.count()), { timeout: 15_000, message: 'a Parts tab or region' }).toBeGreaterThan(0);
  if (await tabs.count()) await tabs.first().click();
  const region = (await regions.count()) ? regions.first() : main(page).getByRole('tabpanel').first();
  await expect(region).toBeVisible();
  return region;
}

/** The Readiness panel on the work order detail (as Run 4 R6b). */
export async function readinessPanel(page: Page, workOrderId: string): Promise<Locator> {
  await page.goto(`/work-orders/${workOrderId}`);
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
  await expect(main(page).getByRole('heading', { name: /^Readiness$/ }).first(), 'the Readiness panel').toBeVisible();
  return main(page).locator('section, .ww-card, aside, details').filter({ has: page.getByRole('heading', { name: /^Readiness$/ }) }).last();
}

/** Clicks the confirming button of a dialog (or scope) by name, the last match (the opener elsewhere on the page is not in the scope). */
export async function confirm(scope: Locator, name: RegExp): Promise<void> {
  await scope.getByRole('button', { name }).last().click();
}


