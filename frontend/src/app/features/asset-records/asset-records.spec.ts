import { Component, Type } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { AssetAddPage } from '../assets/asset-add';
import { AssetLookups } from '../assets/models';
import { AssetClassFields } from './class-fields';
import { AssetCost } from './cost';
import { AssetDocuments } from './documents';
import {
  AssetBomView, AssetClassFieldsView, AssetDocumentsView, AssetWarrantiesView, CostOfOwnershipView, DocumentRow, revisionText, sizeText, validateBom,
  validateFields, validateUpload, validateWarranty,
} from './models';
import { AssetPartsList } from './parts-list';
import { AssetWarranties } from './warranties';
import { Toast } from '../../shell/toast';

const RULES = { extensions: ['.pdf', '.png', '.jpg', '.jpeg', '.csv', '.txt'], contentTypes: ['application/pdf'], maxBytes: 26214400, citation: 'Wrenchwell platform default' };

function rev(n: number, current: boolean): DocumentDocRev {
  return {
    id: `r${n}`, revisionNo: n, fileName: `manual-rev${n}.pdf`, contentType: 'application/pdf', sizeBytes: 2048 * n, sha256: `${n}`.repeat(64), revisionNote: null,
    effectiveDate: null, uploadedAt: '2026-10-30T14:00:00Z', uploadedByName: 'Pat Planner', supersededAt: current ? null : '2026-10-30T15:00:00Z', current,
  };
}
type DocumentDocRev = DocumentRow['revisions'][number];

const MANUAL: DocumentRow = {
  id: 'd1', title: 'Pump manual', categoryValueId: 'cat-m', categoryLabel: 'Manual', description: null, status: 'current', currentRevisionNo: 2, offlineWanted: false,
  archivedAt: null, rowVersion: 2, revisions: [rev(2, true), rev(1, false)],
};

const DOCS: AssetDocumentsView = {
  assetId: 'a1', items: [MANUAL], categories: [{ id: 'cat-m', label: 'Manual', active: true, detail: 'manual' }], rules: RULES,
  permissions: { canAdd: true, canRevise: true, canArchive: true, readOnlyReason: null },
};

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 50; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(f: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 5; i++) {
    await new Promise((r) => setTimeout(r, 0));
    f.detectChanges();
  }
}

function type(el: HTMLElement, selector: string, value: string): void {
  const input = el.querySelector(selector) as HTMLInputElement;
  input.value = value;
  input.dispatchEvent(new Event('input'));
  input.dispatchEvent(new Event('change'));
}

function choose(el: HTMLElement, selector: string, value: string): void {
  const select = el.querySelector(selector) as HTMLSelectElement;
  select.value = value;
  select.dispatchEvent(new Event('change'));
}

function click(el: HTMLElement, text: string): void {
  const b = [...el.querySelectorAll('button')].find((x) => x.textContent?.trim() === text);
  if (!b) throw new Error(`no button "${text}"`);
  b.click();
}

function bed(): HttpTestingController {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
  return TestBed.inject(HttpTestingController);
}

async function mount<T>(type: Type<T>, inputs: Record<string, unknown>): Promise<ComponentFixture<T>> {
  const f = TestBed.createComponent(type);
  for (const [k, v] of Object.entries(inputs)) f.componentRef.setInput(k, v);
  f.detectChanges();
  return f;
}

