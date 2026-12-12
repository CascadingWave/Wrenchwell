import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { MAT_DIALOG_DATA, MatDialog, MatDialogRef } from '@angular/material/dialog';
import { of } from 'rxjs';
import { ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { idn } from '../../core/strings/identity';
import { ApiKeyDialog, ApiKeyDialogData, ServiceAccountFormPage, ServiceAccountListPage } from './service-accounts';
import { TeamFormPage, TeamListPage } from './teams';
import { QualificationTypesPage } from './qualification-types';
import { DelegationFormPage, DelegationListPage } from './delegations';
import { PasswordResetCompletePage, PasswordResetRequestPage } from './password-reset';
import { UserIpRangesSection, UserQualificationsSection } from './user-sections';
import { ipConflict, keyExpiryError, scopeLabel, todayIn } from './models';
import { Toast } from '../../shell/toast';

// Run 2 C-16: a page opened from an emailed link primes the XSRF cookie with GET /auth/xsrf only when the cookie is
// missing; these specs model a browser that already holds it, so the requests under test come first.
beforeEach(() => {
  document.cookie = 'XSRF-TOKEN=spec; path=/';
});

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };
const SITES = [{ id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'x', country: 'US', timeZone: 'America/Chicago', status: 'active' }];

function signInAs(permissions: string[], id = 'u-me'): void {
  TestBed.inject(Session).me.set({
    user: { id, name: 'Ada Admin', email: 'admin@acme.test' }, organization: ORG, permissions, sites: SITES,
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 50; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

function type(el: HTMLElement, selector: string, value: string): void {
  const input = el.querySelector(selector) as HTMLInputElement;
  input.value = value;
  input.dispatchEvent(new Event('input'));
  input.dispatchEvent(new Event('change'));
}

function click(el: HTMLElement, text: string): void {
  const btn = [...el.querySelectorAll('button')].find((b) => b.textContent?.trim() === text) as HTMLButtonElement | undefined;
  if (!btn) throw new Error(`no button "${text}"`);
  btn.click();
}

const problem = (status: number, detail: string, errors?: Record<string, string[]>) => ({ type: 'x', title: 't', status, detail, errors });

const ROUTES: Routes = [
  { path: 'admin/service-accounts', component: ServiceAccountListPage },
  { path: 'admin/service-accounts/new', component: ServiceAccountFormPage },
  { path: 'admin/service-accounts/:id', component: ServiceAccountFormPage },
  { path: 'admin/teams', component: TeamListPage },
  { path: 'admin/teams/new', component: TeamFormPage },
  { path: 'admin/teams/:id', component: TeamFormPage },
  { path: 'admin/qualification-types', component: QualificationTypesPage },
  { path: 'admin/delegations', component: DelegationListPage },
  { path: 'admin/delegations/new', component: DelegationFormPage },
  { path: 'admin/delegations/:id', component: DelegationFormPage },
  { path: 'password-reset', component: PasswordResetRequestPage },
  { path: 'password-reset/:token', component: PasswordResetCompletePage },
];

function setup(extra: unknown[] = []): HttpTestingController {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter(ROUTES), ...(extra as never[])] });
  return TestBed.inject(HttpTestingController);
}

const ADMIN = ['service_accounts.view', 'service_accounts.create', 'service_accounts.edit', 'service_accounts.administer', 'teams.view', 'teams.create', 'teams.edit',
  'teams.administer', 'users.view', 'users.administer', 'roles.view', 'qualifications.view', 'qualifications.create', 'qualifications.edit', 'qualifications.administer'];

const USERS = { items: [{ id: 'u-me', fullName: 'Ada Admin', email: 'a@x', employeeNumber: null, status: 'active', roles: [], lastSignInAt: null }, { id: 'u2', fullName: 'Pat Planner', email: 'p@x', employeeNumber: null, status: 'active', roles: [], lastSignInAt: null }], total: 2, pageNumber: 1, pageSize: 100 };

