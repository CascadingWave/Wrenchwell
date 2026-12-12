import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { AssetDetailPage } from './asset-detail';
import { AssetDetail } from './models';

/**
 * Run 9 R2 frontend (QA, red first): the Attributes tab on the asset detail (PEN-17, spec 6), a new section of the existing AssetDetailPage
 * with tab id "t-attributes" labelled "Attributes" (needs only assets.view). API (spec 5): GET /assets/{id}/attributes?asOf= -> [{ code,
 * label, valueType, scale, protected, value, effectiveFrom, editKind, reason, recordedByName }]; GET /assets/{id}/attributes/{code}/history
 * -> rows (oldest first; a correction carries supersedesId and reason); POST /assets/{id}/attributes/{code} { value, effectiveFrom,
 * editKind ("changed" | "correction"), reason } with X-Client-Operation-Id (assets.edit).
 * Screen contract (QA readings): per attribute row two actions "Changed on" and "Correct (was wrong from the start)" (aria-label may add the
 * attribute label); dialogs are forms data-ww-form="attr-changed" (Value, Effective from; Save) and data-ww-form="attr-correct" (Value,
 * Reason; Save correction; the effective date is the corrected row's, shown read-only). A decimal of scale 2 refuses "22.505" at the field
 * ("allows 2 decimal places"); a correction without a reason is refused at the field ("Say why the old value was wrong."). A protected
 * attribute shows "Set by a person only".
 */

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Eli Editor', email: 'eli.editor@acme.test' }, organization: ORG, permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const ASSET: AssetDetail = {
  id: 'a1', shortCode: 'AST-000003', tag: 'RTU-3', name: 'Rooftop unit 3', description: null, classId: 'c-rtu', className: 'Rooftop units', namingConvention: null,
  locationId: 'l1', locationPath: 'Plant 1 / Roof', siteId: 's1', siteName: 'Plant 1', siteTimeZone: 'America/Chicago', parent: null, children: [],
  manufacturer: null, model: null, serialNumber: null, criticalityLevelId: null, criticalityLabel: null, criticalityConsequence: null,
  safetyCritical: false, status: 'in_service', outOfServiceReason: null, outOfServiceSince: null, retiredAt: null, retiredByName: null, retirementReason: null,
  disposalDate: null, disposalMethod: null, disposalValue: null, installDate: null, purchaseDate: null, purchaseCost: null, replacementValue: null, supplierName: null,
  isCatchAll: false, needsCompletion: false, createdAt: '2026-01-01T14:00:00Z', createdByName: 'Pat Planner', updatedAt: '2026-01-01T14:00:00Z', updatedByName: 'Pat Planner',
  rowVersion: 1, tagHistory: [], statusHistory: [], downtime: [], totalDowntimeHours: 0, packFlags: [], availablePackFlags: [],
  downtimeRate: { assetRate: null, assetRateFrom: null, classRate: null, effectiveRate: null, effectiveSource: null, history: [] },
  restriction: { restricted: false, roleNames: [], userHoldsRole: false, reason: null }, transfers: [], dataQuality: [],
  permissions: { canEdit: true, canChangeStatus: true, canRetire: true, canDispose: true, canRequestTransfer: true, canSetRate: true, canSetFlags: true, canReactivate: true, readOnlyReason: null },
};

const ATTRS = [
  { code: 'full_charge', label: 'Full charge (lb)', valueType: 'decimal', scale: 2, protected: false, value: '22.50', effectiveFrom: '2026-01-01', editKind: 'correction',
    reason: 'Nameplate misread; photo attached', recordedByName: 'Eli Editor' },
  { code: 'refrigerant_type', label: 'Refrigerant type', valueType: 'choice', scale: null, protected: true, value: 'R-410A', effectiveFrom: '2026-01-01', editKind: 'changed', reason: null, recordedByName: 'Eli Editor' },
];
const HISTORY = [
  { id: 'h1', value: '25.00', effectiveFrom: '2026-01-01', editKind: 'changed', reason: null, supersedesId: null, recordedByName: 'Pat Planner', recordedAt: '2026-01-01T15:00:00Z' },
  { id: 'h2', value: '22.50', effectiveFrom: '2026-01-01', editKind: 'correction', reason: 'Nameplate misread; photo attached', supersedesId: 'h1', recordedByName: 'Eli Editor', recordedAt: '2026-05-02T15:00:00Z' },
];

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const buttons = (root: ParentNode, name: RegExp) => [...root.querySelectorAll('button')].filter((b) => name.test(b.getAttribute('aria-label') || text(b))) as HTMLButtonElement[];

