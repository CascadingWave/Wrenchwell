import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { AssetDetailPage } from './asset-detail';
import { AssetDetail } from './models';

/**
 * Run 13 R5, FX13-2 (carried F1138, F1139; red first). The server omits every money field from the asset detail of a caller without any work
 * order access at the asset's site (CostFields.Omit: downtimeRate, purchaseCost, replacementValue, totalDowntimeHours). asset-detail.ts reads
 * a.downtimeRate unguarded (rateText, a.downtimeRate.history.length in the Cost card), so the badge Operator and Driver's page throws a
 * TypeError during change detection and the status chip stays empty (role-pages-r6.spec.ts:82 at gate 4).
 * - AC1 (red today): with the four fields removed the page renders, no error is thrown, the status chip has text, there is no #t-cost and no
 *   "Cost" entry in the section nav, and GET /assets/{id}/cost is never requested (the cost component lives inside the same guard).
 * - AC2 (guard, green today): a technician's full body still shows #t-cost with the rate "85.00" and requests the cost of ownership.
 * Fixture pattern: asset-detail-r6.spec.ts:33 (the same asset shape; values synthetic).
 */

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };
const OPERATOR_DRIVER = ['assets.view', 'meters.view', 'meters.create']; // baseline "Operator and Driver" (TenantProvisioning)
const TECHNICIAN = ['locations.view', 'assets.view', 'assets.create', 'documents.view', 'meters.view', 'meters.create', 'labels.view', 'transfers.view', 'sites.view', 'work_orders.view'];

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Omar Operator', email: 'omar.operator@acme.test' }, organization: ORG, permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const FULL: AssetDetail = {
  id: 'a1', shortCode: 'AST-000001', tag: 'CWP-01', name: 'Chilled water pump set 1', description: null, classId: 'c-pump', className: 'Pumps', namingConvention: null,
  locationId: 'l1', locationPath: 'Plant 1 / Pump room', siteId: 's1', siteName: 'Plant 1', siteTimeZone: 'America/Chicago', parent: null, children: [],
  manufacturer: 'Northfield Pumps', model: 'NF-200', serialNumber: 'NFP-20031', criticalityLevelId: null, criticalityLabel: null, criticalityConsequence: null,
  safetyCritical: false, status: 'in_service', outOfServiceReason: null, outOfServiceSince: null, retiredAt: null, retiredByName: null, retirementReason: null,
  disposalDate: null, disposalMethod: null, disposalValue: null, installDate: null, purchaseDate: null, purchaseCost: 12500, replacementValue: 18000, supplierName: null,
  isCatchAll: false, needsCompletion: false, createdAt: '2026-10-30T14:00:00Z', createdByName: 'Pat Planner', updatedAt: '2026-10-30T14:00:00Z', updatedByName: 'Pat Planner',
  rowVersion: 1, tagHistory: [], statusHistory: [], downtime: [], totalDowntimeHours: 0, packFlags: [], availablePackFlags: [],
  downtimeRate: {
    assetRate: 85, assetRateFrom: '2027-01-01', classRate: null, effectiveRate: 85, effectiveSource: 'asset',
    history: [{ ratePerHour: 85, effectiveFrom: '2027-01-01', effectiveTo: null, byName: 'Pat Planner' }],
  },
  restriction: { restricted: false, roleNames: [], userHoldsRole: false, reason: null }, transfers: [], dataQuality: [],
  permissions: {
    canEdit: false, canChangeStatus: false, canRetire: false, canDispose: false, canRequestTransfer: false, canSetRate: false, canSetFlags: false, canReactivate: false,
    readOnlyReason: 'Your role can view this asset only.',
  },
} as unknown as AssetDetail;

/** The operator's body as the server answers it: the four money fields omitted (CostFields.Omit), not null. */
function operatorBody(): AssetDetail {
  const body = { ...(FULL as unknown as Record<string, unknown>) };
  for (const key of ['downtimeRate', 'purchaseCost', 'replacementValue', 'totalDowntimeHours']) delete body[key];
  return body as unknown as AssetDetail;
}

/** Opens /assets/a1 as a person holding `permissions` with the detail `body`; every URL requested and every error thrown while rendering. */
async function openAs(permissions: string[], body: AssetDetail): Promise<{ el: HTMLElement; urls: string[]; errors: unknown[] }> {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'assets/:id', component: AssetDetailPage }])] });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  const h = await RouterTestingHarness.create();
  await h.navigateByUrl('/assets/a1');
  const urls: string[] = [];
  const errors: unknown[] = [];
  for (let i = 0; i < 10; i++) {
    await new Promise((r) => setTimeout(r, 0));
    try {
      h.detectChanges();
    } catch (e) {
      errors.push(e);
    }
    for (const req of http.match(() => true)) {
      urls.push(req.request.urlWithParams);
      if (req.request.url === '/api/v1/assets/a1') req.flush(body);
    }
  }
  return { el: h.routeNativeElement as HTMLElement, urls, errors };
}

describe('Run 13 R5 FX13-2: the operator asset page without cost fields (F1138, F1139)', () => {
  it('FX13-2-AC1 (red today): the operator page renders without the money fields: no error, status chip filled, no Cost card or nav entry, no cost request', async () => {
    const { el, urls, errors } = await openAs(OPERATOR_DRIVER, operatorBody());
    expect(errors.map((e) => String(e))).toEqual([]);
    expect(el.querySelector('h1')!.textContent).toContain('CWP-01 Chilled water pump set 1');
    const status = el.querySelector('[data-testid="status"]');
    expect(status).not.toBeNull();
    expect((status!.textContent ?? '').trim().length).toBeGreaterThan(0);
    expect(el.querySelector('#t-cost')).toBeNull();
    const tabs = [...el.querySelectorAll('nav.ww-tabs a')].map((a) => a.textContent!.trim());
    expect(tabs).not.toContain('Cost');
    expect(urls).not.toContain('/api/v1/assets/a1/cost');
  });

  it('FX13-2-AC2 (guard): a technician with the full body sees the Cost card with the rate 85.00 and its history, and the cost of ownership is requested', async () => {
    const { el, urls, errors } = await openAs(TECHNICIAN, FULL);
    expect(errors.map((e) => String(e))).toEqual([]);
    const card = el.querySelector('#t-cost');
    expect(card).not.toBeNull();
    expect(card!.textContent).toContain('85.00');
    expect(urls).toContain('/api/v1/assets/a1/cost');
  });
});
