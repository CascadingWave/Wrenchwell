import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { AppDialog, LeaveChoice } from '../../shell/app-dialog';
import { DirtyTracker } from '../../shell/dirty';
import { CustodyCheckOutPage } from './custody-checkout';

/**
 * Run 2 Round E, scr-ast-custody-checkout (SCR-AST-020; AST-30 / INV-29). Mockup design/ui-spec/scr-ast-custody-checkout.html,
 * form data-ww-form="ast-custody-checkout". Route /assets/custody/check-out?code=<short code> (the label scan landing) or ?asset=<id>.
 * Contract: GET /api/v1/custody/lookup?code= answers { asset, portable, available, reason, openRecord, defaultDueBackAt, ... };
 * GET /api/v1/custody/conditions the active condition values; POST /api/v1/custody/check-out { assetId, holderUserId?, dueBackAt?,
 * conditionOut?, conditionOutNote? } answers 201 with the record.
 * Acceptance (spec 8): the scan opens the form with asset, holder = me, default due-back and condition Good filled; one tap on
 * Check out completes it. Already out / not portable / out of service are refused with the reason. Cancel on a dirty form clears
 * the unsaved key (no "Leave this page?").
 * Red until custody-checkout.ts exports CustodyCheckOutPage (red by compile).
 */

@Component({ template: '<p>landed</p>' })
class Landed {}

// ---------------------------------------------------------------------------------------------- helpers (shared text)
const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };

/** Baseline Technician plus the custody grants of spec 4.7 (view, create for self). */
const TECHNICIAN = ['locations.view', 'assets.view', 'assets.create', 'documents.view', 'meters.view', 'meters.create', 'labels.view', 'transfers.view', 'sites.view',
  'custody.view', 'custody.create'];
/** Baseline Supervisor with custody (spec 4.7: view, create, edit, administer) and assets.edit. */
const SUPERVISOR = ['locations.view', 'assets.view', 'assets.edit', 'transfers.view', 'sites.view', 'custody.view', 'custody.create', 'custody.edit', 'custody.administer'];