describe('identity helpers (R6c)', () => {
  it('renders scope keys as area and verb (view = read, create = record)', () => {
    expect(scopeLabel('assets.view')).toBe('Assets: read');
    expect(scopeLabel('asset_classes.create')).toBe('Asset classes: record');
    expect(scopeLabel('meters.export')).toBe('Meters: export');
  });

  it('checks a key expiry: required, after today, within the maximum lifetime', () => {
    expect(keyExpiryError('', '2026-10-30', 365)).toBe(idn.sa.expiryRequired);
    expect(keyExpiryError('2026-10-30', '2026-10-30', 365)).toBe(idn.sa.expiryFuture);
    expect(keyExpiryError('2027-10-31', '2026-10-30', 365)).toContain('365');
    expect(keyExpiryError('2027-06-30', '2026-10-30', 365)).toBeNull();
    expect(todayIn('UTC', Date.parse('2026-10-30T23:30:00Z'))).toBe('2026-10-30');
  });

  it('tells an own-lockout warning (confirmable) from a last-administrator refusal', () => {
    expect(ipConflict(new ApiError(409, problem(409, 'This range does not include your current address (198.51.100.7).') as never, null))).toBe('own-lockout');
    expect(ipConflict(new ApiError(409, problem(409, 'This range would lock you out, and you are the last administrator. Add a range that includes your current address.') as never, null))).toBe('last-admin');
    expect(ipConflict(new ApiError(409, problem(409, 'Retired') as never, null))).toBeNull();
    expect(ipConflict(new ApiError(422, null, null))).toBeNull();
  });
});