describe('asset record helpers (R5c)', () => {
  it('AST-19: revision text as in the mockup, sizes in words', () => {
    expect(revisionText(MANUAL)).toBe('Rev 2 (Rev 1 readable)');
    expect(revisionText({ ...MANUAL, currentRevisionNo: 1, revisions: [rev(1, true)] })).toBe('Rev 1');
    expect(sizeText(26214400)).toBe('25 MB');
    expect(sizeText(2048)).toBe('2 KB');
  });

  it('AST-19 S3: an executable, an unknown type or an oversized file is refused before any upload', () => {
    expect(validateUpload(null, RULES)).toBe('Choose a file to upload.');
    expect(validateUpload({ name: 'setup.exe', size: 10 }, RULES)).toBe('This file type is not accepted. Allowed: PDF, PNG, JPG, JPEG, CSV, TXT.');
    expect(validateUpload({ name: 'page.html', size: 10 }, RULES)).toContain('not accepted');
    expect(validateUpload({ name: 'big.pdf', size: RULES.maxBytes + 1 }, RULES)).toBe('The file is too large. The limit is 25 MB.');
    expect(validateUpload({ name: 'Manual.PDF', size: 10 }, RULES)).toBeNull();
  });

  it('AST-21 S3 and AST-20 S3: end before start and a quantity of 0 or less are field errors', () => {
    const w = validateWarranty({ provider: 'Acme', startDate: '2026-06-01', endDate: '2026-05-31', terms: '', alertLeadDays: '30', documentIds: [] });
    expect(w['endDate']).toBe('The end date cannot be before the start date.');
    expect(validateWarranty({ provider: '', startDate: '', endDate: '', terms: '', alertLeadDays: '-1', documentIds: [] })['alertLeadDays']).toBe('Enter a whole number of days, 0 or more.');
    expect(validateBom({ partDescription: 'Seal', quantity: '0', note: '' })['quantity']).toBe('Quantity must be greater than 0.');
    expect(validateBom({ partDescription: 'Seal', quantity: '-1', note: '' })['quantity']).toBe('Quantity must be greater than 0.');
    expect(validateBom({ partDescription: 'Seal', quantity: '1.2345', note: '' })['quantity']).toBe('Use at most three decimal places.');
    expect(validateBom({ partDescription: 'Seal', quantity: '2.5', note: '' })).toEqual({});
  });

  it('AST-09 S2: a required class field is enforced on a full create; numbers and dates are checked', () => {
    const fields = [{ definitionId: 'f1', label: 'Commissioned', dataKind: 'date', required: true }, { definitionId: 'f2', label: 'Size', dataKind: 'number', required: false }];
    expect(validateFields(fields, { f1: '', f2: 'big' }, true)).toEqual({ 'customFields.f1': 'Commissioned is required.', 'customFields.f2': 'Size: enter a number, for example 12.5.' });
    expect(validateFields(fields, { f1: '', f2: '12.5' }, false)).toEqual({});
  });
});

