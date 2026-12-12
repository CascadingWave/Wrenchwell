import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { op } from '../../core/strings/operator';
import { AppDialog, LeaveChoice } from '../../shell/app-dialog';
import { DirtyTracker } from '../../shell/dirty';
import { OperatorSession } from './operator-core';
import { TenantDetail, TenantDetailPage, TenantLimit } from './tenants';

/**
 * Run 2 Round A, UX1-CANCEL: Cancel on the operator tenant limit form (DirtyTracker key tenants-save-limit) drops the
 * form's unsaved state; without Cancel the key stays.
 */
async function request(http: HttpTestingController, url: string): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = http.match((r) => r.url === url);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no request to ${url}`);
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

const DETAIL: TenantDetail = {
  id: 't1', name: 'Northgate Works', code: 'ngw', status: 'active', defaultTimeZone: 'America/Chicago', deploymentMode: 'hosted',
  templateName: 'Standard manufacturing', templateVersion: 3, createdAt: '2026-09-14T15:00:00Z', rowVersion: 4, offboarding: null,
};
const LIMITS: TenantLimit[] = [
  { limitKind: 'requests_per_period', limitValue: 1000, unit: 'requests', warningThreshold: null, effectiveFrom: null, currentUse: null, breached: null, rowVersion: 1 },
];

describe('UX1-CANCEL: Cancel forgets the tenant limit form', () => {
  let app: HTMLElement;

  afterEach(() => app?.remove());

  async function openTypedLimit(): Promise<{ el: HTMLElement; h: RouterTestingHarness; tracker: DirtyTracker }> {
    const confirmLeave = vi.fn(async (): Promise<LeaveChoice> => 'keep');
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'operator/tenants/:id', component: TenantDetailPage }]),
        { provide: AppDialog, useValue: { confirmLeave } }],
    });
    const http = TestBed.inject(HttpTestingController);
    TestBed.inject(OperatorSession).me.set({ id: 'op1', name: 'Olga Operator', email: 'olga@example.test', role: 'console_administrator', session: { idleExpiresAt: null, absoluteExpiresAt: null } });
    const tracker = TestBed.inject(DirtyTracker);
    const h = await RouterTestingHarness.create();
    // the tracker follows forms of the signed-in shells only (.ww-app main)
    app = document.createElement('div');
    app.className = 'ww-app';
    const main = document.createElement('main');
    app.appendChild(main);
    document.body.appendChild(app);
    main.appendChild(h.fixture.nativeElement);

    const nav = h.navigateByUrl('/operator/tenants/t1');
    (await request(http, '/api/v1/operator/tenants/t1')).flush(DETAIL);
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    const limitsTab = [...el.querySelectorAll<HTMLAnchorElement>('.ww-tabs a')].find((a) => a.textContent === op.detail.tabs.limits)!;
    limitsTab.click();
    (await request(http, '/api/v1/operator/tenants/t1/limits')).flush(LIMITS);
    await settle(h);
    ([...el.querySelectorAll('button')].find((b) => b.textContent?.trim() === op.detail.limits.edit) as HTMLButtonElement).click();
    await settle(h);
    const value = el.querySelector('form[data-ww-form="tenants-save-limit"] #lv') as HTMLInputElement;
    expect(value).not.toBeNull();
    value.value = '5000';
    value.dispatchEvent(new Event('input', { bubbles: true }));
    await settle(h);
    expect(tracker.dirty()).toBe(true); // control: typing marked the form
    return { el, h, tracker };
  }

  it('UXCANCEL_AC2_GivenTypedTenantLimitForm_WhenCancelPressed_ThenTrackerForgetsTenantsSaveLimit', async () => {
    const { el, h, tracker } = await openTypedLimit();
    const cancel = [...el.querySelectorAll('form[data-ww-form="tenants-save-limit"] button')].find((b) => b.textContent?.trim() === 'Cancel') as HTMLButtonElement;
    expect(cancel).toBeTruthy();
    cancel.click();
    await settle(h);
    expect(el.querySelector('form[data-ww-form="tenants-save-limit"]')).toBeNull(); // the form closed
    expect(tracker.dirty()).toBe(false);
    expect(await tracker.confirmLeave()).toBe(true);
  });

  it('UXCANCEL_AC2_GivenTypedTenantLimitForm_WhenNotCancelled_ThenTrackerKeepsTenantsSaveLimit', async () => {
    const { tracker } = await openTypedLimit();
    tracker.clear('some-other-form');
    expect(tracker.dirty()).toBe(true);
    tracker.clear('tenants-save-limit'); // the key is exactly tenants-save-limit
    expect(tracker.dirty()).toBe(false);
  });
});
