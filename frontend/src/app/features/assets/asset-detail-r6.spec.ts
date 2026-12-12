import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { AssetDetailPage, SECTION_NEEDS, visibleSections } from './asset-detail';
import { AssetDetail } from './models';

// R6i W1 (PLT-53, AST-24): the asset page a badge-signed operator/driver reaches by scanning a label requested
// GET /assets/{id}/documents, got 403 and showed "You do not have permission to do this". The page now renders and
// requests a section only when the person holds the section's view permission.

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };
const OPERATOR_DRIVER = ['assets.view', 'meters.view', 'meters.create']; // baseline "Operator and Driver" (TenantProvisioning)
const TECHNICIAN = ['locations.view', 'assets.view', 'assets.create', 'documents.view', 'meters.view', 'meters.create', 'labels.view', 'transfers.view', 'sites.view'];

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Dana Driver', email: 'dana.driver@acme.test' }, organization: ORG, permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const ASSET: AssetDetail = {
  id: 'a1', shortCode: 'AST-000001', tag: 'CWP-01', name: 'Chilled water pump set 1', description: null, classId: 'c-pump', className: 'Pumps', namingConvention: null,
  locationId: 'l1', locationPath: 'North Plant / Pump room', siteId: 's1', siteName: 'North Plant', siteTimeZone: 'America/Chicago', parent: null, children: [],
  manufacturer: 'Northfield Pumps', model: 'NF-200', serialNumber: 'NFP-20031', criticalityLevelId: null, criticalityLabel: null, criticalityConsequence: null,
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

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 8; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

/** Opens /assets/a1 as a person holding `permissions`; answers the asset and returns every URL the page requested. */
async function openAs(permissions: string[]): Promise<{ el: HTMLElement; urls: string[] }> {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'assets/:id', component: AssetDetailPage }])] });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  const h = await RouterTestingHarness.create();
  await h.navigateByUrl('/assets/a1');
  const urls: string[] = [];
  for (let i = 0; i < 8; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
    for (const req of http.match(() => true)) {
      urls.push(req.request.urlWithParams);
      if (req.request.url === '/api/v1/assets/a1') req.flush(ASSET);
    }
  }
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, urls };
}

describe('asset detail: sections follow the signed-in person\'s permissions (R6i W1, PLT-53, AST-24)', () => {
  it('the operator/driver role: no documents or labels request, section or tab; meters shown; no permission banner', async () => {
    const { el, urls } = await openAs(OPERATOR_DRIVER);
    expect(el.querySelector('h1')!.textContent).toContain('CWP-01 Chilled water pump set 1');
    expect(el.textContent).toContain('North Plant / Pump room');
    expect(el.querySelector('[data-testid="status"]')).not.toBeNull();
    expect(urls).not.toContain('/api/v1/assets/a1/documents');
    expect(urls.some((u) => u.startsWith('/api/v1/labels/'))).toBe(false);
    expect(urls).toContain('/api/v1/assets/a1/meters');
    expect(el.querySelector('#t-documents')).toBeNull();
    expect(el.querySelector('#t-labels')).toBeNull();
    expect(el.querySelector('#t-meters')).not.toBeNull();
    const tabs = [...el.querySelectorAll('nav.ww-tabs a')].map((a) => a.textContent!.trim());
    expect(tabs).not.toContain('Documents');
    expect(tabs).not.toContain('Labels');
    expect(tabs).toContain('Meters');
    expect(el.textContent).not.toContain('You do not have permission to do this');
  });

  it('a technician (documents, meters and labels view) gets every section and its request', async () => {
    const { el, urls } = await openAs(TECHNICIAN);
    expect(urls).toContain('/api/v1/assets/a1/documents');
    expect(urls).toContain('/api/v1/labels/assets/a1');
    expect(urls).toContain('/api/v1/assets/a1/meters');
    for (const id of ['#t-documents', '#t-labels', '#t-meters']) expect(el.querySelector(id)).not.toBeNull();
  });

  it('visibleSections keeps sections that need only assets.view and drops the ones whose permission is missing', () => {
    const all = Object.keys(SECTION_NEEDS).map((id) => ({ id, label: id })).concat([{ id: 't-overview', label: 'Overview' }]);
    expect(visibleSections(all, () => false).map((x) => x.id)).toEqual(['t-overview']);
    expect(visibleSections(all, (k) => k === 'meters.view').map((x) => x.id)).toEqual(['t-meters', 't-overview']);
  });
});
