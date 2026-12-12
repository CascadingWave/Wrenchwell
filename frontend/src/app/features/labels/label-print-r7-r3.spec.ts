import { TestRequest } from '@angular/common/http/testing';
import { Opened, buttons, field, links, path, seen, step, text, tick } from '../reports/reports-spec-kit';
import { openRoutes } from '../reports/reports-spec-kit-r3';
import { locationRoutes } from '../locations/locations.routes';
import { LabelFormat } from './models';

/**
 * Run 7 R3 (QA qa12, red first): the location mode of scr-ast-label-print at /locations/labels (ONB-R7-3). Contract
 * frontend/e2e/run7-r3-contract.md section 7. h1 "Print location labels"; ids from ?ids=; GET /labels/formats; "Print preview" posts
 * POST /labels/locations/preview {locationIds, formatId} and shows each label's name, path and short code, the skipped locations under
 * "Not printed" as "<name>: <reason>" (never dropped) and the server notice; "Print" posts POST /labels/locations/print {locationIds,
 * formatId, copies, output}; no print-record card and no reprint. No ids: "No locations selected" with "Open locations". The asset mode at
 * /assets/labels is unchanged (its own spec).
 */

afterEach(() => { seen.length = 0; });
beforeEach(() => {
  // the ZPL download goes through a blob link; the test browser may lack the object-URL functions
  const u = URL as unknown as { createObjectURL?: unknown; revokeObjectURL?: unknown };
  if (typeof u.createObjectURL !== 'function') u.createObjectURL = () => 'blob:r7r3';
  if (typeof u.revokeObjectURL !== 'function') u.revokeObjectURL = () => undefined;
});

const fmtOf = (o: Partial<LabelFormat>): LabelFormat => ({
  id: 'f-qr', name: 'Label printer QR 50 x 25', kind: 'label_printer', pageWidthMm: 50, pageHeightMm: 25, gridColumns: null, gridRows: null, codeKind: 'qr',
  fieldsPrinted: ['name', 'path', 'short_code'], labelWidthMm: 50, labelHeightMm: 25, qrErrorCorrection: 'M', ...o,
} as LabelFormat);
const FORMATS = [fmtOf({}), fmtOf({ id: 'f-128', name: 'Label printer Code 128', codeKind: 'code128' })];
const PERMS = ['locations.view', 'labels.view', 'labels.create'];
const PREVIEW_URL = '/api/v1/labels/locations/preview';
const PRINT_URL = '/api/v1/labels/locations/print';
const SVG = '<svg xmlns="http://www.w3.org/2000/svg" width="10" height="10"><rect width="10" height="10"/></svg>';

const PREVIEW = {
  labels: [
    { locationId: 'n-ng', name: 'Northgate Plant', path: 'Northgate Plant', shortCode: 'NG1', payload: 'https://cmms.example.test/locations/n-ng', codeSvg: SVG },
    { locationId: 'n-pr', name: 'Pump room', path: 'Northgate Plant / Building A / Pump room', shortCode: null, payload: 'https://cmms.example.test/locations/n-pr', codeSvg: SVG },
  ],
  skipped: [{ locationId: 'n-wh', name: 'Westfield Hub', reason: 'No short code' }],
  notice: null,
};

