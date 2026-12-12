import { TestRequest } from '@angular/common/http/testing';
import { Opened, buttons, param, path, seen, step, text, tick } from '../reports/reports-spec-kit';
import { openRoutes } from '../reports/reports-spec-kit-r3';
import { assetRoutes } from './assets.routes';

/**
 * Run 7 R3 (QA qa12, red first), ONB-R7-6 on scr-ast-asset-list (/assets). Contract frontend/e2e/run7-r3-contract.md section 8:
 * "Export CSV" (a button beside "Print labels for selection") only with assets.export; GET /assets/export.csv through the API client
 * with the applied list filters (includeRetired=true when Show retired is applied); a 422 export_too_large shows the server's detail in an
 * alert and saves no file. The existing names (h1 "Assets", "Print labels for selection", "Scan label") are unchanged.
 */

afterEach(() => { seen.length = 0; });

const LOOKUPS = {
  classes: [{ id: 'c-pump', label: 'Pump', active: true, detail: null }],
  criticalityLevels: [], sites: [{ id: 's1', label: 'Northgate Plant', active: true, detail: 'America/Chicago' }], locations: [],
  outOfServiceReasons: [], retirementReasons: [], transferReasons: [], packFlags: [], roles: [], canCreate: true, canEdit: true, canAdminister: false,
};
const ITEM = {
  id: 'a1', shortCode: 'K7Q2M9', tag: 'P-200', name: 'Transfer pump 2', classId: 'c-pump', className: 'Pump', locationId: 'l-pump', locationPath: 'Northgate Plant / Pump room',
  status: 'in_service', criticalityLabel: null, safetyCritical: false, needsCompletion: false, isCatchAll: false, packFlags: [], matchedOldTag: null,
};
const table = () => ({
  '/api/v1/assets/lookups': LOOKUPS,
  '/api/v1/assets/browse/locations': [{ id: 'n-site', parentId: null, name: 'Northgate Plant', shortCode: 'NG1', isSite: true, status: 'active', hasChildren: false, assetCount: 1 }],
  '/api/v1/assets': { items: [ITEM], total: 1, pageNumber: 1, pageSize: 25, anyAssets: true },
});
const EXPORT_URL = '/api/v1/assets/export.csv';

async function openAssets(perms: string[]): Promise<Opened> {
  return openRoutes(assetRoutes, '/assets', table(), perms, null);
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

const asBlob = (r: TestRequest, body: string) => (r.request.responseType === 'blob' ? new Blob([body]) : body);

describe('scr-ast-asset-list Export CSV (ONB-R7-6, Run 7 R3)', () => {
  it('ONB_R7_6_AC5_GivenNoAssetsExport_WhenTheListOpens_ThenNoExportCsvAndTheExistingActionsUnchanged', async () => {
    const o = await openAssets(['assets.view', 'labels.view']);
    expect(text(o.el.querySelector('h1'))).toBe('Assets');
    expect(buttons(o.el, /^Export all \(CSV\)$/) /* review fix round 2 (37), disclosed: relabelled */.length).toBe(0);
    expect(text(o.el)).toContain('Print labels for selection');
  });

  it('ONB_R7_6_AC1_GivenAssetsExport_WhenPressedWithShowRetired_ThenTheExportCarriesTheAppliedFilters', async () => {
    const o = await openAssets(['assets.view', 'assets.export']);
    (o.el.querySelector('#aret') as HTMLInputElement).click();
    const site = o.el.querySelector('#asi') as HTMLSelectElement;
    site.value = 's1';
    site.dispatchEvent(new Event('change', { bubbles: true }));
    (o.el.querySelector('form.ww-filters button[type="submit"]') as HTMLButtonElement).click();
    await step(o);
    const b = buttons(o.el, /^Export all \(CSV\)$/) /* review fix round 2 (37), disclosed: relabelled */[0];
    expect(b, 'Export CSV with assets.export').toBeTruthy();
    b.click();
    const r = await request(o, EXPORT_URL);
    expect(param(r, 'includeRetired')).toBe('true');
    expect(param(r, 'siteId')).toBe('s1');
    r.flush(asBlob(r, '﻿external_key,tag,name\r\n,P-200,Transfer pump 2\r\n') as Blob);
    await step(o);
    expect(o.el.querySelector('[role="alert"]')).toBeNull();
  });

  it('ONB_R7_6_AC1_GivenExportTooLarge_WhenRefused_ThenTheDetailInAnAlert', async () => {
    const o = await openAssets(['assets.view', 'assets.export']);
    buttons(o.el, /^Export all \(CSV\)$/) /* review fix round 2 (37), disclosed: relabelled */[0].click();
    const r = await request(o, EXPORT_URL);
    const body = JSON.stringify({ status: 422, title: 'Refused', code: 'export_too_large', detail: 'This export has 2,000 rows; the limit is 1,000.', rowCount: 2000, maxRows: 1000,
      errors: { file: ['This export has 2,000 rows; the limit is 1,000.'] } });
    r.flush(asBlob(r, body) as Blob, { status: 422, statusText: 'Refused' });
    await step(o);
    expect(text(o.el.querySelector('[role="alert"]'))).toContain('This export has 2,000 rows; the limit is 1,000.');
  });
});
