import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { AssetDetailPage } from './asset-detail';
import { AssetDetail } from './models';

/**
 * Run 4 R2b (QA, red first): the "PM" tab of the asset detail (PM spec 10.1 "a PM tab listing instances for the asset with next due and open
 * order"; brief qa_r2b: GET /scheduling/assets/{id}/pm, PM number and name, state, next due, latest allowed with the zone). The asset detail
 * mockup draws no PM tab, so its wording is the contract's.
 * QA assumptions (one line each):
 * - the tab follows the R6i section rule (SECTION_NEEDS): asked and shown only for a person holding scheduling.view.
 * - the tab is a link in nav.ww-tabs named "PM" (like the existing sections); each row links the PM number to /scheduling/pm/:id.
 * - a zone label is the IANA id or its abbreviation; a date is ISO or "d Mon yyyy".
 */

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Pat Planner', email: 'pat.planner@acme.test' }, organization: ORG, permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const ASSET: AssetDetail = {
  id: 'a1', shortCode: 'AST-000310', tag: 'B-1', name: 'Boiler B-1', description: null, classId: 'c-boiler', className: 'Boilers', namingConvention: null,
  locationId: 'l1', locationPath: 'North Plant / Boiler house', siteId: 's1', siteName: 'North Plant', siteTimeZone: 'America/Chicago', parent: null, children: [],
  manufacturer: 'Northfield Boilers', model: 'NB-400', serialNumber: 'NB-40031', criticalityLevelId: null, criticalityLabel: null, criticalityConsequence: null,
  safetyCritical: false, status: 'in_service', outOfServiceReason: null, outOfServiceSince: null, retiredAt: null, retiredByName: null, retirementReason: null,
  disposalDate: null, disposalMethod: null, disposalValue: null, installDate: null, purchaseDate: null, purchaseCost: null, replacementValue: null, supplierName: null,
  isCatchAll: false, needsCompletion: false, createdAt: '2026-10-30T14:00:00Z', createdByName: 'Pat Planner', updatedAt: '2026-10-30T14:00:00Z', updatedByName: 'Pat Planner',
  rowVersion: 1, tagHistory: [], statusHistory: [], downtime: [], totalDowntimeHours: 0, packFlags: [], availablePackFlags: [],
  downtimeRate: { assetRate: null, assetRateFrom: null, classRate: null, effectiveRate: null, effectiveSource: null, history: [] },
  restriction: { restricted: false, roleNames: [], userHoldsRole: false, reason: null }, transfers: [], dataQuality: [],
  permissions: {
    canEdit: false, canChangeStatus: false, canRetire: false, canDispose: false, canRequestTransfer: false, canSetRate: false, canSetFlags: false, canReactivate: false,
    readOnlyReason: 'Your role can view this asset only.',
  },
};

const PM_URL = '/api/v1/scheduling/assets/a1/pm';
const ITEMS = {
  items: [
    { pmScheduleId: 'pm2', number: 'PM-000019', name: 'Annual pressure vessel inspection', state: 'active', regulated: true, instanceId: 'i9', instanceState: 'waiting',
      nextDue: '2027-03-01', latestAllowed: '2027-03-10', siteTzId: 'America/Chicago' },
    { pmScheduleId: 'pm5', number: 'PM-000027', name: 'Boiler weekly walk-round', state: 'suspended', regulated: false, instanceId: 'i12', instanceState: 'suspended',
      nextDue: null, latestAllowed: null, siteTzId: 'America/Chicago' },
  ],
};

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const CHICAGO = /America\/Chicago|\bC[SD]?T\b/;

async function openAs(permissions: string[], pm: object = ITEMS): Promise<{ el: HTMLElement; urls: string[] }> {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'assets/:id', component: AssetDetailPage }])] });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  const h = await RouterTestingHarness.create();
  await h.navigateByUrl('/assets/a1');
  const urls: string[] = [];
  for (let i = 0; i < 10; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
    for (const req of http.match(() => true)) {
      urls.push(req.request.url);
      if (req.request.url === '/api/v1/assets/a1') req.flush(ASSET);
      if (req.request.url === PM_URL) req.flush(pm);
    }
  }
  // the tab may load its list when opened: open it and answer once more
  const tab = [...(h.routeNativeElement as HTMLElement).querySelectorAll('nav.ww-tabs a, [role="tab"]')].find((a) => text(a) === 'PM') as HTMLElement | undefined;
  if (tab && !urls.includes(PM_URL)) {
    tab.click();
    for (let i = 0; i < 6; i++) {
      await new Promise((r) => setTimeout(r, 0));
      h.detectChanges();
      for (const req of http.match((r) => r.url === PM_URL)) {
        urls.push(req.request.url);
        req.flush(pm);
      }
    }
  }
  return { el: h.routeNativeElement as HTMLElement, urls };
}

const rowOf = (el: HTMLElement, needle: string) =>
  [...el.querySelectorAll('tbody tr, li')].filter((r) => text(r).includes(needle)).sort((a, b) => text(a).length - text(b).length)[0] as HTMLElement | undefined;

describe('asset detail PM tab (Run 4 R2b, PM spec 10.1)', () => {
  it('PMS_ASSET_GivenSchedulingView_WhenOpened_ThenAPmTabListsEachPmWithStateNextDueLatestAllowedAndTheZone', async () => {
    const { el, urls } = await openAs(['assets.view', 'scheduling.view']);
    const tabs = [...el.querySelectorAll('nav.ww-tabs a, [role="tab"]')].map((a) => text(a));
    expect(tabs).toContain('PM');
    expect(urls).toContain(PM_URL);
    const reg = rowOf(el, 'PM-000019');
    expect(reg, 'row PM-000019').toBeTruthy();
    expect(text(reg)).toContain('Annual pressure vessel inspection');
    expect(text(reg)).toMatch(/Active/);
    expect(text(reg)).toMatch(/2027-03-01|\b1 Mar 2027\b/);
    expect(text(reg)).toMatch(/2027-03-10|\b10 Mar 2027\b/);
    const table = reg!.closest('table');
    expect(text(table?.querySelector('thead')) + ' ' + text(reg)).toMatch(CHICAGO);
    const link = reg!.querySelector('a[href]');
    expect(link?.getAttribute('href')).toBe('/scheduling/pm/pm2');
    const sus = rowOf(el, 'PM-000027');
    expect(sus, 'row PM-000027').toBeTruthy();
    expect(text(sus)).toMatch(/Suspended/);
  });

  it('PMS_ASSET_GivenNoPm_WhenOpened_ThenThePmTabSaysSo', async () => {
    const { el } = await openAs(['assets.view', 'scheduling.view'], { items: [] });
    expect(text(el)).toMatch(/No PM schedules?/i);
  });

  it('PMS_ASSET_GivenNoSchedulingView_WhenOpened_ThenNoPmRequestAndNoPmTab', async () => {
    const { el, urls } = await openAs(['assets.view']);
    expect(urls).not.toContain(PM_URL);
    const tabs = [...el.querySelectorAll('nav.ww-tabs a, [role="tab"]')].map((a) => text(a));
    expect(tabs).not.toContain('PM');
    expect(text(el)).not.toContain('You do not have permission to do this');
  });
});