describe('service accounts (scr-idn-svcacct-list, scr-idn-svcacct-form, PLT-20)', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify({ ignoreCancelled: true }));

  it('list: shows scopes as labels and a stopped account (owner deactivated) by text, not colour alone', async () => {
    const http = setup();
    signInAs(ADMIN);
    const harness = await RouterTestingHarness.create();
    const nav = harness.navigateByUrl('/admin/service-accounts');
    (await request(http, '/api/v1/service-accounts')).flush({
      items: [
        { id: 'a1', name: 'ERP sync', ownerUserId: 'u-me', ownerName: 'Ada Admin', ownerActive: true, status: 'active', scopes: ['assets.view', 'assets.edit'], activeKeys: 2 },
        { id: 'a2', name: 'Old importer', ownerUserId: 'u9', ownerName: 'Dana Driver', ownerActive: false, status: 'active', scopes: ['assets.view'], activeKeys: 0 },
      ], total: 2, pageNumber: 1, pageSize: 25,
    });
    await nav;
    await settle(harness.fixture);
    const el = harness.routeNativeElement as HTMLElement;
    expect(el.textContent).toContain('Assets: read, Assets: edit');
    expect(el.textContent).toContain('Stopped: owner deactivated');
    expect(el.textContent).toContain('Dana Driver (deactivated)');
    // only the running account offers Disable
    expect([...el.querySelectorAll('button')].filter((b) => b.textContent?.trim() === idn.sa.disable).length).toBe(1);
  });

  it('list: an empty organization shows the first action; a failed load shows the error, not an empty list', async () => {
    const http = setup();
    signInAs(ADMIN);
    const harness = await RouterTestingHarness.create();
    const nav = harness.navigateByUrl('/admin/service-accounts');
    (await request(http, '/api/v1/service-accounts')).flush({ items: [], total: 0, pageNumber: 1, pageSize: 25 });
    await nav;
    await settle(harness.fixture);
    const el = harness.routeNativeElement as HTMLElement;
    expect(el.textContent).toContain(idn.sa.empty);
    (el.querySelector('#sa-q') as HTMLInputElement).value = 'x';
    type(el, '#sa-q', 'x');
    click(el, 'Apply filters');
    (await request(http, '/api/v1/service-accounts')).flush(problem(500, 'boom'), { status: 500, statusText: 'Error' });
    await settle(harness.fixture);
    expect(el.textContent).toContain('could not be loaded');
    expect(el.textContent).not.toContain(idn.sa.empty);
  });

  it('add: saving without a scope shows the field error, announced and described, and sends nothing; a server 422 lands at its field', async () => {
    const http = setup();
    signInAs(ADMIN);
    const harness = await RouterTestingHarness.create();
    const nav = harness.navigateByUrl('/admin/service-accounts/new');
    (await request(http, '/api/v1/users')).flush(USERS);
    (await request(http, '/api/v1/service-accounts/scopes')).flush(['assets.view', 'assets.create']);
    await nav;
    await settle(harness.fixture);
    const el = harness.routeNativeElement as HTMLElement;
    type(el, '#sa-name', 'ERP sync');
    type(el, '#sa-purpose', 'Nightly sync');
    click(el, idn.sa.save);
    await settle(harness.fixture);
    expect(el.querySelector('[role="alert"]')?.textContent).toContain(idn.sa.scopeRequired);
    expect(el.querySelector('#sa-scopes-e')?.textContent).toContain(idn.sa.scopeRequired);
    expect(el.querySelector('fieldset')?.getAttribute('aria-describedby')).toContain('sa-scopes-e');
    expect(http.match((r) => r.method === 'POST').length).toBe(0);

    (el.querySelector('#sa-sc-assets\\.view') as HTMLInputElement).click();
    click(el, idn.sa.save);
    const post = await request(http, '/api/v1/service-accounts', 'POST');
    expect(post.request.body).toEqual({ name: 'ERP sync', purpose: 'Nightly sync', ownerUserId: 'u-me', scopes: ['assets.view'], rowVersion: null });
    post.flush(problem(422, 'Validation', { name: ['Another service account has this name.'] }), { status: 422, statusText: 'Unprocessable' });
    await settle(harness.fixture);
    expect(el.querySelector('#sa-name-e')?.textContent).toContain('Another service account has this name.');
    expect(el.querySelector('#sa-name')?.getAttribute('aria-invalid')).toBe('true');
  });

  const DETAIL = {
    id: 'a1', name: 'ERP sync', purpose: 'Nightly', ownerUserId: 'u-me', ownerName: 'Ada Admin', ownerActive: true, status: 'active', scopes: ['assets.view'], rowVersion: 5,
    keys: [{ id: 'k1', label: 'main', keyPrefix: 'wwk_9F2A', scopes: ['assets.view'], issuedAt: '2026-06-01T12:00:00Z', expiresAt: '2026-12-31T12:00:00Z', lastUsedAt: null, revokedAt: null, revokeReason: null, status: 'active' }],
    availableScopes: ['assets.view', 'assets.create'], maxKeyLifetimeDays: 365,
  };

  it('edit: an owner-deactivated account is locked except the owner; a 412 offers reload and overwrite', async () => {
    const http = setup();
    signInAs(ADMIN);
    const harness = await RouterTestingHarness.create();
    const nav = harness.navigateByUrl('/admin/service-accounts/a1');
    (await request(http, '/api/v1/users')).flush(USERS);
    (await request(http, '/api/v1/service-accounts/a1')).flush({ ...DETAIL, ownerActive: false, ownerName: 'Dana Driver' });
    await nav;
    await settle(harness.fixture);
    const el = harness.routeNativeElement as HTMLElement;
    expect(el.textContent).toContain('ERP sync has stopped');
    expect(el.textContent).toContain('Its owner Dana Driver is deactivated');
    expect((el.querySelector('#sa-name') as HTMLInputElement).readOnly).toBe(true);
    expect((el.querySelector('#sa-owner') as HTMLSelectElement).disabled).toBe(false);
    expect(el.textContent).toContain(idn.sa.keyLockedHint);

    const owner = el.querySelector('#sa-owner') as HTMLSelectElement;
    owner.value = 'u2';
    owner.dispatchEvent(new Event('change'));
    click(el, idn.sa.save);
    (await request(http, '/api/v1/service-accounts/a1', 'PUT')).flush(problem(412, 'changed'), { status: 412, statusText: 'Precondition Failed' });
    await settle(harness.fixture);
    expect(el.textContent).toContain('This service account was changed by someone else');
    expect([...el.querySelectorAll('button')].some((b) => b.textContent?.trim() === 'Overwrite')).toBe(true);
  });

  it('create key: the value is shown once in a dialog and cleared when the dialog closes; it is never on the page', async () => {
    let opened: ApiKeyDialogData | null = null;
    let seenWhileOpen = '';
    const fakeDialog = { open: (_c: unknown, cfg: { data: ApiKeyDialogData; disableClose: boolean }) => {
      opened = cfg.data;
      seenWhileOpen = cfg.data.created.key;
      expect(cfg.disableClose).toBe(true);
      return { afterClosed: () => of(true) };
    } };
    const http = setup([{ provide: MatDialog, useValue: fakeDialog }]);
    signInAs(ADMIN);
    const harness = await RouterTestingHarness.create();
    const nav = harness.navigateByUrl('/admin/service-accounts/a1');
    (await request(http, '/api/v1/users')).flush(USERS);
    (await request(http, '/api/v1/service-accounts/a1')).flush(DETAIL);
    await nav;
    await settle(harness.fixture);
    const el = harness.routeNativeElement as HTMLElement;
    click(el, idn.sa.createKey);
    await settle(harness.fixture);
    expect(el.querySelector('#key-expiry-e')?.textContent).toContain(idn.sa.expiryRequired);
    expect(http.match((r) => r.method === 'POST').length).toBe(0);

    type(el, '#key-expiry', '2099-01-01');
    click(el, idn.sa.createKey);
    await settle(harness.fixture);
    expect(el.querySelector('#key-expiry-e')?.textContent).toContain('365');
    const tomorrow = new Date(Date.now() + 3 * 86400_000).toISOString().slice(0, 10);
    type(el, '#key-expiry', tomorrow);
    click(el, idn.sa.createKey);
    const post = await request(http, '/api/v1/service-accounts/a1/keys', 'POST');
    expect(post.request.body).toEqual({ label: null, scopes: ['assets.view'], expiresOn: tomorrow });
    post.flush({ id: 'k2', key: 'wwk_SECRET_VALUE_123', keyPrefix: 'wwk_SECR', scopes: ['assets.view'], expiresAt: '2026-11-02T00:00:00Z' });
    (await request(http, '/api/v1/users')).flush(USERS);
    (await request(http, '/api/v1/service-accounts/a1')).flush(DETAIL);
    await settle(harness.fixture);
    expect(seenWhileOpen).toBe('wwk_SECRET_VALUE_123');
    expect(opened!.created.key).toBe('');
    expect(el.textContent).not.toContain('wwk_SECRET_VALUE_123');
    expect(location.href).not.toContain('SECRET');
  });
});

