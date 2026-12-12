import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Type } from '@angular/core';
import { provideRouter } from '@angular/router';
import { Session } from '../../core/session';
import { AssetValidityCard } from './asset-r6-cards';
import { AssetPackRecordLinks, newRecordLabel } from './asset-pack-records';

/**
 * Run 13 R3 close, Developer decisions F1281 (R3-Q2) and F1282 (R3-Q3; red first):
 * - F1281: the asset page offers "New <type>" for each pack record type its class's pack data names (pack_config.asset_record_types) and the
 *   caller's types list includes, linking to /records/pack/<type>/new?assetId=<id>&siteId=<site>; only with pack_records.create; nothing when
 *   the class names none.
 * - F1282 (FLT-39-AC1): the Valid through card draws the validity answer's notPassed items, one line "<type name>: not passed (<failing>)".
 * Synthetic data; generic codes (no pack literal).
 */

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Ivan Inspector', email: 'ivan@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Freight', defaultTimeZone: 'America/Chicago' },
    permissions,
    sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const tick = () => new Promise((r) => setTimeout(r, 0));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

async function request(http: HttpTestingController, url: string): Promise<TestRequest> {
  for (let i = 0; i < 80; i++) {
    const found = http.match((r) => r.url === url && r.method === 'GET');
    if (found.length) return found[0];
    await tick();
  }
  throw new Error(`no GET request to ${url}`);
}

async function mount<T>(cmp: Type<T>, permissions: string[], inputs: Record<string, unknown>) {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
  signInAs(permissions);
  const http = TestBed.inject(HttpTestingController);
  const f = TestBed.createComponent(cmp);
  for (const [k, v] of Object.entries(inputs)) f.componentRef.setInput(k, v);
  f.detectChanges();
  const settle = async () => {
    for (let i = 0; i < 6; i++) {
      await tick();
      f.detectChanges();
    }
  };
  return { f, http, el: f.nativeElement as HTMLElement, settle };
}

const TYPES = { items: [{ code: 'test_vehicle_report', name: 'Vehicle report' }, { code: 'test_other', name: 'Other report' }] };

describe('Run 13 R3 close: New <type> on the asset page (F1281, R3-Q2)', () => {
  it('F1281_GivenClassNamesAType_WhenShown_ThenOneLinkToTheNewFormWithTheAsset', async () => {
    const { http, el, settle } = await mount(AssetPackRecordLinks, ['assets.view', 'pack_records.view', 'pack_records.create'],
      { assetId: 'a-trk-101', siteId: 's1', codes: ['test_vehicle_report', 'test_not_on'] });
    (await request(http, '/api/v1/pack-records/types')).flush(TYPES);
    await settle();
    const links = [...el.querySelectorAll('a')];
    expect(links.map((a) => text(a)), 'only the named type the caller has on').toEqual(['New vehicle report']);
    const href = links[0].getAttribute('href') ?? '';
    expect(href.split('?')[0]).toBe('/records/pack/test_vehicle_report/new');
    expect(href).toContain('assetId=a-trk-101');
    expect(href).toContain('siteId=s1');
  });

  it('F1281_GivenNoCreatePermission_WhenShown_ThenNoLinkAndNoRead', async () => {
    const { http, el, settle } = await mount(AssetPackRecordLinks, ['assets.view', 'pack_records.view'], { assetId: 'a-trk-101', codes: ['test_vehicle_report'] });
    await settle();
    expect(http.match((r) => r.url === '/api/v1/pack-records/types').length).toBe(0);
    expect(el.querySelector('a')).toBeNull();
  });

  it('F1281_GivenClassNamesNone_WhenShown_ThenNothing', async () => {
    const { http, el, settle } = await mount(AssetPackRecordLinks, ['assets.view', 'pack_records.view', 'pack_records.create'], { assetId: 'a-trk-101', codes: [] });
    await settle();
    expect(http.match((r) => r.url === '/api/v1/pack-records/types').length).toBe(0);
    expect(el.querySelector('section')).toBeNull();
  });

  it('the link reads "New <type>" with the first letter lowered, an acronym kept', () => {
    expect(newRecordLabel('Periodic inspection report')).toBe('New periodic inspection report');
    expect(newRecordLabel('DVIR')).toBe('New DVIR');
  });
});

describe('Run 13 R3 close: the Valid through card draws not passed (F1282, FLT-39-AC1)', () => {
  it('F1282_GivenNotPassedType_WhenCardLoads_ThenOneLineNamingTheFailingComponents', async () => {
    const { http, el, settle } = await mount(AssetValidityCard, ['assets.view'], { assetId: 'a-trk-102' });
    (await request(http, '/api/v1/assets/a-trk-102/validity')).flush({
      items: [],
      notPassed: [{ recordType: 'test_vehicle_report', recordTypeLabel: 'Vehicle report', state: 'not_passed', recordId: 'r1', inspectionDate: '2027-03-02', failing: ['Tires', 'Lighting'] }],
    });
    await settle();
    const card = el.querySelector('#t-validity')!;
    expect(text(card.querySelector('[data-validity="not-passed"]'))).toBe('Vehicle report: not passed (Tires, Lighting)');
    expect(text(card)).not.toContain('No valid-through date is derived');
  });

  it('sibling: a derived row and no notPassed keep the valid-through line only', async () => {
    const { http, el, settle } = await mount(AssetValidityCard, ['assets.view'], { assetId: 'a-trk-103' });
    (await request(http, '/api/v1/assets/a-trk-103/validity')).flush({
      items: [{ id: 'v1', recordType: 'test_vehicle_report', recordTypeLabel: 'Vehicle report', validThrough: '2028-03-02', daysLeft: 300, sourceRecordId: 'r2', derivationCode: 'x' }],
      notPassed: [],
    });
    await settle();
    const card = el.querySelector('#t-validity')!;
    expect(text(card)).toContain('Vehicle report, valid through 2028-03-02');
    expect(card.querySelector('[data-validity="not-passed"]')).toBeNull();
  });
});
