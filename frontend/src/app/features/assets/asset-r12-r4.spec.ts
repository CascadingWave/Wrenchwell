import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { AssetReadinessCard, idleText, tierText } from './asset-readiness-r12';
import { astR12 } from './assets-strings-r7';
import { CustodyCheckOutPage, checkOutWarningText, checkOutWarnings } from './custody-checkout';
import { alteredDialog, statusDialog } from './dialogs';
import { AssetDetail, todayIn } from './models';

/**
 * Run 12 R4 UI (Builder B19; SAF-58 to SAF-61, SAF-59-AC3, SAF-36-AC3; spec 6: no new screen, F727). On the existing lazy asset screens:
 * the status dialog records the idle date on a move to standby or mothballed (422 idle_since_in_future shown at the field); "Record
 * alteration" posts /assets/{id}/altered; the readiness card reads GET /assets/{id}/return-readiness (required, present and missing tiers,
 * confirmations, ready), shows idle days and "Initial inspection pending"; the custody check-out answers 409 qualification_warning with the
 * warning dialog and a reason (Run 3 pattern), sent again with acknowledgmentReason.
 */

@Component({ template: '<p>landed</p>' })
class Landed {}

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };
const ZONE = 'America/Chicago';

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Tess Technician', email: 'tess@acme.test' }, organization: ORG, permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(h: { detectChanges(): void }, rounds = 6): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

const ASSET = {
  id: 'a1', tag: 'T-014', name: 'Forklift', status: 'in_service', siteTimeZone: ZONE, rowVersion: 7, children: [], packFlags: [], availablePackFlags: [],
} as unknown as AssetDetail;
const LOOKUPS = { outOfServiceReasons: [{ id: 'r1', label: 'Damaged', active: true }], retirementReasons: [] } as never;

describe('Run 12 R4: status dialog idle date (SAF-60-AC4)', () => {
  it('a move to standby or mothballed shows the idle date, today by default, and sends it', () => {
    const now = Date.parse('2027-03-09T12:05:00Z');
    const d = statusDialog(ASSET, LOOKUPS, now);
    const idle = d.fields.find((f) => f.key === 'idleSince')!;
    expect(idle.label).toBe(astR12.idleDate.label);
    expect(idle.kind).toBe('date');
    expect(d.initial['idleSince']).toBe(todayIn(ZONE, now));
    expect(idle.show!({ status: 'standby' })).toBe(true);
    expect(idle.show!({ status: 'mothballed' })).toBe(true);
    expect(idle.show!({ status: 'out_of_service' })).toBe(false);
    expect(idle.show!({ status: 'in_service' })).toBe(false);
    const r = d.request({ ...d.initial, status: 'standby', idleSince: '2027-03-01' });
    expect(r.path).toBe('/assets/a1/status');
    expect(r.body).toEqual(expect.objectContaining({ status: 'standby', idleSince: '2027-03-01' }));
  });

  it('no idle date is sent for any other move; a future idle date is refused at the field', () => {
    const d = statusDialog(ASSET, LOOKUPS);
    expect(d.request({ ...d.initial, status: 'out_of_service', reasonValueId: 'r1' }).body).not.toHaveProperty('idleSince');
    const future = new Date(Date.now() + 3 * 86400_000).toISOString().slice(0, 10);
    expect(d.validate({ ...d.initial, status: 'standby', idleSince: future })['idleSince']).toBe(astR12.idleDate.future);
    expect(d.validate({ ...d.initial, status: 'standby', idleSince: '' })['idleSince']).toBe(astR12.idleDate.required);
    expect(d.validate({ ...d.initial, status: 'standby' })['idleSince']).toBeUndefined();
  });
});

describe('Run 12 R4: Record alteration (SAF-59-AC3)', () => {
  it('posts the date and the note to /assets/{id}/altered; the note is required and the date never after today', () => {
    const d = alteredDialog(ASSET, Date.parse('2027-03-09T12:05:00Z'));
    expect(d.confirm).toBe(astR12.altered.confirm);
    expect(d.initial['alteredOn']).toBe('2027-03-09');
    expect(d.validate({ alteredOn: '2027-03-09', note: ' ' })['note']).toBe(astR12.altered.noteRequired);
    const future = new Date(Date.now() + 3 * 86400_000).toISOString().slice(0, 10);
    expect(d.validate({ alteredOn: future, note: 'New hoist fitted' })['alteredOn']).toBe(astR12.altered.future);
    expect(d.request({ alteredOn: '2027-03-08', note: ' New hoist fitted ' })).toEqual({ path: '/assets/a1/altered', body: { alteredOn: '2027-03-08', note: 'New hoist fitted' } });
  });
});

