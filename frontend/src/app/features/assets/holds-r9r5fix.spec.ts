import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Session } from '../../core/session';
import { AssetHoldsCard } from './asset-holds';

/**
 * Run 9 R5 K684 step (QA, red first): the Holds card's clear and restore (PEN-37-AC2, D17). QA readings (the Developer's markup must match or
 * Gate 4 names the difference):
 * - U1: a hold row carries clearanceRequired (the hold's reason has a status clearance rule that needs a certification). "Clear" of such a
 *   restored hold reads GET /api/v1/certifications/for-subject?subjectType=hold&subjectId={id} and the form data-ww-form="hold-clear" offers a
 *   select labelled "Certification" listing the certified ones; Clear POSTs /api/v1/holds/{id}/clear { certificationId, overrideReason: null }.
 *   With no certification the form names how to record one (the sentence mentions the certifications API, POST /api/v1/certifications) and posts
 *   nothing.
 * - U2: Restore POSTs /api/v1/holds/{id}/restore with an X-Client-Operation-Id header.
 */

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Ivan Inspector', email: 'ivan@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions,
    sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
}

const tick = () => new Promise((r) => setTimeout(r, 0));
const path = (r: { url: string }) => r.url.split('?')[0];
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

async function request(http: HttpTestingController, url: string, method: string, f: { detectChanges(): void }): Promise<TestRequest> {
  for (let i = 0; i < 60; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick();
    f.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(f: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await tick();
    f.detectChanges();
  }
}

const AWAITING = { id: 'h1', state: 'restored_awaiting_signoff', reasonLabel: 'Brake defect, certify before use', reasonNote: null, startedAt: '2027-02-04T14:15:00Z',
  countsAsDowntime: false, clearanceRequired: true };
const ACTIVE = { ...AWAITING, id: 'h2', state: 'active', reasonLabel: 'Sprinkler impairment', clearanceRequired: false };

function mount(holds: unknown[]) {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
  signInAs(['assets.view', 'assets.edit', 'assets.approve']);
  const f = TestBed.createComponent(AssetHoldsCard);
  f.componentRef.setInput('assetId', 'a1');
  f.componentRef.setInput('holds', holds);
  f.componentRef.setInput('zone', 'America/Chicago');
  f.detectChanges();
  return { f, el: f.nativeElement as HTMLElement, http: TestBed.inject(HttpTestingController) };
}

function clickNamed(root: ParentNode, name: RegExp): void {
  const b = [...root.querySelectorAll('button')].find((x) => name.test(x.getAttribute('aria-label') || text(x))) as HTMLButtonElement | undefined;
  if (!b) throw new Error(`no button ${name}`);
  b.click();
}

describe('hold clear with a certification (U1, PEN-37-AC2)', () => {
  it('HOLDFIX_U1_GivenClearanceRequired_WhenClearing_ThenCertificationOfferedAndItsIdSent', async () => {
    const { f, el, http } = mount([AWAITING]);
    clickNamed(el, /^Clear hold: Brake defect/);
    await settle(f);
    const read = await request(http, '/api/v1/certifications/for-subject', 'GET', f);
    expect(read.request.urlWithParams).toContain('subjectType=hold');
    expect(read.request.urlWithParams).toContain('subjectId=h1');
    read.flush({ items: [{ id: 'c1', outcome: 'certified', certificationTypeLabel: 'Repair certification', certifiedAt: '2027-02-05T15:30:00Z', certifierName: 'Eli Ellis' }] });
    await settle(f);
    const form = el.querySelector('form[data-ww-form="hold-clear"]') as HTMLFormElement | null;
    expect(form, 'the clear form').toBeTruthy();
    const label = [...form!.querySelectorAll('label')].find((l) => /^Certification/.test(text(l)));
    expect(label, 'a Certification field').toBeTruthy();
    const select = form!.querySelector(`[id="${label!.getAttribute('for')}"]`) as HTMLSelectElement;
    expect([...select.options].map((o) => o.value)).toContain('c1');
    select.value = 'c1';
    select.dispatchEvent(new Event('change', { bubbles: true }));
    await settle(f);
    clickNamed(form!, /^Clear$/);
    const post = await request(http, '/api/v1/holds/h1/clear', 'POST', f);
    expect(post.request.body).toEqual(expect.objectContaining({ certificationId: 'c1' }));
  });

  it('HOLDFIX_U1_GivenNoCertification_WhenClearing_ThenReasonedErrorNamingTheApiAndNothingPosted', async () => {
    const { f, el, http } = mount([AWAITING]);
    clickNamed(el, /^Clear hold: Brake defect/);
    await settle(f);
    (await request(http, '/api/v1/certifications/for-subject', 'GET', f)).flush({ items: [] });
    await settle(f);
    expect(text(el)).toMatch(/\/api\/v1\/certifications/);
    const form = el.querySelector('form[data-ww-form="hold-clear"]');
    if (form) {
      const submit = [...form.querySelectorAll('button')].find((b) => /^Clear$/.test(text(b))) as HTMLButtonElement | undefined;
      submit?.click();
      await settle(f);
    }
    expect(http.match((r) => path(r) === '/api/v1/holds/h1/clear').length).toBe(0);
  });
});

describe('hold restore operation id (U2)', () => {
  it('HOLDFIX_U2_GivenActiveHold_WhenRestored_ThenOperationIdHeaderSent', async () => {
    const { f, el, http } = mount([ACTIVE]);
    clickNamed(el, /^Restore hold: Sprinkler impairment/);
    const post = await request(http, '/api/v1/holds/h2/restore', 'POST', f);
    expect(post.request.headers.get('X-Client-Operation-Id'), 'an X-Client-Operation-Id header').toBeTruthy();
  });
});