describe('API key dialog (show once)', () => {
  it('shows the key with a copy button and clears it on "I have copied the key"', async () => {
    const close = vi.fn();
    const data: ApiKeyDialogData = { accountName: 'ERP sync', created: { id: 'k', key: 'wwk_ONCE', keyPrefix: 'wwk_ONCE', scopes: ['assets.view'], expiresAt: '2027-06-30T00:00:00Z' } };
    TestBed.configureTestingModule({ providers: [{ provide: MAT_DIALOG_DATA, useValue: data }, { provide: MatDialogRef, useValue: { close } }] });
    const f = TestBed.createComponent(ApiKeyDialog);
    f.detectChanges();
    const el = f.nativeElement as HTMLElement;
    expect((el.querySelector('#ww-new-key') as HTMLInputElement).value).toBe('wwk_ONCE');
    expect(el.querySelector('label[for="ww-new-key"]')).not.toBeNull();
    expect(el.textContent).toContain('New API key for ERP sync');
    expect(el.textContent).toContain('Assets: read');
    click(el, idn.sa.ack);
    f.detectChanges();
    expect(close).toHaveBeenCalledWith(true);
    expect(data.created.key).toBe('');
    expect((el.querySelector('#ww-new-key') as HTMLInputElement).value).toBe('');
  });
});

