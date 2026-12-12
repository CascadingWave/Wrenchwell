import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Component } from '@angular/core';
import { MatDialog } from '@angular/material/dialog';
import { of } from 'rxjs';
import { Session } from '../../core/session';
import { PmImport } from './pm-import';

/**
 * Run 4 R4b frontend, scr-pm-import (QA, red first: pm-import.ts does not exist yet, so an import error is the expected red).
 * Contract: brief qa_r4b; forks r4_forks.md K61, K62; PmR4Contracts.cs PmImportReport { batchId, state, rows, creates, updates, unchanged,
 * proposals, errors: [{ line, field, reason }], pendingApproval? }. API (all /api/v1, camelCase): POST /scheduling/pm/import/preview
 * (multipart, field "file") -> PmImportReport (state previewed, writes nothing but the batch row); POST /scheduling/pm/import/{batchId}/commit
 * -> PmImportReport (state committed; all-or-nothing; a second commit answers 409). Route /scheduling/pm/import (lazy, declared before pm/:id),
 * data-ww-form="pm-import". Component: QA choice PmImport in features/scheduling/pm-import.ts (beside pm-list.ts, like the R2b/R3b names).
 * Mockup (the only UI source): design/ui-spec/scr-pm-import.html on the REUSE frame shell/wizard (step indicator li.wz-step, action bar Cancel /
 * Back / primary; Cancel asks in the app dialog when anything was entered). Spec: PM 7.12, 10 (scr-pm-import).
 * ACs: PMS-18 AC1 (dry run lists each bad row with line and reason and writes nothing), AC2 (commit stamps the batch; all-or-nothing),
 * AC3 (a row changing a protected attribute is reported "pending approval"), AC4 (export/import round trip is the backend's).
 * Mockup-vs-contract differences resolved here (one line each):
 * - steps: mockup states Upload / Preview / Committing / Done; spec 7.12 and the brief name the three steps Choose file, Preview, Commit:
 *   the brief's labels are asserted.
 * - commit with errors: the mockup offers "Commit the 2 ready rows and skip the 3 others"; K61 is all-or-nothing and the brief says commit is
 *   disabled while errors exist: the contract is asserted (no partial commit).
 * - mockup "Match assets by" (Asset number / Label code): not in the contract (assets by tag, K61): not asserted.
 * - mockup preview table per row (Row / Name / Asset tag / ... / Result); the contract report has counts and errors only: counts and each
 *   error's line and reason are asserted; pending approval rows come from report.pendingApproval.
 * - mockup "up to 500 rows"; rule data import_max_rows 5000 (K49): the number is not asserted.
 * QA assumptions (one line each):
 * - the file is an input[type=file] inside form pm-import; the step-1 primary is "Preview", "Next" or "Upload and preview"; the commit button
 *   is "Commit" or "Commit N rows" (on step 2, or on step 3 after "Next").
 * - "disabled with a reason" = disabled and aria-describedby names an element with text (the wizard frame's wz-why).
 * - Cancel with no file leaves for /scheduling/pm without asking; with a chosen file it asks through AppDialog.confirmLeave (MatDialog).
 */

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Pat Planner', email: 'planner@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));

async function request(http: HttpTestingController, url: string, method = 'GET', h?: { detectChanges(): void }): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick(i < 20 ? 0 : 25);
    h?.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await tick();
    h.detectChanges();
  }
}

/** Answers any read the page makes on load (sites, lookups) with an empty but valid body. */
function answerReads(http: HttpTestingController): void {
  for (const r of http.match((x) => x.method === 'GET')) r.flush(path(r.request) === '/api/v1/sites' ? [SITE] : {});
}

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const buttons = (root: ParentNode, name: RegExp) => [...root.querySelectorAll('button')].filter((b) => name.test(text(b))) as HTMLButtonElement[];
const isOff = (c: HTMLElement) => (c as HTMLButtonElement).disabled === true || c.getAttribute('aria-disabled') === 'true';

function describedText(c: HTMLElement, root: ParentNode): string {
  const ids = (c.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean);
  return ids.map((id) => text(root.querySelector(`[id="${id}"]`) ?? c.ownerDocument.getElementById(id))).join(' ');
}

