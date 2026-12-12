import { TestBed } from '@angular/core/testing';
import { TestRequest } from '@angular/common/http/testing';
import { Toast } from '../../shell/toast';
import { Opened, buttons, path, seen, step, text, tick } from '../reports/reports-spec-kit';
import { openRoutes } from '../reports/reports-spec-kit-r3';
import { locationRoutes } from '../locations/locations.routes';
import { assetRoutes } from './assets.routes';

/**
 * Run 7 review fix round 2, item 37 (QA qa14, red first). The server's CSV exports of assets, locations and asset classes bind ONLY siteId
 * and includeRetired, so the list filters must not travel and the button must not promise them (Developer's choice, the conservative
 * relabel): the request carries only siteId and includeRetired (no q, status, classId), the button reads "Export all (CSV)", a hint
 * beside or under it reads "Exports everything at the chosen site, retired included. List filters are not applied.", and the success
 * toast does not say filters were applied. Siblings (green today): the request URL and the download still work.
 */

afterEach(() => { seen.length = 0; });

const NEW_LABEL = /^Export all \(CSV\)$/;
const ANY_LABEL = /^(Export CSV|Export all \(CSV\))$/;
const HINT = 'Exports everything at the chosen site, retired included. List filters are not applied.';
const ALLOWED = new Set(['siteId', 'includeRetired']);

const asBlob = (r: TestRequest, body: string) => (r.request.responseType === 'blob' ? new Blob([body]) : body);
const toastText = () => TestBed.inject(Toast).current()?.text ?? '';

