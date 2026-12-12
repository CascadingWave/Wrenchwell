import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { MatDialog } from '@angular/material/dialog';
import { of } from 'rxjs';
import { Session } from '../../core/session';
import { Toast } from '../../shell/toast';
import { ImportDetailPage } from './import-detail';
import { ImportListPage } from './import-list';
import { ImportWizardPage } from './import-wizard';
import { ImportBatchDetail, ImportPage, ImportTemplateView, draftStep, importStepStates, isUncommitted, maxStep } from './models';

// UX1 Round B: the import wizard on per-step routes (Standard 10.2-10.7, 10.9) and the import list's drafts (10.4, 9.3-9.6).

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };
const LABELS = ['Choose template', 'Upload CSV', 'Choose mode', 'Dry run', 'Commit batch'];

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

function button(el: HTMLElement, text: string): HTMLButtonElement {
  const b = [...el.querySelectorAll('button')].find((x) => x.textContent?.trim() === text) as HTMLButtonElement | undefined;
  if (!b) throw new Error(`no button "${text}"`);
  return b;
}

@Component({ selector: 'ww-stub', template: '<p>stub</p>' })
class Stub {}

let dialogAnswer: unknown = true;

function bed(): HttpTestingController {
  dialogAnswer = true;
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(),
      provideRouter([
        { path: 'imports', component: ImportListPage },
        { path: 'imports/new', component: ImportWizardPage },
        { path: 'imports/new/step/:step', component: ImportWizardPage },
        { path: 'imports/:id/step/:step', component: ImportWizardPage },
        { path: 'imports/:id', component: ImportDetailPage },
        { path: 'assets', component: Stub },
      ]),
      { provide: MatDialog, useValue: { open: () => ({ afterClosed: () => of(dialogAnswer) }) } },
    ],
  });
  return TestBed.inject(HttpTestingController);
}

const TEMPLATES: ImportTemplateView[] = [
  { kind: 'assets', version: 1, importOrder: 3, columns: [{ name: 'tag', required: true, description: 't', example: 'P-1' }], permissionArea: 'assets', permissionAction: 'create', canImport: true },
];

function batch(over: Partial<ImportBatchDetail> = {}): ImportBatchDetail {
  return {
    id: 'b1', batchNumber: 'IMP-000008', kind: 'assets', templateVersion: 1, sourceFileId: 'f1', fileName: 'assets_ng1.csv', fileSizeBytes: 14_336,
    fileHash: 'b41e', mode: 'create_only', skipBadRows: false, status: 'validated', uploadedByName: 'Pat Planner', uploadedAt: '2026-10-30T12:55:00Z',
    committedByName: null, committedAt: null, rowsTotal: 3, counts: { created: 0, updated: 0, unchanged: 0, errors: 0, skipped: 0, pending: 3 },
    hasErrorFile: false, duplicateOfBatch: null, warnings: [], canRun: true, canUndo: false, rowVersion: 4, timeZone: 'America/Chicago', ...over,
  };
}

/** Opens a wizard route for batch b1 and answers its two reads (templates, then the batch). */
async function openBatchStep(http: HttpTestingController, url: string, b: ImportBatchDetail | 404): Promise<RouterTestingHarness> {
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  (await request(http, '/api/v1/imports/templates')).flush(TEMPLATES);
  const get = await request(http, '/api/v1/imports/b1');
  if (b === 404) get.flush({ type: 'x', title: 'Not found', status: 404, detail: 'Not found.' }, { status: 404, statusText: 'Not Found' });
  else get.flush(b);
  await nav;
  await settle(h);
  return h;
}

const current = (el: HTMLElement) => el.querySelector('li.wz-step[aria-current="step"]')?.textContent ?? '';
const words = (el: HTMLElement) => [...el.querySelectorAll('li.wz-step .wz-word')].map((w) => w.textContent?.trim());
const stepItem = (el: HTMLElement, label: string) => [...el.querySelectorAll('li.wz-step')].find((li) => li.textContent?.includes(label)) as HTMLElement;

