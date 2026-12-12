import { TestRequest } from '@angular/common/http/testing';
import { Opened, buttons, path, seen, step, tick } from '../reports/reports-spec-kit';
import { openRoutes } from '../reports/reports-spec-kit-r3';
import { schedulingRoutes } from './scheduling.routes';

/**
 * Run 7 Gate 4 fix loop, item 41 part (QA qa19, red first). On scr-pm-import "Download error file" sets busy (FIX2_38), and busy today also
 * shows the commit step's status text "Committing. Nothing is saved unless every row is saved..." while the error file downloads. The
 * download has its own status text, "Preparing the error file." (role="status"), and the Committing text is absent meanwhile. Helpers follow
 * pm-csv.r7fix2.spec.ts.
 */

afterEach(() => { seen.length = 0; });

const ERROR_FILE_URL = '/api/v1/scheduling/pm/import/pb-7/error-file';
const PREVIEW_URL = '/api/v1/scheduling/pm/import/preview';
const PERMS = ['scheduling.view', 'scheduling.create'];
const PREPARING = 'Preparing the error file.';
const flat = (el: Element) => (el.textContent ?? '').replace(/\s+/g, ' ');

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

describe('FIX3_41 scr-pm-import Download error file: its own status text, not the Committing text', () => {
  it('FIX3_41 GivenARowErrorPreview_WhenTheErrorFileIsDownloading_ThenPreparingTheErrorFileShownAndNoCommittingText', async () => {
    const o = await withErrors();
    expect(flat(o.el), 'precondition: no Committing text before the download').not.toContain('Committing');
    buttons(o.el, /^Download error file$/)[0].click();
    const r = await request(o, ERROR_FILE_URL);
    o.h.detectChanges();
    expect(flat(o.el), 'the commit text is not shown during the error file download').not.toContain('Committing');
    const status = [...o.el.querySelectorAll('[role="status"]')].find((x) => flat(x).includes(PREPARING));
    expect(status, `a status "${PREPARING}" during the download`).toBeTruthy();
    r.flush(new Blob(['name,asset_tag,row_number,error\r\n,P-1,2,Name is required.\r\n']));
    await step(o);
    expect(flat(o.el), 'the download status goes after').not.toContain(PREPARING);
  });

  it('FIX3_41 sibling GivenARowErrorPreview_WhenNoDownload_ThenNeitherStatusText (pin)', async () => {
    const o = await withErrors();
    expect(flat(o.el)).not.toContain('Committing');
    expect(flat(o.el)).not.toContain(PREPARING);
  });
});