function paramKeys(r: TestRequest): string[] {
  const keys = new Set(r.request.params.keys());
  for (const k of new URLSearchParams(r.request.urlWithParams.split('?')[1] ?? '').keys()) keys.add(k);
  return [...keys];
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

function setValue(el: HTMLElement, selector: string, value: string): void {
  const c = el.querySelector(selector) as HTMLInputElement | HTMLSelectElement | null;
  if (!c) throw new Error(`no control ${selector}`);
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

function firstRealOption(el: HTMLElement, selector: string): string {
  const s = el.querySelector(selector) as HTMLSelectElement;
  const o = [...s.options].find((x) => x.value !== '');
  if (!o) throw new Error(`no option in ${selector}`);
  return o.value;
}

async function applyFilters(o: Opened): Promise<void> {
  (o.el.querySelector('form.ww-filters button[type="submit"]') as HTMLButtonElement).click();
  await step(o);
}

// ------------------------------------------------------------------------------------------------ assets

const LOOKUPS = {
  classes: [{ id: 'c-pump', label: 'Pump', active: true, detail: null }],
  criticalityLevels: [], sites: [{ id: 's1', label: 'Northgate Plant', active: true, detail: 'America/Chicago' }], locations: [],
  outOfServiceReasons: [], retirementReasons: [], transferReasons: [], packFlags: [], roles: [], canCreate: true, canEdit: true, canAdminister: false,
};
const ITEM = {
  id: 'a1', shortCode: 'K7Q2M9', tag: 'P-200', name: 'Transfer pump 2', classId: 'c-pump', className: 'Pump', locationId: 'l-pump', locationPath: 'Northgate Plant / Pump room',
  status: 'in_service', criticalityLabel: null, safetyCritical: false, needsCompletion: false, isCatchAll: false, packFlags: [], matchedOldTag: null,
};
const assetTable = () => ({
  '/api/v1/assets/lookups': LOOKUPS,
  '/api/v1/assets/browse/locations': [{ id: 'n-site', parentId: null, name: 'Northgate Plant', shortCode: 'NG1', isSite: true, status: 'active', hasChildren: false, assetCount: 1 }],
  '/api/v1/assets': { items: [ITEM], total: 1, pageNumber: 1, pageSize: 25, anyAssets: true },
});
const ASSET_EXPORT = '/api/v1/assets/export.csv';

describe('FIX2_37 scr-ast-asset-list Export all (CSV)', () => {
  const openAssets = () => openRoutes(assetRoutes, '/assets', assetTable(), ['assets.view', 'assets.export'], null);

  async function filtered(): Promise<Opened> {
    const o = await openAssets();
    setValue(o.el, '#aq', 'pump');
    setValue(o.el, '#acls', 'c-pump');
    setValue(o.el, '#ast', firstRealOption(o.el, '#ast'));
    setValue(o.el, '#asi', 's1');
    await applyFilters(o);
    return o;
  }

  it('FIX2_37 GivenListFilters_WhenExportAllPressed_ThenOnlySiteIdAndIncludeRetiredTravel', async () => {
    const o = await filtered();
    buttons(o.el, ANY_LABEL)[0].click();
    const r = await request(o, ASSET_EXPORT);
    expect(paramKeys(r).filter((k) => !ALLOWED.has(k)), 'no q, status, classId').toEqual([]);
    expect(r.request.params.get('siteId') ?? new URLSearchParams(r.request.urlWithParams.split('?')[1] ?? '').get('siteId'), 'the chosen site').toBe('s1');
    expect(r.request.params.get('includeRetired') ?? new URLSearchParams(r.request.urlWithParams.split('?')[1] ?? '').get('includeRetired'), 'retired included').toBe('true');
    r.flush(asBlob(r, '﻿external_key,tag,name\r\n,P-200,Transfer pump 2\r\n') as Blob);
  });

  it('FIX2_37 GivenTheList_WhenOpened_ThenTheButtonReadsExportAllAndTheHintSaysFiltersAreNotApplied', async () => {
    const o = await openAssets();
    expect(buttons(o.el, NEW_LABEL).length, 'the button "Export all (CSV)"').toBe(1);
    expect(buttons(o.el, /^Export CSV$/).length, 'the old label is gone').toBe(0);
    expect(text(o.el)).toContain(HINT);
  });

  it('FIX2_37 sibling GivenExport_WhenTheFileIsAnswered_ThenNoAlertAndTheToastDoesNotMentionFilters', async () => {
    const o = await filtered();
    buttons(o.el, ANY_LABEL)[0].click();
    const r = await request(o, ASSET_EXPORT);
    expect(path(r.request)).toBe(ASSET_EXPORT);
    r.flush(asBlob(r, '﻿external_key,tag,name\r\n,P-200,Transfer pump 2\r\n') as Blob);
    await step(o);
    expect(o.el.querySelector('[role="alert"]')).toBeNull();
    expect(toastText()).not.toMatch(/filter/i);
  });
});

// ------------------------------------------------------------------------------------------------ locations

const ROOTS = {
  items: [{ id: 'n-ng', name: 'Northgate Plant', shortCode: 'NG1', nodeTypeId: 't-site', nodeTypeName: 'Site', parentId: null, isRoot: true, status: 'active', level: 1, childCount: 0 }],
  treeLevels: 4, guidance: { warnAboveLevels: 8, citation: 'Wrenchwell platform default', exceeded: false },
};
const LOC_EXPORT = '/api/v1/locations/export.csv';

describe('FIX2_37 scr-ast-location-list Export all (CSV)', () => {
  const openList = () => openRoutes(locationRoutes, '/locations', { '/api/v1/location-types': [], '/api/v1/locations/tree': ROOTS }, ['locations.view', 'locations.export'], null);

  it('FIX2_37 GivenASearch_WhenExportAllPressed_ThenOnlySiteIdAndIncludeRetiredTravelAndRetiredIsIncluded', async () => {
    const o = await openList();
    setValue(o.el, '#lq', 'north');
    await applyFilters(o);
    buttons(o.el, ANY_LABEL)[0].click();
    const r = await request(o, LOC_EXPORT);
    expect(paramKeys(r).filter((k) => !ALLOWED.has(k)), 'no q').toEqual([]);
    expect(r.request.params.get('includeRetired') ?? new URLSearchParams(r.request.urlWithParams.split('?')[1] ?? '').get('includeRetired'), 'retired included without Show closed').toBe('true');
    r.flush(asBlob(r, '﻿external_key,name\r\nNG1,Northgate Plant\r\n') as Blob);
  });

  it('FIX2_37 GivenTheList_WhenOpened_ThenTheButtonReadsExportAllAndTheHintSaysFiltersAreNotApplied', async () => {
    const o = await openList();
    expect(buttons(o.el, NEW_LABEL).length).toBe(1);
    expect(buttons(o.el, /^Export CSV$/).length).toBe(0);
    expect(text(o.el)).toContain(HINT);
  });

  it('FIX2_37 sibling GivenExport_WhenTheFileIsAnswered_ThenNoAlertAndTheToastDoesNotMentionFilters', async () => {
    const o = await openList();
    buttons(o.el, ANY_LABEL)[0].click();
    const r = await request(o, LOC_EXPORT);
    r.flush(asBlob(r, '﻿external_key,name\r\nNG1,Northgate Plant\r\n') as Blob);
    await step(o);
    expect(o.el.querySelector('[role="alert"]')).toBeNull();
    expect(toastText()).not.toMatch(/filter/i);
  });
});

// ------------------------------------------------------------------------------------------------ asset classes

const CLASSES = {
  items: [{ id: 'c-pump', name: 'Pump', parentClassName: null, namingConvention: null, defaultCriticalityLabel: null, downtimeRatePerHour: null, status: 'active', assetCount: 3 }],
  total: 1, pageNumber: 1, pageSize: 25,
};
const CLS_EXPORT = '/api/v1/asset-classes/export.csv';

describe('FIX2_37 scr-ast-class-list Export all (CSV)', () => {
  const openClasses = () => openRoutes(locationRoutes, '/assets/classes', { '/api/v1/asset-classes': CLASSES }, ['asset_classes.view', 'asset_classes.create', 'asset_classes.export'], null);

  it('FIX2_37 GivenSearchAndStatus_WhenExportAllPressed_ThenOnlySiteIdAndIncludeRetiredTravel', async () => {
    const o = await openClasses();
    setValue(o.el, '#cq', 'pump');
    setValue(o.el, '#cst', 'active');
    await applyFilters(o);
    buttons(o.el, ANY_LABEL)[0].click();
    const r = await request(o, CLS_EXPORT);
    expect(paramKeys(r).filter((k) => !ALLOWED.has(k)), 'no q, status').toEqual([]);
    expect(r.request.params.get('includeRetired') ?? new URLSearchParams(r.request.urlWithParams.split('?')[1] ?? '').get('includeRetired'), 'retired included').toBe('true');
    r.flush(asBlob(r, '﻿name,description\r\nPump,Pumps\r\n') as Blob);
  });

  it('FIX2_37 GivenTheList_WhenOpened_ThenTheButtonReadsExportAllAndTheHintSaysFiltersAreNotApplied', async () => {
    const o = await openClasses();
    expect(buttons(o.el, NEW_LABEL).length).toBe(1);
    expect(buttons(o.el, /^Export CSV$/).length).toBe(0);
    // Developer, review fix round 2 (disclosed edit): classes have no site, so their hint names every class
    expect(text(o.el)).toContain('Exports every class, retired included. List filters are not applied.');
  });

  it('FIX2_37 sibling GivenExport_WhenTheFileIsAnswered_ThenNoAlertAndTheToastDoesNotMentionFilters', async () => {
    const o = await openClasses();
    buttons(o.el, ANY_LABEL)[0].click();
    const r = await request(o, CLS_EXPORT);
    r.flush(asBlob(r, '﻿name,description\r\nPump,Pumps\r\n') as Blob);
    await step(o);
    expect(o.el.querySelector('[role="alert"]')).toBeNull();
    expect(toastText()).not.toMatch(/filter/i);
  });
});