describe('import wizard steps (UX1 Round B, pure rules)', () => {
  it('an uncommitted batch resumes at the first step not Done; the furthest step a route may show follows the server state', () => {
    expect(isUncommitted('validated')).toBe(true);
    expect(isUncommitted('dry_run_done')).toBe(true);
    expect(['committed', 'rejected', 'undone', 'discarded', 'uploaded'].some(isUncommitted)).toBe(false);
    expect(draftStep('validated')).toBe(3);
    expect(draftStep('dry_run_done')).toBe(5);
    expect(maxStep(null, false)).toBe(1);
    expect(maxStep(null, true)).toBe(2);
    expect(maxStep('validated', true)).toBe(4);
    expect(maxStep('dry_run_done', true)).toBe(5);
  });

  it('states: earlier steps Done, the shown step Current (Needs attention after a failed Next), later ones Upcoming', () => {
    expect(importStepStates(LABELS, 3, false).map((s) => s.state)).toEqual(['done', 'done', 'current', 'upcoming', 'upcoming']);
    expect(importStepStates(LABELS, 1, true).map((s) => s.state)).toEqual(['attention', 'upcoming', 'upcoming', 'upcoming', 'upcoming']);
    expect(importStepStates(LABELS, 5, false).map((s) => s.label)).toEqual(LABELS);
  });
});

