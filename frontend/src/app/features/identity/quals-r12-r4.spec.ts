import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Session } from '../../core/session';
import { idn } from '../../core/strings/identity';
import { r4 } from './r4-strings';
import { UserQualificationsSection } from './user-sections';

/**
 * Run 12 R4 (SAF-36; S38; Builder B19): the existing qualification form gains "Evaluated on" (evaluatedOn). Under a type with a maximum
 * validity (pack data) the server answers 422 evaluated_on_required at evaluatedOn and 422 qualification_validity_exceeds_maximum at
 * expiresOn; each message is shown at its field. The form sends evaluatedOn only when given (a Run 1 body stays as it was).
 */
beforeEach(() => {
  document.cookie = 'XSRF-TOKEN=spec; path=/';
});

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };
const ADMIN = ['users.view', 'users.administer', 'qualifications.view', 'qualifications.create', 'qualifications.edit', 'qualifications.administer'];
const TYPE = { id: 'ty-truck', name: 'Truck operator', issuerGuidance: null, requiresExpiry: false, requiresEvidence: false, status: 'active', inUse: 0, rowVersion: 1 };

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 60; i++) {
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

function click(el: HTMLElement, label: string): void {
  const b = [...el.querySelectorAll('button')].find((x) => x.textContent?.trim() === label) as HTMLButtonElement | undefined;
  if (!b) throw new Error(`no button "${label}"`);
  b.click();
}

async function openForm(): Promise<{ el: HTMLElement; f: ReturnType<typeof TestBed.createComponent<UserQualificationsSection>>; http: HttpTestingController }> {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Ada Admin', email: 'a@acme.test' }, organization: ORG, permissions: ADMIN, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
  const f = TestBed.createComponent(UserQualificationsSection);
  f.componentRef.setInput('userId', 'u2');
  f.componentRef.setInput('userName', 'Luc Arceneaux');
  f.detectChanges();
  (await request(http, '/api/v1/users/u2/qualifications')).flush([]);
  await settle(f);
  const el = f.nativeElement as HTMLElement;
  click(el, idn.quals.add);
  (await request(http, '/api/v1/qualification-types')).flush([TYPE]);
  await settle(f);
  const sel = el.querySelector('#q-type') as HTMLSelectElement;
  sel.value = 'ty-truck';
  sel.dispatchEvent(new Event('change'));
  await settle(f);
  return { el, f, http };
}

describe('Run 12 R4: qualification evaluated on and the validity cap (SAF-36)', () => {
  it('the form has a labelled "Evaluated on" date with its hint, and sends evaluatedOn when given', async () => {
    const { el, f, http } = await openForm();
    const input = el.querySelector('#q-evaluated') as HTMLInputElement;
    expect(input.type).toBe('date');
    expect(el.querySelector('label[for="q-evaluated"]')?.textContent).toContain(r4.quals.evaluatedOn);
    expect(el.querySelector('#q-evaluated-h')?.textContent).toBe(r4.quals.evaluatedOnHint);
    expect(r4.quals.evaluatedOnHint).not.toMatch(/\d/); // no regulatory number in UI copy (the cap is pack data)
    type(el, '#q-evaluated', '2027-03-01');
    click(el, idn.quals.save);
    await settle(f);
    const post = await request(http, '/api/v1/users/u2/qualifications', 'POST');
    expect(post.request.body).toEqual(expect.objectContaining({ qualificationTypeId: 'ty-truck', evaluatedOn: '2027-03-01', expiresOn: null }));
  });

  it('control: without an evaluation date the body carries no evaluatedOn (the Run 1 body)', async () => {
    const { el, f, http } = await openForm();
    click(el, idn.quals.save);
    await settle(f);
    const post = await request(http, '/api/v1/users/u2/qualifications', 'POST');
    expect(post.request.body).not.toHaveProperty('evaluatedOn');
  });

  it('422 qualification_validity_exceeds_maximum is shown at the expiry; 422 evaluated_on_required at the evaluation date', async () => {
    const { el, f, http } = await openForm();
    type(el, '#q-evaluated', '2027-03-01');
    type(el, '#q-expires', '2031-03-01');
    click(el, idn.quals.save);
    await settle(f);
    const cap = 'Expiry cannot be later than 2030-03-01, 36 months after the evaluation';
    (await request(http, '/api/v1/users/u2/qualifications', 'POST')).flush(
      { type: 'x', title: 'Validation', status: 422, detail: cap, code: 'qualification_validity_exceeds_maximum', maxExpiresOn: '2030-03-01', errors: { expiresOn: [cap] } },
      { status: 422, statusText: 'Unprocessable Entity' });
    await settle(f);
    expect(el.querySelector('#q-expires-e')?.textContent).toBe(cap);
    expect(el.querySelector('#q-expires')?.getAttribute('aria-invalid')).toBe('true');
    expect(el.querySelector('#q-evaluated-e')).toBeNull();

    type(el, '#q-evaluated', '');
    click(el, idn.quals.save);
    await settle(f);
    (await request(http, '/api/v1/users/u2/qualifications', 'POST')).flush(
      { type: 'x', title: 'Validation', status: 422, detail: 'Give the evaluation date: ...', code: 'evaluated_on_required', errors: { evaluatedOn: ['Give the evaluation date.'] } },
      { status: 422, statusText: 'Unprocessable Entity' });
    await settle(f);
    expect(el.querySelector('#q-evaluated-e')?.textContent).toBe('Give the evaluation date.');
    expect(el.querySelector('#q-evaluated')?.getAttribute('aria-invalid')).toBe('true');
  });
});
