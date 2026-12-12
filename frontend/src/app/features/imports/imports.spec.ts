import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { ImportDetailPage } from './import-detail';
import { ImportListPage } from './import-list';
import { ImportWizardPage } from './import-wizard';
import { ImportBatchDetail, ImportPage, ImportRowPage, ImportTemplateView, messageText, rawText, recordLink } from './models';

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Pat Planner', email: 'planner@acme.test' }, organization: ORG, permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

function click(el: HTMLElement, text: string, scope = ''): void {
  const button = [...el.querySelectorAll(`${scope} button`.trim())].find((b) => b.textContent?.trim() === text) as HTMLButtonElement | undefined;
  if (!button) throw new Error(`no button "${text}"`);
  button.click();
}

@Component({ selector: 'ww-stub', template: '<p>stub</p>' })
class Stub {}

function bed(): HttpTestingController {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'imports', component: ImportListPage },
      { path: 'imports/new', component: ImportWizardPage },
      { path: 'imports/new/step/:step', component: ImportWizardPage },
      { path: 'imports/:id/step/:step', component: ImportWizardPage },
      { path: 'imports/:id', component: ImportDetailPage },
      { path: 'assets', component: Stub },
    ])],
  });
  return TestBed.inject(HttpTestingController);
}

const TEMPLATES: ImportTemplateView[] = [
  { kind: 'asset_classes', version: 1, importOrder: 1, columns: [{ name: 'external_key', required: true, description: 'k', example: 'C1' }, { name: 'name', required: true, description: 'n', example: 'Pumps' }], permissionArea: 'asset_classes', permissionAction: 'create', canImport: true },
  { kind: 'assets', version: 1, importOrder: 3, columns: [{ name: 'external_key', required: true, description: 'k', example: 'A1' }, { name: 'tag', required: true, description: 't', example: 'P-1' }, { name: 'model', required: false, description: 'm', example: null }], permissionArea: 'assets', permissionAction: 'create', canImport: true },
];

function batch(over: Partial<ImportBatchDetail> = {}): ImportBatchDetail {
  return {
    id: 'b1', batchNumber: 'IMP-000008', kind: 'assets', templateVersion: 1, sourceFileId: 'f1', fileName: 'assets_ng1.csv', fileSizeBytes: 14_336,
    fileHash: 'b41e000000000000000000000000000000000000000000000000000000007d0', mode: 'create_only', skipBadRows: false, status: 'validated',
    uploadedByName: 'Pat Planner', uploadedAt: '2026-10-30T12:55:00Z', committedByName: null, committedAt: null, rowsTotal: 3,
    counts: { created: 0, updated: 0, unchanged: 0, errors: 0, skipped: 0, pending: 3 }, hasErrorFile: false, duplicateOfBatch: null, warnings: [],
    canRun: true, canUndo: false, rowVersion: 1, timeZone: 'America/Chicago', ...over,
  };
}

const ROWS: ImportRowPage = {
  items: [
    { rowNumber: 2, rawValues: { external_key: 'A1', tag: 'P-1' }, outcome: 'created', messages: [], externalKey: 'A1', targetRecordType: 'asset', targetRecordId: 'a1' },
    { rowNumber: 3, rawValues: { external_key: 'A2', tag: 'P-2' }, outcome: 'updated', messages: [{ column: 'model', text: 'CP-100 to CP-200', isWarning: true }], externalKey: 'A2', targetRecordType: 'asset', targetRecordId: 'a2' },
    { rowNumber: 4, rawValues: { external_key: 'A3', tag: '' }, outcome: 'error', messages: [{ column: 'tag', text: 'Tag is required.', isWarning: false }], externalKey: 'A3', targetRecordType: null, targetRecordId: null },
  ],
  total: 3, pageNumber: 1, pageSize: 25,
};