function field(root: ParentNode, label: RegExp): HTMLInputElement | null {
  for (const l of [...root.querySelectorAll('label')]) {
    if (!label.test(text(l))) continue;
    const id = l.getAttribute('for');
    const c = id ? (root.querySelector(`[id="${id}"]`) ?? l.ownerDocument.getElementById(id)) : l.querySelector('input, select, textarea');
    if (c) return c as HTMLInputElement;
  }
  return null;
}

function fill(root: ParentNode, label: RegExp, value: string): void {
  const c = field(root, label);
  if (!c) throw new Error(`no field labelled ${label}`);
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

function form(key: string): HTMLFormElement {
  const f = document.querySelector(`form[data-ww-form="${key}"]`);
  if (!f) throw new Error(`no form ${key}`);
  return f as HTMLFormElement;
}

const TABLE: Record<string, unknown> = {
  '/api/v1/assets/a1': ASSET, '/api/v1/assets/a1/attributes': ATTRS, '/api/v1/assets/a1/attributes/full_charge/history': HISTORY,
};

async function settle(h: { detectChanges(): void }, http: HttpTestingController): Promise<void> {
  for (let i = 0; i < 10; i++) {
    await tick();
    h.detectChanges();
    for (const r of http.match((x) => x.method === 'GET' && path(x) in TABLE)) r.flush(TABLE[path(r.request)] as object);
  }
}

async function request(http: HttpTestingController, url: string, method: string, h: { detectChanges(): void }): Promise<TestRequest> {
  for (let i = 0; i < 60; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick();
    h.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function open(permissions: string[]) {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'assets/:id', component: AssetDetailPage }])] });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  const h = await RouterTestingHarness.create();
  await h.navigateByUrl('/assets/a1');
  await settle(h, http);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

const section = (el: HTMLElement) => el.querySelector('#t-attributes') as HTMLElement | null;
const rowOf = (el: HTMLElement, label: string) => [...(section(el)?.querySelectorAll('tbody tr') ?? [])].find((r) => text(r).includes(label)) as HTMLElement | undefined;
const EDITOR = ['assets.view', 'assets.edit'];

