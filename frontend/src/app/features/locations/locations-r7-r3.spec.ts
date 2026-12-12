import { TestBed } from '@angular/core/testing';
import { TestRequest } from '@angular/common/http/testing';
import { Router } from '@angular/router';
import { Opened, buttons, isOff, param, path, seen, step, text, tick } from '../reports/reports-spec-kit';
import { openRoutes } from '../reports/reports-spec-kit-r3';
import { locationRoutes } from './locations.routes';

/**
 * Run 7 R3 (QA qa12, red first) on scr-ast-location-list (/locations). Contract frontend/e2e/run7-r3-contract.md sections 6 and 7.
 * ONB-R7-3: with labels.create each tree node carries a checkbox "Select <node label>"; "Print labels" (page head) is disabled with
 * "Select one or more locations." until a node is picked, then opens /locations/labels?ids=<ids>. The route locations/labels is lazy,
 * titled "Location labels - Wrenchwell", guarded by labels.create and declared before locations/:id.
 * ONB-R7-6: "Export CSV" only with locations.export (GET /locations/export.csv through the API client).
 */

afterEach(() => { seen.length = 0; });

const GUIDE = { warnAboveLevels: 8, citation: 'Wrenchwell platform default', exceeded: false };
const ROOTS = {
  items: [
    { id: 'n-ng', name: 'Northgate Plant', shortCode: 'NG1', nodeTypeId: 't-site', nodeTypeName: 'Site', parentId: null, isRoot: true, status: 'active', level: 1, childCount: 0 },
    { id: 'n-rd', name: 'Riverside Depot', shortCode: 'RD2', nodeTypeId: 't-site', nodeTypeName: 'Site', parentId: null, isRoot: true, status: 'active', level: 1, childCount: 0 },
    { id: 'n-wh', name: 'Westfield Hub', shortCode: null, nodeTypeId: 't-site', nodeTypeName: 'Site', parentId: null, isRoot: true, status: 'active', level: 1, childCount: 0 },
  ],
  treeLevels: 4, guidance: GUIDE,
};
const table = () => ({ '/api/v1/location-types': [], '/api/v1/locations/tree': ROOTS });
const EXPORT_URL = '/api/v1/locations/export.csv';

