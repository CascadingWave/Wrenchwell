import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Session } from '../../core/session';
import { AppDialog, LeaveChoice } from '../../shell/app-dialog';
import { UserQualificationsSection } from './user-sections';

/**
 * Run 2 Round B, C-03 (PLT-18): the qualification form (users > user detail > qualifications) gains a file input labelled
 * "Evidence file" with the hint "Files are not scanned for malware. PDF, PNG or JPEG."; a qualification with evidence shows
 * the file name, size, a Download link (href /api/v1/users/{u}/qualifications/{q}/evidence) and a Remove button; saving with
 * a chosen file sends multipart (FormData with "data" = the JSON body and "file"). A type that requires evidence is
 * satisfied by a file when no certificate number is typed. Compiles against today's component; fails at run time.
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

const TYPE = { id: 't1', name: 'Gas safe', issuerGuidance: null, requiresExpiry: false, requiresEvidence: true, status: 'active', inUse: 0, rowVersion: 1 };
const WITH_EVIDENCE = {
  id: 'q1', userId: 'u2', qualificationTypeId: 't1', typeName: 'Gas safe', certificateNumber: null, issuer: 'State board', issuedOn: null, expiresOn: null,
  verifiedByName: null, verifiedOn: null, status: 'valid', daysToExpiry: null, rowVersion: 3,
  evidenceFile: { id: 'f1', name: 'gas-card.pdf', sizeBytes: 2048, uploadedAt: '2026-11-01T10:00:00Z' },
};

describe('C-03 qualification evidence on the qualification form', () => {
  let app: HTMLElement;
  let http: HttpTestingController;

  afterEach(() => app?.remove());

  async function open(rows: unknown[]): Promise<ComponentFixture<UserQualificationsSection>> {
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
    (await request(http, '/api/v1/users/u2/qualifications')).flush(rows);
    await settle(f);
    return f;
  }

  const form = (f: ComponentFixture<UserQualificationsSection>) => (f.nativeElement as HTMLElement).querySelector('form[data-ww-form="qualification-form"]') as HTMLFormElement;

  function fileInput(f: ComponentFixture<UserQualificationsSection>): HTMLInputElement | null {
    const fm = form(f);
    const label = [...fm.querySelectorAll('label')].find((l) => l.textContent?.trim().startsWith('Evidence file'));
    if (!label) return null;
    const forId = label.getAttribute('for');
    return (forId ? fm.querySelector(`#${forId}`) : label.querySelector('input')) as HTMLInputElement | null;
  }

  it('C03_UI_GivenAddForm_WhenOpened_ThenEvidenceFileInputWithLabelAndHint', async () => {
    const f = await open([]);
    void f.componentInstance.startAdd();
    (await request(http, '/api/v1/qualification-types')).flush([TYPE]);
    await settle(f);
    const input = fileInput(f);
    expect(input).toBeTruthy();
    expect(input!.type).toBe('file');
    expect(form(f).textContent).toContain('Files are not scanned for malware. PDF, PNG or JPEG.');
  });

  it('C03_UI_GivenQualificationWithEvidence_WhenEdited_ThenFileNameSizeDownloadLinkAndRemoveShown', async () => {
    const f = await open([WITH_EVIDENCE]);
    void f.componentInstance.startEdit(WITH_EVIDENCE as never);
    (await request(http, '/api/v1/qualification-types')).flush([TYPE]);
    await settle(f);
    const section = f.nativeElement as HTMLElement;
    expect(section.textContent).toContain('gas-card.pdf');
    expect(section.textContent).toMatch(/2(\.0)?\s?KB|2,048|2048/i); // the size, in a readable form
    const link = [...section.querySelectorAll('a')].find((a) => a.textContent?.trim().startsWith('Download')) as HTMLAnchorElement | undefined;
    expect(link).toBeTruthy();
    expect(link!.getAttribute('href')).toBe('/api/v1/users/u2/qualifications/q1/evidence');
    expect([...form(f).querySelectorAll('button')].some((b) => b.textContent?.trim().startsWith('Remove'))).toBe(true);
  });

  it('C03_UI_GivenRequiresEvidenceTypeAndChosenFileWithoutNumber_WhenSaved_ThenMultipartWithDataAndFileSent', async () => {
    const f = await open([]);
    void f.componentInstance.startAdd();
    (await request(http, '/api/v1/qualification-types')).flush([TYPE]);
    await settle(f);
    const select = form(f).querySelector('#q-type') as HTMLSelectElement;
    select.value = 't1';
    select.dispatchEvent(new Event('change', { bubbles: true }));
    await settle(f);
    const input = fileInput(f);
    expect(input).toBeTruthy();
    const file = new File(['%PDF-1.4 evidence'], 'gas-card.pdf', { type: 'application/pdf' });
    Object.defineProperty(input!, 'files', { value: [file], configurable: true });
    input!.dispatchEvent(new Event('change', { bubbles: true }));
    await settle(f);

    form(f).dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle(f);
    const post = await request(http, '/api/v1/users/u2/qualifications', 'POST');
    const body = post.request.body;
    expect(body instanceof FormData).toBe(true);
    const fd = body as FormData;
    const data = JSON.parse(String(fd.get('data')));
    expect(data.qualificationTypeId).toBe('t1');
    expect(data.certificateNumber ?? null).toBeNull();
    const sent = fd.get('file') as File;
    expect(sent).toBeTruthy();
    expect(sent.name).toBe('gas-card.pdf');
    post.flush({ id: 'q-new' });
    await settle(f);
  });

  it('C03_UI_GivenNoFileChosen_WhenSaved_ThenJsonBodyAsToday', async () => {
    const f = await open([]);
    void f.componentInstance.startAdd();
    (await request(http, '/api/v1/qualification-types')).flush([{ ...TYPE, requiresEvidence: false }]);
    await settle(f);
    const select = form(f).querySelector('#q-type') as HTMLSelectElement;
    select.value = 't1';
    select.dispatchEvent(new Event('change', { bubbles: true }));
    await settle(f);
    form(f).dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle(f);
    const post = await request(http, '/api/v1/users/u2/qualifications', 'POST');
    expect(post.request.body instanceof FormData).toBe(false); // control: no file, the JSON body is unchanged
    expect((post.request.body as { qualificationTypeId: string }).qualificationTypeId).toBe('t1');
    post.flush({ id: 'q-new' });
    await settle(f);
  });
});
