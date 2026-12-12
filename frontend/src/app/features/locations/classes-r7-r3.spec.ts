import { TestBed } from '@angular/core/testing';
import { TestRequest } from '@angular/common/http/testing';
import { DirtyTracker } from '../../shell/dirty';
import { Opened, buttons, field, isOff, opIdOf, path, seen, step, text, tick } from '../reports/reports-spec-kit';
import { openRoutes } from '../reports/reports-spec-kit-r3';
import { locationRoutes } from './locations.routes';

/**
 * Run 7 R3 (QA qa12, red first) on scr-ast-class-list (/assets/classes). Contract frontend/e2e/run7-r3-contract.md section 5.
 * ONB-R7-2: "Add from library" opens the panel "Starter class library" (GET /asset-classes/library only when opened; opening writes nothing);
 * form data-ww-form="ast-class-library"; entries grouped by the server's groups (fieldset/legend), each a checkbox named by the entry name;
 * present = disabled + "Already in your classes", retired = disabled + "Retired class with this name"; "Add selected classes" disabled with
 * "Choose at least one class." while nothing is picked, and with the read-only reason without asset_classes.create; POST
 * /asset-classes/library/add {codes} with X-Client-Operation-Id; result banner "Classes added" with Added and Skipped; Cancel clears the key.
 * ONB-R7-6: "Export CSV" only with asset_classes.export (GET /asset-classes/export.csv through the API client; a 422 shows the detail).
 */

afterEach(() => { seen.length = 0; });

const LIST_URL = '/api/v1/asset-classes';
const LIB_URL = '/api/v1/asset-classes/library';
const ADD_URL = '/api/v1/asset-classes/library/add';
const EXPORT_URL = '/api/v1/asset-classes/export.csv';
const FORM_KEY = 'ast-class-library';

const PAGE = {
  items: [
    { id: 'c-pump', name: 'Pump', parentClassName: null, namingConvention: 'PMP-{site}-{nnn}', defaultCriticalityLabel: null, downtimeRatePerHour: null, status: 'active', assetCount: 3 },
    { id: 'c-motor', name: 'Motor', parentClassName: null, namingConvention: null, defaultCriticalityLabel: null, downtimeRatePerHour: null, status: 'retired', assetCount: 0 },
  ],
  total: 2, pageNumber: 1, pageSize: 25,
};
const LIBRARY = {
  version: 1,
  groups: [
    { name: 'Rotating equipment', entries: [
      { code: 'pump', name: 'Pump', description: 'Centrifugal and positive displacement pumps.', namingConvention: 'PMP-{site}-{nnn}', state: 'present' },
      { code: 'motor', name: 'Motor', description: 'Electric motors.', namingConvention: 'MTR-{site}-{nnn}', state: 'retired' },
      { code: 'conveyor', name: 'Conveyor', description: 'Belt and roller conveyors.', namingConvention: 'CNV-{site}-{nnn}', state: 'available' },
    ] },
    { name: 'Building services', entries: [
      { code: 'ahu', name: 'Air handling unit', description: 'Air handlers.', namingConvention: 'AHU-{site}-{nn}', state: 'available' },
    ] },
  ],
};

const VIEW = ['asset_classes.view'];
const CREATE = ['asset_classes.view', 'asset_classes.create'];
const table = () => ({ [LIST_URL]: PAGE });

