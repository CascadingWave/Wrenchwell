import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { PermitCancelDialog } from './permit-cancel';
import { PermitNewPage } from './permit-new';
import { permitRoutes } from './permits.routes';

/**
 * Run 12 R2e (QA, red first): the R2 fix slice for the runtime-validation defects.
 * D-R2-1 (blocker): /permits/:id "Sign slot N" opened ww-sig-dialog in collect mode, which read GET /signature-policy WITHOUT the subject and so
 *   got the generic answer (simple, personal: "Tap Sign", no inputs), while the server signs every permit slot Part 11 style (PermitSignaturePort,
 *   fork K667: password and authenticator code; 403 signature_factor_required otherwise). The fake server here answers like the real one: the
 *   generic policy for a request without a subject, and the Part 11 answer only for the permit subject (subjectType work_order_permit, subjectId
 *   the permit). Whichever way the fix goes (the dialog asks for the permit subject's policy, or the permit slot is known to need both factors),
 *   the dialog must show the password and the 6-digit code and the sign POST must carry both.
 * D-R2-2 (minor): /permits/new showed the server sentence "... create the permit from its group (templateGroup) or ..." - an API field name.
 *   The person sees a sentence with no API field name (no camelCase identifier), whatever the server text.
 * The work-order safety panel (wo-safety.ts) does not sign permit slots (no slots/{n}/sign and no ww-sig-dialog for a permit there), so it has
 * no case here. Synthetic fixtures only.
 */

const S1 = { id: 's1', name: 'Houma Plant', shortCode: 'HP', city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const S2 = { id: 's2', name: 'Gray Yard', shortCode: 'GY', city: 'Gray', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[], sites = [S1, S2]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Dana Whitfield', email: 'dana@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites,
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
/** An API field name as a person would see it: a camelCase identifier (templateGroup, permitTemplateVersionId). */
const CAMEL = /\b[a-z]+[A-Z][A-Za-z0-9]*\b/;

async function request(http: HttpTestingController, url: string, method = 'GET', h?: { detectChanges(): void }): Promise<TestRequest> {
  for (let i = 0; i < 80; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick();
    h?.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8, h?: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) r.flush(table[path(r.request)] as object);
    await tick();
    h?.detectChanges();
  }
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await tick();
    h.detectChanges();
  }
}

function set(c: Element | null, value: string): void {
  if (!c) throw new Error('no control');
  (c as HTMLInputElement).value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

function submit(root: ParentNode, key: string): void {
  const f = root.querySelector(`form[data-ww-form="${key}"]`) as HTMLFormElement | null;
  if (!f) throw new Error(`no form ${key}`);
  f.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
}

function button(root: ParentNode, name: RegExp): HTMLButtonElement {
  const b = [...root.querySelectorAll('button')].find((x) => name.test(x.getAttribute('aria-label') || text(x))) as HTMLButtonElement | undefined;
  if (!b) throw new Error(`no button ${name}`);
  return b;
}

const refused = (status: number, body: Record<string, unknown>) => ({ status, statusText: 'Error', body: { type: 'urn:x', title: 'Request refused', status, ...body } });

@Component({ template: '' })
class Blank {}

const USERS = { items: [{ id: 'u2', fullName: 'Sam Ortiz' }] };
const TEMPLATES = { items: [{ id: 'pt1', name: 'Confined space entry', active: true }, { id: 'pt2', name: 'Hot work', active: true }] };
const BASE: Record<string, unknown> = { '/api/v1/users': USERS, '/api/v1/checklists/permit-templates': TEMPLATES };

async function open(url: string, permissions: string[], table: Record<string, unknown> = {}) {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'permits', children: permitRoutes }, { path: '**', component: Blank }])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  TestBed.inject(Session).siteId.set('s1');
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, { ...BASE, ...table });
  await nav;
  await settle(h);
  await pump(http, { ...BASE, ...table }, 4, h);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