describe('Documents section (AST-19)', () => {
  it('lists the document with its revision, hash and offline flag; the history offers a download per revision', async () => {
    const http = bed();
    const f = await mount(AssetDocuments, { assetId: 'a1', zone: 'America/Chicago' });
    (await request(http, '/api/v1/assets/a1/documents')).flush(DOCS);
    await settle(f);
    const el = f.nativeElement as HTMLElement;
    expect(el.querySelector('[data-testid="doc-revision"]')?.textContent).toBe('Rev 2 (Rev 1 readable)');
    expect(el.textContent).toContain('Allowed file types: PDF, PNG, JPG, JPEG, CSV, TXT. Size limit: 25 MB');
    expect(el.textContent).not.toContain('Delete');
    click(el, 'Pump manual');
    await settle(f);
    const links = [...el.querySelectorAll('a[download]')].map((a) => a.getAttribute('href'));
    expect(links).toEqual(['/api/v1/documents/d1/revisions/2/file', '/api/v1/documents/d1/revisions/1/file']);
  });

  it('S3: an executable is refused at the file field before any upload is sent', async () => {
    const http = bed();
    const f = await mount(AssetDocuments, { assetId: 'a1' });
    (await request(http, '/api/v1/assets/a1/documents')).flush(DOCS);
    await settle(f);
    const el = f.nativeElement as HTMLElement;
    click(el, 'Add document');
    await settle(f);
    type(el, '#doc-title', 'Installer');
    choose(el, '#doc-cat', 'cat-m');
    const input = el.querySelector('#doc-file') as HTMLInputElement;
    Object.defineProperty(input, 'files', { value: [new File(['MZ'], 'setup.exe', { type: 'application/x-msdownload' })] });
    input.dispatchEvent(new Event('change'));
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle(f);
    expect(el.querySelector('#doc-file-e')?.textContent).toContain('This file type is not accepted');
    expect(http.match((r) => r.method === 'POST').length).toBe(0);
  });

  it('S1: a PDF is uploaded as a form with the title and category; the list reloads', async () => {
    const http = bed();
    const f = await mount(AssetDocuments, { assetId: 'a1' });
    (await request(http, '/api/v1/assets/a1/documents')).flush({ ...DOCS, items: [] });
    await settle(f);
    const el = f.nativeElement as HTMLElement;
    expect(el.textContent).toContain('No documents yet');
    click(el, 'Add document');
    await settle(f);
    type(el, '#doc-title', 'Pump manual');
    choose(el, '#doc-cat', 'cat-m');
    const input = el.querySelector('#doc-file') as HTMLInputElement;
    Object.defineProperty(input, 'files', { value: [new File(['%PDF-1.4'], 'manual.pdf', { type: 'application/pdf' })] });
    input.dispatchEvent(new Event('change'));
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    const post = await request(http, '/api/v1/assets/a1/documents', 'POST');
    const body = post.request.body as FormData;
    expect(body.get('title')).toBe('Pump manual');
    expect(body.get('categoryValueId')).toBe('cat-m');
    expect((body.get('file') as File).name).toBe('manual.pdf');
    post.flush(MANUAL);
    (await request(http, '/api/v1/assets/a1/documents')).flush(DOCS);
    await settle(f);
    expect(el.textContent).toContain('Document added.');
  });

  it('S4: offline, opening a document says the app is offline instead of failing', async () => {
    const http = bed();
    const f = await mount(AssetDocuments, { assetId: 'a1' });
    (await request(http, '/api/v1/assets/a1/documents')).flush(DOCS);
    await settle(f);
    const el = f.nativeElement as HTMLElement;
    click(el, 'Pump manual');
    await settle(f);
    const spy = vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false);
    const ev = new MouseEvent('click', { cancelable: true });
    el.querySelector('a[download]')!.dispatchEvent(ev);
    await settle(f);
    expect(ev.defaultPrevented).toBe(true);
    expect(el.querySelector('[role="alert"]')?.textContent).toContain('You are offline');
    spy.mockRestore();
  });
});

describe('Warranties section (AST-21)', () => {
  const VIEW: AssetWarrantiesView = {
    assetId: 'a1', today: '2026-10-31', defaultLeadDays: 30, defaultLeadDaysCitation: 'Wrenchwell platform default', documentChoices: [{ documentId: 'd1', title: 'Pump manual' }],
    canAdd: true, readOnlyReason: null,
    items: [{ id: 'w1', provider: 'Old Co', startDate: '2023-01-01', endDate: '2025-01-01', terms: null, alertLeadDays: 30, alertFrom: '2024-12-02', status: 'expired', documents: [], createdAt: '', createdByName: 'Pat' }],
  };

  it('S4: an expired warranty stays, labelled expired; S3: end before start is refused at the field with no request', async () => {
    const http = bed();
    const f = await mount(AssetWarranties, { assetId: 'a1' });
    (await request(http, '/api/v1/assets/a1/warranties')).flush(VIEW);
    await settle(f);
    const el = f.nativeElement as HTMLElement;
    expect(el.querySelector('[data-testid="warranty-status"]')?.textContent).toBe('Expired');
    click(el, 'Add warranty');
    // opening the form refreshes the view so documents added during this visit are offered
    (await request(http, '/api/v1/assets/a1/warranties')).flush(VIEW);
    await settle(f);
    expect((el.querySelector('#war-lead') as HTMLInputElement).value).toBe('30');
    type(el, '#war-prov', 'Acme Pumps');
    type(el, '#war-start', '2026-06-01');
    type(el, '#war-end', '2026-05-31');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle(f);
    expect(el.querySelector('#war-end-e')?.textContent).toBe('The end date cannot be before the start date.');
    expect(http.match((r) => r.method === 'POST').length).toBe(0);
  });
});

