import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';

/**
 * Run 16 R5 FX16-43 (ruling RS-R5-6): the invite screen (scr-idn-user-add, /admin/users/new) shows the advisory e-record training warning that
 * POST /users now answers when the attached role holds a sign verb (InviteUserResult plus warnings: [{ code, typeName, expiresOn }]). Contract
 * for the Developer: inside the success state, a role="status" box data-testid="invite-grant-warnings" with one li per warning carrying
 * data-code and the existing grantWarningText sentence (rr4.grant.codes); absent when warnings is absent or empty; the one-time link
 * (data-testid="invite-link") still shows. The invitation is never blocked. Synthetic data only.
 */

const SITE = { id: 's1', name: 'Plant 1', shortCode: 'P1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const TYPE = 'Electronic records and signature training';
const ROLES = [{ id: 'r1', name: 'Signer', description: null, baseline: false, status: 'active', permissionCount: 4, assignedUsers: 0 }];
const TABLE: Record<string, unknown> = { '/api/v1/roles': ROLES };
const PERMS = ['users.view', 'users.create', 'users.administer', 'roles.view'];
const RESULT = (o: Record<string, unknown> = {}) => ({ userId: 'u9', invitationId: 'i9', acceptPath: '/invitation#o1.tok', expiresAt: '2027-01-21T15:00:00Z', ...o });

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Dana Whitfield', email: 'dana@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions,
    sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));

async function request(http: HttpTestingController, url: string, method = 'GET', h?: { detectChanges(): void }): Promise<TestRequest> {
  for (let i = 0; i < 80; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick();
    h?.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) r.flush(table[path(r.request)] as object);
    await tick();
  }
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await tick();
    h.detectChanges();
  }
}

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

function field(root: ParentNode, label: RegExp): HTMLInputElement | HTMLSelectElement | null {
  for (const l of [...root.querySelectorAll('label')]) {
    if (!label.test(text(l))) continue;
    const id = l.getAttribute('for');
    const c = id ? (root.querySelector(`[id="${id}"]`) ?? l.ownerDocument.getElementById(id)) : l.querySelector('input, select, textarea');
    if (c) return c as HTMLInputElement;
  }
  return null;
}

function set(el: HTMLInputElement | HTMLSelectElement | null, value: string): void {
  if (!el) throw new Error('no field');
  el.value = value;
  el.dispatchEvent(new Event('input', { bubbles: true }));
  el.dispatchEvent(new Event('change', { bubbles: true }));
}

function form(root: ParentNode, key: string): HTMLFormElement {
  const f = root.querySelector(`form[data-ww-form="${key}"]`);
  if (!f) throw new Error(`no form ${key}`);
  return f as HTMLFormElement;
}

const submit = (f: HTMLFormElement) => f.dispatchEvent(new Event('submit', { cancelable: true }));

@Component({ template: '' })
class Blank {}

function routeFor(url: string, list: Routes = appRoutes, prefix: string[] = []): { full: string; route: Route } | undefined {
  const segs = url.split('?')[0].split('/').filter((s) => s !== '');
  for (const r of list) {
    const own = (r.path ?? '').split('/').filter((s) => s !== '');
    const full = [...prefix, ...own];
    const fits = full.length <= segs.length && full.every((p, i) => p.startsWith(':') || p === segs[i]);
    if (!fits) continue;
    if (r.loadChildren && full.length > 0) return { full: full.join('/'), route: r };
    if (r.loadComponent && full.length === segs.length) return { full: full.join('/'), route: r };
    const inner = r.children ? routeFor(url, r.children, full) : undefined;
    if (inner) return inner;
  }
  return undefined;
}

async function open(url: string, permissions: string[], table: Record<string, unknown>) {
  const hit = routeFor(url);
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(hit ? [{ path: hit.full, loadChildren: hit.route.loadChildren, loadComponent: hit.route.loadComponent, canActivate: hit.route.canActivate } as Route] : []),
      { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, table);
  await nav;
  await settle(h);
  await pump(http, table, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

async function invite(answer: object) {
  const { el, h, http } = await open('/admin/users/new', PERMS, TABLE);
  const f = form(el, 'users-send');
  set(f.querySelector<HTMLInputElement>('#email'), 'ivy.invitee@acme.test');
  set(f.querySelector<HTMLInputElement>('#name'), 'Ivy Invitee');
  set(f.querySelector<HTMLSelectElement>('#role'), 'r1');
  await settle(h);
  submit(f);
  (await request(http, '/api/v1/users', 'POST', h)).flush(answer, { status: 201, statusText: 'Created' });
  await pump(http, TABLE, 4);
  await settle(h);
  return el;
}

describe('Run 16 R5 FX16-43 invitation training warning', () => {
  it('FX16_43_AC1_GivenInviteWithSigningRole_ThenWarningShowsBesideTheLink', async () => {
    const el = await invite(RESULT({ warnings: [{ code: 'ers_training_missing', typeName: TYPE, expiresOn: null }] }));
    expect(el.querySelector('[data-testid="invite-link"]'), 'the one-time link still shows').toBeTruthy();
    const box = el.querySelector('[data-testid="invite-grant-warnings"]');
    expect(box, 'the invite warning box').toBeTruthy();
    expect(box?.getAttribute('role')).toBe('status');
    const li = box?.querySelector('li');
    expect(li?.getAttribute('data-code')).toBe('ers_training_missing');
    expect(text(li)).toContain(`${TYPE}: none recorded.`);
  });

  it('FX16_43_AC2_GivenInviteWithoutWarnings_ThenNoBox', async () => {
    const el = await invite(RESULT({ warnings: [] }));
    expect(el.querySelector('[data-testid="invite-link"]')).toBeTruthy();
    expect(el.querySelector('[data-testid="invite-grant-warnings"]')).toBeNull();
  });

  it('FX16_43_AC2_GivenOldAnswerWithoutWarningsField_ThenNoBoxAndNoUndefined', async () => {
    const el = await invite(RESULT());
    expect(el.querySelector('[data-testid="invite-grant-warnings"]')).toBeNull();
    expect(text(el)).not.toContain('undefined');
  });
});