describe('teams (scr-idn-team-list, scr-idn-team-form, PLT-18/19)', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify({ ignoreCancelled: true }));

  it('list: rows with site, members and status; no-results offers clear filters', async () => {
    const http = setup();
    signInAs(ADMIN);
    const harness = await RouterTestingHarness.create();
    const nav = harness.navigateByUrl('/admin/teams');
    (await request(http, '/api/v1/teams')).flush({ items: [{ id: 't1', name: 'Riverside Maintenance', description: null, siteId: 's1', siteName: 'Riverside Depot', status: 'active', members: 6, roles: 1, ipRanges: 0 }], total: 1, pageNumber: 1, pageSize: 25 });
    await nav;
    await settle(harness.fixture);
    const el = harness.routeNativeElement as HTMLElement;
    expect(el.textContent).toContain('Riverside Maintenance');
    expect(el.textContent).toContain('Riverside Depot');
    type(el, '#tm-q', 'zzz');
    click(el, 'Apply filters');
    (await request(http, '/api/v1/teams')).flush({ items: [], total: 0, pageNumber: 1, pageSize: 25 });
    await settle(harness.fixture);
    expect(el.textContent).toContain(idn.teams.noResults);
  });

  it('add: name and site are required before any call', async () => {
    const http = setup();
    signInAs(ADMIN);
    const harness = await RouterTestingHarness.create();
    const nav = harness.navigateByUrl('/admin/teams/new');
    (await request(http, '/api/v1/sites')).flush([{ id: 's1', name: 'Northgate Plant', shortCode: 'NG1' }]);
    await nav;
    await settle(harness.fixture);
    const el = harness.routeNativeElement as HTMLElement;
    click(el, idn.teams.save);
    await settle(harness.fixture);
    expect(el.querySelector('#tm-name-e')?.textContent).toContain(idn.teams.nameRequired);
    expect(el.querySelector('#tm-site-e')?.textContent).toContain(idn.teams.siteRequired);
    expect(el.textContent).toContain('Please fix 2 problem(s)');
    expect(http.match((r) => r.method === 'POST').length).toBe(0);
  });

  it('edit: a missing or other-organization team shows not found', async () => {
    const http = setup();
    signInAs(ADMIN);
    const harness = await RouterTestingHarness.create();
    const nav = harness.navigateByUrl('/admin/teams/t404');
    (await request(http, '/api/v1/sites')).flush([]);
    (await request(http, '/api/v1/teams/t404')).flush(problem(404, 'Not found'), { status: 404, statusText: 'Not Found' });
    await nav;
    await settle(harness.fixture);
    expect((harness.routeNativeElement as HTMLElement).textContent).toContain('This record does not exist or was removed');
  });

  const TEAM = {
    id: 't1', name: 'Riverside Maintenance', description: 'crew', siteId: 's1', status: 'active', rowVersion: 2,
    members: [{ id: 'm1', userId: 'u2', fullName: 'Pat Planner', joinedOn: '2026-03-02', leftOn: null }],
    roles: [], ipRanges: [],
  };

  it('edit: adds a member, and a range that would lock the administrator out asks to Save anyway', async () => {
    const http = setup();
    signInAs(ADMIN);
    const harness = await RouterTestingHarness.create();
    const nav = harness.navigateByUrl('/admin/teams/t1');
    (await request(http, '/api/v1/sites')).flush([{ id: 's1', name: 'Northgate Plant', shortCode: 'NG1' }]);
    (await request(http, '/api/v1/teams/t1')).flush(TEAM);
    (await request(http, '/api/v1/users')).flush({ ...USERS, items: [...USERS.items, { ...USERS.items[1], id: 'u3', fullName: 'Tess Technician' }] });
    (await request(http, '/api/v1/roles')).flush([]);
    await nav;
    await settle(harness.fixture);
    const el = harness.routeNativeElement as HTMLElement;
    // current members are not offered again
    const options = [...(el.querySelector('#tm-add-member') as HTMLSelectElement).options].map((o) => o.textContent);
    expect(options).toContain('Tess Technician');
    expect(options).not.toContain('Pat Planner');
    click(el, idn.teams.addMember);
    await settle(harness.fixture);
    expect(el.querySelector('#tm-add-member-e')?.textContent).toContain(idn.teams.memberRequired);

    type(el, '#tm-ip-range', '198.51.100.0/24');
    click(el, idn.ip.addRange);
    const first = await request(http, '/api/v1/teams/t1/ip-ranges', 'POST');
    expect(first.request.body).toEqual({ range: '198.51.100.0/24', description: null, confirmOwnLockout: false });
    first.flush(problem(409, 'This range does not include your current address (203.0.113.9). Confirm to save it anyway.'), { status: 409, statusText: 'Conflict' });
    await settle(harness.fixture);
    expect(el.textContent).toContain(idn.ip.lockoutTitle);
    click(el, idn.ip.saveAnyway);
    const second = await request(http, '/api/v1/teams/t1/ip-ranges', 'POST');
    expect(second.request.body).toEqual({ range: '198.51.100.0/24', description: null, confirmOwnLockout: true });
    second.flush({ id: 'r1' });
    (await request(http, '/api/v1/teams/t1')).flush(TEAM);
    await settle(harness.fixture);
    // UX1 rule 9.10: the save is confirmed by the toast (it replaced the inline success line)
    expect(TestBed.inject(Toast).current()?.text).toBe('Range 198.51.100.0/24 added.');
  });

  it('a retired team is locked: no save, no member or range controls', async () => {
    const http = setup();
    signInAs(ADMIN);
    const harness = await RouterTestingHarness.create();
    const nav = harness.navigateByUrl('/admin/teams/t1');
    (await request(http, '/api/v1/sites')).flush([]);
    (await request(http, '/api/v1/teams/t1')).flush({ ...TEAM, status: 'retired' });
    (await request(http, '/api/v1/users')).flush(USERS);
    (await request(http, '/api/v1/roles')).flush([]);
    await nav;
    await settle(harness.fixture);
    const el = harness.routeNativeElement as HTMLElement;
    expect(el.textContent).toContain('Riverside Maintenance is retired');
    expect(el.querySelector('#tm-add-member')).toBeNull();
    expect(el.querySelector('#tm-ip-range')).toBeNull();
    expect([...el.querySelectorAll('button')].some((b) => b.textContent?.trim() === idn.teams.save)).toBe(false);
  });
});

