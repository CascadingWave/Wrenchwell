import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { Api } from '../../core/api';
import { Me, Session } from '../../core/session';
import { AppDialog, LeaveChoice } from '../../shell/app-dialog';
import { PublicForm } from './models';
import { PublicFormPage } from './public';

/**
 * Run 3 R7b, MOB-25-AC4 and Requests spec R-5 (contract F134; QA, red first): the PUBLIC request form never writes to browser
 * storage. Its contact fields (name, email, phone) are personal data; its draft lives only in memory for the page's life, so
 * typing, waiting past any capture debounce and the pagehide of a reload leave no ww.draft key and no typed value in
 * sessionStorage or localStorage - with nobody signed in, and also when a staff person is signed in in the same tab.
 * The page is rendered as the router does (outside the staff shell) with the API answered by a fake.
 * The public form's own Send again (same body and form token) is not re-tested here.
 */
const FORM: PublicForm = {
  status: 'enabled', emergencyNotice: 'This form is not for emergencies. Call 555-0100.', siteName: null,
  locations: [{ id: 'loc-1', label: 'Pump room' }], photosAccepted: false, maxPhotos: 0, formToken: 'form-token-r7b', categories: [],
};

const PII = { name: 'Rory Reporter R7B', email: 'rory.r7b@example.test', phone: '+1 555 0177 R7B', what: 'Hand dryer grinding R7B' };

const staff = (): Me => ({
  user: { id: 'u1', name: 'Avery Admin', email: 'admin@acme.test' },
  organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
  permissions: [], sites: [],
  session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
});

function everything(): string {
  const all: string[] = [];
  for (let i = 0; i < sessionStorage.length; i++) all.push(`${sessionStorage.key(i)}=${sessionStorage.getItem(sessionStorage.key(i)!)}`);
  for (let i = 0; i < localStorage.length; i++) all.push(`${localStorage.key(i)}=${localStorage.getItem(localStorage.key(i)!)}`);
  return all.join('\n');
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 8; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

describe('public request form keeps nothing in browser storage (Run 3 R7b, MOB-25-AC4, R-5)', () => {
  let host: HTMLElement;

  beforeEach(() => {
    sessionStorage.clear();
    localStorage.clear();
    const api = {
      get: vi.fn(async (path: string) => (path.includes('/form') ? { ...FORM, locations: [...FORM.locations] } : {})),
      post: vi.fn(async () => ({})),
    };
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(), provideHttpClientTesting(), provideRouter([]),
        { provide: Api, useValue: api },
        { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ token: 'tok-r7b' }), queryParamMap: convertToParamMap({}) } } },
        { provide: AppDialog, useValue: { confirmLeave: vi.fn(async (): Promise<LeaveChoice> => 'keep') } },
      ],
    });
    host = document.createElement('div'); // the bare public shell: not .ww-app
    document.body.appendChild(host);
  });

  afterEach(() => {
    host.remove();
    sessionStorage.clear();
    localStorage.clear();
  });

  async function fillAndLeave(signedIn: boolean): Promise<HTMLElement> {
    TestBed.inject(Session).me.set(signedIn ? staff() : null);
    const f = TestBed.createComponent(PublicFormPage);
    host.appendChild(f.nativeElement);
    f.detectChanges();
    await settle(f);
    const el = f.nativeElement as HTMLElement;
    const form = el.querySelector('form[data-ww-form="wrq-public-form"]');
    expect(form, 'the public form rendered').not.toBeNull();
    const type = (sel: string, value: string) => {
      const c = el.querySelector(sel) as HTMLInputElement | HTMLTextAreaElement;
      expect(c, sel).not.toBeNull();
      c.value = value;
      c.dispatchEvent(new Event('input', { bubbles: true }));
    };
    type('#pf-what', PII.what);
    type('#pf-name', PII.name);
    type('#pf-mail', PII.email);
    type('#pf-phone', PII.phone);
    f.detectChanges();
    await new Promise((r) => setTimeout(r, 3000)); // past any input-capture debounce
    window.dispatchEvent(new Event('pagehide')); // the reload
    await settle(f);
    return el;
  }

  it('MOB25_AC4_R5_GivenAnonymousVisitor_WhenTypingAndReloading_ThenNoDraftAndNoPersonalDataInStorage', async () => {
    const el = await fillAndLeave(false);
    const stored = everything();
    expect(stored).not.toMatch(/ww\.draft\./);
    for (const v of Object.values(PII)) expect(stored).not.toContain(v);
    expect((el.querySelector('#pf-name') as HTMLInputElement).value).toBe(PII.name); // kept in memory for the page's life
  }, 15_000);

  it('MOB25_AC4_R5_GivenStaffSignedInInSameTab_WhenTypingOnPublicFormAndReloading_ThenStillNothingStored', async () => {
    await fillAndLeave(true);
    const stored = everything();
    expect(stored).not.toMatch(/ww\.draft\./);
    for (const v of Object.values(PII)) expect(stored).not.toContain(v);
  }, 15_000);
});
