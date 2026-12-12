import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Me, Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { StaffShell } from '../../shell/staff-shell';
import { OperatorSession, OperatorShell } from './operator-core';
import { operatorRoutes } from './operator.routes';
import {
  CONFIRM_MISMATCH, FORM_KEYS_R4, OP_TEMPLATES, OPERATOR_TEMPLATES_URL, OPERATOR_TENANTS_URL, SANDBOXES_URL, SANDBOX_RESET_URL, SANDBOX_TAKEN, sandboxList, sandboxResult,
} from '../reports/reports-spec-kit-r4';

/**
 * Run 6 R4b (QA, red first) scr-sbx-operator "Sandboxes" at /operator/sandboxes (a lazy child of the operator console, NOT under reports; mockup
 * scr-sbx-operator.html, data-area operator, data-active "Sandboxes"; PLT-32-AC1..AC5, A8, RS7) and the permanent sandbox banner of the staff
 * shell (PLT-32 rule 3: GET /auth/me carries environment production | sandbox). API (built, OperatorEndpoints.cs, operator realm only):
 * GET /operator/sandboxes?search=&status= -> SandboxListItem[] { id, code, name, parentCode, status, seedState, createdAt, lastResetAt,
 * replacedById }; POST /operator/sandboxes { name, code (3-40 a-z 0-9 -), templateId, parentOrgId?, defaultTimeZone, firstAdminEmail } -> 202
 * SandboxResult { id, code, status, seedState, replacesId, firstAdminAcceptPath (shown once), firstAdminInvitationExpiresAt }; 409
 * sandbox_code_taken; 422 sandbox_template_invalid (a production template), sandbox_parent_invalid, field errors (name, code, templateId,
 * defaultTimeZone, firstAdminEmail); POST /operator/sandboxes/{id}/reset { reason, confirmCode } -> 202 SandboxResult (reset = REPLACE: the old
 * organization is offboarded, the new code is <code>-rN); 409 sandbox_only_operation, sandbox_resetting; 422 confirm_code_mismatch.
 * Built gap (flagged): GET /operator/templates carries no kind, so the template picker cannot hide production templates (the server refuses).
 * Binding UI decisions: create from a template; reset = replace, with a typed-code confirmation; the banner text ("What a sandbox is": no real
 * tenant data copied in, notifications suppressed, exports marked SANDBOX, keys do not cross); form data-ww-form "sbx-create-form" (Cancel
 * clears); "Sandboxes" in the operator menu.
 * QA assumptions (flagged): "Create sandbox"; labels "Name", "Short code", "Provisioning template" (or "Template"), "Default time zone",
 * "First administrator email"; row action "Reset" opening a dialog with "Reason" and "Type the sandbox short code" (confirm "Reset sandbox");
 * the staff banner is an element with role="status" or role="note" (or class ww-env-banner) whose text names "sandbox", with no close button.
 */

const ME_OP = { id: 'op1', name: 'Olga Operator', email: 'olga@example.test', role: 'console_administrator', session: { idleExpiresAt: null, absoluteExpiresAt: null } };
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const seen: TestRequest[] = [];
const path = (r: { url: string }) => r.url.split('?')[0];

type Opened = { el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController; table: Record<string, unknown> };

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 6): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) { seen.push(r); r.flush(table[path(r.request)] as object); }
    await tick();
  }
}

async function settle(o: Opened): Promise<void> {
  for (let i = 0; i < 6; i++) { await tick(); o.h.detectChanges(); }
  await pump(o.http, o.table, 4);
  for (let i = 0; i < 4; i++) { await tick(); o.h.detectChanges(); }
  o.el = o.h.routeNativeElement as HTMLElement;
}

/** The operator console's children mounted under 'operator' without its shell and guard (the console session is set directly). */
async function openOp(url: string, table: Record<string, unknown>): Promise<Opened> {
  const consoleRoute = operatorRoutes.find((r) => r.path === 'operator')!;
  const routes: Routes = [{ path: 'operator', children: consoleRoute.children ?? [] }];
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter(routes)] });
  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(OperatorSession).me.set(ME_OP as never);
  const h = await RouterTestingHarness.create();
  for (const old of [...document.querySelectorAll('[data-sbx-kit]')]) old.remove();
  const app = document.createElement('div');
  app.className = 'ww-app';
  app.setAttribute('data-sbx-kit', '');
  const main = document.createElement('main');
  app.appendChild(main);
  document.body.appendChild(app);
  main.appendChild(h.fixture.nativeElement);
  const nav = h.navigateByUrl(url);
  await pump(http, table);
  await nav;
  const o = { el: h.routeNativeElement as HTMLElement, h, http, table };
  await settle(o);
  return o;
}