describe('address ranges on the user record (PLT-19)', () => {
  it('the last-administrator refusal cannot be confirmed', async () => {
    const http = setup();
    signInAs(ADMIN);
    const f = TestBed.createComponent(UserIpRangesSection);
    f.componentRef.setInput('userId', 'u2');
    f.detectChanges();
    (await request(http, '/api/v1/users/u2/ip-ranges')).flush([{ id: 'r1', appliesTo: 'user', userId: 'u2', teamId: null, range: '203.0.113.0/24', description: null, active: true, addedByName: 'Ada Admin', addedAt: '2026-04-10T12:00:00Z' }]);
    await settle(f);
    const el = f.nativeElement as HTMLElement;
    expect(el.textContent).toContain('203.0.113.0/24');
    expect(el.textContent).toContain('User');
    click(el, idn.ip.addRange);
    await settle(f);
    expect(el.querySelector('#u-ip-range-e')?.textContent).toContain(idn.ip.rangeRequired);
    type(el, '#u-ip-range', '10.0.0.0/8');
    click(el, idn.ip.addRange);
    (await request(http, '/api/v1/users/u2/ip-ranges', 'POST')).flush(problem(409, 'This range would lock you out, and you are the last administrator.'), { status: 409, statusText: 'Conflict' });
    await settle(f);
    expect(el.textContent).toContain(idn.ip.lastAdminTitle);
    expect([...el.querySelectorAll('button')].some((b) => b.textContent?.trim() === idn.ip.saveAnyway)).toBe(false);
  });
});

describe('qualifications on the user record (PLT-18)', () => {
  const QUAL = { id: 'q1', userId: 'u2', qualificationTypeId: 'ty1', typeName: 'Forklift certification', certificateNumber: 'C-0412', issuer: 'Example Board', issuedOn: '2025-11-01',
    expiresOn: '2026-11-30', verifiedByName: 'Ada Admin', verifiedOn: '2025-11-02', status: 'expiring', daysToExpiry: 31, rowVersion: 1 };

  it('shows status as text plus chip, expands history, and requires the type fields before saving', async () => {
    const http = setup();
    signInAs(ADMIN);
    const f = TestBed.createComponent(UserQualificationsSection);
    f.componentRef.setInput('userId', 'u2');
    f.componentRef.setInput('userName', 'Pat Planner');
    f.detectChanges();
    (await request(http, '/api/v1/users/u2/qualifications')).flush([QUAL, { ...QUAL, id: 'q2', typeName: 'Lockout/tagout', status: 'expired', daysToExpiry: null }]);
    await settle(f);
    const el = f.nativeElement as HTMLElement;
    const chips = [...el.querySelectorAll('.ww-status')].map((c) => c.textContent?.trim()); // UX1: icon-and-word status badges
    expect(chips.some((c) => c?.includes('Expiring'))).toBe(true);
    expect(chips.some((c) => c?.includes('Expired'))).toBe(true);
    expect(el.textContent).toContain('31 day(s) left');

    click(el, 'Show history of Forklift certification');
    (await request(http, '/api/v1/qualifications/q1/history')).flush([{ at: '2025-11-02T12:00:00Z', action: 'verified', actorName: 'Ada Admin', oldValue: null, newValue: 'C-0412', reason: null }]);
    await settle(f);
    expect(el.textContent).toContain('History of Forklift certification');
    expect(el.querySelector('[aria-expanded="true"]')).not.toBeNull();

    click(el, idn.quals.add);
    (await request(http, '/api/v1/qualification-types')).flush([{ id: 'ty1', name: 'Forklift certification', issuerGuidance: 'Board', requiresExpiry: true, requiresEvidence: true, status: 'active', inUse: 1, rowVersion: 1 }]);
    await settle(f);
    const sel = el.querySelector('#q-type') as HTMLSelectElement;
    sel.value = 'ty1';
    sel.dispatchEvent(new Event('change'));
    await settle(f);
    click(el, idn.quals.save);
    await settle(f);
    expect(el.querySelector('#q-cert-e')?.textContent).toContain(idn.quals.evidenceRequired);
    expect(el.querySelector('#q-expires-e')?.textContent).toContain(idn.quals.expiryRequired);
    expect(http.match((r) => r.method === 'POST').length).toBe(0);

    type(el, '#q-cert', 'C-9');
    type(el, '#q-expires', '2027-01-01');
    click(el, idn.quals.save);
    const post = await request(http, '/api/v1/users/u2/qualifications', 'POST');
    expect(post.request.body).toEqual({ qualificationTypeId: 'ty1', certificateNumber: 'C-9', issuer: null, issuedOn: null, expiresOn: '2027-01-01', verified: false, rowVersion: null });
    post.flush({ id: 'q3' });
    (await request(http, '/api/v1/users/u2/qualifications')).flush([QUAL]);
    await settle(f);
    expect(el.textContent).toContain(idn.quals.savedNotice);
  });
});

