import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { op } from '../../core/strings/operator';
import { OperatorSession, bytesText, countText } from './operator-core';
import { TenantDetail, TenantDetailPage, TenantListItem, TenantListPage, tenantActions, validateProvision } from './tenants';

async function request(http: HttpTestingController, url: string): Promise<TestRequest> {
  for (let i = 0; i < 50; i++) {
    const found = http.match((r) => r.url === url);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no request to ${url}`);
}

async function settle(h: RouterTestingHarness): Promise<void> {
  for (let i = 0; i < 5; i++) await new Promise((r) => setTimeout(r, 0));
  h.detectChanges();
}

const TENANTS: TenantListItem[] = [
  { id: 't1', name: 'Northgate Works', code: 'ngw', status: 'active', users: 142, sites: 2, storageBytes: 13314398618, countsMeasuredAt: '2026-10-30T10:00:00Z' },
  { id: 't2', name: 'Lakeside Foods', code: 'lks', status: 'suspended', users: 58, sites: 1, storageBytes: 0, countsMeasuredAt: '2026-10-30T10:00:00Z' },
  { id: 't3', name: 'Hillcrest Mills', code: 'hcm', status: 'offboarding', users: null, sites: null, storageBytes: null, countsMeasuredAt: null },
];

function detail(over: Partial<TenantDetail> = {}): TenantDetail {
  return {
    id: 't1', name: 'Northgate Works', code: 'ngw', status: 'active', defaultTimeZone: 'America/Chicago', deploymentMode: 'hosted',
    templateName: 'Standard manufacturing', templateVersion: 3, createdAt: '2026-09-14T15:00:00Z', rowVersion: 4, offboarding: null, ...over,
  };
}

describe('PLT-43 operator console: tenant list (scr-plt-tenant-list)', () => {
  let http: HttpTestingController;
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'operator/tenants', component: TenantListPage }])],
    });
    http = TestBed.inject(HttpTestingController);
  });

  it('counts that were never measured read "Not measured", never zero', () => {
    expect(countText(null)).toBe('Not measured');
    expect(bytesText(undefined)).toBe('Not measured');
    expect(countText(0)).toBe('0');
    expect(bytesText(0)).toBe('0 B');
    expect(bytesText(13314398618)).toBe('12.4 GB');
  });

  it('shows name, code, status as icon and text, users, sites and storage for each organization', async () => {
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/operator/tenants');
    (await request(http, '/api/v1/operator/tenants')).flush(TENANTS);
    await nav;
    await settle(h);
    const rows = Array.from(h.routeNativeElement!.querySelectorAll('tbody tr')).map((r) => Array.from(r.querySelectorAll('td')).map((td) => td.textContent!.trim()));
    // UX1: sorted by name (the default sort header); the status badge's icon is an SVG, so the cell text is the word
    expect(rows.map((r) => r.slice(0, 6))).toEqual([
      ['Hillcrest Mills', 'hcm', 'Offboarding', 'Not measured', 'Not measured', 'Not measured'],
      ['Lakeside Foods', 'lks', 'Suspended', '58', '1', '0 B'],
      ['Northgate Works', 'ngw', 'Active', '142', '2', '12.4 GB'],
    ]);
    // status is never colour alone: each badge carries its label and an icon
    const chips = Array.from(h.routeNativeElement!.querySelectorAll('tbody .ww-status'));
    expect(chips.map((c) => c.className)).toEqual(['ww-status ww-status--neutral', 'ww-status ww-status--warning', 'ww-status ww-status--success']);
    expect(chips.every((c) => !!c.querySelector('ww-icon, svg'))).toBe(true);
    expect(h.routeNativeElement!.textContent).toContain(op.tenants.hint);
    http.verify();
  });

  it('distinguishes empty (first action offered) from no results (filters clearable)', async () => {
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/operator/tenants');
    (await request(http, '/api/v1/operator/tenants')).flush([]);
    await nav;
    await settle(h);
    expect(h.routeNativeElement!.textContent).toContain(op.tenants.empty);

    const input = h.routeNativeElement!.querySelector<HTMLInputElement>('#q')!;
    input.value = 'zzz';
    input.dispatchEvent(new Event('input'));
    h.routeNativeElement!.querySelector<HTMLFormElement>('form.ww-filters')!.dispatchEvent(new Event('submit'));
    const req = await request(http, '/api/v1/operator/tenants');
    expect(req.request.params.get('search')).toBe('zzz');
    req.flush([]);
    await settle(h);
    expect(h.routeNativeElement!.textContent).toContain(op.tenants.noResults);
    expect(h.routeNativeElement!.textContent).not.toContain(op.tenants.empty);
  });

  it('an unavailable source renders as unavailable, never as an empty list', async () => {
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/operator/tenants');
    (await request(http, '/api/v1/operator/tenants')).flush(null, { status: 503, statusText: 'Unavailable' });
    await nav;
    await settle(h);
    expect(h.routeNativeElement!.textContent).toContain(op.tenants.unavailableTitle);
    expect(h.routeNativeElement!.textContent).not.toContain(op.tenants.empty);
    expect(h.routeNativeElement!.querySelector('tbody')).toBeNull();
  });
});

describe('PLT-43/PLT-47 operator console: tenant detail (scr-plt-tenant-detail)', () => {
  let http: HttpTestingController;
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'operator/tenants/:id', component: TenantDetailPage }])],
    });
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(OperatorSession).me.set({ id: 'op1', name: 'Olga Operator', email: 'olga@example.test', role: 'console_administrator', session: { idleExpiresAt: null, absoluteExpiresAt: null } });
  });

  it('offers lifecycle actions by status; keep-or-purge only after the export delivery is recorded (AC1)', () => {
    expect(tenantActions(detail())).toEqual(['suspend', 'startOffboarding']);
    expect(tenantActions(detail({ status: 'suspended' }))).toEqual(['reactivate', 'startOffboarding']);
    const started = { startedAt: '2026-10-30T10:00:00Z', exportManifestId: null, exportStatus: null, exportCompletedAt: null, exportDeliveredAt: null, decision: null, decidedAt: null, canChooseKeepOrPurge: false, canMarkOffboarded: false };
    expect(tenantActions(detail({ status: 'offboarding', offboarding: started }))).toEqual([]);
    const produced = { ...started, exportManifestId: 'm1', exportStatus: 'succeeded', exportCompletedAt: '2026-10-30T10:05:00Z' };
    expect(tenantActions(detail({ status: 'offboarding', offboarding: produced }))).toEqual(['recordDelivery']);
    const delivered = { ...produced, exportDeliveredAt: '2026-10-30T11:00:00Z', canChooseKeepOrPurge: true };
    expect(tenantActions(detail({ status: 'offboarding', offboarding: delivered }))).toEqual(['keepOrPurge']);
    const decided = { ...delivered, decision: 'keep', decidedAt: '2026-10-30T12:00:00Z', canChooseKeepOrPurge: false, canMarkOffboarded: true };
    expect(tenantActions(detail({ status: 'offboarding', offboarding: decided }))).toEqual(['markOffboarded']);
    expect(tenantActions(detail({ status: 'offboarded' }))).toEqual([]);
  });

  it('shows registry fields and the suspended state, and offers no tenant records, audit rows or files', async () => {
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/operator/tenants/t1');
    (await request(http, '/api/v1/operator/tenants/t1')).flush(detail({ status: 'suspended' }));
    await nav;
    await settle(h);
    const text = h.routeNativeElement!.textContent!;
    expect(h.routeNativeElement!.querySelector('h1')!.textContent).toBe('Tenant: Northgate Works (ngw)');
    expect(text).toContain('Standard manufacturing v3');
    expect(text).toContain(op.detail.suspendedTitle);
    expect(text).toContain(op.noTenantData.title);
    const buttons = Array.from(h.routeNativeElement!.querySelectorAll('button')).map((b) => b.textContent!.trim());
    expect(buttons).toContain(op.detail.reactivate);
    expect(buttons).not.toContain(op.detail.suspend);
    // no link anywhere on the screen leads into the staff (tenant data) area
    const links = Array.from(h.routeNativeElement!.querySelectorAll('a[href]')).map((a) => a.getAttribute('href')!);
    expect(links.every((l) => l === '#' || l.startsWith('/operator'))).toBe(true);
    http.verify();
  });

  it('the offboarding panel states the export gate and the keep default', async () => {
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/operator/tenants/t1');
    (await request(http, '/api/v1/operator/tenants/t1')).flush(detail({
      status: 'offboarding',
      offboarding: { startedAt: '2026-10-30T10:00:00Z', exportManifestId: null, exportStatus: null, exportCompletedAt: null, exportDeliveredAt: null, decision: null, decidedAt: null, canChooseKeepOrPurge: false, canMarkOffboarded: false },
    }));
    await nav;
    await settle(h);
    const text = h.routeNativeElement!.textContent!;
    expect(text).toContain(op.detail.gateNote);
    expect(text).toContain(op.detail.exportNone);
    expect(text).toContain(op.detail.decisionNone);
    const buttons = Array.from(h.routeNativeElement!.querySelectorAll('button')).map((b) => b.textContent!.trim());
    expect(buttons).not.toContain(op.detail.keepOrPurge);
  });

  it('an organization id that does not exist reads not found with no existence hint', async () => {
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/operator/tenants/t9');
    (await request(http, '/api/v1/operator/tenants/t9')).flush({ type: 'urn:wrenchwell:problem:not-found', title: 'Not found', status: 404, detail: 'The record was not found.' }, { status: 404, statusText: 'Not Found' });
    await nav;
    await settle(h);
    expect(h.routeNativeElement!.textContent).toContain(op.detail.notFoundBody);
    expect(h.routeNativeElement!.querySelector('.ww-tabs')).toBeNull();
  });

  it('the usage tab shows counts from the counters (refreshed by the tenant side) with the measured time', async () => {
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/operator/tenants/t1');
    (await request(http, '/api/v1/operator/tenants/t1')).flush(detail());
    await nav;
    await settle(h);
    const usageTab = Array.from(h.routeNativeElement!.querySelectorAll<HTMLAnchorElement>('.ww-tabs a')).find((a) => a.textContent === op.detail.tabs.usage)!;
    usageTab.click();
    const req = await request(http, '/api/v1/operator/tenants/t1/usage/refresh');
    expect(req.request.method).toBe('POST');
    req.flush({ counters: [{ metric: 'users', value: 142, measuredAt: '2026-10-30T10:00:00Z' }, { metric: 'file_bytes', value: 1024, measuredAt: '2026-10-30T10:00:00Z' }] });
    await settle(h);
    const kpis = Array.from(h.routeNativeElement!.querySelectorAll('.ww-kpi')).map((k) => k.textContent!.trim());
    expect(kpis).toEqual(['142Users', 'Not measuredSites', 'Not measuredAssets', '1.0 KBStorage used']);
    expect(h.routeNativeElement!.textContent).toContain('Counts as of 2026-10-30 10:00 UTC.');
  });
});

describe('PLT-44 provision form validation', () => {
  it('flags each required field at the field', () => {
    expect(Object.keys(validateProvision({ templateId: '', name: ' ', code: 'X', timeZone: '', email: 'nope' })).sort()).toEqual(['code', 'defaultTimeZone', 'firstAdminEmail', 'name', 'templateId']);
    expect(validateProvision({ templateId: 't', name: 'Maple Plastics', code: 'mpl', timeZone: 'America/Chicago', email: 'first.admin@example.test' })).toEqual({});
    expect(validateProvision({ templateId: 't', name: 'M', code: 'MPL', timeZone: 'America/Chicago', email: 'a@b' })).toEqual({});
  });
});
