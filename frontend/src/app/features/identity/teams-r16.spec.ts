import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';

/**
 * Run 16 R5 FX16-42 (ruling RS-R5-6): the team screen shows the advisory e-record training warnings that the team role grant and the team join
 * now answer (POST /teams/{id}/roles: { id, warnings: [{ userId, name, code, typeName, expiresOn }], more }; POST /teams/{id}/members:
 * { id, warnings: [...] }). Contract for the Developer:
 * - roles section: a role="status" box data-testid="team-grant-warnings", one li per warning with data-code and data-user (the userId), text
 *   "{name}: " followed by the existing grantWarningText sentence (rr4.grant.codes, e.g. "Electronic records and signature training: none
 *   recorded."); when more &gt; 0 an element data-testid="team-grant-warnings-more" whose text carries the number.
 * - members section: the same box with data-testid="team-member-warnings".
 * - the boxes stay after the screen reloads the team; absent when the answer has no warnings. The grant and the join are never blocked.
 * Synthetic data only.
 */

const SITE = { id: 's1', name: 'Plant 1', shortCode: 'P1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const TYPE = 'Electronic records and signature training';
const TEAM = {
  id: 't1', name: 'Night shift', description: null, siteId: 's1', status: 'active', rowVersion: 1, ipRanges: [], roles: [],
  members: [
    { id: 'm1', userId: 'u1', fullName: 'Ana Alvarez', joinedOn: '2027-01-11', leftOn: null },
    { id: 'm2', userId: 'u2', fullName: 'Bo Brown', joinedOn: '2027-01-11', leftOn: null },
  ],
};
const USERS = { items: [
  { id: 'u1', fullName: 'Ana Alvarez', email: 'ana@acme.test', employeeNumber: null, status: 'active', roles: [], lastSignInAt: null },
  { id: 'u2', fullName: 'Bo Brown', email: 'bo@acme.test', employeeNumber: null, status: 'active', roles: [], lastSignInAt: null },
  { id: 'u3', fullName: 'Cy Chen', email: 'cy@acme.test', employeeNumber: null, status: 'active', roles: [], lastSignInAt: null },
], page: 1, pageSize: 100, total: 3 };
const ROLES = [{ id: 'r1', name: 'Signer', description: null, baseline: false, status: 'active', permissionCount: 4, assignedUsers: 0 }];
const TABLE: Record<string, unknown> = { '/api/v1/sites': [SITE], '/api/v1/teams/t1': TEAM, '/api/v1/users': USERS, '/api/v1/roles': ROLES };
const PERMS = ['teams.view', 'teams.edit', 'users.view', 'users.administer', 'roles.view'];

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

async function grant(answer: object) {
  const { el, h, http } = await open('/admin/teams/t1', PERMS, TABLE);
  const f = form(el, 'teams-assign-role');
  set(field(f, /^Role\b/), 'r1');
  set(field(f, /^Reason\b/), 'Night shift signers');
  await settle(h);
  submit(f);
  (await request(http, '/api/v1/teams/t1/roles', 'POST', h)).flush(answer);
  await pump(http, TABLE, 4);
  await settle(h);
  return el;
}

async function join(answer: object) {
  const { el, h, http } = await open('/admin/teams/t1', PERMS, TABLE);
  const f = form(el, 'teams-add-member');
  set(field(f, /Person to add/), 'u3');
  await settle(h);
  submit(f);
  (await request(http, '/api/v1/teams/t1/members', 'POST', h)).flush(answer);
  await pump(http, TABLE, 4);
  await settle(h);
  return el;
}

describe('Run 16 R5 FX16-42 team grant training warnings', () => {
  it('FX16_42_AC1_GivenTeamGrantWithWarning_ThenPersonAndSentenceShow', async () => {
    const el = await grant({ id: 'g1', warnings: [{ userId: 'u2', name: 'Bo Brown', code: 'ers_training_missing', typeName: TYPE, expiresOn: null }], more: 0 });
    const box = el.querySelector('[data-testid="team-grant-warnings"]');
    expect(box, 'the team grant warning box').toBeTruthy();
    expect(box?.getAttribute('role')).toBe('status');
    const items = [...(box?.querySelectorAll('li') ?? [])];
    expect(items.length).toBe(1);
    expect(items[0].getAttribute('data-code')).toBe('ers_training_missing');
    expect(items[0].getAttribute('data-user')).toBe('u2');
    expect(text(items[0])).toContain('Bo Brown');
    expect(text(items[0])).toContain(`${TYPE}: none recorded.`);
    expect(text(box)).not.toContain('Ana Alvarez');
    expect(el.querySelector('[data-testid="team-grant-warnings-more"]'), 'no more line when more is 0').toBeNull();
  });

  it('FX16_42_AC1_GivenMoreThanTheCap_ThenMoreCountShows', async () => {
    const el = await grant({ id: 'g1', warnings: [{ userId: 'u2', name: 'Bo Brown', code: 'ers_training_missing', typeName: TYPE, expiresOn: null }], more: 7 });
    const more = el.querySelector('[data-testid="team-grant-warnings-more"]');
    expect(more, 'the more line').toBeTruthy();
    expect(text(more)).toContain('7');
  });

  it('FX16_42_AC3_GivenGrantWithoutWarnings_ThenNoBox', async () => {
    const el = await grant({ id: 'g1', warnings: [], more: 0 });
    expect(el.querySelector('[data-testid="team-grant-warnings"]')).toBeNull();
  });

  it('FX16_42_AC3_GivenOldAnswerWithIdOnly_ThenNoBoxAndNoError', async () => {
    const el = await grant({ id: 'g1' });
    expect(el.querySelector('[data-testid="team-grant-warnings"]')).toBeNull();
    expect(text(el)).not.toContain('undefined');
  });

  it('FX16_42_AC2_GivenJoinWithExpiredTraining_ThenMemberWarningShowsDate', async () => {
    const el = await join({ id: 'm9', warnings: [{ userId: 'u3', name: 'Cy Chen', code: 'ers_training_expired', typeName: TYPE, expiresOn: '2027-01-11' }] });
    const box = el.querySelector('[data-testid="team-member-warnings"]');
    expect(box, 'the member warning box').toBeTruthy();
    const li = box?.querySelector('li');
    expect(li?.getAttribute('data-code')).toBe('ers_training_expired');
    expect(li?.getAttribute('data-user')).toBe('u3');
    expect(text(li)).toContain('Cy Chen');
    expect(text(li)).toContain(`${TYPE}: expired on 2027-01-11.`);
  });

  it('FX16_42_AC2_GivenJoinWithoutWarnings_ThenNoMemberBox', async () => {
    const el = await join({ id: 'm9', warnings: [] });
    expect(el.querySelector('[data-testid="team-member-warnings"]')).toBeNull();
  });
});
