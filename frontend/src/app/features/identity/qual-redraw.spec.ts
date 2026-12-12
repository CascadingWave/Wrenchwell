import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Session } from '../../core/session';
import { AppDialog, LeaveChoice } from '../../shell/app-dialog';
import { DirtyTracker } from '../../shell/dirty';
import { UserQualificationsSection } from './user-sections';

/**
 * UX1 Gate 5 in-flight fix OF1 (Orchestrator 2026-11-01): a form that Angular redraws while its component keeps the draft
 * keeps its unsaved state. The user detail Qualifications add form sits inside the section's loading if/else; a Revoke on
 * another row reloads the list, so the form is destroyed and drawn again with the typed values. The page must stay dirty
 * and leaving must ask.
 */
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

describe('a redrawn form keeps its unsaved state (OF1)', () => {
  let app: HTMLElement;

  afterEach(() => app?.remove());

  it('Qualifications add form: typed, then the list reloads (a Revoke); still dirty and leaving asks', async () => {
    const confirmLeave = vi.fn(async (): Promise<LeaveChoice> => 'keep');
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]), { provide: AppDialog, useValue: { confirmLeave } }],
    });
    const http = TestBed.inject(HttpTestingController);
    TestBed.inject(Session).me.set({
      user: { id: 'u-me', name: 'Ada Admin', email: 'admin@acme.test' },
      organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
      permissions: ['users.view', 'qualifications.view', 'qualifications.create', 'qualifications.edit'], sites: [],
      session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
    } as never);
    const tracker = TestBed.inject(DirtyTracker);

    app = document.createElement('div');
    app.className = 'ww-app';
    const main = document.createElement('main');
    app.appendChild(main);
    document.body.appendChild(app);

    const f = TestBed.createComponent(UserQualificationsSection);
    main.appendChild(f.nativeElement);
    f.componentRef.setInput('userId', 'u2');
    f.componentRef.setInput('userName', 'Pat Planner');
    f.detectChanges();
    (await request(http, '/api/v1/users/u2/qualifications')).flush([]);
    await settle(f);

    void f.componentInstance.startAdd();
    (await request(http, '/api/v1/qualification-types')).flush([]);
    await settle(f);
    const cert = f.nativeElement.querySelector('#q-cert') as HTMLInputElement;
    cert.value = 'C-9999';
    cert.dispatchEvent(new Event('input', { bubbles: true }));
    await settle(f);
    expect(tracker.dirty()).toBe(true);

    void f.componentInstance.load(); // what a Revoke on another row does after the server confirms
    await settle(f);
    (await request(http, '/api/v1/users/u2/qualifications')).flush([]);
    await settle(f);
    expect((f.nativeElement.querySelector('#q-cert') as HTMLInputElement).value).toBe('C-9999'); // redrawn with the draft
    expect(tracker.dirty()).toBe(true);
    expect(await tracker.confirmLeave()).toBe(false);
    expect(confirmLeave).toHaveBeenCalledTimes(1);
  });
});

/**
 * Run 2 Round A, UX1-CANCEL: Cancel on the Qualifications add form drops the form's unsaved state (DirtyTracker key
 * qualification-form), so a later menu click does not ask "Leave this page?". Without Cancel the key stays.
 */
describe('UX1-CANCEL: Cancel forgets the qualification form', () => {
  let app: HTMLElement;

  afterEach(() => app?.remove());

  async function openTyped(): Promise<{ f: ComponentFixture<UserQualificationsSection>; tracker: DirtyTracker }> {
    const confirmLeave = vi.fn(async (): Promise<LeaveChoice> => 'keep');
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]), { provide: AppDialog, useValue: { confirmLeave } }],
    });
    const http = TestBed.inject(HttpTestingController);
    TestBed.inject(Session).me.set({
      user: { id: 'u-me', name: 'Ada Admin', email: 'admin@acme.test' },
      organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
      permissions: ['users.view', 'qualifications.view', 'qualifications.create', 'qualifications.edit'], sites: [],
      session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
    } as never);
    const tracker = TestBed.inject(DirtyTracker);
    app = document.createElement('div');
    app.className = 'ww-app';
    const main = document.createElement('main');
    app.appendChild(main);
    document.body.appendChild(app);
    const f = TestBed.createComponent(UserQualificationsSection);
    main.appendChild(f.nativeElement);
    f.componentRef.setInput('userId', 'u2');
    f.componentRef.setInput('userName', 'Pat Planner');
    f.detectChanges();
    (await request(http, '/api/v1/users/u2/qualifications')).flush([]);
    await settle(f);
    void f.componentInstance.startAdd();
    (await request(http, '/api/v1/qualification-types')).flush([]);
    await settle(f);
    const cert = f.nativeElement.querySelector('#q-cert') as HTMLInputElement;
    cert.value = 'C-1234';
    cert.dispatchEvent(new Event('input', { bubbles: true }));
    await settle(f);
    expect(tracker.dirty()).toBe(true); // control: typing marked the form
    return { f, tracker };
  }

  it('UXCANCEL_AC1_GivenTypedQualificationForm_WhenCancelPressed_ThenTrackerForgetsQualificationForm', async () => {
    const { f, tracker } = await openTyped();
    const cancel = [...(f.nativeElement as HTMLElement).querySelectorAll('form[data-ww-form="qualification-form"] button')]
      .find((b) => b.textContent?.trim() === 'Cancel') as HTMLButtonElement;
    expect(cancel).toBeTruthy();
    cancel.click();
    await settle(f);
    expect((f.nativeElement as HTMLElement).querySelector('form[data-ww-form="qualification-form"]')).toBeNull(); // the form closed
    expect(tracker.dirty()).toBe(false);
    expect(await tracker.confirmLeave()).toBe(true); // leaving does not ask
  });

  it('UXCANCEL_AC1_GivenTypedQualificationForm_WhenNotCancelled_ThenTrackerKeepsQualificationForm', async () => {
    const { tracker } = await openTyped();
    expect(tracker.dirty()).toBe(true);
    tracker.clear('some-other-form'); // forgetting another key leaves this one
    expect(tracker.dirty()).toBe(true);
    tracker.clear('qualification-form'); // the key is exactly qualification-form
    expect(tracker.dirty()).toBe(false);
  });
});