async function request(o: Opened, url: string, method = 'POST'): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const f = o.http.match((r) => path(r) === url && r.method === method);
    if (f.length) return f[f.length - 1];
    await tick(i < 20 ? 0 : 25);
    o.h.detectChanges();
  }
  throw new Error(`no ${method} ${url}`);
}

const nameOf = (b: Element) => b.getAttribute('aria-label') || text(b);
const buttons = (root: ParentNode, n: RegExp) => [...root.querySelectorAll('button, a')].filter((b) => n.test(nameOf(b))) as HTMLElement[];
const form = (key: string) => document.querySelector(`form[data-ww-form="${key}"]`) as HTMLFormElement | null;
function field(root: ParentNode, label: RegExp): HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement | null {
  for (const l of [...root.querySelectorAll('label')]) {
    if (!label.test(text(l))) continue;
    const id = l.getAttribute('for');
    const c = id ? document.getElementById(id) : l.querySelector('input, select, textarea');
    if (c) return c as HTMLInputElement;
  }
  return null;
}
function fill(root: ParentNode, label: RegExp, value: string): void {
  const c = field(root, label);
  if (!c) throw new Error(`no field ${label}`);
  if (c.tagName === 'SELECT') {
    const s = c as HTMLSelectElement;
    s.value = ([...s.options].find((x) => x.value === value || text(x).startsWith(value)) ?? s.options[0]).value;
  } else c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}
const errorAt = (c: Element | null) => {
  if (!c) return '';
  const ids = (c.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean);
  return `${ids.map((id) => text(document.getElementById(id))).join(' ')} ${text(c.closest('.ww-field')?.querySelector('.ww-error'))}`.trim();
};
const dialog = (o: Opened) => (document.querySelector('[role="dialog"], dialog') as HTMLElement | null) ?? o.el;
const visible = (o: Opened) => `${text(o.el)} ${text(document.querySelector('[role="dialog"], dialog'))}`;
const URL = '/operator/sandboxes';
const table = () => ({ [SANDBOXES_URL]: sandboxList(), [OPERATOR_TEMPLATES_URL]: OP_TEMPLATES, [OPERATOR_TENANTS_URL]: [] });

async function createForm(o: Opened): Promise<HTMLFormElement> {
  buttons(o.el, /^Create sandbox$/)[0].click();
  await settle(o);
  const f = form(FORM_KEYS_R4.sandbox);
  if (!f) throw new Error('no form sbx-create-form');
  return f;
}

function fillValid(f: HTMLFormElement): void {
  fill(f, /^Name/, 'Training sandbox B');
  fill(f, /^Short code/, 'training-b');
  fill(f, /^(Provisioning )?template/i, 'Standard plant sandbox');
  fill(f, /^Default time zone/, 'America/Chicago');
  fill(f, /^First administrator email/, 'trainer@example.test');
}

afterEach(() => { seen.length = 0; });