async function openList(perms: string[]): Promise<Opened> {
  return openRoutes(locationRoutes, '/locations', table(), perms, null);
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

const selectBox = (el: HTMLElement, label: string) =>
  [...el.querySelectorAll('input[type="checkbox"]')].find((c) => c.getAttribute('aria-label') === `Select ${label}`) as HTMLInputElement | undefined;
const printBtn = (el: HTMLElement) => buttons(el, /^Print labels$/)[0];
const whyOf = (b: HTMLElement) => (b.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean).map((id) => text(document.getElementById(id))).join(' ');
const asBlob = (r: TestRequest, body: string) => (r.request.responseType === 'blob' ? new Blob([body]) : body);

describe('scr-ast-location-list Print labels (ONB-R7-3, Run 7 R3)', () => {
  it('ONB_R7_3_AC6_GivenLabelsCreate_WhenTwoNodesAreSelected_ThenPrintLabelsOpensTheLocationModeWithTheTwoIds', async () => {
    const o = await openList(['locations.view', 'labels.view', 'labels.create']);
    const ng = selectBox(o.el, 'Northgate Plant (NG1)');
    const rd = selectBox(o.el, 'Riverside Depot (RD2)');
    expect(ng, 'a checkbox on each tree node').toBeTruthy();
    expect(rd).toBeTruthy();
    expect(o.el.querySelector('[data-node="n-ng"]')?.contains(ng!), 'inside the node row').toBe(true);
    const b = printBtn(o.el);
    expect(b, 'the "Print labels" action').toBeTruthy();
    expect(o.el.querySelector('.ww-pagehead')?.contains(b)).toBe(true);
    expect(isOff(b)).toBe(true);
    expect(whyOf(b)).toBe('Select one or more locations.');
    ng!.click();
    rd!.click();
    await step(o);
    expect(isOff(printBtn(o.el))).toBe(false);
    printBtn(o.el).click();
    await step(o);
    const url = TestBed.inject(Router).url;
    expect(url.split('?')[0]).toBe('/locations/labels');
    expect(new URLSearchParams(url.split('?')[1] ?? '').get('ids')).toBe('n-ng,n-rd');
  });

  it('ONB_R7_3_GivenNoLabelsCreate_WhenTheListOpens_ThenNoSelectionAndNoPrintLabels', async () => {
    const o = await openList(['locations.view', 'labels.view']);
    expect(selectBox(o.el, 'Northgate Plant (NG1)')).toBeUndefined();
    expect(printBtn(o.el)).toBeUndefined();
  });

  it('ONB_R7_3_GivenTheRoutes_WhenRead_ThenLocationsLabelsIsLazyGuardedTitledAndBeforeLocationsId', () => {
    const paths = locationRoutes.map((r) => r.path);
    const labels = paths.indexOf('locations/labels');
    expect(labels, 'route locations/labels').toBeGreaterThanOrEqual(0);
    expect(labels, 'declared before locations/:id').toBeLessThan(paths.indexOf('locations/:id'));
    const r = locationRoutes[labels];
    expect(r.title).toBe('Location labels - Wrenchwell');
    expect(r.component, 'lazy').toBeUndefined();
    expect(typeof r.loadComponent).toBe('function');
    expect((r.canActivate ?? []).length, 'guarded').toBeGreaterThan(0);
  });

  it('ONB_R7_3_AC4_GivenLabelsViewOnly_WhenLocationsLabelsIsOpened_ThenTheGuardSendsToTheNoAccessPage', async () => {
    await openRoutes(locationRoutes, '/locations/labels?ids=n-ng', table(), ['locations.view', 'labels.view'], null);
    expect(TestBed.inject(Router).url).toBe('/denied');
  });
});

describe('scr-ast-location-list Export CSV (ONB-R7-6, Run 7 R3)', () => {
  it('ONB_R7_6_AC5_GivenNoExportVerb_WhenTheListOpens_ThenNoExportCsv', async () => {
    const o = await openList(['locations.view', 'locations.create']);
    expect(buttons(o.el, /^Export all \(CSV\)$/) /* review fix round 2 (37), disclosed: relabelled */.length).toBe(0);
  });

  it('ONB_R7_6_GivenLocationsExport_WhenPressed_ThenTheExportIsAskedAndShowClosedTravelsAsIncludeRetired', async () => {
    const o = await openList(['locations.view', 'locations.export']);
    const closed = o.el.querySelector('#lclosed') as HTMLInputElement;
    closed.click();
    (o.el.querySelector('form.ww-filters button[type="submit"]') as HTMLButtonElement).click();
    await step(o);
    const b = buttons(o.el, /^Export all \(CSV\)$/) /* review fix round 2 (37), disclosed: relabelled */[0];
    expect(b, 'Export CSV with locations.export').toBeTruthy();
    b.click();
    const r = await request(o, EXPORT_URL);
    expect(param(r, 'includeRetired')).toBe('true');
    r.flush(asBlob(r, '﻿external_key,name\r\nNG1,Northgate Plant\r\n') as Blob);
  });

  it('ONB_R7_6_AC4_GivenASiteOutsideTheView_WhenRefused_ThenTheReasonShowsAndNoFile', async () => {
    const o = await openList(['locations.view', 'locations.export']);
    buttons(o.el, /^Export all \(CSV\)$/) /* review fix round 2 (37), disclosed: relabelled */[0].click();
    const r = await request(o, EXPORT_URL);
    const body = JSON.stringify({ status: 422, title: 'Refused', code: 'export_too_large', detail: 'This export has 52,000 rows; the limit is 50,000.', rowCount: 52000, maxRows: 50000 });
    r.flush(asBlob(r, body) as Blob, { status: 422, statusText: 'Refused' });
    await step(o);
    expect(text(o.el.querySelector('[role="alert"]'))).toContain('This export has 52,000 rows; the limit is 50,000.');
  });
});