const FIELDS = [
  { key: 'atmos', label: 'Atmosphere test', type: 'text', required: true },
  { key: 'note', label: 'Note', type: 'text', required: false },
];
const DETAIL = (over: Record<string, unknown> = {}) => ({
  id: 'p1', status: 'pending', current: false, permitTemplateId: 'pt1', name: 'Confined space entry', permitTemplateVersionId: 'v2', versionNo: 2, maxDurationMinutes: 480,
  minWaitMinutes: null, earlyClose: null, fieldsSchema: FIELDS, signerSlots: [{ slotNo: 1, meaning: 'Entry authorized', signerRole: null, required: true }],
  slots: [{ slotNo: 1, meaning: 'Entry authorized', signerRole: null, required: true, signedByUserId: null, signedByName: null, signedAt: null, signatureId: null }],
  fieldValues: { atmos: 'O2 20.9', note: 'North hatch' }, permitNumber: 'CSE-0041', issuedAt: null, expiresAt: null, expiredAt: null, cancelledAt: null, cancelReason: null,
  workOrderId: null, subjectKind: 'asset', subjectId: 'a1', siteId: 's1', hardStop: true, enteredBy: 'u-me', links: [], rowVersion: 4, requestedDurationMinutes: 240,
  entries: [], children: [], ...over,
});

const MEANINGS = [{ id: 'm1', code: 'entry_authorized', label: 'Entry authorized' }];
/** The live server's generic answer (no subject): the organization has not switched Part 11 on for work orders; personal device. */
const GENERIC = { level: 'simple', deviceClass: 'personal', requires: [], credentialOrPin: false, pinAvailable: false, meanings: MEANINGS, subjectMeaning: null };
/** A permit slot (PermitSignaturePort, fork K667): Part 11 style, the password and the second factor at every slot, never a PIN. */
const PERMIT_SLOT = { level: 'part11', deviceClass: 'personal', requires: ['credential', 'second_factor'], credentialOrPin: false, pinAvailable: false, meanings: MEANINGS,
  subjectMeaning: 'Entry authorized' };

/**
 * Answers every GET /signature-policy the way the server does: the Part 11 answer only when the request names the permit as its subject
 * (subjectType work_order_permit, subjectId p1; a slotNo may ride along), the generic answer otherwise. Returns the parameters seen.
 */
async function answerPolicies(http: HttpTestingController, h: { detectChanges(): void }, rounds = 12): Promise<string[]> {
  const seen: string[] = [];
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) === '/api/v1/signature-policy')) {
      const p = r.request.params;
      seen.push(p.keys().map((k) => `${k}=${p.get(k)}`).join('&') || '(no parameters)');
      const permitSubject = p.get('subjectType') === 'work_order_permit' && p.get('subjectId') === 'p1';
      r.flush(permitSubject ? PERMIT_SLOT : GENERIC);
    }
    await tick();
    h.detectChanges();
  }
  return seen;
}

// ------------------------------------------------------------------------------------------------ D-R2-1 scr-prm-detail Sign slot N