describe('Run 12 R4: return-to-service readiness card (SAF-60, SAF-61; spec 6)', () => {
  const READY = {
    assetId: 'a1', status: 'standby', idleSince: '2026-09-01', requiredTiers: ['frequent', 'periodic'],
    presentTiers: [{ tier: 'frequent', inspectionId: 'i1', performedOn: '2027-03-02' }], missingTiers: ['periodic'],
    confirmations: [{ label: 'Load test recorded', passed: true }, { label: 'Hook latch checked', passed: false }], missingConfirmations: ['Hook latch checked'], ready: false,
  };

  function mount(inputs: Record<string, unknown>): { el: HTMLElement; f: ReturnType<typeof TestBed.createComponent<AssetReadinessCard>>; http: HttpTestingController } {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    const http = TestBed.inject(HttpTestingController);
    const f = TestBed.createComponent(AssetReadinessCard);
    for (const [k, v] of Object.entries({ assetId: 'a1', status: 'standby', ...inputs })) f.componentRef.setInput(k, v);
    f.detectChanges();
    return { el: f.nativeElement as HTMLElement, f, http };
  }

  it('lists the required, present and missing tiers, the confirmations and not ready, with the idle days', async () => {
    const { el, f, http } = mount({ idleSince: '2026-09-01', idleDays: 189 });
    (await request(http, '/api/v1/assets/a1/return-readiness')).flush(READY);
    await settle(f);
    expect(text(el.querySelector('[data-testid="idle-days"]'))).toBe('Idle since 2026-09-01 (189 days).');
    expect(text(el.querySelector('[data-testid="readiness-required"]'))).toBe('Frequent, Periodic');
    expect(text(el.querySelector('[data-testid="readiness-present"]'))).toBe('Frequent inspection, performed 2027-03-02');
    expect(text(el.querySelector('[data-testid="readiness-missing"]'))).toBe('Periodic');
    expect(text(el.querySelector('[data-testid="readiness-confirmations"]'))).toContain('Hook latch checked: Not confirmed yet');
    expect(text(el.querySelector('[data-testid="readiness-missing-confirmations"]'))).toContain('Hook latch checked');
    expect(text(el.querySelector('[data-testid="readiness-ready"]'))).toBe(astR12.readiness.notReady);
  });

  it('a ready asset says so; nothing missing is shown as None', async () => {
    const { el, f, http } = mount({ status: 'out_of_service' });
    (await request(http, '/api/v1/assets/a1/return-readiness')).flush({ ...READY, status: 'out_of_service', presentTiers: [], requiredTiers: ['periodic'], missingTiers: [], confirmations: [], missingConfirmations: [], ready: true });
    await settle(f);
    expect(text(el.querySelector('[data-testid="readiness-missing"]'))).toBe(astR12.readiness.none);
    expect(text(el.querySelector('[data-testid="readiness-ready"]'))).toBe(astR12.readiness.ready);
  });

  it('a failed read never shows ready; an asset in service reads nothing and shows no card', async () => {
    const { el, f, http } = mount({});
    (await request(http, '/api/v1/assets/a1/return-readiness')).flush({ title: 'x', status: 503 }, { status: 503, statusText: 'Unavailable' });
    await settle(f);
    expect(el.querySelector('[data-testid="readiness-failed"]')).not.toBeNull();
    expect(el.querySelector('[data-testid="readiness-ready"]')).toBeNull();

    TestBed.resetTestingModule();
    const other = mount({ status: 'in_service' });
    await settle(other.f);
    expect(other.http.match((r) => r.url.includes('return-readiness')).length).toBe(0);
    expect(other.el.querySelector('[data-testid="readiness"]')).toBeNull();
  });

  it('"Initial inspection pending" shows while an initial inspection is open (records and reminds), for an asset in service too', async () => {
    const { el, f } = mount({ status: 'in_service', initialPending: true });
    await settle(f);
    expect(text(el.querySelector('[data-testid="initial-pending"] h2'))).toBe('Initial inspection pending');
    expect(text(el.querySelector('[data-testid="initial-pending"]'))).not.toMatch(/certif/i);
  });

  it('tier and idle words', () => {
    expect(tierText('initial')).toBe('Initial');
    expect(tierText('monthly_hook')).toBe('Monthly hook');
    expect(idleText(null, 3)).toBeNull();
    expect(idleText('2027-01-02', null)).toBe('Idle since 2027-01-02.');
  });
});