const PRIMARY = /^(Preview|Next|Upload and preview|Upload)$/;
const COMMIT = /^Commit( \d+ (rows?|schedules?))?$/;

@Component({ template: '<p>list</p>' })
class ListStub {}

let dialogAnswer: unknown = 'keep';
let dialogOpened = 0;

function bed(): HttpTestingController {
  dialogAnswer = 'keep';
  dialogOpened = 0;
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(),
      provideRouter([
        { path: 'scheduling/pm/import', component: PmImport },
        { path: 'scheduling/pm', component: ListStub },
        { path: '**', component: ListStub },
      ]),
      { provide: MatDialog, useValue: { open: () => { dialogOpened++; return { afterClosed: () => of(dialogAnswer) }; } } },
    ],
  });
  return TestBed.inject(HttpTestingController);
}

async function openWizard(http: HttpTestingController): Promise<{ el: HTMLElement; h: RouterTestingHarness }> {
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/scheduling/pm/import');
  for (let i = 0; i < 4; i++) {
    answerReads(http);
    await tick();
  }
  await nav;
  await settle(h);
  answerReads(http);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h };
}

const wizardForm = (el: ParentNode) => (el.querySelector('form[data-ww-form="pm-import"]') ?? document.querySelector('form[data-ww-form="pm-import"]')) as HTMLFormElement | null;
const fileInput = (el: ParentNode) => (wizardForm(el) ?? el).querySelector('input[type="file"]') as HTMLInputElement | null;

async function chooseFile(el: HTMLElement, h: { detectChanges(): void }, name = 'pm-schedules.csv', body = 'number,name,site,asset_tag\r\n,Quarterly lube pump 5,NG1,AST-000170\r\n'): Promise<File> {
  const input = fileInput(el);
  expect(input, 'a file input in form pm-import').toBeTruthy();
  const file = new File([body], name, { type: 'text/csv' });
  Object.defineProperty(input!, 'files', { value: [file], configurable: true });
  input!.dispatchEvent(new Event('change', { bubbles: true }));
  input!.dispatchEvent(new Event('input', { bubbles: true }));
  await settle(h);
  return file;
}

const primary = (el: HTMLElement) => buttons(el, PRIMARY).pop();

/** The commit button: on the preview step, else on the step after "Next". */
async function commitButton(el: HTMLElement, h: { detectChanges(): void }): Promise<HTMLButtonElement | undefined> {
  let c = buttons(el, COMMIT).pop();
  if (!c) {
    const next = buttons(el, /^Next$/).pop();
    if (next && !isOff(next)) {
      next.click();
      await settle(h);
      c = buttons(el, COMMIT).pop();
    } else if (next) return next; // a disabled Next on the preview step blocks the commit just the same
  }
  return c;
}

const REPORT = (o: Record<string, unknown> = {}) => ({
  batchId: 'b1', state: 'previewed', rows: 5, creates: 2, updates: 1, unchanged: 0, proposals: 1,
  errors: [
    { line: 4, field: 'asset_tag', reason: 'No asset with the tag AST-999999 at Northgate Plant.' },
    { line: 6, field: 'first_due', reason: 'Use a local date in the form YYYY-MM-DD.' },
  ],
  pendingApproval: null, ...o,
});
const CLEAN = (o: Record<string, unknown> = {}) => REPORT({ rows: 4, creates: 2, updates: 1, proposals: 1, errors: [], ...o });

async function previewed(http: HttpTestingController, el: HTMLElement, h: { detectChanges(): void }, report: object): Promise<TestRequest> {
  await chooseFile(el, h);
  primary(el)!.click();
  await settle(h);
  const req = await request(http, '/api/v1/scheduling/pm/import/preview', 'POST', h);
  req.flush(report);
  await settle(h);
  return req;
}