describe('qualification types (PLT-18 AC6)', () => {
  it('lists types with in-use counts, says there is no delete, and validates the name', async () => {
    const http = setup();
    signInAs(ADMIN);
    const harness = await RouterTestingHarness.create();
    const nav = harness.navigateByUrl('/admin/qualification-types');
    (await request(http, '/api/v1/qualification-types')).flush([{ id: 'ty1', name: 'Forklift certification', issuerGuidance: null, requiresExpiry: true, requiresEvidence: false, status: 'active', inUse: 4, rowVersion: 1 }]);
    await nav;
    await settle(harness.fixture);
    const el = harness.routeNativeElement as HTMLElement;
    expect(el.textContent).toContain('Forklift certification');
    expect(el.textContent).toContain(idn.qt.noDelete);
    expect(el.textContent).not.toMatch(/\bDelete\b/);
    click(el, idn.qt.add);
    await settle(harness.fixture);
    click(el, idn.qt.save);
    await settle(harness.fixture);
    expect(el.querySelector('#qt-name-e')?.textContent).toContain(idn.qt.nameRequired);
    expect(http.match((r) => r.method === 'POST').length).toBe(0);
  });
});

describe('delegations (scr-idn-delegation-list, scr-idn-delegation-form, PLT-17)', () => {
  const OPTIONS = { approvalAreas: ['asset_transfers'], people: [{ id: 'u-me', fullName: 'Sam Supervisor' }, { id: 'u2', fullName: 'Pat Planner' }], canDelegateForOthers: false };

  it('list: period, scope and status as text; an auditor (no approve right) sees it read only', async () => {
    const http = setup();
    signInAs(['delegations.view']);
    const harness = await RouterTestingHarness.create();
    const nav = harness.navigateByUrl('/admin/delegations');
    (await request(http, '/api/v1/delegations/options')).flush(OPTIONS);
    (await request(http, '/api/v1/delegations')).flush([{ id: 'd1', delegatorId: 'u9', delegatorName: 'Sam Supervisor', delegateId: 'u2', delegateName: 'Pat Planner', startsOn: '2026-11-02', endsOn: '2026-11-13',
      scope: { areas: ['asset_transfers'], allSites: true, siteIds: [] }, reason: 'Leave', revokedAt: null, status: 'active', createdAt: '2026-10-30T12:00:00Z' }]);
    await nav;
    await settle(harness.fixture);
    const el = harness.routeNativeElement as HTMLElement;
    expect(el.textContent).toContain('2026-11-02 to 2026-11-13');
    expect(el.textContent).toContain('Asset transfers approvals (All sites)');
    expect(el.textContent).toContain(idn.del.readOnly);
    // UX1 rule 9.4: Add delegation is shown disabled with the reason, never as a working link
    expect(el.querySelector('a[href="/admin/delegations/new"]')).toBeNull();
    expect((el.querySelector('.ww-mainaction button') as HTMLButtonElement | null)?.disabled).toBe(true);
    expect(el.textContent).not.toContain(idn.del.revoke);
    expect(el.textContent).toContain(idn.del.rule);
  });

  it('add: you cannot delegate to yourself and the end cannot be before the start; nothing is sent', async () => {
    const http = setup();
    signInAs(['asset_transfers.approve']);
    const harness = await RouterTestingHarness.create();
    const nav = harness.navigateByUrl('/admin/delegations/new');
    (await request(http, '/api/v1/delegations/options')).flush(OPTIONS);
    await nav;
    await settle(harness.fixture);
    const el = harness.routeNativeElement as HTMLElement;
    const sel = el.querySelector('#dl-delegate') as HTMLSelectElement;
    sel.value = 'u-me';
    sel.dispatchEvent(new Event('change'));
    type(el, '#dl-start', '2099-11-13');
    type(el, '#dl-end', '2099-11-02');
    click(el, idn.del.save);
    await settle(harness.fixture);
    expect(el.querySelector('#dl-delegate-e')?.textContent).toContain(idn.del.delegateSelf);
    expect(el.querySelector('#dl-end-e')?.textContent).toContain(idn.del.endBeforeStart);
    expect(el.querySelector('#dl-areas-e')?.textContent).toContain(idn.del.areasRequired);
    expect(http.match((r) => r.method === 'POST').length).toBe(0);
  });
});