describe('scr-sbx-operator (PLT-32)', () => {
  it('R6R4_SBX_GivenTheRoutes_WhenRead_ThenSandboxesIsALazyLeaveGuardedConsoleChildTitled', () => {
    const children = operatorRoutes.find((r) => r.path === 'operator')!.children ?? [];
    const r = children.filter((x) => x.path === 'sandboxes');
    expect(r.length).toBe(1);
    expect(typeof r[0].loadComponent).toBe('function');
    expect(r[0].component).toBeUndefined();
    expect(String(r[0].title)).toBe('Sandboxes - Operator console');
    expect((r[0].canDeactivate ?? []).length, 'the console leave guard').toBeGreaterThan(0);
  });

  it('R6R4_SBX_GivenTheOperatorMenu_WhenRead_ThenSandboxesFollowsTheExistingItems', () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
    const shell = TestBed.createComponent(OperatorShell).componentInstance as unknown as { items: { label: string; link: string }[] };
    expect(shell.items.map((i) => [i.label, i.link])).toEqual([
      ['Tenants', '/operator/tenants'], ['Operator accounts', '/operator/accounts'], ['Templates', '/operator/templates'], ['Operations', '/operator/operations'],
      ['Sandboxes', '/operator/sandboxes'],
    ]);
  });

  it('PLT32_AC1_GivenTheList_WhenOpened_ThenH1TheExplanationAndEachSandboxWithStateCountsOnly', async () => {
    const o = await openOp(URL, table());
    expect(text(o.el.querySelector('h1'))).toBe('Sandboxes');
    expect(seen.some((r) => path(r.request) === SANDBOXES_URL)).toBe(true);
    const page = text(o.el);
    expect(page).toMatch(/synthetic/i);
    expect(page).toMatch(/No real tenant data/i);
    expect(page).toMatch(/suppressed/i);
    expect(page).toMatch(/SANDBOX/);
    expect(page).toContain('Training sandbox A');
    expect(page).toContain('training-a');
    expect(page).toMatch(/Resetting|Wait for the reset/i);
  });

  it('PLT32_AC1_GivenAValidSandbox_WhenCreated_ThenPostTheBuiltBodyAndTheAcceptPathShowsOnce', async () => {
    const o = await openOp(URL, table());
    fillValid(await createForm(o));
    buttons(form(FORM_KEYS_R4.sandbox)!, /^Create sandbox$/).pop()!.click();
    const r = await request(o, SANDBOXES_URL);
    const b = r.request.body as Record<string, unknown>;
    expect([b['name'], b['code'], b['templateId'], b['defaultTimeZone'], b['firstAdminEmail']])
      .toEqual(['Training sandbox B', 'training-b', 'tp-sbx', 'America/Chicago', 'trainer@example.test']);
    r.flush(sandboxResult(), { status: 202, statusText: 'Accepted' });
    await settle(o);
    expect(visible(o), 'the sign-in link for the sandbox only, shown once').toContain('/invitation#tok-sbx-1');
    expect(visible(o)).toContain('training-b');
  });

  it('PLT32_AC2_GivenATakenName_WhenTheServerRefuses_ThenItsMessageShowsAndTheFormStays', async () => {
    const o = await openOp(URL, table());
    fillValid(await createForm(o));
    buttons(form(FORM_KEYS_R4.sandbox)!, /^Create sandbox$/).pop()!.click();
    (await request(o, SANDBOXES_URL)).flush({ status: 409, title: 'Conflict', code: 'sandbox_code_taken', detail: SANDBOX_TAKEN, errors: {} }, { status: 409, statusText: 'Conflict' });
    await settle(o);
    expect(form(FORM_KEYS_R4.sandbox)).toBeTruthy();
    expect(visible(o)).toContain(SANDBOX_TAKEN);
  });

  it('PLT32_GivenABadShortCode_WhenTheServerRefusesTheField_ThenTheMessageIsAtShortCode', async () => {
    const o = await openOp(URL, table());
    const f = await createForm(o);
    fillValid(f);
    fill(f, /^Short code/, 'X');
    buttons(form(FORM_KEYS_R4.sandbox)!, /^Create sandbox$/).pop()!.click();
    await settle(o);
    const posted = o.http.match((r) => path(r) === SANDBOXES_URL && r.method === 'POST');
    const msg = 'Use 3 to 40 letters, digits or hyphens, starting and ending with a letter or digit.';
    if (posted.length) {
      posted[0].flush({ status: 400, title: 'Invalid', code: 'validation_failed', errors: { code: [msg] } }, { status: 400, statusText: 'Bad Request' });
      await settle(o);
    }
    expect(errorAt(field(form(FORM_KEYS_R4.sandbox)!, /^Short code/))).not.toBe('');
  });

  it('PLT32_AC4_GivenReset_WhenConfirmedWithTheCode_ThenPostResetWithReasonAndConfirmCodeAndTheReplacementShows', async () => {
    const o = await openOp(URL, table());
    const row = [...o.el.querySelectorAll('tbody tr, li')].find((x) => text(x).includes('Training sandbox A'))!;
    buttons(row, /^Reset$/)[0].click();
    await settle(o);
    const d = dialog(o);
    expect(text(d), 'reset replaces: this cannot be undone').toMatch(/cannot be undone/i);
    fill(d, /^Reason/, 'Training course finished');
    fill(d, /short code|sandbox number/i, 'training-a');
    buttons(document.body, /^Reset sandbox$/).pop()!.click();
    const r = await request(o, SANDBOX_RESET_URL('sb-1'));
    expect(r.request.body).toEqual({ reason: 'Training course finished', confirmCode: 'training-a' });
    r.flush(sandboxResult({ id: 'sb-1b', code: 'training-a-r1', replacesId: 'sb-1' }), { status: 202, statusText: 'Accepted' });
    await settle(o);
    expect(visible(o)).toContain('training-a-r1');
  });

  it('PLT32_AC4_GivenAWrongConfirmationCode_WhenTheServerRefuses_ThenItsMessageShows', async () => {
    const o = await openOp(URL, table());
    const row = [...o.el.querySelectorAll('tbody tr, li')].find((x) => text(x).includes('Training sandbox A'))!;
    buttons(row, /^Reset$/)[0].click();
    await settle(o);
    const d = dialog(o);
    fill(d, /^Reason/, 'Training course finished');
    fill(d, /short code|sandbox number/i, 'training-x');
    buttons(document.body, /^Reset sandbox$/).pop()!.click();
    await settle(o);
    const posted = o.http.match((r) => path(r) === SANDBOX_RESET_URL('sb-1') && r.method === 'POST');
    if (posted.length) {
      posted[0].flush({ status: 422, title: 'Refused', code: 'confirm_code_mismatch', detail: CONFIRM_MISMATCH, errors: {} }, { status: 422, statusText: 'Refused' });
      await settle(o);
      expect(visible(o)).toContain(CONFIRM_MISMATCH);
    } else {
      expect(visible(o), 'refused before sending').toMatch(/short code|does not match/i);
    }
  });

  it('PLT32_GivenADirtyCreateForm_WhenCancelIsPressed_ThenItsKeyIsCleared', async () => {
    const o = await openOp(URL, table());
    const f = await createForm(o);
    fill(f, /^Name/, 'Second thoughts');
    await settle(o);
    const tracker = TestBed.inject(DirtyTracker);
    expect(tracker.isDirty(FORM_KEYS_R4.sandbox)).toBe(true);
    buttons(form(FORM_KEYS_R4.sandbox)!, /^Cancel$/)[0].click();
    await settle(o);
    expect(tracker.isDirty(FORM_KEYS_R4.sandbox)).toBe(false);
  });
});

