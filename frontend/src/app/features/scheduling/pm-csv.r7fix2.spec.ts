import { TestBed } from '@angular/core/testing';
import { HttpClient, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { ApiError } from '../../core/api';
import { Opened, buttons, path, seen, step, tick } from '../reports/reports-spec-kit';
import { openRoutes } from '../reports/reports-spec-kit-r3';
import { downloadCsv } from './pm-csv';
import { schedulingRoutes } from './scheduling.routes';

/**
 * Run 7 review fix round 2, item 38 part 1 (QA qa14, red first). pm-csv.ts downloadCsv (the PM import error file, the PM template): an HTTP
 * problem answer (a blob body, since the request asks for a blob) is thrown as an ApiError that CARRIES the problem detail (today it is
 * new ApiError(status, null, null)); on scr-pm-import "Download error file" sets busy while the download runs and clears it after.
 */

afterEach(() => { seen.length = 0; });

const ERROR_FILE_PATH = '/scheduling/pm/import/pb-7/error-file';
const ERROR_FILE_URL = '/api/v1' + ERROR_FILE_PATH;
const DETAIL = 'The error file of this preview has expired. Preview the file again.';
const problemBlob = (status: number) =>
  new Blob([JSON.stringify({ type: 'about:blank', title: 'Not found', status, detail: DETAIL })], { type: 'application/problem+json' });

describe('FIX2_38 pm-csv downloadCsv keeps the problem detail', () => {
  function setup(): { http: HttpClient; ctl: HttpTestingController } {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    return { http: TestBed.inject(HttpClient), ctl: TestBed.inject(HttpTestingController) };
  }

  for (const status of [404, 410, 422]) {
    it(`FIX2_38 GivenAProblem${status}WithDetail_WhenDownloaded_ThenTheApiErrorCarriesTheDetail`, async () => {
      const { http, ctl } = setup();
      const p = downloadCsv(http, ERROR_FILE_PATH, {}, 'pm-import-errors.csv').then(() => null, (e: unknown) => e);
      const r = ctl.expectOne((x) => x.url === ERROR_FILE_URL);
      r.flush(problemBlob(status), { status, statusText: 'Refused' });
      const err = await p;
      expect(err, 'an ApiError').toBeInstanceOf(ApiError);
      expect((err as ApiError).status).toBe(status);
      expect((err as ApiError).problem, 'the problem is kept (not null)').not.toBeNull();
      expect((err as ApiError).problem?.detail).toBe(DETAIL);
    });
  }

  it('FIX2_38 sibling GivenA200File_WhenDownloaded_ThenResolvesWithTheExportNotice (pin)', async () => {
    const { http, ctl } = setup();
    const p = downloadCsv(http, ERROR_FILE_PATH, {}, 'pm-import-errors.csv');
    const r = ctl.expectOne((x) => x.url === ERROR_FILE_URL);
    r.flush(new Blob(['name,row_number,error\r\n']), { headers: { 'X-Export-Notice': 'capped' } });
    expect(await p).toBe('capped');
  });
});

// ------------------------------------------------------------------------------------------------ scr-pm-import

const PREVIEW_URL = '/api/v1/scheduling/pm/import/preview';
const PERMS = ['scheduling.view', 'scheduling.create'];

async function request(o: Opened, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = o.http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick(i < 20 ? 0 : 20);
    o.h.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function withErrors(): Promise<Opened> {
  const o = await openRoutes([{ path: 'scheduling', children: schedulingRoutes }], '/scheduling/pm/import', {}, PERMS, null);
  const input = o.el.querySelector('#pi-file') as HTMLInputElement;
  Object.defineProperty(input, 'files', { value: [new File(['name,asset_tag\r\n,P-1\r\n'], 'pm.csv', { type: 'text/csv' })], configurable: true });
  input.dispatchEvent(new Event('change', { bubbles: true }));
  await step(o);
  buttons(o.el.querySelector('.pi-wz') ?? o.el, /^Preview$/)[0].click();
  (await request(o, PREVIEW_URL, 'POST')).flush({
    batchId: 'pb-7', state: 'previewed', rows: 2, creates: 1, updates: 0, unchanged: 0, proposals: 0,
    errors: [{ line: 2, field: 'name', reason: 'Name is required.' }], pendingApproval: [],
  });
  await step(o);
  return o;
}

describe('FIX2_38 scr-pm-import Download error file: busy and the server detail', () => {
  it('FIX2_38 GivenARowErrorPreview_WhenTheErrorFileIsDownloading_ThenBusyIsSetDuringAndClearedAfter', async () => {
    const o = await withErrors();
    const cmp = o.h.routeDebugElement!.componentInstance as { busy: () => boolean };
    buttons(o.el, /^Download error file$/)[0].click();
    const r = await request(o, ERROR_FILE_URL);
    o.h.detectChanges();
    expect(cmp.busy(), 'busy while the download runs').toBe(true);
    expect((buttons(o.el, /^Download error file$/)[0] as HTMLButtonElement).disabled, 'the button is disabled meanwhile').toBe(true);
    r.flush(new Blob(['name,asset_tag,row_number,error\r\n,P-1,2,Name is required.\r\n']));
    await step(o);
    expect(cmp.busy(), 'busy cleared after').toBe(false);
  });

  it('FIX2_38 GivenARefusedErrorFile_WhenDownloaded_ThenTheServerDetailIsShownAndBusyCleared', async () => {
    const o = await withErrors();
    const cmp = o.h.routeDebugElement!.componentInstance as { busy: () => boolean };
    buttons(o.el, /^Download error file$/)[0].click();
    const r = await request(o, ERROR_FILE_URL);
    r.flush(problemBlob(404), { status: 404, statusText: 'Not Found' });
    for (let i = 0; i < 5; i++) await step(o);
    expect((o.el.textContent ?? '').replace(/\s+/g, ' '), 'the server detail on the page').toContain(DETAIL);
    expect(cmp.busy()).toBe(false);
  });
});