describe('Parts list section (AST-20)', () => {
  it('S2: a line shows "none yet" for the part link and the screen states the placeholder', async () => {
    const http = bed();
    const f = await mount(AssetPartsList, { assetId: 'a1' });
    const view: AssetBomView = { assetId: 'a1', canAdd: true, readOnlyReason: null, items: [{ id: 'l1', partDescription: 'Mechanical seal 40 mm', quantity: 1, note: null, partId: null, createdAt: '', createdByName: 'Pat' }] };
    (await request(http, '/api/v1/assets/a1/bom')).flush(view);
    await settle(f);
    const el = f.nativeElement as HTMLElement;
    expect(el.querySelector('tbody tr')?.textContent).toContain('none yet');
    expect(el.querySelector('[data-testid="parts-placeholder"]')?.textContent).toContain('Link to part ties it to a catalogue part'); // Run 5 R2 disclosed edit (K215, AST-20): the copy no longer promises a later catalogue
    click(el, 'Add part line');
    await settle(f);
    type(el, '#bom-desc', 'Coupling insert');
    type(el, '#bom-qty', '0');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle(f);
    expect(el.querySelector('#bom-qty-e')?.textContent).toBe('Quantity must be greater than 0.');
  });
});

describe('Cost of ownership (AST-23)', () => {
  it('S2: work-order lines are marked "provided with work orders", never 0; each line shows the definition the API computed it by', async () => {
    const http = bed();
    const f = await mount(AssetCost, { assetId: 'a1' });
    const view: CostOfOwnershipView = {
      assetId: 'a1', currency: 'USD', timeZone: 'America/Chicago', computedAt: '2026-10-31T12:00:00Z', knownTotal: 4620, knownTotalDefinition: 'Cost of ownership so far: the sum of the lines marked as included.',
      downtime: [{ start: '2025-06-02T08:00:00Z', end: '2025-06-02T11:30:00Z', hours: 3.5, ratePerHour: 120, rateSource: 'asset', cost: 420, notCountedReason: null }],
      lines: [
        { code: 'purchase_cost', label: 'Purchase cost', amount: 4200, state: 'value', definition: 'The purchase cost recorded on the asset.', inTotal: true },
        { code: 'downtime_cost', label: 'Downtime cost', amount: 420, state: 'value', definition: 'Hours times the rate in force on the day the interval started.', inTotal: true },
        { code: 'work_order_labor', label: 'Work-order labor', amount: null, state: 'provided_with_work_orders', definition: 'Arrives with work orders.', inTotal: false },
      ],
    };
    (await request(http, '/api/v1/assets/a1/cost')).flush(view);
    await settle(f);
    const el = f.nativeElement as HTMLElement;
    const labor = el.querySelector('[data-testid="cost-work_order_labor"]')!;
    expect(labor.textContent).toContain('Provided with work orders');
    expect(labor.textContent).not.toContain('0.00');
    expect(el.querySelector('[data-testid="cost-downtime_cost"]')?.textContent).toContain('Hours times the rate in force on the day the interval started.');
    expect(el.querySelector('[data-testid="cost-total"]')?.textContent).toContain('USD 4,620.00');
  });
});