describe('import helpers', () => {
  it('messages read "column: text" with errors first; raw values in file order; records link to their screens', () => {
    expect(messageText([{ column: 'name', text: 'similar', isWarning: true }, { column: 'tag', text: 'Tag is required.', isWarning: false }])).toBe('tag: Tag is required.; name: similar');
    expect(messageText([])).toBe('-');
    expect(rawText({ a: 'Pump 5', b: null, c: 'NG1/Line 1' })).toBe('Pump 5, NG1/Line 1');
    expect(recordLink(ROWS.items[0])).toEqual(['/assets', 'a1']);
    expect(recordLink({ ...ROWS.items[0], targetRecordType: 'location_node' })).toEqual(['/locations', 'a1']);
    expect(recordLink(ROWS.items[2])).toBeNull();
  });
});

describe('scr-ast-import-list', () => {
  it('lists batches with kind, status as text and rows ok / error, in the organization zone; Start import with create', async () => {
    const http = bed();
    signInAs(['imports.view', 'imports.create']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/imports');
    const page: ImportPage = {
      items: [{ id: 'b1', batchNumber: 'IMP-000008', kind: 'assets', fileName: 'assets_ng1.csv', uploadedByName: 'Pat Planner', uploadedAt: '2026-10-30T12:55:00Z',
        status: 'rejected', rowsTotal: 100, rowsOk: 97, rowsError: 3, hasErrorFile: true }],
      total: 1, pageNumber: 1, pageSize: 25, anyBatches: true, canStart: true, timeZone: 'America/Chicago',
    };
    (await request(http, '/api/v1/imports')).flush(page);
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    const cells = [...el.querySelectorAll('tbody td')].map((td) => td.textContent?.trim());
    // UX1 Round B: the uploaded time is a friendly date with the exact time in its title; the status is a badge (icon + word)
    expect([...cells.slice(0, 4), ...cells.slice(5, 7)]).toEqual(['IMP-000008', 'Assets', 'assets_ng1.csv', 'Pat Planner', 'Rejected', '100 (97 / 3)']);
    expect(el.querySelector('tbody time')?.getAttribute('datetime')).toBe('2026-10-30T12:55:00Z');
    expect(el.querySelector('tbody time')?.getAttribute('title')).toContain('2026-10-30');
    expect(el.querySelector('.ww-status--danger')?.textContent?.trim()).toBe('Rejected');
    expect(el.textContent).toContain('Start import');
    expect(el.textContent).toContain('Download error report');
  });

  it('shows the empty state; a read-only role sees Start import disabled with the reason (UX1 9.4)', async () => {
    const http = bed();
    signInAs(['imports.view']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/imports');
    (await request(http, '/api/v1/imports')).flush({ items: [], total: 0, pageNumber: 1, pageSize: 25, anyBatches: false, canStart: false, timeZone: 'UTC' });
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(el.querySelector('.ww-empty h2')?.textContent).toBe('No imports yet');
    expect([...el.querySelectorAll('a')].some((b) => b.textContent?.trim() === 'Start import')).toBe(false);
    const start = [...el.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Start import') as HTMLButtonElement;
    expect(start.disabled).toBe(true);
    expect(el.querySelector('#' + start.getAttribute('aria-describedby'))?.textContent).toContain('Read only for your role');
  });
});

describe('scr-ast-import-wizard', () => {
  it('denied: no importable template shows the denied banner and a disabled Next with the reason', async () => {
    const http = bed();
    signInAs(['imports.view']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/imports/new');
    (await request(http, '/api/v1/imports/templates')).flush(TEMPLATES.map((t) => ({ ...t, canImport: false })));
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(el.querySelector('[role="alert"] h2')?.textContent).toBe('You do not have permission to start imports');
    const next = [...el.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Next') as HTMLButtonElement;
    expect(next.disabled).toBe(true);
    expect(el.querySelector('#' + next.getAttribute('aria-describedby'))?.textContent?.trim()).toBe('Unavailable for your role.');
  });

  it('walks template, upload (with a file error announced at the field), mode, dry run with row results, then commit', async () => {
    const http = bed();
    signInAs(['imports.view', 'imports.create', 'assets.create']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/imports/new');
    (await request(http, '/api/v1/imports/templates')).flush(TEMPLATES);
    await nav;
    await settle(h);
    let el = h.routeNativeElement as HTMLElement;
    // step 1: the template table names required columns; Next without a choice is refused at the field
    expect([...el.querySelectorAll('tbody tr')].map((r) => r.children[1].textContent)).toEqual(['external_key, name', 'external_key, tag']);
    click(el, 'Next', '.ww-formfoot');
    await settle(h);
    expect(el.querySelector('#w1-e')?.textContent).toBe('Choose a template.');
    expect(el.querySelector('#w1-tpl')?.getAttribute('aria-describedby')).toContain('w1-e');
    const select = el.querySelector('#w1-tpl') as HTMLSelectElement;
    select.value = 'assets';
    select.dispatchEvent(new Event('change'));
    await settle(h);
    click(el, 'Next', '.ww-formfoot');
    // UX1 Round B: step 2 has its own route (/imports/new/step/2?kind=assets), so the new page reads the templates again
    (await request(http, '/api/v1/imports/templates')).flush(TEMPLATES);
    await settle(h);
    el = h.routeNativeElement as HTMLElement;

    // step 2: the server refuses the header; the reason is shown at the field and in the banner
    const input = el.querySelector('#w2-file') as HTMLInputElement;
    // Run 7 R3 (disclosed amendment, ONB-R7-5): the browser now reads the header row and a header that misses a required column opens the
    // column mapping with Next disabled, so the file carries the template's headers; the server's refusal below is still the mocked answer
    const file = new File(['external_key,tag\nA1,P-1\n'], 'assets_ng1.csv', { type: 'text/csv' });
    Object.defineProperty(input, 'files', { value: [file] });
    input.dispatchEvent(new Event('change'));
    click(el, 'Next', '.ww-formfoot');
    const bad = await request(http, '/api/v1/imports', 'POST');
    expect((bad.request.body as { kind: string; fileName: string }).kind).toBe('assets');
    bad.flush({ type: 'x', title: 'Validation', status: 422, detail: 'Fix the file and upload again.', errors: { file: ['Required column "tag" is missing.'] } }, { status: 422, statusText: 'Unprocessable' });
    await settle(h);
    expect(el.querySelector('#w2-e')?.textContent).toBe('Required column "tag" is missing.');
    expect(el.querySelector('.ww-banner--error h2')?.textContent).toBe('Fix the file and upload again');

    // a corrected upload is staged; the batch's own step 3 opens (/imports/b1/step/3) with the duplicate-file warning
    click(el, 'Next', '.ww-formfoot');
    (await request(http, '/api/v1/imports', 'POST')).flush(batch({ warnings: ['This file was already imported in batch IMP-000007.'] }));
    (await request(http, '/api/v1/imports/templates')).flush(TEMPLATES);
    await settle(h);
    el = h.routeNativeElement as HTMLElement;
    expect(el.querySelector('#wz-step-h')?.textContent).toBe('Step 3: Choose mode');
    expect(el.textContent).toContain('already imported in batch IMP-000007');
    (el.querySelector('#w3-skip') as HTMLInputElement).click();
    await settle(h);
    click(el, 'Next', '.ww-formfoot');
    await settle(h);

    // step 4: Next needs the dry run; the dry run sends mode and skip and lists row outcomes
    click(el, 'Next', '.ww-formfoot');
    await settle(h);
    expect(el.textContent).toContain('Run the dry run before you continue.');
    click(el, 'Run dry run');
    const dry = await request(http, '/api/v1/imports/b1/dry-run', 'POST');
    expect(dry.request.body).toEqual({ mode: 'create_only', skipBadRows: true, rowVersion: 1 });
    dry.flush(batch({ status: 'dry_run_done', rowVersion: 2, skipBadRows: true, counts: { created: 1, updated: 1, unchanged: 0, errors: 1, skipped: 0, pending: 0 }, hasErrorFile: true }));
    (await request(http, '/api/v1/imports/b1/rows')).flush(ROWS);
    await settle(h);
    const rows = [...el.querySelectorAll('tbody tr')].map((r) => [...r.children].map((c) => c.textContent?.trim()));
    expect(rows).toEqual([['2', 'Created', '-'], ['3', 'Updated', 'model: CP-100 to CP-200'], ['4', 'Error', 'tag: Tag is required.']]);
    expect(el.textContent).toContain('Download error report');
    click(el, 'Next', '.ww-formfoot');
    await settle(h);

    // step 5: the summary follows the mode; commit opens the batch
    expect(el.querySelector('#wz-step-h')?.textContent).toBe('Step 5: Commit batch');
    expect(el.querySelector('.wz-willhappen')?.textContent).toContain('Skip bad rows is on, so 2 rows import and the error file holds 1.');
    click(el, 'Commit batch');
    const commit = await request(http, '/api/v1/imports/b1/commit', 'POST');
    expect(commit.request.body).toEqual({ mode: 'create_only', skipBadRows: true, rowVersion: 2 });
    commit.flush(batch({ status: 'committed', rowVersion: 3 }));
    await settle(h);
    expect(TestBed.inject(Session)).toBeTruthy();
    (await request(http, '/api/v1/imports/b1')).flush(batch({ status: 'committed', rowVersion: 3 }));
    (await request(http, '/api/v1/imports/b1/rows')).flush(ROWS);
    await settle(h);
    expect((h.routeNativeElement as HTMLElement).querySelector('h1')?.textContent).toBe('Import batch IMP-000008');
  });
});

describe('scr-ast-import-detail', () => {
  it('shows the batch, rows with outcome and record links, and the locked undo state with its reason', async () => {
    const http = bed();
    signInAs(['imports.view', 'imports.create', 'imports.administer', 'assets.create']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/imports/b1');
    (await request(http, '/api/v1/imports/b1')).flush(batch({ status: 'committed', committedAt: '2026-10-30T13:20:00Z', canUndo: true, canRun: false, mode: 'create_only', skipBadRows: true,
      counts: { created: 60, updated: 30, unchanged: 7, errors: 0, skipped: 3, pending: 0 }, hasErrorFile: true }));
    (await request(http, '/api/v1/imports/b1/rows')).flush(ROWS);
    await nav;
    (await request(http, '/api/v1/imports/b1/undo-check')).flush({ canUndo: false, reason: 'row 3: asset AST-000142 was edited or used after the import.', recordsToUndo: 60 });
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    const kv = [...el.querySelectorAll('.ww-kv dd')].map((d) => d.textContent?.trim());
    expect(kv).toContain('Create only; skip bad rows: yes');
    expect(kv).toContain('60 / 30 / 7 / 3');
    expect(kv).toContain('2026-10-30 08:20 CDT');
    expect(el.querySelector('.ww-banner--locked h2')?.textContent).toBe('Undo is not available');
    const undo = [...el.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Undo batch') as HTMLButtonElement;
    expect(undo.disabled).toBe(true);
    expect(el.querySelector('#undo-why')?.textContent).toContain('was edited or used after the import');
    const links = [...el.querySelectorAll('tbody a.ww-rec')].map((a) => a.getAttribute('href'));
    expect(links).toEqual(['/assets/a1', '/assets/a2']);
  });

  it('not found: another organization\'s id discloses nothing', async () => {
    const http = bed();
    signInAs(['imports.view']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/imports/zz');
    (await request(http, '/api/v1/imports/zz')).flush({ type: 'x', title: 'Not found', status: 404, detail: 'The record was not found.' }, { status: 404, statusText: 'Not Found' });
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(el.querySelector('h1')?.textContent).toBe('This record does not exist or was removed');
    expect(el.textContent).not.toContain('Undo batch');
  });
});
