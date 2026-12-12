import { TestRequest } from '@angular/common/http/testing';
import { Opened, buttons, path, seen, step, text, tick } from '../reports/reports-spec-kit';
import { openRoutes } from '../reports/reports-spec-kit-r3';
import { schedulingRoutes } from './scheduling.routes';

/**
 * Run 7 R3 (QA qa12, red first), ONB-R7-7 on scr-pm-import (/scheduling/pm/import). Contract frontend/e2e/run7-r3-contract.md section 10.
 * A preview with row errors offers "Download error file" (GET /scheduling/pm/import/{batchId}/error-file, through the API client); no
 * error, no button. A size refusal in the one shape (422 code, detail, rowCount/maxRows or bytes/maxBytes, errors.file) shows under the
 * file field; with no errors the detail is shown there (the frontend error mapper reads detail when errors is absent).
 */

afterEach(() => { seen.length = 0; });

const PREVIEW_URL = '/api/v1/scheduling/pm/import/preview';
const ERROR_FILE_URL = '/api/v1/scheduling/pm/import/pb-7/error-file';
const PERMS = ['scheduling.view', 'scheduling.create'];

async function openImport(): Promise<Opened> {
  return openRoutes([{ path: 'scheduling', children: schedulingRoutes }], '/scheduling/pm/import', {}, PERMS, null);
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

async function previewFile(o: Opened): Promise<TestRequest> {
  const input = o.el.querySelector('#pi-file') as HTMLInputElement;
  expect(input, 'the file field').toBeTruthy();
  Object.defineProperty(input, 'files', { value: [new File(['name,asset_tag\r\n=SUM(1),P-1\r\n'], 'pm.csv', { type: 'text/csv' })], configurable: true });
  input.dispatchEvent(new Event('change', { bubbles: true }));
  await step(o);
  buttons(o.el.querySelector('.pi-wz') ?? o.el, /^Preview$/)[0].click();
  return request(o, PREVIEW_URL, 'POST');
}

const report = (errors: { line: number; field: string | null; reason: string }[]) =>
  ({ batchId: 'pb-7', state: 'previewed', rows: 6, creates: 4 - errors.length + 2, updates: 0, unchanged: 0, proposals: 0, errors, pendingApproval: [] });
const asBlob = (r: TestRequest, body: string) => (r.request.responseType === 'blob' ? new Blob([body]) : body);

describe('scr-pm-import error file and refusal shape (ONB-R7-7, Run 7 R3)', () => {
  it('ONB_R7_7_AC4_GivenAPreviewWithRowErrors_WhenShown_ThenDownloadErrorFileAsksTheBatchErrorFile', async () => {
    const o = await openImport();
    (await previewFile(o)).flush(report([{ line: 2, field: 'name', reason: 'Name is required.' }, { line: 5, field: 'asset_tag', reason: 'Asset not found.' }]));
    await step(o);
    const b = buttons(o.el, /^Download error file$/)[0];
    expect(b, 'Download error file when rows failed').toBeTruthy();
    b.click();
    const r = await request(o, ERROR_FILE_URL);
    r.flush(asBlob(r, '﻿name,asset_tag,row_number,error\r\n\'=SUM(1),P-1,2,Name is required.\r\n') as Blob);
    await step(o);
    expect(o.el.querySelector('#pi-fail')).toBeNull();
  });

  it('ONB_R7_7_AC4_GivenACleanPreview_WhenShown_ThenNoDownloadErrorFile', async () => {
    const o = await openImport();
    (await previewFile(o)).flush(report([]));
    await step(o);
    expect(buttons(o.el, /^Download error file$/).length).toBe(0);
  });

  it('ONB_R7_7_AC3_GivenTheTenantRowLimit_WhenRefusedWithTheOneShape_ThenTheDetailShowsUnderTheFileField', async () => {
    const o = await openImport();
    const detail = 'The file has 150 rows; one PM schedule import takes at most 100 rows. Split it into smaller files.';
    (await previewFile(o)).flush({ status: 422, title: 'Refused', code: 'import_too_large', detail, rowCount: 150, maxRows: 100, errors: { file: [detail] } },
      { status: 422, statusText: 'Refused' });
    await step(o);
    expect(text(o.el.querySelector('#pi-file-e'))).toBe(detail);
  });

  it('ONB_R7_7_AC2_GivenARefusalWithDetailOnly_WhenRefused_ThenTheDetailShowsUnderTheFileField', async () => {
    const o = await openImport();
    const detail = 'The file is 6,144 KB; the limit is 5,120 KB. Split it into smaller files.';
    (await previewFile(o)).flush({ status: 422, title: 'Refused', code: 'import_file_too_large', detail, bytes: 6291456, maxBytes: 5242880 },
      { status: 422, statusText: 'Refused' });
    await step(o);
    expect(text(o.el.querySelector('#pi-file-e'))).toBe(detail);
  });
});
