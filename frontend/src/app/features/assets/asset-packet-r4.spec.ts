import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { AssetDetailPage } from './asset-detail';
import { AssetDetail } from './models';

/**
 * Run 6 R4b (QA, red first; RPT-17 shortcut, digest R4.3, P 14 row 52): the asset detail offers "Request packet" ONLY when the server's
 * canRequestPacket (being added to the asset view by the backend builder) is true; a link to /reports/packets?record=asset:<id> (the packets
 * page prefill). The built packet service answers 422 packet_record_unsupported for assets (K327, PARTIAL), so the backend is expected to send
 * false until asset packets exist; the test pins the screen rule only.
 * QA assumptions (flagged): the flag is a top-level boolean of AssetDetail (not inside permissions); name "Request packet" (or "Request audit
 * packet"); the colon may be URL-encoded.
 */

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };
const PERMS = ['assets.view', 'records.export', 'reports.view', 'reports.export'];
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

const ASSET = {
  id: 'a1', shortCode: 'AST-000004', tag: 'CNV-04', name: 'Conveyor 4', description: null, classId: 'c-conv', className: 'Conveyors', namingConvention: null,
  locationId: 'l1', locationPath: 'Northgate Plant / Line 2', siteId: 's1', siteName: 'Northgate Plant', siteTimeZone: 'America/Chicago', parent: null, children: [],
  manufacturer: null, model: null, serialNumber: null, criticalityLevelId: null, criticalityLabel: null, criticalityConsequence: null,
  safetyCritical: false, status: 'in_service', outOfServiceReason: null, outOfServiceSince: null, retiredAt: null, retiredByName: null, retirementReason: null,
  disposalDate: null, disposalMethod: null, disposalValue: null, installDate: null, purchaseDate: null, purchaseCost: null, replacementValue: null, supplierName: null,
  isCatchAll: false, needsCompletion: false, createdAt: '2026-10-30T14:00:00Z', createdByName: 'Pat Planner', updatedAt: '2026-10-30T14:00:00Z', updatedByName: 'Pat Planner',
  rowVersion: 1, tagHistory: [], statusHistory: [], downtime: [], totalDowntimeHours: 0, packFlags: [], availablePackFlags: [],
  downtimeRate: { assetRate: null, assetRateFrom: null, classRate: null, effectiveRate: null, effectiveSource: null, history: [] },
  restriction: { restricted: false, roleNames: [], userHoldsRole: false, reason: null }, transfers: [], dataQuality: [],
  permissions: { canEdit: false, canChangeStatus: false, canRetire: false, canDispose: false, canRequestTransfer: false, canSetRate: false, canSetFlags: false, canReactivate: false,
    readOnlyReason: null },
} as unknown as AssetDetail;

async function openAsset(view: object): Promise<HTMLElement> {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'assets/:id', component: AssetDetailPage }])] });
  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' }, organization: ORG, permissions: PERMS, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
  const h = await RouterTestingHarness.create();
  await h.navigateByUrl('/assets/a1');
  for (let i = 0; i < 12; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
    for (const req of http.match((r) => r.url === '/api/v1/assets/a1')) req.flush(view);
  }
  return h.routeNativeElement as HTMLElement;
}

const packetLinks = (el: HTMLElement) => [...el.querySelectorAll('a')].filter((a) => /^Request (audit )?packet$/.test(a.getAttribute('aria-label') || text(a))) as HTMLAnchorElement[];

describe('scr-ast-detail, Request packet (RPT-17 shortcut)', () => {
  it('RPT17_SHORTCUT_GivenCanRequestPacket_WhenOpened_ThenALinkToThePacketsPageWithTheAssetPrefilled', async () => {
    const a = packetLinks(await openAsset({ ...ASSET, canRequestPacket: true }));
    expect(a.length).toBe(1);
    expect(decodeURIComponent(a[0].getAttribute('href') ?? '')).toBe('/reports/packets?record=asset:a1');
  });

  it('RPT17_SHORTCUT_GivenCanRequestPacketFalse_WhenOpened_ThenNoShortcut', async () => {
    expect(packetLinks(await openAsset({ ...ASSET, canRequestPacket: false }))).toEqual([]);
  });

  it('RPT17_SHORTCUT_GivenNoFlag_WhenOpened_ThenNoShortcutAndNoClientRule', async () => {
    expect(packetLinks(await openAsset(ASSET))).toEqual([]);
  });
});