describe('scr-pm-import (PmImport, PMS-18)', () => {
  it('PMS18_WIZ_GivenTheWizard_WhenOpened_ThenTheFormKeyTheThreeStepsChooseFilePreviewCommitAndStepOneIsCurrent', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.create', 'scheduling.edit']);
    const { el } = await openWizard(http);
    expect(text(el.querySelector('h1'))).toMatch(/Import PM schedules/i);
    expect(wizardForm(el), 'form pm-import').toBeTruthy();
    const labels = [...el.querySelectorAll('li.wz-step .wz-label')].map((x) => text(x));
    expect(labels).toEqual(['Choose file', 'Preview', 'Commit']);
    expect(text(el.querySelector('li.wz-step[aria-current="step"]'))).toContain('Choose file');
    expect(fileInput(el)!.getAttribute('accept') ?? '', 'CSV only').toMatch(/csv/i);
    expect(buttons(el, /^Download template$/).length + [...el.querySelectorAll('a')].filter((a) => /^Download template$/.test(text(a))).length, 'Download template').toBeGreaterThan(0);
  });

  it('PMS18_WIZ_GivenNoFile_WhenPreviewIsPressed_ThenTheFileFieldShowsAnErrorAndNothingIsSent', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.create']);
    const { el, h } = await openWizard(http);
    const go = primary(el);
    expect(go, 'the step-1 primary').toBeTruthy();
    if (!isOff(go!)) {
      go!.click();
      await settle(h);
      expect(fileInput(el)!.getAttribute('aria-invalid'), 'the file field is marked').toBe('true');
      expect(text(el)).toMatch(/choose (a|the) (CSV )?file|file is required|select a file/i);
    } else {
      expect(describedText(go!, el).length, 'the disabled primary names its reason').toBeGreaterThan(0);
    }
    http.expectNone((r) => r.method === 'POST');
  });

  it('PMS18_AC1_GivenAFileWithBadRows_WhenPreviewed_ThenItPostsTheFileAsMultipartAndShowsTheCountsAndEachErrorWithLineAndReason', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.create', 'scheduling.edit']);
    const { el, h } = await openWizard(http);
    const req = await previewed(http, el, h, REPORT());
    const body = req.request.body as FormData;
    expect(body instanceof FormData, 'multipart form data').toBe(true);
    const sent = body.get('file') as File | null;
    expect(sent, 'the field "file"').toBeTruthy();
    expect(sent!.name).toBe('pm-schedules.csv');
    expect(text(el.querySelector('li.wz-step[aria-current="step"]'))).toContain('Preview');
    const t = text(el);
    expect(t).toMatch(/\b5\b[^.]{0,20}rows?|rows?[^.]{0,20}\b5\b/i);
    expect(t).toMatch(/\b2\b[^.]{0,30}(create|new)|(create|new)[^.]{0,30}\b2\b/i);
    expect(t).toMatch(/\b1\b[^.]{0,30}update|update[^.]{0,30}\b1\b/i);
    expect(t).toMatch(/pending approval/i);
    for (const e of REPORT().errors) {
      const row = ([...el.querySelectorAll('tbody tr, li')] as HTMLElement[]).filter((r) => text(r).includes(e.reason)).sort((a, b) => text(a).length - text(b).length)[0];
      expect(row, `the error "${e.reason}"`).toBeTruthy();
      expect(text(row)).toMatch(new RegExp(`(Line|Row)?\\s*\\b${e.line}\\b`));
    }
  });

  it('PMS18_AC1_GivenErrorsInThePreview_WhenShown_ThenCommitIsDisabledWithAReasonAndNothingIsCommitted', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.create', 'scheduling.edit']);
    const { el, h } = await openWizard(http);
    await previewed(http, el, h, REPORT());
    const c = await commitButton(el, h);
    expect(c, 'a Commit (or Next) control').toBeTruthy();
    expect(isOff(c!), 'commit is disabled while errors exist (all-or-nothing, K61)').toBe(true);
    expect(describedText(c!, el).length, 'it names its reason').toBeGreaterThan(0);
    c!.click();
    await settle(h);
    http.expectNone((r) => r.method === 'POST' && /\/import\/[^/]+\/commit$/.test(path(r)));
  });

  it('PMS18_AC1_GivenErrors_WhenACorrectedFileIsChosen_ThenANewPreviewIsAskedAndCommitBecomesAvailable', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.create', 'scheduling.edit']);
    const { el, h } = await openWizard(http);
    await previewed(http, el, h, REPORT());
    if (!fileInput(el)) {
      buttons(el, /^Back$/).pop()?.click();
      await settle(h);
    }
    await chooseFile(el, h, 'pm-schedules-fixed.csv');
    const again = primary(el) ?? buttons(el, /^(Preview again|Upload again)$/).pop();
    again?.click();
    await settle(h);
    const req = await request(http, '/api/v1/scheduling/pm/import/preview', 'POST', h);
    expect(((req.request.body as FormData).get('file') as File).name).toBe('pm-schedules-fixed.csv');
    req.flush(CLEAN({ batchId: 'b2' }));
    await settle(h);
    const c = await commitButton(el, h);
    expect(c && !isOff(c), 'commit is available with no errors').toBe(true);
  });

  it('PMS18_AC2_GivenACleanPreview_WhenCommitted_ThenItPostsTheBatchCommitAndListsThePendingApprovalRows', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.create', 'scheduling.edit']);
    const { el, h } = await openWizard(http);
    await previewed(http, el, h, CLEAN());
    http.expectNone((r) => r.method === 'POST' && /\/commit$/.test(path(r)));
    const c = await commitButton(el, h);
    expect(c && !isOff(c), 'Commit').toBe(true);
    c!.click();
    await settle(h);
    const confirm = document.querySelector('[role="dialog"], dialog');
    if (confirm && buttons(confirm, /^Commit/).length) buttons(confirm, /^Commit/).pop()!.click();
    await settle(h);
    const post = await request(http, '/api/v1/scheduling/pm/import/b1/commit', 'POST', h);
    post.flush(CLEAN({ state: 'committed', pendingApproval: ['PM-000019 Annual pressure vessel inspection'] }));
    await settle(h);
    expect(text(document.body)).toContain('PM-000019 Annual pressure vessel inspection');
    expect(text(document.body)).toMatch(/pending approval/i);
    expect(text(document.body)).toMatch(/\b2\b[^.]{0,40}(created|draft)|(created|draft)[^.]{0,40}\b2\b/i);
  });

  it('PMS18_AC2_GivenTheBatchWasAlreadyCommitted_WhenCommitAnswers409_ThenTheMessageShowsAndNothingIsPostedAgain', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.create', 'scheduling.edit']);
    const { el, h } = await openWizard(http);
    await previewed(http, el, h, CLEAN());
    (await commitButton(el, h))!.click();
    await settle(h);
    const confirm = document.querySelector('[role="dialog"], dialog');
    if (confirm && buttons(confirm, /^Commit/).length) buttons(confirm, /^Commit/).pop()!.click();
    await settle(h);
    const post = await request(http, '/api/v1/scheduling/pm/import/b1/commit', 'POST', h);
    post.flush({ type: 'urn:wrenchwell:problem:pm-import-committed', title: 'Request refused', status: 409, detail: 'This import was already committed.', code: 'pm_import_committed' },
      { status: 409, statusText: 'Conflict' });
    await settle(h);
    expect(text(document.body)).toContain('This import was already committed.');
    expect(http.match((r) => r.method === 'POST' && /\/commit$/.test(path(r))).length, 'no automatic retry').toBe(0);
  });

  it('PMS18_WIZ_GivenNoFile_WhenCancelled_ThenItLeavesForTheListWithoutAsking', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.create']);
    const { el, h } = await openWizard(http);
    buttons(el, /^Cancel$/).pop()!.click();
    await settle(h);
    await tick(20);
    await settle(h);
    expect(dialogOpened, 'no question without a file').toBe(0);
    expect(TestBed.inject(Router).url).toBe('/scheduling/pm');
  });

  it('PMS18_WIZ_GivenAChosenFile_WhenCancelled_ThenItAsksBeforeLeavingAndStaysWhenKept', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.create']);
    const { el, h } = await openWizard(http);
    await chooseFile(el, h);
    dialogAnswer = 'keep';
    buttons(el, /^Cancel$/).pop()!.click();
    await settle(h);
    await tick(20);
    await settle(h);
    expect(dialogOpened, 'the leave question').toBe(1);
    expect(TestBed.inject(Router).url).toBe('/scheduling/pm/import');
    dialogAnswer = 'discard';
    buttons(el, /^Cancel$/).pop()!.click();
    await settle(h);
    await tick(20);
    await settle(h);
    expect(TestBed.inject(Router).url).toBe('/scheduling/pm');
    http.expectNone((r) => r.method === 'POST');
  });
});
