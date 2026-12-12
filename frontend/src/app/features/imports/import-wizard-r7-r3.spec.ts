import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { AppDialog } from '../../shell/app-dialog';
import { DirtyTracker } from '../../shell/dirty';
import { Blank, buttons, isOff, path, settle, text, tick } from '../reports/reports-spec-kit';
import { importRoutes } from './imports.routes';
import { ImportBatchDetail, ImportTemplateView } from './models';

/**
 * Run 7 R3 (QA qa12, red first): the import wizard finish. Contract: frontend/e2e/run7-r3-contract.md sections 2 and 3.
 * ONB-R7-1: ?kind=users preselects the People template. ONB-R7-5: step 2 (form import-step2) reads the header row of the chosen file;
 * "Not needed" when every required column is present by name (normalised) or alias and nothing is unknown (upload carries no columnMap);
 * otherwise the mapping table (caption "Column mapping", one select "Template column for <header>" per file header, "Ignore this column"),
 * Next disabled with the reason in text until each required column is covered and no target is used twice; the upload carries columnMap
 * {header as written: template column} for every header not ignored. ONB-R7-7: a refusal shows under the file field from errors.file, else
 * the detail. Cancel then Leave and discard clears the dirty key import-step2. Import batch: "Columns mapped" list when columnMap is set.
 */

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };
const PERMS = ['imports.view', 'imports.create', 'locations.create', 'users.create', 'users.administer', 'users.view'];
const TEMPLATES_URL = '/api/v1/imports/templates';

type Col = ImportTemplateView['columns'][number] & { aliases?: string[] };
const col = (name: string, required: boolean, aliases?: string[]): Col => ({ name, required, description: name, example: null as unknown as string, ...(aliases ? { aliases } : {}) });

const TEMPLATES: ImportTemplateView[] = [
  { kind: 'locations', version: 1, importOrder: 1, permissionArea: 'locations', permissionAction: 'create', canImport: true,
    columns: [col('external_key', true), col('name', true), col('parent', false), col('short_code', false)] },
  { kind: 'users', version: 1, importOrder: 9, permissionArea: 'users', permissionAction: 'create', canImport: true,
    columns: [col('external_key', true), col('full_name', true, ['name']), col('email', true, ['e-mail']), col('role', false), col('sites', false)] },
];

function batch(over: Partial<ImportBatchDetail> & { columnMap?: Record<string, string> | null } = {}): ImportBatchDetail {
  return {
    id: 'b1', batchNumber: 'IMP-000021', kind: 'locations', templateVersion: 1, sourceFileId: 'f1', fileName: 'sites.csv', fileSizeBytes: 120,
    fileHash: 'ab12', mode: 'create_only', skipBadRows: false, status: 'committed', uploadedByName: 'Avery Admin', uploadedAt: '2026-11-11T12:55:00Z',
    committedByName: 'Avery Admin', committedAt: '2026-11-11T13:00:00Z', rowsTotal: 2, counts: { created: 2, updated: 0, unchanged: 0, errors: 0, skipped: 0, pending: 0 },
    hasErrorFile: false, duplicateOfBatch: null, warnings: [], canRun: true, canUndo: false, rowVersion: 3, timeZone: 'America/Chicago', ...over,
  } as ImportBatchDetail;
}

let leaveChoice: 'discard' | 'keep' | 'draft' = 'discard';

type Opened = { el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController };

async function openWizard(url: string, templates = TEMPLATES): Promise<Opened> {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([...importRoutes, { path: '**', component: Blank }]),
      { provide: AppDialog, useValue: { confirmLeave: async () => leaveChoice } }],
  });
  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' }, organization: ORG, permissions: PERMS, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
  const h = await RouterTestingHarness.create();
  // the dirty tracker follows forms inside .ww-app main only
  for (const old of [...document.querySelectorAll('[data-r7r3-imp]')]) old.remove();
  const app = document.createElement('div');
  app.className = 'ww-app';
  app.setAttribute('data-r7r3-imp', '');
  const main = document.createElement('main');
  app.appendChild(main);
  document.body.appendChild(app);
  main.appendChild(h.fixture.nativeElement);
  const nav = h.navigateByUrl(url);
  await answer(http, TEMPLATES_URL, templates);
  await nav;
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