describe('password reset (scr-idn-password-reset, PLT-21)', () => {
  async function requestFor(status: number): Promise<string> {
    const http = setup();
    const harness = await RouterTestingHarness.create();
    const nav = harness.navigateByUrl('/password-reset?org=acme');
    (await request(http, '/api/v1/auth/organization')).flush({ name: 'Acme Facilities' });
    await nav;
    await settle(harness.fixture);
    const el = harness.routeNativeElement as HTMLElement;
    type(el, '#rs-email', 'someone@acme.test');
    click(el, idn.reset.request);
    const post = await request(http, '/api/v1/auth/password-reset', 'POST');
    expect(post.request.body).toEqual({ organization: 'acme', email: 'someone@acme.test' });
    if (status === 202) post.flush({ detail: 'If an account uses this address...' }, { status: 202, statusText: 'Accepted' });
    else post.flush(problem(status, 'nope'), { status, statusText: 'x' });
    await settle(harness.fixture);
    const text = el.querySelector('#rs-sent')?.textContent ?? '';
    TestBed.resetTestingModule();
    return text;
  }

  it('shows the same confirmation whatever the answer (no account enumeration)', async () => {
    const known = await requestFor(202);
    const unknown = await requestFor(404);
    const refused = await requestFor(403);
    expect(known).toContain(idn.reset.sentTitle);
    expect(unknown).toBe(known);
    expect(refused).toBe(known);
  });

  it('request: the email is required before any call', async () => {
    const http = setup();
    const harness = await RouterTestingHarness.create();
    const nav = harness.navigateByUrl('/password-reset?org=acme');
    (await request(http, '/api/v1/auth/organization')).flush({ name: 'Acme Facilities' });
    await nav;
    await settle(harness.fixture);
    const el = harness.routeNativeElement as HTMLElement;
    click(el, idn.reset.request);
    await settle(harness.fixture);
    expect(el.querySelector('#rs-email-e')?.textContent).toContain(idn.reset.emailRequired);
    expect(http.match((r) => r.method === 'POST').length).toBe(0);
  });

  it('complete: an invalid token links to a new request; mismatch and policy errors are shown at the field', async () => {
    let http = setup();
    let harness = await RouterTestingHarness.create();
    let nav = harness.navigateByUrl('/password-reset/bad-token');
    (await request(http, '/api/v1/auth/password-reset/peek', 'POST')).flush({ detail: 'This reset link is not valid, was already used or has expired.' }, { status: 404, statusText: 'Not Found' });
    await nav;
    await settle(harness.fixture);
    let el = harness.routeNativeElement as HTMLElement;
    expect(el.textContent).toContain(idn.reset.invalidTitle);
    expect(el.querySelector('a[href="/password-reset"]')).not.toBeNull();
    TestBed.resetTestingModule();

    http = setup();
    harness = await RouterTestingHarness.create();
    nav = harness.navigateByUrl('/password-reset/tok.abc');
    (await request(http, '/api/v1/auth/password-reset/peek', 'POST')).flush({ organizationName: 'Acme Facilities', expiresAt: '2026-10-30T15:00:00Z', passwordMinLength: 12 });
    await nav;
    await settle(harness.fixture);
    el = harness.routeNativeElement as HTMLElement;
    expect(el.textContent).toContain('At least 12 characters');
    type(el, '#rs-pw', 'short');
    type(el, '#rs-pw2', 'other');
    click(el, idn.reset.set);
    await settle(harness.fixture);
    expect(el.querySelector('#rs-pw-e')?.textContent).toContain('Use at least 12 characters.');
    expect(el.querySelector('#rs-pw2-e')?.textContent).toContain(idn.reset.mismatch);
    expect(http.match((r) => r.method === 'POST').length).toBe(0);

    type(el, '#rs-pw', 'password1234');
    type(el, '#rs-pw2', 'password1234');
    click(el, idn.reset.set);
    (await request(http, '/api/v1/auth/password-reset/complete', 'POST')).flush(problem(422, 'Validation', { password: ['This password is on the common-password list. Choose another.'] }), { status: 422, statusText: 'x' });
    await settle(harness.fixture);
    expect(el.querySelector('#rs-pw-e')?.textContent).toContain('common-password list');
    expect(el.querySelector('#rs-pw')?.getAttribute('aria-describedby')).toContain('rs-pw-e');

    type(el, '#rs-pw', 'a-much-better-passphrase');
    type(el, '#rs-pw2', 'a-much-better-passphrase');
    click(el, idn.reset.set);
    (await request(http, '/api/v1/auth/password-reset/complete', 'POST')).flush({ reset: true });
    await settle(harness.fixture);
    expect(el.textContent).toContain(idn.reset.doneTitle);
    expect(el.querySelector('a[href="/sign-in"]')).not.toBeNull();
  });
});