describe('Run 12 R2e scr-prm-detail: a permit slot signs with the password and the code (D-R2-1)', () => {
  it('R2E_D1_GivenAPermitSlot_WhenSignIsOpened_ThenTheDialogAsksPasswordAndSixDigitCodeAndPostsBoth', async () => {
    const { el, h, http } = await open('/permits/p1', ['work_orders.view', 'work_orders.execute', 'work_orders.sign'], { '/api/v1/permits/p1': DETAIL() });
    button(el, /^Sign slot 1: Entry authorized$/).click();
    await settle(h);
    const seen = await answerPolicies(http, h);
    await settle(h);
    const dlg = el.querySelector('form[data-ww-form="sig-dialog"]');
    expect(dlg, 'the signature dialog is open').toBeTruthy();
    // never the generic "Tap Sign to sign as yourself." with no inputs
    expect(text(dlg), `policy requests seen: [${seen.join(' | ')}]`).not.toContain('Tap Sign to sign as yourself.');
    const pw = el.querySelector('#sig-pw') as HTMLInputElement | null;
    const code = el.querySelector('#sig-code') as HTMLInputElement | null;
    expect(pw, `the password is asked for the permit slot; policy requests seen: [${seen.join(' | ')}]`).toBeTruthy();
    expect(code, `the authenticator code is asked for the permit slot; policy requests seen: [${seen.join(' | ')}]`).toBeTruthy();
    expect(pw!.type).toBe('password');
    expect(code!.getAttribute('maxlength')).toBe('6');
    expect(el.querySelector('#sig-secret'), 'not the shared-device "password or PIN" field').toBeNull();

    // a 5-digit code is refused before anything is sent
    set(pw, 'correct horse');
    set(code, '12345');
    submit(el, 'sig-dialog');
    await settle(h);
    expect(http.match((r) => r.method === 'POST' && path(r) === '/api/v1/permits/p1/slots/1/sign').length).toBe(0);
    expect(text(el.querySelector('#sig-code-e'))).toBe('Enter the 6-digit code.');

    set(el.querySelector('#sig-pw'), 'correct horse');
    set(el.querySelector('#sig-code'), '123456');
    submit(el, 'sig-dialog');
    const post = await request(http, '/api/v1/permits/p1/slots/1/sign', 'POST', h);
    expect(post.request.body).toEqual({ password: 'correct horse', secondFactorCode: '123456', rowVersion: 4 });
    expect(post.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    post.flush(DETAIL({ status: 'current', current: true, rowVersion: 5,
      slots: [{ slotNo: 1, meaning: 'Entry authorized', required: true, signedByUserId: 'u-me', signedByName: 'Dana Whitfield', signedAt: '2026-11-17T13:00:00Z', signatureId: 'g1' }] }));
    await pump(http, { '/api/v1/permits/p1': DETAIL({ status: 'current', current: true, rowVersion: 5,
      slots: [{ slotNo: 1, meaning: 'Entry authorized', required: true, signedByUserId: 'u-me', signedByName: 'Dana Whitfield', signedAt: '2026-11-17T13:00:00Z', signatureId: 'g1' }] }) }, 6, h);
    await settle(h);
    expect(text(el)).toContain('Slot 1 signed.');
    expect(text(el)).not.toContain('Enter your password and the 6-digit code from your authenticator app.');
  });

  it('R2E_D1_GivenAPermitSlot_WhenSignIsOpenedTwice_ThenEachOpeningAsksBothFactorsAndNothingIsKept', async () => {
    const { el, h, http } = await open('/permits/p1', ['work_orders.view', 'work_orders.execute', 'work_orders.sign'], { '/api/v1/permits/p1': DETAIL() });
    button(el, /^Sign slot 1: Entry authorized$/).click();
    await settle(h);
    const seen = await answerPolicies(http, h);
    expect(el.querySelector('#sig-pw'), `the password is asked on the first opening; policy requests seen: [${seen.join(' | ')}]`).toBeTruthy();
    set(el.querySelector('#sig-pw'), 'correct horse');
    set(el.querySelector('#sig-code'), '123456');
    button(el.querySelector('form[data-ww-form="sig-dialog"]')!, /^Cancel$/).click();
    await settle(h);
    expect(el.querySelector('form[data-ww-form="sig-dialog"]')).toBeNull();
    button(el, /^Sign slot 1: Entry authorized$/).click();
    await settle(h);
    await answerPolicies(http, h);
    expect(el.querySelector('#sig-pw'), 'the password asked again').toBeTruthy();
    expect(el.querySelector('#sig-code'), 'the code asked again').toBeTruthy();
    expect((el.querySelector('#sig-pw') as HTMLInputElement).value, 'the password is never kept').toBe('');
    expect((el.querySelector('#sig-code') as HTMLInputElement).value, 'the code is never kept').toBe('');
  });
});

// ------------------------------------------------------------------------------------------------ D-R2-3 the cancel dialog's signature

/**
 * D-R2-3 (found in R2e): a version with cancel_requires_signature is cancelled through PermitSignaturePort.VerifyFactorsAsync, the same Part 11
 * ceremony as a slot (integration R2eFixTests.D_R2_3_*: the password only is 403 signature_factor_required, in a fresh session and after a
 * two-factor slot signing; the password and the code cancel). permit-cancel.ts marks the code optional and sends null when it is empty.
 */
async function mountCancel(permissions: string[], inputs: Record<string, unknown>) {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
  signInAs(permissions);
  const http = TestBed.inject(HttpTestingController);
  const f = TestBed.createComponent(PermitCancelDialog);
  for (const [k, v] of Object.entries(inputs)) f.componentRef.setInput(k, v);
  f.detectChanges();
  return { el: f.nativeElement as HTMLElement, http, h: { detectChanges: () => f.detectChanges() }, f };
}

const PREVIEW_PLAIN = { permitId: 'p1', status: 'current', children: [], atCancelFields: [],
  minimumWait: { outcome: 'none', earliestCloseAt: null, earliestCloseLocal: null, anchorField: null }, overrideNeeded: false };

describe('Run 12 R2e permit cancel dialog: a cancel signature asks the password and the code (D-R2-3)', () => {
  it('R2E_D3_GivenAVersionThatCancelsWithASignature_WhenCancelled_ThenPasswordAndSixDigitCodeAreRequiredAndBothPosted', async () => {
    const { el, http, h, f } = await mountCancel(['work_orders.view', 'work_orders.execute'], { permitId: 'p1', number: 'CSE-0041', versionId: 'v2' });
    let done = 0;
    f.componentInstance.cancelled.subscribe(() => done++);
    (await request(http, '/api/v1/permits/p1/cancel-preview', 'GET', h)).flush(PREVIEW_PLAIN);
    (await request(http, '/api/v1/checklists/permit-template-versions/v2', 'GET', h)).flush({ id: 'v2', versionNo: 2, state: 'published', cancelRequiresSignature: true });
    await settle(h);
    const pw = el.querySelector('#pc-pw') as HTMLInputElement | null;
    const code = el.querySelector('#pc-code') as HTMLInputElement | null;
    expect(pw, 'the password is asked').toBeTruthy();
    expect(code, 'the authenticator code is asked').toBeTruthy();
    expect(text(el.querySelector('label[for="pc-code"] .ww-req')), 'the code carries the same required marker as the password, not "optional"')
      .toBe(text(el.querySelector('label[for="pc-pw"] .ww-req')));

    // the password without a code is refused before anything is sent (the server refuses it 403 signature_factor_required)
    set(el.querySelector('#pc-reason'), 'Entry finished');
    set(pw, 'correct horse');
    submit(el, 'prm-cancel');
    await settle(h);
    expect(http.match((r) => r.method === 'POST').length, 'nothing sent without the code').toBe(0);
    expect(text(el.querySelector('#pc-code-e'))).toBe('Enter the 6-digit code.');
    expect(el.querySelector('#pc-code')!.getAttribute('aria-invalid')).toBe('true');

    set(el.querySelector('#pc-pw'), 'correct horse');
    set(el.querySelector('#pc-code'), '123456');
    submit(el, 'prm-cancel');
    const post = await request(http, '/api/v1/permits/p1/cancel', 'POST', h);
    expect(post.request.body).toEqual(expect.objectContaining({ reason: 'Entry finished', password: 'correct horse', secondFactorCode: '123456' }));
    expect(post.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    post.flush({ id: 'p1', status: 'cancelled' });
    await settle(h);
    expect(done).toBe(1);
  });
});

// ------------------------------------------------------------------------------------------------ D-R2-2 scr-prm-new mode refusal wording

describe('Run 12 R2e scr-prm-new: the mode refusal names no API field (D-R2-2)', () => {
  const TEMPLATE = { id: 'pt1', name: 'Hot work permit, internal', versions: [
    { id: 'v2', versionNo: 2, state: 'published', fieldsSchema: FIELDS, maxDurationMinutes: 480, durationRequired: false },
  ] };

  it('R2E_D2_GivenTheAssetFlagPicksTheOtherPermit_WhenRefused_ThenTheMessageShownHasNoApiFieldName', async () => {
    const o = await open('/permits/new', ['work_orders.view', 'work_orders.execute'], { '/api/v1/checklists/permit-templates/pt1': TEMPLATE });
    set(o.el.querySelector('#pn-template'), 'pt1');
    await pump(o.http, { '/api/v1/checklists/permit-templates/pt1': TEMPLATE }, 4, o.h);
    await settle(o.h);
    (o.h.routeDebugElement!.componentInstance as PermitNewPage).asset.set({ id: 'a1', label: 'Reactor feed pump P-101' });
    o.h.detectChanges();
    submit(o.el, 'prm-new');
    const post = await request(o.http, '/api/v1/permits', 'POST', o.h);
    // the server sentence as the R2 build sends it (the screen must not show an API field name whatever the server text is)
    const r = refused(422, { detail: 'The asset\'s flag decides which of these permits applies; create the permit from its group (templateGroup) or choose the other one.',
      code: 'permit_mode_selected_by_asset', field: 'permitTemplateVersionId', templateGroup: 'hot_work', flagSet: true });
    post.flush(r.body, { status: r.status, statusText: r.statusText });
    await settle(o.h);
    const shown = text(o.el.querySelector('#pn-template-e'));
    expect(shown).toContain('The asset\'s flag decides which of these permits applies');
    expect(shown).not.toContain('templateGroup');
    expect(shown, `no camelCase identifier in "${shown}"`).not.toMatch(CAMEL);
    for (const a of [...o.el.querySelectorAll('[role="alert"], .ww-error')]) {
      expect(text(a), 'no API field name in any message shown').not.toMatch(CAMEL);
    }
    // the group the server named is still offered (the data, not the field name)
    expect(button(o.el, /^Create it from group hot_work$/)).toBeTruthy();
  });
});