describe('the sandbox banner of the staff shell (PLT-32 rule 3)', () => {
  const ORG = { id: 'o-sbx', code: 'training-b', name: 'Training sandbox B', defaultTimeZone: 'America/Chicago' };
  const me = (environment: string): Me => ({
    environment, user: { id: 'u1', name: 'Tara Trainer', email: 'trainer@example.test' }, organization: ORG, permissions: [], sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as unknown as Me);

  const banner = (root: HTMLElement) => [...root.querySelectorAll('.ww-env-banner, [role="status"], [role="note"], [role="region"]')].find((b) => /sandbox/i.test(text(b))) as HTMLElement | undefined;

  function shell(environment: string): HTMLElement {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
    TestBed.inject(Session).me.set(me(environment));
    const f = TestBed.createComponent(StaffShell);
    f.detectChanges();
    return f.nativeElement as HTMLElement;
  }

  it('PLT32_AC3_GivenASandboxOrganization_WhenTheShellRenders_ThenAPermanentSandboxBannerWithoutAClose', () => {
    const el = shell('sandbox');
    const b = banner(el);
    expect(b, 'the banner from /auth/me environment').toBeTruthy();
    expect(text(b)).toMatch(/sandbox/i);
    expect(text(b)).toMatch(/synthetic|not production|test/i);
    expect([...b!.querySelectorAll('button')].filter((x) => /close|dismiss|hide/i.test(nameOf(x))), 'cannot be hidden').toEqual([]);
  });

  it('PLT32_AC3_GivenAProductionOrganization_WhenTheShellRenders_ThenNoSandboxBanner', () => {
    expect(banner(shell('production'))).toBeUndefined();
  });
});