function signInAs(permissions: string[], user = { id: 'u-me', name: 'Tess Technician', email: 'tess.technician@acme.test' }): void {
  TestBed.inject(Session).me.set({
    user, organization: ORG, permissions, sites: [],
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

/** Pending requests to a URL (any method) without waiting. */
function pending(http: HttpTestingController, url: string, method?: string): TestRequest[] {
  return http.match((r) => r.url === url && (!method || r.method === method));
}

async function settle(h: { detectChanges(): void }, rounds = 6): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

/** The control a visible label names (label[for] or a control inside the label), matched on the label's text. */
function field<T extends HTMLElement = HTMLInputElement>(root: HTMLElement, label: RegExp): T | null {
  for (const l of Array.from(root.querySelectorAll('label'))) {
    if (!label.test((l.textContent ?? '').replace(/\s+/g, ' ').trim())) continue;
    const id = l.getAttribute('for');
    const control = id ? root.querySelector(`[id="${id}"]`) : l.querySelector('input, select, textarea');
    if (control) return control as T;
  }
  return null;
}

/** The visible value of a control: an input's value or a select's chosen option text. */
function shown(control: HTMLElement | null): string {
  if (!control) return '';
  if (control instanceof HTMLSelectElement) return (control.selectedOptions[0]?.textContent ?? '').trim();
  return ((control as HTMLInputElement).value ?? '').trim();
}

function typeInto(control: HTMLElement | null, value: string): void {
  if (!control) throw new Error('no control to type into');
  (control as HTMLInputElement).value = value;
  control.dispatchEvent(new Event('input', { bubbles: true }));
  control.dispatchEvent(new Event('change', { bubbles: true }));
}

/** Chooses the option whose text matches (a select), dispatching change. */
function chooseOption(control: HTMLElement | null, text: RegExp): void {
  if (!(control instanceof HTMLSelectElement)) throw new Error('not a select');
  const option = Array.from(control.options).find((o) => text.test((o.textContent ?? '').trim()));
  if (!option) throw new Error(`no option ${text} in ${Array.from(control.options).map((o) => o.textContent).join(' | ')}`);
  control.value = option.value;
  control.dispatchEvent(new Event('change', { bubbles: true }));
}

function button(root: HTMLElement, name: RegExp): HTMLButtonElement | null {
  return (Array.from(root.querySelectorAll('button')).find((b) => name.test((b.textContent ?? '').replace(/\s+/g, ' ').trim())) as HTMLButtonElement | undefined) ?? null;
}

function link(root: HTMLElement, name: RegExp): HTMLAnchorElement | null {
  return (Array.from(root.querySelectorAll('a')).find((a) => name.test((a.textContent ?? '').replace(/\s+/g, ' ').trim())) as HTMLAnchorElement | undefined) ?? null;
}

function text(root: HTMLElement | null): string {
  return (root?.textContent ?? '').replace(/\s+/g, ' ');
}

/** The asset detail's / check-in form's "take out of service" control: a checkbox (spec "Also take this item out of service") or the mockup's select. */
function outOfServiceControl(root: HTMLElement): HTMLInputElement | HTMLSelectElement | null {
  return field<HTMLInputElement | HTMLSelectElement>(root, /take (this item|the asset) out of service/i);
}

/** Turns the out-of-service option on, whichever control the screen uses. */
function turnOnOutOfService(control: HTMLInputElement | HTMLSelectElement): void {
  if (control instanceof HTMLSelectElement) chooseOption(control, /^Yes/);
  else if (!control.checked) control.click();
}

/** A record view (contract of GET /custody/{id}); open, held by Tess, checked out by Sam. */
function record(over: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    id: 'r1', assetId: 'a1', assetShortCode: 'AST-000231', assetTag: 'AST-000231', assetName: 'Torque wrench 3/4 in', className: 'Hand tools', siteId: 's1', siteName: 'North Plant',
    siteTimeZone: 'America/Chicago', holderUserId: 'u-me', holderName: 'Tess Technician', checkedOutBy: 'u-sam', checkedOutByName: 'Sam Supervisor',
    checkedOutAt: '2026-10-30T14:00:00Z', dueBackAt: '2026-11-06T22:00:00Z', conditionOut: 'good', conditionOutNote: null, status: 'out', overdue: false, overdueFlaggedAt: null,
    daysOverdue: null, checkedInAt: null, checkedInBy: null, checkedInByName: null, conditionIn: null, conditionInNote: null, returnReason: null, outOfServiceSet: null,
    mine: true, canCheckIn: true, canChangeDue: true, rowVersion: 3, ...over,
  };
}

/** GET /custody/conditions (active values of custody_condition). */
const CONDITIONS = [
  { id: 'v-good', code: 'good', label: 'Good' }, { id: 'v-fair', code: 'fair', label: 'Fair' },
  { id: 'v-worn', code: 'worn', label: 'Worn' }, { id: 'v-damaged', code: 'damaged', label: 'Damaged' },
];

/** The tracker follows forms of the signed-in shells only (.ww-app main): mounts the harness root there. Returns the wrapper to remove. */
function mountInApp(host: HTMLElement): HTMLElement {
  const app = document.createElement('div');
  app.className = 'ww-app';
  const main = document.createElement('main');
  app.appendChild(main);
  document.body.appendChild(app);
  main.appendChild(host);
  return app;
}

const LOOKUP = {
  asset: { id: 'a1', shortCode: 'AST-000231', tag: 'AST-000231', name: 'Torque wrench 3/4 in', className: 'Hand tools', siteId: 's1', siteName: 'North Plant',
    siteTimeZone: 'America/Chicago', locationName: 'Tool crib', status: 'in_service' },
  portable: true, available: true, reason: null, openRecord: null,
  defaultDueBackAt: '2026-11-03T15:00:00Z', maxDueBackAt: '2027-01-31T15:00:00Z', canCheckOutForOthers: false,
};

describe('scr-ast-custody-checkout: scan landing and check-out (AST-30, INV-29)', () => {
  let app: HTMLElement | undefined;
  let confirmLeave: ReturnType<typeof vi.fn>;

  afterEach(() => app?.remove());

  async function open(url: string, lookup: Record<string, unknown>, permissions = TECHNICIAN): Promise<{ el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController; lookupReq: TestRequest }> {
    confirmLeave = vi.fn(async (): Promise<LeaveChoice> => 'keep');
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(),
        provideRouter([{ path: 'assets/custody/check-out', component: CustodyCheckOutPage }, { path: 'assets/custody', component: Landed }, { path: 'assets/:id', component: Landed }]),
        { provide: AppDialog, useValue: { confirmLeave } }],
    });
    const http = TestBed.inject(HttpTestingController);
    signInAs(permissions);
    const h = await RouterTestingHarness.create();
    app = mountInApp(h.fixture.nativeElement);
    const nav = h.navigateByUrl(url);
    const lookupReq = await request(http, '/api/v1/custody/lookup');
    lookupReq.flush(lookup);
    await nav;
    for (let i = 0; i < 10; i++) {
      await settle(h, 1);
      for (const c of pending(http, '/api/v1/custody/conditions')) c.flush(CONDITIONS);
    }
    return { el: h.routeNativeElement as HTMLElement, h, http, lookupReq };
  }

  it('Custody_ScanLanding_GivenPortableAssetCode_WhenOpened_ThenDefaultsFilledAndOneTapChecksOut', async () => {
    const { el, h, http, lookupReq } = await open('/assets/custody/check-out?code=AST-000231', LOOKUP);
    expect(lookupReq.request.params.get('code')).toBe('AST-000231');
    expect(el.querySelector('h1')?.textContent).toContain('Check out an asset');
    const form = el.querySelector('form[data-ww-form="ast-custody-checkout"]') as HTMLFormElement;
    expect(form).not.toBeNull();
    expect(text(form)).toContain('AST-000231');
    expect(text(form)).toContain('Torque wrench 3/4 in');
    expect(shown(field(form, /^Holder/))).toContain('Tess Technician'); // defaults to me
    expect(shown(field(form, /^Due back/))).toMatch(/^2026-11-03/); // defaultDueBackAt in site time (09:00 America/Chicago)
    expect(shown(field(form, /^Condition now/))).toBe('Good');

    button(form, /^Check out$/)!.click(); // the one tap after the scan
    await settle(h);
    const posts = pending(http, '/api/v1/custody/check-out', 'POST');
    expect(posts.length).toBe(1);
    const body = posts[0].request.body as Record<string, unknown>;
    expect(body['assetId']).toBe('a1');
    expect(body['conditionOut']).toBe('good');
    expect([null, undefined, 'u-me']).toContain(body['holderUserId']);
    const sent = Date.parse(String(body['dueBackAt'] ?? ''));
    expect(Number.isNaN(sent)).toBe(false);
    expect(Math.abs(sent - Date.parse(LOOKUP.defaultDueBackAt))).toBeLessThan(24 * 3600_000); // the default due-back (same site day)
    posts[0].flush(record({ id: 'r7', status: 'out', holderUserId: 'u-me', checkedOutBy: 'u-me', checkedOutByName: 'Tess Technician', dueBackAt: '2026-11-03T15:00:00Z' }), { status: 201, statusText: 'Created' });
    await settle(h);
    expect(pending(http, '/api/v1/custody/check-out', 'POST').length).toBe(0); // no second submit
  });

  it('INV29_AC3_GivenCheckOutScreen_WhenOpened_ThenConsumablePartsHintNearAssetAndOnlyAnAssetIsTaken', async () => {
    const { el } = await open('/assets/custody/check-out?code=AST-000231', LOOKUP);
    const form = el.querySelector('form[data-ww-form="ast-custody-checkout"]') as HTMLFormElement;
    const asset = field<HTMLElement>(form, /^Asset/);
    expect(asset).not.toBeNull();
    // the hint is stated exactly, in the Asset field (its description or the field container)
    const hint = 'Consumable parts are issued from stock, not checked out.';
    const described = (asset!.getAttribute('aria-describedby') ?? '').split(' ').filter(Boolean)
      .map((id) => text(el.querySelector(`[id="${id}"]`) as HTMLElement).trim());
    const container = text((asset!.closest('.ww-field') ?? asset!.parentElement) as HTMLElement);
    expect(described.includes(hint) || container.includes(hint)).toBe(true);
    expect(text(el).split(hint).length - 1).toBe(1); // stated once
    // no part can be chosen: the form has no part control and the request carries an asset only
    expect(field(form, /part/i)).toBeNull();
    expect(form.querySelector('[name*="part" i], [id*="part" i]')).toBeNull();
  });

  it('Custody_CheckOut_GivenTechnicianWithoutCustodyEdit_WhenOpened_ThenHolderIsFixedToMe', async () => {
    const { el } = await open('/assets/custody/check-out?code=AST-000231', LOOKUP);
    const holder = field<HTMLSelectElement | HTMLInputElement>(el, /^Holder/)!;
    expect(holder).not.toBeNull();
    const choosable = holder instanceof HTMLSelectElement ? !holder.disabled && holder.options.length > 1 : !(holder as HTMLInputElement).disabled && !(holder as HTMLInputElement).readOnly;
    expect(choosable).toBe(false); // TEC: self only (spec 4.7)
  });

  it('Custody_CheckOut_GivenAssetAlreadyOut_WhenOpened_ThenRefusedNamingHolderAndNoCheckOut', async () => {
    const out = { ...LOOKUP, available: false, reason: 'custody_already_out',
      openRecord: record({ id: 'r9', holderUserId: 'u-sam', holderName: 'Sam Supervisor', checkedOutAt: '2026-10-30T14:00:00Z' }) };
    const { el, h, http } = await open('/assets/custody/check-out?code=AST-000231', out);
    const alert = Array.from(el.querySelectorAll('[role="alert"]')).map((a) => text(a as HTMLElement)).join(' ');
    expect(alert).toContain('This asset is already checked out');
    expect(alert).toContain('Sam Supervisor');
    expect(alert).toContain('2026-10-30');
    const go = button(el, /^Check out$/);
    if (go) {
      expect(go.disabled).toBe(true);
      go.click();
      await settle(h);
    }
    expect(pending(http, '/api/v1/custody/check-out', 'POST').length).toBe(0);
  });

  it('Custody_CheckOut_GivenNotPortableClass_WhenOpened_ThenCannotBeCheckedOutBanner', async () => {
    const { el, http } = await open('/assets/custody/check-out?asset=a1', { ...LOOKUP, portable: false, available: false, reason: 'custody_not_portable' });
    expect(text(el)).toContain('This asset cannot be checked out');
    expect(text(el)).toContain('not marked portable');
    expect(button(el, /^Check out$/)?.disabled ?? true).toBe(true);
    expect(pending(http, '/api/v1/custody/check-out', 'POST').length).toBe(0);
  });

  it('Custody_CheckOut_GivenOutOfServiceAsset_WhenOpened_ThenOutOfServiceBanner', async () => {
    const { el } = await open('/assets/custody/check-out?asset=a1', { ...LOOKUP, available: false, reason: 'custody_asset_unavailable', asset: { ...LOOKUP.asset, status: 'out_of_service' } });
    expect(text(el)).toContain('This asset is out of service');
    expect(button(el, /^Check out$/)?.disabled ?? true).toBe(true);
  });

  it('Custody_CheckOut_GivenServerRefusesDueInPast_WhenSubmitted_ThenFieldErrorShownAndFormKept', async () => {
    const { el, h, http } = await open('/assets/custody/check-out?code=AST-000231', LOOKUP);
    button(el, /^Check out$/)!.click();
    await settle(h);
    const post = await request(http, '/api/v1/custody/check-out', 'POST');
    post.flush({ title: 'Validation failed', status: 422, code: 'custody_due_in_past', errors: { dueBackAt: ['Due back must be today (2026-11-02) or later.'] } },
      { status: 422, statusText: 'Unprocessable Entity' });
    await settle(h);
    expect(text(el)).toContain('Due back must be today (2026-11-02) or later.');
    expect(el.querySelector('form[data-ww-form="ast-custody-checkout"]')).not.toBeNull();
    expect(Array.from(el.querySelectorAll('[aria-invalid="true"]')).length).toBeGreaterThan(0);
  });

  it('Custody_CheckOut_GivenRaceLostAtServer_WhenSubmitted_ThenAlreadyCheckedOutConflictShown', async () => {
    const { el, h, http } = await open('/assets/custody/check-out?code=AST-000231', LOOKUP);
    button(el, /^Check out$/)!.click();
    await settle(h);
    (await request(http, '/api/v1/custody/check-out', 'POST')).flush(
      { title: 'Conflict', status: 409, code: 'custody_already_out', detail: 'Sam Supervisor has had AST-000231 since 2026-10-30.' }, { status: 409, statusText: 'Conflict' });
    await settle(h);
    expect(text(el)).toContain('This asset is already checked out');
  });

  it('Custody_CheckOut_GivenDirtyForm_WhenCancelPressed_ThenUnsavedKeyClearedWithoutLeavePrompt', async () => {
    const { el, h } = await open('/assets/custody/check-out?code=AST-000231', LOOKUP);
    const tracker = TestBed.inject(DirtyTracker);
    typeInto(field<HTMLTextAreaElement>(el, /^Notes?/), 'Handle is loose');
    await settle(h);
    expect(tracker.dirty()).toBe(true); // control: typing marked the form
    const cancel = (button(el, /^Cancel$/) ?? link(el, /^Cancel$/))!;
    expect(cancel).not.toBeNull();
    cancel.click();
    await settle(h);
    expect(tracker.dirty()).toBe(false);
    expect(confirmLeave).not.toHaveBeenCalled();
  });
});