describe('asset detail: Attributes tab (PEN-17)', () => {
  it('ATTR_TAB_GivenAttributes_WhenOpened_ThenTabAndValueInForceWithEffectiveDateKindAndReason', async () => {
    const { el } = await open(['assets.view']);
    const tabs = [...el.querySelectorAll('nav.ww-tabs a')].map((a) => text(a));
    expect(tabs).toContain('Attributes');
    const row = rowOf(el, 'Full charge (lb)');
    expect(row, 'a row per attribute').toBeTruthy();
    for (const v of ['22.50', '2026-01-01', 'Nameplate misread; photo attached']) expect(text(row)).toContain(v);
    expect(text(row)).toMatch(/Correct(ion|ed)/);
  });

  it('ATTR_TAB_GivenViewOnly_WhenOpened_ThenNoChangeOrCorrectAction', async () => {
    const { el } = await open(['assets.view']);
    const row = rowOf(el, 'Full charge (lb)')!;
    for (const name of [/^Changed on/, /^Correct \(was wrong from the start\)/]) {
      const b = buttons(row, name)[0];
      expect(!b || b.disabled).toBe(true);
    }
  });

  it('ATTR_TAB_PEN17_AC1_GivenHistory_WhenOpened_ThenOldRowStillListedBesideTheCorrection', async () => {
    const { el, h, http } = await open(EDITOR);
    const historyButton = buttons(rowOf(el, 'Full charge (lb)')!, /History/)[0];
    historyButton?.click();
    await settle(h, http);
    const all = text(section(el));
    expect(all).toContain('25.00');
    expect(all).toContain('22.50');
  });

  it('ATTR_CHANGED_PEN17_AC2_GivenChangedOnDate_WhenSaved_ThenPostsChangedKindWithTheDate', async () => {
    const { el, h, http } = await open(EDITOR);
    buttons(rowOf(el, 'Full charge (lb)')!, /^Changed on/)[0]!.click();
    await settle(h, http);
    const f = form('attr-changed');
    fill(f, /^Value/, '30.00');
    fill(f, /^Effective from/, '2026-09-01');
    await settle(h, http);
    buttons(f, /^Save$/)[0]!.click();
    await settle(h, http);
    const req = await request(http, '/api/v1/assets/a1/attributes/full_charge', 'POST', h);
    expect(req.request.body).toEqual(expect.objectContaining({ value: '30.00', effectiveFrom: '2026-09-01', editKind: 'changed' }));
    expect(req.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
  });

  it('ATTR_CORRECT_PEN17_AC1_GivenCorrection_WhenSaved_ThenPostsCorrectionWithReasonAndTheOriginalDate', async () => {
    const { el, h, http } = await open(EDITOR);
    buttons(rowOf(el, 'Full charge (lb)')!, /^Correct \(was wrong from the start\)/)[0]!.click();
    await settle(h, http);
    const f = form('attr-correct');
    expect(text(f)).toContain('2026-01-01');
    fill(f, /^Value/, '22.40');
    fill(f, /^Reason/, 'Nameplate photo re-read by the supervisor');
    await settle(h, http);
    buttons(f, /^Save correction$/)[0]!.click();
    await settle(h, http);
    const req = await request(http, '/api/v1/assets/a1/attributes/full_charge', 'POST', h);
    expect(req.request.body).toEqual(expect.objectContaining({ value: '22.40', effectiveFrom: '2026-01-01', editKind: 'correction', reason: 'Nameplate photo re-read by the supervisor' }));
  });

  it('ATTR_CORRECT_PEN17_AC3_GivenNoReason_WhenSaved_ThenRefusedAtTheFieldAndNothingSent', async () => {
    const { el, h, http } = await open(EDITOR);
    buttons(rowOf(el, 'Full charge (lb)')!, /^Correct \(was wrong from the start\)/)[0]!.click();
    await settle(h, http);
    const f = form('attr-correct');
    fill(f, /^Value/, '22.40');
    await settle(h, http);
    buttons(f, /^Save correction$/)[0]!.click();
    await settle(h, http);
    expect(field(f, /^Reason/)!.getAttribute('aria-invalid')).toBe('true');
    expect(text(f)).toContain('Say why the old value was wrong.');
    http.expectNone((r) => r.method === 'POST' && path(r) === '/api/v1/assets/a1/attributes/full_charge');
  });

  it('ATTR_CHANGED_PEN17_AC3_GivenThreeDecimalsAtScaleTwo_WhenSaved_ThenRefusedAtTheFieldAndNothingSent', async () => {
    const { el, h, http } = await open(EDITOR);
    buttons(rowOf(el, 'Full charge (lb)')!, /^Changed on/)[0]!.click();
    await settle(h, http);
    const f = form('attr-changed');
    fill(f, /^Value/, '22.505');
    fill(f, /^Effective from/, '2026-10-01');
    await settle(h, http);
    buttons(f, /^Save$/)[0]!.click();
    await settle(h, http);
    expect(field(f, /^Value/)!.getAttribute('aria-invalid')).toBe('true');
    expect(text(f)).toMatch(/allows 2 decimal places/);
    http.expectNone((r) => r.method === 'POST' && path(r) === '/api/v1/assets/a1/attributes/full_charge');
  });

  it('ATTR_CHANGED_PEN17_AC3_GivenDateTaken_WhenServerAnswers409_ThenTheMessageIsShown', async () => {
    const { el, h, http } = await open(EDITOR);
    buttons(rowOf(el, 'Full charge (lb)')!, /^Changed on/)[0]!.click();
    await settle(h, http);
    const f = form('attr-changed');
    fill(f, /^Value/, '30.00');
    fill(f, /^Effective from/, '2026-09-01');
    await settle(h, http);
    buttons(f, /^Save$/)[0]!.click();
    await settle(h, http);
    (await request(http, '/api/v1/assets/a1/attributes/full_charge', 'POST', h)).flush(
      { status: 409, code: 'attribute_effective_date_taken', detail: 'A value is already recorded for this date. Correct it instead.' }, { status: 409, statusText: 'Conflict' });
    await settle(h, http);
    expect(text(document.body)).toContain('A value is already recorded for this date. Correct it instead.');
  });

  it('ATTR_TAB_GivenProtectedAttribute_WhenOpened_ThenMarkedSetByAPersonOnly', async () => {
    const { el } = await open(EDITOR);
    expect(text(rowOf(el, 'Refrigerant type'))).toContain('Set by a person only');
  });
});