describe('Class fields (AST-09 S2)', () => {
  const LOOKUPS: AssetLookups = {
    classes: [{ id: 'c-pump', label: 'Pump', active: true, detail: null }], criticalityLevels: [], sites: [],
    locations: [{ id: 'l-pump', path: 'North Plant / Pump room', siteId: 's1', open: true }], outOfServiceReasons: [], retirementReasons: [], transferReasons: [],
    packFlags: [], roles: [], canCreate: true, canEdit: true, canAdminister: false,
  };

  @Component({ selector: 'ww-stub', template: '<p>stub</p>' })
  class Stub {}

  it('Add asset pre-fills the class defaults, keeps an edited value and sends the class fields with the create', async () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'assets/new', component: AssetAddPage }, { path: 'assets/:id', component: Stub }])],
    });
    const http = TestBed.inject(HttpTestingController);
    TestBed.inject(Session).me.set({
      user: { id: 'u', name: 'Pat Planner', email: 'p@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme', defaultTimeZone: 'America/Chicago' },
      permissions: ['assets.view', 'assets.create', 'assets.edit'], sites: [],
      session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
    });
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/assets/new');
    (await request(http, '/api/v1/assets/lookups')).flush(LOOKUPS);
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    type(el, '#an', 'Feed pump 9');
    choose(el, '#ac', 'c-pump');
    choose(el, '#al', 'l-pump');
    type(el, '#at', 'P-900');
    const defs = await request(http, '/api/v1/assets/class-fields');
    expect(defs.request.params.get('classId')).toBe('c-pump');
    defs.flush([
      { definitionId: 'f-size', label: 'Impeller size', dataKind: 'number', choices: null, required: false, defaultValue: '250', helpText: null },
      { definitionId: 'f-seal', label: 'Seal type', dataKind: 'choice', choices: ['mechanical', 'packing'], required: false, defaultValue: 'mechanical', helpText: null },
      { definitionId: 'f-comm', label: 'Commissioned', dataKind: 'date', choices: null, required: true, defaultValue: null, helpText: null },
    ]);
    await settle(h);
    expect((el.querySelector('#acf-f-size') as HTMLInputElement).value).toBe('250');
    expect((el.querySelector('#acf-f-seal') as HTMLSelectElement).value).toBe('mechanical');

    // the required field is enforced before any call
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle(h);
    expect(el.querySelector('#acf-f-comm-e')?.textContent).toBe('Commissioned is required.');
    expect(http.match((r) => r.url === '/api/v1/assets/check').length).toBe(0);

    type(el, '#acf-f-size', '300');
    type(el, '#acf-f-comm', '2026-01-15');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    (await request(http, '/api/v1/assets/check', 'POST')).flush({ warnings: [] });
    const create = await request(http, '/api/v1/assets', 'POST');
    expect((create.request.body as Record<string, unknown>)['customFields']).toEqual([
      { definitionId: 'f-size', value: '300' }, { definitionId: 'f-seal', value: 'mechanical' }, { definitionId: 'f-comm', value: '2026-01-15' },
    ]);
    create.flush({ id: 'new-1', shortCode: 'AST-000009', replayed: false });
    await settle(h);
  });

  it('asset detail shows the class fields and saves a change with PUT', async () => {
    const http = bed();
    const f = await mount(AssetClassFields, { assetId: 'a1', className: 'Pump' });
    const view: AssetClassFieldsView = {
      assetId: 'a1', classId: 'c-pump', canEdit: true, readOnlyReason: null,
      fields: [{ definitionId: 'f-size', label: 'Impeller size', dataKind: 'number', choices: null, required: false, value: '250', helpText: null, fromClass: true }],
    };
    (await request(http, '/api/v1/assets/a1/custom-fields')).flush(view);
    await settle(f);
    const el = f.nativeElement as HTMLElement;
    type(el, '#acf-f-size', '275.5');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    const put = await request(http, '/api/v1/assets/a1/custom-fields', 'PUT');
    expect(put.request.body).toEqual({ fields: [{ definitionId: 'f-size', value: '275.5' }] });
    put.flush({ ...view, fields: [{ ...view.fields[0], value: '275.5' }] });
    await settle(f);
    expect(TestBed.inject(Toast).current()?.text).toBe('Class fields saved.'); // UX1 rule 9.10: the toast replaces the inline banner
  });
});