describe('Run 12 R4: custody check-out qualification warning (SAF-36-AC3, F505, F540)', () => {
  const LOOKUP = {
    asset: { id: 'a1', shortCode: 'T-014', tag: 'T-014', name: 'Forklift', className: 'Powered industrial truck', siteId: 's1', siteName: 'Plant 1',
      siteTimeZone: ZONE, locationName: 'Yard', status: 'in_service' },
    portable: true, available: true, reason: null, openRecord: null, defaultDueBackAt: '2027-03-10T15:00:00Z', maxDueBackAt: '2027-04-30T15:00:00Z', canCheckOutForOthers: false,
  };
  const WARNING = { title: 'Conflict', status: 409, code: 'qualification_warning', detail: 'Qualification warning: ...',
    warnings: [{ userId: 'u-me', qualificationId: null, typeName: 'Truck operator', status: 'missing', expiresOn: null, message: 'Tess Technician holds no Truck operator record.' }] };
  let app: HTMLElement | undefined;
  afterEach(() => {
    app?.remove();
    document.querySelectorAll('.cdk-overlay-container').forEach((n) => (n.innerHTML = ''));
  });

  async function open(): Promise<{ el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController }> {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(),
        provideRouter([{ path: 'assets/custody/check-out', component: CustodyCheckOutPage }, { path: 'assets/:id', component: Landed }])],
    });
    const http = TestBed.inject(HttpTestingController);
    signInAs(['assets.view', 'custody.view', 'custody.create']);
    const h = await RouterTestingHarness.create();
    app = document.createElement('div');
    app.className = 'ww-app';
    const main = document.createElement('main');
    app.appendChild(main);
    document.body.appendChild(app);
    main.appendChild(h.fixture.nativeElement);
    const nav = h.navigateByUrl('/assets/custody/check-out?code=T-014');
    (await request(http, '/api/v1/custody/lookup')).flush(LOOKUP);
    await nav;
    for (let i = 0; i < 10; i++) {
      await settle(h, 1);
      for (const c of http.match((r) => r.url === '/api/v1/custody/conditions')) c.flush([{ id: 'v-good', code: 'good', label: 'Good' }]);
    }
    return { el: h.routeNativeElement as HTMLElement, h, http };
  }

  const submitButton = (el: HTMLElement) => [...el.querySelectorAll('button')].find((b) => text(b) === 'Check out') as HTMLButtonElement;
  const dialogButton = (name: string) => [...document.querySelectorAll('mat-dialog-container button, .cdk-overlay-container button')].find((b) => text(b) === name) as HTMLButtonElement | undefined;

  it('409 qualification_warning opens the warning dialog; with a reason the check-out is sent again carrying acknowledgmentReason', async () => {
    const { el, h, http } = await open();
    submitButton(el).click();
    await settle(h);
    const first = await request(http, '/api/v1/custody/check-out', 'POST');
    expect(first.request.body).not.toHaveProperty('acknowledgmentReason');
    first.flush(WARNING, { status: 409, statusText: 'Conflict' });
    await settle(h, 10);
    const overlay = document.querySelector('.cdk-overlay-container') as HTMLElement;
    expect(text(overlay)).toContain('Qualification warning for Tess Technician');
    expect(text(overlay)).toContain('Tess Technician holds no Truck operator record.');
    // the reason is required: confirming without it sends nothing
    dialogButton('Check out anyway')!.click();
    await settle(h);
    expect(http.match((r) => r.url === '/api/v1/custody/check-out').length).toBe(0);
    const reason = overlay.querySelector('#ww-confirm-reason') as HTMLTextAreaElement;
    reason.value = 'Evaluation booked for Friday; supervised use';
    reason.dispatchEvent(new Event('input'));
    dialogButton('Check out anyway')!.click();
    await settle(h, 10);
    const second = await request(http, '/api/v1/custody/check-out', 'POST');
    expect((second.request.body as Record<string, unknown>)['acknowledgmentReason']).toBe('Evaluation booked for Friday; supervised use');
  });

  it('cancelling the warning dialog sends nothing more and leaves the form', async () => {
    const { el, h, http } = await open();
    submitButton(el).click();
    await settle(h);
    (await request(http, '/api/v1/custody/check-out', 'POST')).flush(WARNING, { status: 409, statusText: 'Conflict' });
    await settle(h, 10);
    dialogButton('Cancel')!.click();
    await settle(h, 10);
    expect(http.match((r) => r.url === '/api/v1/custody/check-out').length).toBe(0);
    expect(el.querySelector('form')).not.toBeNull();
  });

  it('warning helpers: only a 409 qualification_warning carries warnings; the server sentence first, else built words', () => {
    const x = new ApiError(409, WARNING as never, WARNING);
    expect(checkOutWarnings(x).length).toBe(1);
    expect(checkOutWarnings(new ApiError(409, { code: 'custody_already_out' } as never, { code: 'custody_already_out' }))).toEqual([]);
    expect(checkOutWarningText({ typeName: 'Truck operator', status: 'expired', expiresOn: '2027-01-31' }, 'Luc')).toBe("Luc's Truck operator expired on 2027-01-31.");
    expect(checkOutWarningText({ typeName: 'Truck operator', status: 'missing' }, 'Luc')).toBe('Luc holds no Truck operator record.');
  });
});
