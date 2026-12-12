import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Session } from '../../core/session';
import { idn } from '../../core/strings/identity';
import { UserQualificationsSection } from './user-sections';

/**
 * Run 12 R4b (QA18, red first; B19 finding 2): the qualification form prefills "Evaluated on" from QualificationView.evaluatedOn when a
 * capped qualification is edited, and shows the cap hint (#q-evaluated-cap, referenced by the date's aria-describedby) when the chosen type
 * carries maxValidityMonths (pack data from QualificationTypeView, never a literal in the UI); no hint for an uncapped type.
 * Fixtures copied from quals-r12-r4.spec.ts.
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

function click(el: HTMLElement, label: string): void {
  const b = [...el.querySelectorAll('button')].find((x) => x.textContent?.trim() === label) as HTMLButtonElement | undefined;
  if (!b) throw new Error(`no button "${label}"`);
  b.click();
}


const CAPPED = { ...TYPE, maxValidityMonths: 36, maxValidityCitation: 'Pack citation (starter, review by your safety person)' };
const PLAIN = { id: 'ty-first-aid', name: 'First aid', issuerGuidance: null, requiresExpiry: false, requiresEvidence: false, status: 'active', inUse: 0, rowVersion: 1 };
const QUAL = {
  id: 'q1', userId: 'u2', qualificationTypeId: 'ty-truck', typeName: 'Truck operator', certificateNumber: 'TO-1001', issuer: 'Site training', issuedOn: '2027-01-20',
  expiresOn: '2030-02-10', verifiedByName: null, verifiedOn: null, status: 'valid', daysToExpiry: 1096, rowVersion: 3, evaluatedOn: '2027-02-10',
};

async function openList(items: unknown[]): Promise<{ el: HTMLElement; f: ReturnType<typeof TestBed.createComponent<UserQualificationsSection>>; http: HttpTestingController }> {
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
  (await request(http, '/api/v1/users/u2/qualifications')).flush(items);
  await settle(f);
  return { el: f.nativeElement as HTMLElement, f, http };
}

function choose(el: HTMLElement, id: string): void {
  const sel = el.querySelector('#q-type') as HTMLSelectElement;
  sel.value = id;
  sel.dispatchEvent(new Event('change'));
}

describe('Run 12 R4b: evaluated on prefilled and the cap hint (SAF-36, B19 finding 2)', () => {
  it('editing a capped qualification prefills Evaluated on from the view and saves it unchanged', async () => {
    const { el, f, http } = await openList([QUAL]);
    click(el, idn.quals.edit);
    (await request(http, '/api/v1/qualification-types')).flush([CAPPED, PLAIN]);
    await settle(f);
    expect((el.querySelector('#q-evaluated') as HTMLInputElement).value).toBe('2027-02-10');
    click(el, idn.quals.save);
    await settle(f);
    const put = await request(http, '/api/v1/qualifications/q1', 'PUT');
    expect(put.request.body).toEqual(expect.objectContaining({ evaluatedOn: '2027-02-10', rowVersion: 3 }));
  });

  it('a capped type shows the cap hint with the months from the type (pack data); an uncapped type shows none', async () => {
    const { el, f, http } = await openList([]);
    click(el, idn.quals.add);
    (await request(http, '/api/v1/qualification-types')).flush([CAPPED, PLAIN]);
    await settle(f);
    choose(el, 'ty-truck');
    await settle(f);
    const hint = el.querySelector('#q-evaluated-cap');
    expect(hint).not.toBeNull();
    expect(hint?.textContent ?? '').toContain('36');
    expect(el.querySelector('#q-evaluated')?.getAttribute('aria-describedby') ?? '').toContain('q-evaluated-cap');
    choose(el, 'ty-first-aid');
    await settle(f);
    expect(el.querySelector('#q-evaluated-cap')).toBeNull();
  });

  it('control: the edit of a qualification whose view has no evaluatedOn sends no evaluatedOn (the Run 1 body)', async () => {
    const { el, f, http } = await openList([{ ...QUAL, qualificationTypeId: 'ty-first-aid', typeName: 'First aid', evaluatedOn: null }]);
    click(el, idn.quals.edit);
    (await request(http, '/api/v1/qualification-types')).flush([CAPPED, PLAIN]);
    await settle(f);
    expect((el.querySelector('#q-evaluated') as HTMLInputElement).value).toBe('');
    click(el, idn.quals.save);
    await settle(f);
    expect((await request(http, '/api/v1/qualifications/q1', 'PUT')).request.body).not.toHaveProperty('evaluatedOn');
  });
});
