import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Session } from '../../core/session';
import { AppDialog, LeaveChoice } from '../../shell/app-dialog';
import { DirtyTracker } from '../../shell/dirty';
import { UserQualificationsSection } from './user-sections';

/** DirtyTracker.isDirty(key) is new in C-04; reached through a loose type so a missing member fails at run time, not compile time. */
const isDirty = (t: DirtyTracker, key: string): boolean => (t as unknown as { isDirty(k: string): boolean }).isDirty(key);


/**
 * Run 2 Round B, C-04 on the opted-in qualification form (key qualification-form, context = the qualification id or "new"):
 * when the section loads and a draft for qualification-form exists for this route, the form opens for that context and the
 * RestoreForm directive fills it (notice shown, form dirty). Cancel and a successful save drop the qualification-form draft
 * (closes L-UX1-CANCEL AC4) as well as clearing the dirty key; another form's draft is left alone.
 * Reached through sessionStorage only (key ww.draft.v1.o1.u-me./ in the test router), so this compiles today.
 */
const KEY = 'ww.draft.v1.o1.u-me./';
const NOTICE = 'We restored what you typed before you were signed out.';
const TYPE = { id: 't1', name: 'Forklift', issuerGuidance: null, requiresExpiry: false, requiresEvidence: false, status: 'active', inUse: 0, rowVersion: 1 };

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 50; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 8; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

function seed(): void {
  sessionStorage.setItem(KEY, JSON.stringify({
    savedAt: new Date().toISOString(), url: '/',
    forms: { 'qualification-form': { context: 'new', fields: { cert: 'C-RESTORED-77', issuer: 'Restored board' } }, 'other-form': { context: null, fields: { x: '1' } } },
  }));
}

const formsInDraft = (): string[] => {
  const raw = sessionStorage.getItem(KEY);
  return raw === null ? [] : Object.keys(JSON.parse(raw).forms ?? {});
};

describe('C-04 drafts on the qualification form', () => {
  let app: HTMLElement;
  let http: HttpTestingController;

  beforeEach(() => sessionStorage.clear());
  afterEach(() => {
    app?.remove();
    sessionStorage.clear();
  });

  async function render(): Promise<{ f: ComponentFixture<UserQualificationsSection>; tracker: DirtyTracker }> {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]), { provide: AppDialog, useValue: { confirmLeave: vi.fn(async (): Promise<LeaveChoice> => 'keep') } }],
    });
    http = TestBed.inject(HttpTestingController);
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
    return { f, tracker };
  }

  const qform = (f: ComponentFixture<UserQualificationsSection>) =>
    (f.nativeElement as HTMLElement).querySelector('form[data-ww-form="qualification-form"]') as HTMLFormElement | null;

  async function openTyped(f: ComponentFixture<UserQualificationsSection>): Promise<void> {
    void f.componentInstance.startAdd();
    (await request(http, '/api/v1/qualification-types')).flush([TYPE]);
    await settle(f);
    const cert = f.nativeElement.querySelector('#q-cert') as HTMLInputElement;
    cert.value = 'C-TYPED';
    cert.dispatchEvent(new Event('input', { bubbles: true }));
    await settle(f);
  }

  it('C04_AC1_GivenQualificationFormOptedIn_WhenOpened_ThenFormCarriesRestoreAttributesWithContextNew', async () => {
    const { f } = await render();
    await openTyped(f);
    const form = qform(f)!;
    expect(form.hasAttribute('data-ww-restore')).toBe(true);
    expect(form.getAttribute('data-ww-restore-context')).toBe('new');
  });

  it('C04_AC1_GivenStoredQualificationDraft_WhenSectionLoads_ThenFormOpensFilledWithNoticeAndDirty', async () => {
    seed();
    const { f, tracker } = await render();
    // the section opens the form for context "new" (it loads the types to do so)
    const types = http.match((r) => r.url === '/api/v1/qualification-types');
    types.forEach((t) => t.flush([TYPE]));
    await settle(f);
    const form = qform(f);
    expect(form).toBeTruthy();
    expect((form!.querySelector('#q-cert') as HTMLInputElement).value).toBe('C-RESTORED-77');
    expect((form!.querySelector('#q-issuer') as HTMLInputElement).value).toBe('Restored board');
    expect(form!.textContent).toContain(NOTICE);
    expect(isDirty(tracker, 'qualification-form')).toBe(true);
    expect(formsInDraft()).toEqual(['other-form']); // taken on restore; the other form's entry stays
  });

  it('C04_AC4_GivenStoredDraft_WhenCancelPressed_ThenQualificationDraftDroppedAndOtherKept', async () => {
    const { f, tracker } = await render();
    await openTyped(f);
    seed(); // a draft for this form exists (for example written at an earlier timeout)
    const cancel = [...qform(f)!.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Cancel') as HTMLButtonElement;
    cancel.click();
    await settle(f);
    expect(tracker.dirty()).toBe(false);
    expect(formsInDraft()).toEqual(['other-form']);
  });

  it('C04_AC4_GivenStoredDraft_WhenSavedSuccessfully_ThenQualificationDraftDropped', async () => {
    const { f } = await render();
    await openTyped(f);
    const select = qform(f)!.querySelector('#q-type') as HTMLSelectElement;
    select.value = 't1';
    select.dispatchEvent(new Event('change', { bubbles: true }));
    await settle(f);
    seed();
    qform(f)!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle(f);
    (await request(http, '/api/v1/users/u2/qualifications', 'POST')).flush({ id: 'q-new' });
    await settle(f);
    expect(formsInDraft()).toEqual(['other-form']);
  });
});