async function openMode(url: string): Promise<Opened> {
  return openRoutes(locationRoutes, url, { '/api/v1/labels/formats': FORMATS }, PERMS, null);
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

describe('scr-ast-label-print, location mode (ONB-R7-3, Run 7 R3)', () => {
  it('ONB_R7_3_AC1_GivenThreeIds_WhenPreviewed_ThenNamePathAndShortCodeShowAndASkippedLocationIsListedNotDropped', async () => {
    const o = await openMode('/locations/labels?ids=n-ng,n-pr,n-wh');
    expect(text(o.el.querySelector('h1'))).toBe('Print location labels');
    expect(seen.some((r) => path(r.request) === '/api/v1/labels/formats'), 'GET /labels/formats').toBe(true);
    expect(o.http.match((r) => path(r) === '/api/v1/labels/candidates').length, 'no asset candidates in location mode').toBe(0);
    expect(text(o.el)).not.toContain('Label print records');
    expect(buttons(o.el, /^Reprint with reason$/).length).toBe(0);
    buttons(o.el, /^Print preview$/)[0].click();
    const pv = await request(o, PREVIEW_URL, 'POST');
    expect(pv.request.body).toEqual({ locationIds: ['n-ng', 'n-pr', 'n-wh'], formatId: 'f-qr' });
    pv.flush(PREVIEW);
    await step(o);
    const page = text(o.el);
    for (const t of ['Northgate Plant', 'NG1', 'Northgate Plant / Building A / Pump room']) expect(page).toContain(t);
    const notPrinted = [...o.el.querySelectorAll('h3')].find((h) => text(h) === 'Not printed');
    expect(notPrinted, 'the "Not printed" list').toBeTruthy();
    expect(text(notPrinted!.parentElement)).toContain('Westfield Hub: No short code');
  });

  it('ONB_R7_3_AC3_GivenNoBaseUrl_WhenPreviewed_ThenTheServerNoticeShows', async () => {
    const o = await openMode('/locations/labels?ids=n-ng');
    buttons(o.el, /^Print preview$/)[0].click();
    const notice = 'QR codes are not printed: the setting Labels:PublicBaseUrl is not set. Labels show the name, path and short code.';
    (await request(o, PREVIEW_URL, 'POST')).flush({ ...PREVIEW, labels: [{ ...PREVIEW.labels[0], payload: null, codeSvg: null }], skipped: [], notice });
    await step(o);
    expect(text(o.el.querySelector('.ww-banner--info[role="status"]'))).toContain(notice);
  });

  it('ONB_R7_3_AC1_GivenCopiesAndZpl_WhenPrinted_ThenThePrintPostCarriesIdsFormatCopiesAndOutput', async () => {
    const o = await openMode('/locations/labels?ids=n-ng,n-pr');
    const copies = field(o.el, /^Copies/) as HTMLInputElement;
    copies.value = '2';
    copies.dispatchEvent(new Event('input', { bubbles: true }));
    const zpl = o.el.querySelector('#o-zpl') as HTMLInputElement;
    expect(zpl, 'ZPL output for a label printer').toBeTruthy();
    zpl.click();
    await step(o);
    expect(text(o.el)).toContain('Labels per location, 1 to 20.');
    buttons(o.el, /^Print$/)[0].click();
    const pr = await request(o, PRINT_URL, 'POST');
    expect(pr.request.body).toMatchObject({ locationIds: ['n-ng', 'n-pr'], formatId: 'f-qr', copies: 2, output: 'zpl' });
    pr.flush({ contentType: 'text/plain', fileName: 'location-labels.zpl', content: '^XA^FDNorthgate Plant^FS^XZ' });
    await step(o);
    expect(text(o.el)).toContain('Labels sent to print: 2 locations.');
  });

  it('ONB_R7_3_AC2_GivenNoneCanPrint_WhenRefused_ThenTheServerReasonShows', async () => {
    const o = await openMode('/locations/labels?ids=n-wh');
    buttons(o.el, /^Print$/)[0].click();
    (await request(o, PRINT_URL, 'POST')).flush({ status: 422, title: 'Refused', code: 'labels_none_selected', detail: 'None of the chosen locations can print on this format.' },
      { status: 422, statusText: 'Refused' });
    await step(o);
    expect(text(o.el.querySelector('#lbl-error, [role="alert"]'))).toContain('None of the chosen locations can print on this format.');
  });

  it('ONB_R7_3_GivenNoIds_WhenOpened_ThenNoLocationsSelectedWithALinkToTheList', async () => {
    const o = await openMode('/locations/labels');
    expect(text(o.el)).toContain('No locations selected');
    expect(links(o.el, /^\/locations$/).some((a) => text(a) === 'Open locations')).toBe(true);
  });
});