describe('scr-wiz-import on step routes (UX1 Round B)', () => {
  it('/imports/new is step 1 and keeps its URL; no old stepper markup; Next with a template opens /imports/new/step/2?kind=assets', async () => {
    const http = bed();
    signInAs(['imports.view', 'imports.create']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/imports/new');
    (await request(http, '/api/v1/imports/templates')).flush(TEMPLATES);
    await nav;
    await settle(h);
    const router = TestBed.inject(Router);
    expect(router.url).toBe('/imports/new');
    let el = h.routeNativeElement as HTMLElement;
    expect(el.querySelector('ol.ww-stepper')).toBeNull();
    expect(current(el)).toContain('Choose template');
    expect(el.querySelectorAll('li.wz-step').length).toBe(5);
    expect([...el.querySelectorAll('li.wz-step .wz-label')].map((x) => x.textContent)).toEqual(LABELS);
    expect(el.querySelector('#wz-step-h')?.textContent).toBe('Step 1: Choose template');

    // Next checks only this step: the error at the field and in the frame's summary; the step needs attention
    button(el, 'Next').click();
    await settle(h);
    expect(el.querySelector('#w1-e')?.textContent).toBe('Choose a template.');
    expect(el.querySelector('.wz-errsum li')?.textContent).toBe('Choose template: Choose a template.');
    expect(words(el)).toContain('Needs attention');

    const select = el.querySelector('#w1-tpl') as HTMLSelectElement;
    select.value = 'assets';
    select.dispatchEvent(new Event('change'));
    await settle(h);
    button(el, 'Next').click();
    (await request(http, '/api/v1/imports/templates')).flush(TEMPLATES);
    await settle(h);
    expect(router.url).toBe('/imports/new/step/2?kind=assets');
    el = h.routeNativeElement as HTMLElement;
    expect(el.querySelector('#wz-step-h')?.textContent).toBe('Step 2: Upload CSV');
    expect(stepItem(el, 'Choose template').querySelector('button')).not.toBeNull();

    // Back keeps the template (it is in the route)
    button(el, 'Back').click();
    (await request(http, '/api/v1/imports/templates')).flush(TEMPLATES);
    await settle(h);
    el = h.routeNativeElement as HTMLElement;
    expect(router.url).toBe('/imports/new?kind=assets');
    expect((el.querySelector('#w1-tpl') as HTMLSelectElement).value).toBe('assets');
  });

  it('/imports/new/step/2 without a template goes back to step 1', async () => {
    const http = bed();
    signInAs(['imports.view', 'imports.create']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/imports/new/step/2');
    (await request(http, '/api/v1/imports/templates')).flush(TEMPLATES);
    await nav;
    (await request(http, '/api/v1/imports/templates')).flush(TEMPLATES);
    await settle(h);
    expect(TestBed.inject(Router).url).toBe('/imports/new');
    expect((h.routeNativeElement as HTMLElement).querySelector('#wz-step-h')?.textContent).toBe('Step 1: Choose template');
  });

  it('a validated batch: a refresh of step 3 keeps step 3 (Done steps are buttons, later ones are not); Back to 2 and 1 shows the staged file and template', async () => {
    const http = bed();
    signInAs(['imports.view', 'imports.create']);
    const h = await openBatchStep(http, '/imports/b1/step/3', batch());
    let el = h.routeNativeElement as HTMLElement;
    expect(el.querySelector('#wz-step-h')?.textContent).toBe('Step 3: Choose mode');
    expect(current(el)).toContain('Choose mode');
    expect(stepItem(el, 'Choose template').querySelector('button')).not.toBeNull();
    expect(stepItem(el, 'Upload CSV').querySelector('button')).not.toBeNull();
    expect(stepItem(el, 'Dry run').querySelector('button')).toBeNull();
    expect(stepItem(el, 'Commit batch').querySelector('button')).toBeNull();
    expect(el.textContent).toContain('rows staged in batch IMP-000008');
    expect(el.textContent).toContain('Draft IMP-000008 is kept on the server.');
    expect((el.querySelector('#w3-c') as HTMLInputElement).checked).toBe(true);

    button(el, 'Back').click();
    await settle(h);
    el = h.routeNativeElement as HTMLElement;
    expect(TestBed.inject(Router).url).toBe('/imports/b1/step/2');
    expect(el.querySelector('#wz-step-h')?.textContent).toBe('Step 2: Upload CSV');
    expect(el.querySelector('#w2-file')).toBeNull();
    expect(el.textContent).toContain('File assets_ng1.csv is uploaded as batch IMP-000008 (3 rows).');

    button(el, 'Back').click();
    await settle(h);
    el = h.routeNativeElement as HTMLElement;
    expect(TestBed.inject(Router).url).toBe('/imports/b1/step/1');
    const select = el.querySelector('#w1-tpl') as HTMLSelectElement;
    expect(select.value).toBe('assets');
    expect(select.disabled).toBe(true);
    http.expectNone('/api/v1/imports/b1/discard');
  });

  it('a step beyond the server state opens the first step not Done (validated: step 5 -> step 3)', async () => {
    const http = bed();
    signInAs(['imports.view', 'imports.create']);
    const h = await openBatchStep(http, '/imports/b1/step/5', batch());
    expect(TestBed.inject(Router).url).toBe('/imports/b1/step/3');
    expect((h.routeNativeElement as HTMLElement).querySelector('#wz-step-h')?.textContent).toBe('Step 3: Choose mode');
  });

  it('a dry_run_done batch: step 5 shows the summary with a Change link per step, one sentence, and Commit batch', async () => {
    const http = bed();
    signInAs(['imports.view', 'imports.create']);
    const h = await openBatchStep(http, '/imports/b1/step/5', batch({ status: 'dry_run_done', skipBadRows: true, counts: { created: 2, updated: 0, unchanged: 0, errors: 1, skipped: 0, pending: 0 } }));
    const el = h.routeNativeElement as HTMLElement;
    expect(el.querySelector('#wz-step-h')?.textContent).toBe('Step 5: Commit batch');
    expect(current(el)).toContain('Commit batch');
    const changes = [...el.querySelectorAll('a.wz-change')].map((a) => [a.getAttribute('aria-label'), a.getAttribute('href')]);
    expect(changes).toEqual([
      ['Change step 1, Choose template', '/imports/b1/step/1'], ['Change step 2, Upload CSV', '/imports/b1/step/2'],
      ['Change step 3, Choose mode', '/imports/b1/step/3?skip=1'], ['Change step 4, Dry run', '/imports/b1/step/4?skip=1'],
    ]);
    expect(el.querySelector('.wz-willhappen')?.textContent).toContain('Skip bad rows is on, so 2 rows import and the error file holds 1.');
    const primary = button(el, 'Commit batch');
    expect(primary.disabled).toBe(false);
  });

  it('a role that cannot commit sees Commit batch disabled with the reason (9.4, 10.7)', async () => {
    const http = bed();
    signInAs(['imports.view']);
    const h = await openBatchStep(http, '/imports/b1/step/5', batch({ status: 'dry_run_done', canRun: false }));
    const el = h.routeNativeElement as HTMLElement;
    const primary = button(el, 'Commit batch');
    expect(primary.disabled).toBe(true);
    expect(el.querySelector('#' + primary.getAttribute('aria-describedby'))?.textContent).toContain('Read only for your role.');
  });

  it('a committed batch\'s step route opens the batch record', async () => {
    const http = bed();
    signInAs(['imports.view']);
    const h = await openBatchStep(http, '/imports/b1/step/3', batch({ status: 'committed' }));
    (await request(http, '/api/v1/imports/b1')).flush(batch({ status: 'committed' }));
    (await request(http, '/api/v1/imports/b1/rows')).flush({ items: [], total: 0, pageNumber: 1, pageSize: 25 });
    await settle(h);
    expect(TestBed.inject(Router).url).toBe('/imports/b1');
    expect((h.routeNativeElement as HTMLElement).querySelector('h1')?.textContent).toBe('Import batch IMP-000008');
  });

  it('another person\'s draft (404) shows no step and discloses nothing', async () => {
    const http = bed();
    signInAs(['imports.view', 'imports.create']);
    const h = await openBatchStep(http, '/imports/b1/step/3', 404);
    const el = h.routeNativeElement as HTMLElement;
    expect(el.querySelector('#wz-step-h')).toBeNull();
    expect(el.querySelector('.ww-empty h2')?.textContent).toBe('This import does not exist or is not available to you');
  });

  it('Cancel with nothing entered leaves for the import list without asking', async () => {
    const http = bed();
    signInAs(['imports.view', 'imports.create']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/imports/new');
    (await request(http, '/api/v1/imports/templates')).flush(TEMPLATES);
    await nav;
    await settle(h);
    button(h.routeNativeElement as HTMLElement, 'Cancel').click();
    (await request(http, '/api/v1/imports')).flush({ items: [], total: 0, pageNumber: 1, pageSize: 25, anyBatches: false, canStart: true, timeZone: 'UTC' });
    await settle(h);
    expect(TestBed.inject(Router).url).toBe('/imports');
  });
});

describe('scr-ast-import-list drafts (UX1 Round B)', () => {
  const DRAFT_PAGE: ImportPage = {
    items: [
      { id: 'b1', batchNumber: 'IMP-000008', kind: 'assets', fileName: 'assets_ng1.csv', uploadedByName: 'Pat Planner', uploadedAt: '2026-10-30T12:55:00Z',
        status: 'validated', rowsTotal: 3, rowsOk: 3, rowsError: 0, hasErrorFile: false, draft: { step: 3, of: 5 }, discardable: true },
      { id: 'b2', batchNumber: 'IMP-000007', kind: 'assets', fileName: 'old.csv', uploadedByName: 'Pat Planner', uploadedAt: '2026-10-29T12:55:00Z',
        status: 'discarded', rowsTotal: 2, rowsOk: 2, rowsError: 0, hasErrorFile: false, draft: null, discardable: false },
    ],
    total: 2, pageNumber: 1, pageSize: 25, anyBatches: true, canStart: true, timeZone: 'America/Chicago',
  };

  async function openList(http: HttpTestingController): Promise<{ h: RouterTestingHarness; el: HTMLElement }> {
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/imports');
    const r = await request(http, '/api/v1/imports');
    expect(r.request.params.get('sort')).toBe('uploadedAt');
    expect(r.request.params.get('dir')).toBe('desc');
    r.flush(DRAFT_PAGE);
    await nav;
    await settle(h);
    return { h, el: h.routeNativeElement as HTMLElement };
  }

  it('a draft shows "Draft - step 3 of 5" with Resume (named with the batch) opening its first step not Done; a discarded batch shows Discarded', async () => {
    const http = bed();
    signInAs(['imports.view', 'imports.create']);
    const { h, el } = await openList(http);
    const [draftRow, discardedRow] = [...el.querySelectorAll('tbody tr')] as HTMLElement[];
    expect(draftRow.querySelector('.wz-draft')?.textContent?.trim()).toBe('Draft - step 3 of 5');
    expect(discardedRow.querySelector('.ww-status')?.textContent?.trim()).toBe('Discarded');
    expect(discardedRow.textContent).not.toContain('Resume');
    const resume = [...draftRow.querySelectorAll('button')].find((b) => b.textContent?.trim().startsWith('Resume'))!;
    expect(resume.textContent?.replace(/\s+/g, ' ').trim()).toBe('Resume IMP-000008');
    // sortable headers carry aria-sort; the row count is under the list
    expect(el.querySelector('th[aria-sort="descending"]')?.textContent).toContain('Uploaded');
    expect(el.querySelector('.ww-listfoot')?.textContent).toContain('Showing 2 of 2 import batches');
    expect(el.querySelector('section[aria-labelledby="others-h"]')).toBeNull(); // not an administrator
    resume.click();
    (await request(http, '/api/v1/imports/templates')).flush(TEMPLATES);
    (await request(http, '/api/v1/imports/b1')).flush(batch());
    await settle(h);
    expect(TestBed.inject(Router).url).toBe('/imports/b1/step/3');
  });

  it('Discard is confirmed first, sends the row version, and the toast says the draft was discarded (no Undo)', async () => {
    const http = bed();
    signInAs(['imports.view', 'imports.create']);
    const { h, el } = await openList(http);
    const discard = [...el.querySelectorAll('tbody tr:first-child button')].find((b) => b.textContent?.trim().startsWith('Discard')) as HTMLButtonElement;
    discard.click();
    (await request(http, '/api/v1/imports/b1')).flush(batch({ rowVersion: 7 }));
    const post = await request(http, '/api/v1/imports/b1/discard', 'POST');
    expect(post.request.body).toEqual({ rowVersion: 7 });
    post.flush(null, { status: 204, statusText: 'No Content' });
    (await request(http, '/api/v1/imports')).flush(DRAFT_PAGE);
    await settle(h);
    const toast = TestBed.inject(Toast).current();
    expect(toast?.text).toBe('Draft IMP-000008 discarded.');
    expect(toast?.undo).toBeUndefined();
  });

  it('Discard answered "keep" by the dialog sends nothing', async () => {
    const http = bed();
    dialogAnswer = undefined;
    signInAs(['imports.view', 'imports.create']);
    const { h, el } = await openList(http);
    ([...el.querySelectorAll('tbody tr:first-child button')].find((b) => b.textContent?.trim().startsWith('Discard')) as HTMLButtonElement).click();
    await settle(h);
    http.expectNone('/api/v1/imports/b1/discard');
    http.expectNone('/api/v1/imports/b1');
  });

  it('an administrator sees "Drafts by others" (owner, friendly start, step, Discard; no Resume) and can discard one', async () => {
    const http = bed();
    signInAs(['imports.view', 'imports.create', 'imports.administer']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/imports');
    (await request(http, '/api/v1/imports')).flush({ ...DRAFT_PAGE, items: [] , anyBatches: false });
    (await request(http, '/api/v1/imports/drafts/others')).flush({ items: [
      { id: 'b9', number: 'IMP-000009', kind: 'assets', fileName: 'rd2.csv', ownerName: 'Pat Planner', createdAt: '2026-10-29T10:00:00Z', step: 5, of: 5, rowVersion: 3 },
    ] });
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    const section = el.querySelector('section[aria-labelledby="others-h"]') as HTMLElement;
    expect(section.querySelector('h2')?.textContent).toBe('Drafts by others');
    const cells = [...section.querySelectorAll('tbody td')].map((td) => td.textContent?.trim());
    expect(cells.slice(0, 4)).toEqual(['IMP-000009', 'Assets', 'rd2.csv', 'Pat Planner']);
    expect(section.querySelector('tbody time')?.getAttribute('datetime')).toBe('2026-10-29T10:00:00Z');
    expect(cells[5]).toBe('Step 5 of 5');
    expect(section.textContent).not.toContain('Resume');
    (section.querySelector('tbody button') as HTMLButtonElement).click();
    const post = await request(http, '/api/v1/imports/b9/discard', 'POST');
    expect(post.request.body).toEqual({ rowVersion: 3 });
    post.flush(null, { status: 204, statusText: 'No Content' });
    (await request(http, '/api/v1/imports')).flush({ ...DRAFT_PAGE, items: [], anyBatches: false });
    (await request(http, '/api/v1/imports/drafts/others')).flush({ items: [] });
    await settle(h);
    expect(TestBed.inject(Toast).current()?.text).toBe('Draft IMP-000009 discarded.');
    expect(section.textContent).toContain('No drafts by other people.');
  });
});