async function openClasses(perms: string[]): Promise<Opened> {
  return openRoutes(locationRoutes, '/assets/classes', table(), perms, null);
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

async function openLibrary(o: Opened): Promise<HTMLElement> {
  const b = buttons(o.el, /^Add from library$/)[0];
  expect(b, 'the "Add from library" action').toBeTruthy();
  b.click();
  (await request(o, LIB_URL)).flush(LIBRARY);
  await step(o);
  const panel = o.el.querySelector('#cls-lib') as HTMLElement | null;
  expect(panel, 'the panel #cls-lib').toBeTruthy();
  return panel!;
}

const box = (panel: HTMLElement, name: string) => field(panel, new RegExp(`^${name}$`)) as HTMLInputElement | null;
const entryRow = (panel: HTMLElement, name: string) => box(panel, name)?.closest('.ww-check, li, div') as HTMLElement | null;
const addBtn = (panel: HTMLElement) => buttons(panel, /^Add selected classes$/)[0];
const whyOf = (b: HTMLElement) => (b.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean).map((id) => text(document.getElementById(id))).join(' ');

function tickBox(c: HTMLInputElement | null): void {
  if (!c) throw new Error('no checkbox');
  c.click();
}

const asBlob = (r: TestRequest, body: string) => (r.request.responseType === 'blob' ? new Blob([body]) : body);

describe('scr-ast-class-list starter class library (ONB-R7-2, Run 7 R3)', () => {
  it('ONB_R7_2_AC1_GivenTheLibrary_WhenOpened_ThenGroupsAndPresentRetiredAvailableStatesAndNothingWritten', async () => {
    const o = await openClasses(CREATE);
    expect(text(o.el.querySelector('h1'))).toBe('Asset classes');
    expect(o.http.match((r) => path(r) === LIB_URL).length, 'the library is read only when the panel opens').toBe(0);
    const panel = await openLibrary(o);
    expect(text(panel.querySelector('h2'))).toBe('Starter class library');
    expect(panel.querySelector(`form[data-ww-form="${FORM_KEY}"]`), 'the form key ast-class-library').toBeTruthy();
    expect([...panel.querySelectorAll('legend')].map((l) => text(l))).toEqual(['Rotating equipment', 'Building services']);
    expect(box(panel, 'Pump')?.disabled, 'present is not selectable').toBe(true);
    expect(text(entryRow(panel, 'Pump'))).toContain('Already in your classes');
    expect(box(panel, 'Motor')?.disabled, 'retired is not selectable (never revived)').toBe(true);
    expect(text(entryRow(panel, 'Motor'))).toContain('Retired class with this name');
    expect(box(panel, 'Conveyor')?.disabled).toBe(false);
    expect(text(entryRow(panel, 'Conveyor'))).toContain('Belt and roller conveyors.');
    expect(isOff(addBtn(panel))).toBe(true);
    expect(whyOf(addBtn(panel))).toBe('Choose at least one class.');
    expect(o.http.match((r) => r.method !== 'GET').length, 'opening the panel writes nothing (AC2)').toBe(0);
  });

  it('ONB_R7_2_AC1_GivenPickedEntries_WhenAdded_ThenPostTheCodesWithAnOperationIdAndShowAddedAndSkippedThenReload', async () => {
    const o = await openClasses(CREATE);
    const panel = await openLibrary(o);
    tickBox(box(panel, 'Conveyor'));
    tickBox(box(panel, 'Air handling unit'));
    await step(o);
    expect(isOff(addBtn(panel))).toBe(false);
    const listReads = () => seen.filter((r) => path(r.request) === LIST_URL).length;
    const before = listReads();
    addBtn(panel).click();
    const post = await request(o, ADD_URL, 'POST');
    expect(post.request.body).toEqual({ codes: ['conveyor', 'ahu'] });
    expect(opIdOf(post), 'X-Client-Operation-Id').toBeTruthy();
    post.flush({ added: [{ code: 'conveyor', classId: 'c-conv' }], skipped: [{ code: 'ahu', reason: 'present' }] });
    await step(o, { [LIB_URL]: LIBRARY });
    const banner = o.el.querySelector('.ww-banner--info[role="status"]');
    expect(text(banner?.querySelector('h3'))).toBe('Classes added');
    expect(text(banner)).toContain('Added: Conveyor.');
    expect(text(banner)).toContain('Skipped: Air handling unit (already in your classes).');
    expect(listReads(), 'the class list reloads').toBeGreaterThan(before);
  });

  it('ONB_R7_2_AC3_GivenViewOnly_WhenThePanelOpens_ThenTheLibraryReadsButAddIsDisabledWithTheReadOnlyReason', async () => {
    const o = await openClasses(VIEW);
    const panel = await openLibrary(o);
    expect(isOff(addBtn(panel))).toBe(true);
    expect(whyOf(addBtn(panel))).toBe('Read only for your role. Ask an administrator or planner to add classes.');
  });

  it('ONB_R7_2_AC4_GivenARefusal_WhenAdded_ThenTheServerDetailInAnAlertAndNoResultBanner', async () => {
    const o = await openClasses(CREATE);
    const panel = await openLibrary(o);
    tickBox(box(panel, 'Conveyor'));
    await step(o);
    addBtn(panel).click();
    const post = await request(o, ADD_URL, 'POST');
    post.flush({ status: 422, title: 'Refused', code: 'library_too_many', detail: 'Add at most 60 classes at a time.' }, { status: 422, statusText: 'Refused' });
    await step(o);
    expect(text(o.el.querySelector('[role="alert"]'))).toContain('Add at most 60 classes at a time.');
    expect([...o.el.querySelectorAll('h3')].some((h) => text(h) === 'Classes added')).toBe(false);
  });

  it('ONB_R7_2_GivenAPickInProgress_WhenCancelled_ThenThePanelClosesAndTheDirtyKeyIsCleared', async () => {
    const o = await openClasses(CREATE);
    const tracker = TestBed.inject(DirtyTracker);
    const panel = await openLibrary(o);
    tickBox(box(panel, 'Conveyor'));
    await step(o);
    expect(tracker.isDirty(FORM_KEY), 'a pick marks the library form').toBe(true);
    buttons(panel, /^Cancel$/)[0].click();
    await step(o);
    expect(tracker.isDirty(FORM_KEY)).toBe(false);
    expect(o.el.querySelector('#cls-lib')).toBeNull();
    expect(o.http.match((r) => r.method === 'POST').length).toBe(0);
  });

  it('ONB_R7_2_GivenTheSource_WhenScanned_ThenTheLibraryFormCarriesItsKey', () => {
    const proc = (globalThis as unknown as { process: { cwd(): string; getBuiltinModule(m: string): unknown } }).process;
    const fs = proc.getBuiltinModule('node:fs') as { readFileSync(p: string, e: 'utf8'): string; existsSync(p: string): boolean };
    const file = [`${proc.cwd()}/src/app/features/locations/classes.ts`, `${proc.cwd()}/frontend/src/app/features/locations/classes.ts`].find((p) => fs.existsSync(p))!;
    expect(fs.readFileSync(file, 'utf8')).toContain(`data-ww-form="${FORM_KEY}"`);
  });
});

describe('scr-ast-class-list Export CSV (ONB-R7-6, Run 7 R3)', () => {
  it('ONB_R7_6_AC5_GivenNoExportVerb_WhenTheListOpens_ThenNoExportCsv', async () => {
    const o = await openClasses(CREATE);
    expect(buttons(o.el, /^Export all \(CSV\)$/) /* review fix round 2 (37), disclosed: relabelled */.length).toBe(0);
  });

  it('ONB_R7_6_GivenTheExportVerb_WhenExportCsvPressed_ThenTheExportIsAskedThroughTheApiClient', async () => {
    const o = await openClasses([...CREATE, 'asset_classes.export']);
    const b = buttons(o.el, /^Export all \(CSV\)$/) /* review fix round 2 (37), disclosed: relabelled */[0];
    expect(b, 'Export CSV with asset_classes.export').toBeTruthy();
    b.click();
    const r = await request(o, EXPORT_URL);
    r.flush(asBlob(r, '﻿name,description\r\nPump,Pumps\r\n') as Blob);
    await step(o);
    expect(o.el.querySelector('[role="alert"]')).toBeNull();
  });

  it('ONB_R7_6_AC1_GivenExportTooLarge_WhenRefused_ThenTheDetailShowsAndNoFile', async () => {
    const o = await openClasses([...CREATE, 'asset_classes.export']);
    buttons(o.el, /^Export all \(CSV\)$/) /* review fix round 2 (37), disclosed: relabelled */[0].click();
    const r = await request(o, EXPORT_URL);
    const body = JSON.stringify({ status: 422, title: 'Refused', code: 'export_too_large', detail: 'This export has 60,000 rows; the limit is 50,000.', rowCount: 60000, maxRows: 50000,
      errors: { file: ['This export has 60,000 rows; the limit is 50,000.'] } });
    r.flush(asBlob(r, body) as Blob, { status: 422, statusText: 'Refused' });
    await step(o);
    expect(text(o.el.querySelector('[role="alert"]'))).toContain('This export has 60,000 rows; the limit is 50,000.');
  });
});