// Developer (disclosed test fix): the lazy wizard chunk can take longer than 40 zero-delay ticks to load under a whole-suite run; poll
// with short real waits after the zero-delay ticks so the first request is not missed
async function answer(http: HttpTestingController, url: string, body: unknown, rounds = 40): Promise<void> {
  for (let i = 0; i < rounds + 30; i++) {
    const r = http.match((x) => x.method === 'GET' && path(x) === url);
    if (r.length) {
      for (const x of r) x.flush(body as object);
      return;
    }
    await tick();
    if (i >= rounds) await new Promise((res) => setTimeout(res, 20)); // after the zero-delay ticks, up to 30 short waits for a lazy chunk
  }
}

async function request(o: Opened, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = o.http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick(i < 20 ? 0 : 20);
    o.h.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

/** Chooses a CSV whose content is given (the browser reads its header row), then lets the page work. */
async function chooseCsv(o: Opened, name: string, content: string): Promise<void> {
  const input = o.el.querySelector('#w2-file') as HTMLInputElement;
  expect(input, 'the Upload CSV field').toBeTruthy();
  Object.defineProperty(input, 'files', { value: [new File([content], name, { type: 'text/csv' })], configurable: true });
  input.dispatchEvent(new Event('input', { bubbles: true }));
  input.dispatchEvent(new Event('change', { bubbles: true }));
  for (let i = 0; i < 6; i++) {
    await tick(10);
    await settle(o.h);
  }
}

const nextBtn = (o: Opened) => buttons(o.el.querySelector('.ww-formfoot') ?? o.el, /^Next$/)[0];
const mapSelect = (o: Opened, header: string) =>
  [...o.el.querySelectorAll('select')].find((s) => s.getAttribute('aria-label') === `Template column for ${header}`
    || text(o.el.querySelector(`label[for="${s.id}"]`)) === `Template column for ${header}`) as HTMLSelectElement | undefined;
const mappingTable = (o: Opened) => [...o.el.querySelectorAll('table')].find((t) => text(t.querySelector('caption')) === 'Column mapping');

function pick(s: HTMLSelectElement | undefined, value: string): void {
  if (!s) throw new Error('no mapping select');
  s.value = value;
  s.dispatchEvent(new Event('change', { bubbles: true }));
}

describe('import wizard, users kind (ONB-R7-1, Run 7 R3)', () => {
  it('ONB_R7_1_GivenKindUsers_WhenTheWizardOpens_ThenThePeopleTemplateIsChosenAndTheOldNoMappingHintIsGone', async () => {
    const o = await openWizard('/imports/new?kind=users');
    const sel = o.el.querySelector('#w1-tpl') as HTMLSelectElement;
    expect(sel.value).toBe('users');
    expect(text(sel.selectedOptions[0])).toBe('People');
    expect(text(o.el)).not.toContain('Column mapping is not in this release');
  });
});

describe('import wizard step 2, column mapping (ONB-R7-5, Run 7 R3)', () => {
  afterEach(() => { leaveChoice = 'discard'; });

  it('ONB_R7_5_AC2_GivenHeadersThatFit_WhenChosen_ThenNotNeededAndTheUploadCarriesNoColumnMap', async () => {
    const o = await openWizard('/imports/new/step/2?kind=locations');
    await chooseCsv(o, 'sites.csv', 'external_key,name,parent\r\nS1,North Plant,\r\n');
    expect(text(o.el.querySelector('#w2-map'))).toBe("The file's headers match the template. No column mapping is needed.");
    expect(mappingTable(o), 'no mapping table when not needed').toBeUndefined();
    nextBtn(o).click();
    const up = await request(o, '/api/v1/imports', 'POST');
    const body = up.request.body as Record<string, unknown>;
    expect(body['kind']).toBe('locations');
    expect('columnMap' in body, 'no columnMap key when the headers fit').toBe(false);
  });

  it('ONB_R7_5_AC1_GivenDifferentHeaders_WhenMapped_ThenUploadIsBlockedUntilCoveredAndCarriesTheMapWithoutIgnoredColumns', async () => {
    const o = await openWizard('/imports/new/step/2?kind=locations');
    await chooseCsv(o, 'my-sites.csv', 'Code,Site Name,Parent,Notes\r\nS1,North Plant,,first\r\n');
    const banner = o.el.querySelector('.ww-banner--info[role="status"]');
    expect(text(banner?.querySelector('h3'))).toBe("Match the file's columns");
    const table = mappingTable(o);
    expect(table, 'the mapping table captioned "Column mapping"').toBeTruthy();
    expect([...table!.querySelectorAll('thead th')].map((t) => text(t))).toEqual(['File column', 'Template column']);
    expect([...table!.querySelectorAll('tbody th[scope="row"]')].map((t) => text(t))).toEqual(['Code', 'Site Name', 'Parent', 'Notes']);
    const notes = mapSelect(o, 'Notes')!;
    expect(text(notes.options[0])).toBe('Ignore this column');
    expect(notes.options[0].value).toBe('');
    expect([...notes.options].slice(1).map((x) => x.value)).toEqual(['external_key', 'name', 'parent', 'short_code']);
    expect(mapSelect(o, 'Parent')!.value, 'auto-suggest by name').toBe('parent');
    expect(mapSelect(o, 'Code')!.value, 'no match: Ignore').toBe('');

    expect(isOff(nextBtn(o)), 'Upload blocked while required columns are uncovered').toBe(true);
    expect(text(o.el.querySelector('.wz-why'))).toBe('Map a file column to each required column: external_key, name.');

    pick(mapSelect(o, 'Code'), 'external_key');
    pick(mapSelect(o, 'Site Name'), 'name');
    await settle(o.h);
    expect(isOff(nextBtn(o))).toBe(false);
    expect(o.el.querySelector('.wz-why')).toBeNull();

    nextBtn(o).click();
    const up = await request(o, '/api/v1/imports', 'POST');
    expect((up.request.body as { columnMap: unknown }).columnMap).toEqual({ Code: 'external_key', 'Site Name': 'name', Parent: 'parent' });
  });

  it('ONB_R7_5_AC4_GivenTwoHeadersOnOneTarget_WhenMapped_ThenNextDisabledWithTheReasonAndNoUpload', async () => {
    const o = await openWizard('/imports/new/step/2?kind=locations');
    await chooseCsv(o, 'dup.csv', 'Code,Site Name,Other name\r\nS1,North,N\r\n');
    pick(mapSelect(o, 'Code'), 'external_key');
    pick(mapSelect(o, 'Site Name'), 'name');
    pick(mapSelect(o, 'Other name'), 'name');
    await settle(o.h);
    expect(isOff(nextBtn(o))).toBe(true);
    expect(text(o.el.querySelector('.wz-why'))).toBe('Two file columns fill name. Choose one.');
    nextBtn(o).click();
    await settle(o.h);
    expect(o.http.match((r) => r.method === 'POST' && path(r) === '/api/v1/imports').length).toBe(0);
  });

  it('ONB_R7_5_GivenAnAliasHeader_WhenChosen_ThenItCountsAsPresent', async () => {
    const o = await openWizard('/imports/new/step/2?kind=users');
    await chooseCsv(o, 'people.csv', 'external_key,full_name,E-mail\r\nP1,Theo Tech,theo@example.test\r\n');
    expect(text(o.el.querySelector('#w2-map'))).toBe("The file's headers match the template. No column mapping is needed.");
    expect(mappingTable(o)).toBeUndefined();
  });

  it('ONB_R7_7_AC2_GivenARefusalWithDetailAndNoErrors_WhenUploaded_ThenTheDetailShowsUnderTheFileField', async () => {
    const o = await openWizard('/imports/new/step/2?kind=users');
    await chooseCsv(o, 'people.csv', 'external_key,full_name,email\r\nP1,Theo Tech,theo@example.test\r\n');
    nextBtn(o).click();
    const up = await request(o, '/api/v1/imports', 'POST');
    const detail = 'The file has 201 rows; one users import takes at most 200 rows. Split it into smaller files.';
    up.flush({ type: 'x', title: 'Refused', status: 422, code: 'import_too_large', detail, rowCount: 201, maxRows: 200 }, { status: 422, statusText: 'Unprocessable' });
    await settle(o.h);
    expect(text(o.el.querySelector('#w2-e'))).toBe(detail);
    expect(o.el.querySelector('#w2-file')?.getAttribute('aria-invalid')).toBe('true');
  });

  it('ONB_R7_7_AC1_GivenTheOneRefusalShape_WhenUploaded_ThenErrorsFileShowsUnderTheFileField', async () => {
    const o = await openWizard('/imports/new/step/2?kind=locations');
    await chooseCsv(o, 'big.csv', 'external_key,name\r\nS1,North\r\n');
    nextBtn(o).click();
    const up = await request(o, '/api/v1/imports', 'POST');
    const detail = 'The file is 6,144 KB; the limit is 5,120 KB. Split it into smaller files.';
    up.flush({ type: 'x', title: 'Refused', status: 422, code: 'import_file_too_large', detail, bytes: 6291456, maxBytes: 5242880, errors: { file: [detail] } },
      { status: 422, statusText: 'Unprocessable' });
    await settle(o.h);
    expect(text(o.el.querySelector('#w2-e'))).toBe(detail);
  });

  it('ONB_R7_5_AC4_GivenColumnMapInvalidFromTheServer_WhenUploaded_ThenTheDetailShowsUnderTheFileField', async () => {
    const o = await openWizard('/imports/new/step/2?kind=locations');
    await chooseCsv(o, 'my-sites.csv', 'Code,Site Name\r\nS1,North\r\n');
    pick(mapSelect(o, 'Code'), 'external_key');
    pick(mapSelect(o, 'Site Name'), 'name');
    await settle(o.h);
    nextBtn(o).click();
    const up = await request(o, '/api/v1/imports', 'POST');
    up.flush({ type: 'x', title: 'Refused', status: 422, code: 'column_map_invalid', detail: 'The column map names short_kode, which is not a column of the locations template.' },
      { status: 422, statusText: 'Unprocessable' });
    await settle(o.h);
    expect(text(o.el.querySelector('#w2-e'))).toBe('The column map names short_kode, which is not a column of the locations template.');
  });

  it('ONB_R7_5_GivenAMappingInProgress_WhenCancelledAndDiscarded_ThenTheDirtyKeyImportStep2IsCleared', async () => {
    const o = await openWizard('/imports/new/step/2?kind=locations');
    const tracker = TestBed.inject(DirtyTracker);
    await chooseCsv(o, 'my-sites.csv', 'Code,Site Name\r\nS1,North\r\n');
    pick(mapSelect(o, 'Code'), 'external_key');
    await settle(o.h);
    expect(tracker.isDirty('import-step2'), 'the mapping marks the step 2 form').toBe(true);
    leaveChoice = 'discard';
    buttons(o.el, /^Cancel$/)[0].click();
    for (let i = 0; i < 4; i++) await settle(o.h);
    expect(tracker.isDirty('import-step2')).toBe(false);
  });
});

describe('import batch, columns mapped (ONB-R7-5, Run 7 R3)', () => {
  async function openDetail(b: ImportBatchDetail): Promise<Opened> {
    const o = await openWizard('/imports/b1', TEMPLATES);
    for (let i = 0; i < 30; i++) {
      for (const r of o.http.match((x) => x.method === 'GET' && path(x) === '/api/v1/imports/b1')) r.flush(b);
      for (const r of o.http.match((x) => x.method === 'GET' && path(x) === '/api/v1/imports/b1/rows')) r.flush({ items: [], total: 0, pageNumber: 1, pageSize: 25 });
      for (const r of o.http.match((x) => x.method === 'GET' && path(x) === '/api/v1/imports/b1/undo-check')) r.flush({ canUndo: false, blockers: [] });
      await tick();
    }
    await settle(o.h);
    o.el = o.h.routeNativeElement as HTMLElement;
    return o;
  }

  it('ONB_R7_5_GivenAMappedBatch_WhenOpened_ThenColumnsMappedListsEachPair', async () => {
    const o = await openDetail(batch({ columnMap: { Code: 'external_key', 'Site Name': 'name' } }));
    const h2 = [...o.el.querySelectorAll('h2')].find((x) => text(x) === 'Columns mapped');
    expect(h2, 'the "Columns mapped" heading').toBeTruthy();
    const dl = h2!.parentElement!.querySelector('dl')!;
    expect([...dl.querySelectorAll('dt')].map((x) => text(x))).toEqual(['Code', 'Site Name']);
    expect([...dl.querySelectorAll('dd')].map((x) => text(x))).toEqual(['external_key', 'name']);
  });

  it('ONB_R7_5_AC2_GivenAnUnmappedBatch_WhenOpened_ThenNoColumnsMappedSection', async () => {
    const o = await openDetail(batch({ columnMap: null }));
    expect([...o.el.querySelectorAll('h2')].some((x) => text(x) === 'Columns mapped')).toBe(false);
  });
});
