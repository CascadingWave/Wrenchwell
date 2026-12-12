import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';

/**
 * Run 16 R3, FX16-1 (spec 4.1; F1723, RS-R16-1), written red first: on /regulated-records/credential-requests/:id a pending request made by
 * the signed-in person offers Withdraw and NOT Reject (the decision is always another person's; the server refuses the requester's reject
 * with 409 credential_requester_cannot_reject, and stays the rule). Control: another administrator sees Reject and not Withdraw (Withdraw is
 * requester only, Run 15 R2). The harness mirrors rr-r15-r2.spec.ts (the signed-in person through Session.me, the lazy route through the
 * app routes, HttpTestingController answering the GETs). Red today: the detail shows Reject to the requester too. Synthetic data only.
 */

const SITE = { id: 's1', name: 'Plant 1', shortCode: 'P1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[], userId: string): void {
  TestBed.inject(Session).me.set({
    user: { id: userId, name: 'Rhea Voss', email: 'rhea@alpha.test' },
    organization: { id: 'o1', code: 'alpha', name: 'Alpha Facilities', defaultTimeZone: 'America/Chicago' },
    permissions,
    sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));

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
const button = (root: ParentNode, name: RegExp) =>
  ([...root.querySelectorAll('button')].filter((b) => name.test(b.getAttribute('aria-label') || text(b))) as HTMLButtonElement[])[0];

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

async function open(url: string, permissions: string[], table: Record<string, unknown>, userId: string) {
  const hit = routeFor(url);
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(hit ? [{ path: hit.full, loadChildren: hit.route.loadChildren, loadComponent: hit.route.loadComponent, canActivate: hit.route.canActivate } as Route] : []),
      { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions, userId);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, table);
  await nav;
  await settle(h);
  await pump(http, table, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

const REQS_URL = '/api/v1/credential-requests';
const UADMIN = ['users.view', 'users.administer'];
const RHEA = 'u-rhea';
const OMAR = 'u-omar';
/** FX16-1-AC1's request: a pending second_factor_reset about Tessa Marsh made by Rhea Voss. */
const REQ = (o: Record<string, unknown> = {}) => ({
  id: 'cr16', status: 'pending', kind: 'second_factor_reset', targetUserId: 'u-tessa', targetName: 'Tessa Marsh', targetIsSigner: false, singleAdministrator: false,
  reason: 'Lost phone', requestedBy: RHEA, requestedByName: 'Rhea Voss', requestedAt: '2027-02-10T15:00:00Z', expiresAt: '2027-02-13T15:00:00Z', ...o,
});

describe('Run 16 R3 credential request detail: the requester withdraws, never rejects (FX16-1)', () => {
  it('FX16_1_GivenThePendingRequestOfTheSignedInPerson_WhenTheDetailOpens_ThenRequesterSeesWithdrawNotReject', async () => {
    // FX16-1 (red first: Reject is shown to the requester today)
    const { el } = await open('/regulated-records/credential-requests/cr16', UADMIN, { [`${REQS_URL}/cr16`]: REQ() }, RHEA);
    expect(text(el)).toContain('Tessa Marsh');
    expect(button(el, /^Withdraw$/), 'the requester may withdraw').toBeTruthy();
    expect(button(el, /^Reject$/), 'the requester is not offered Reject (credential_requester_cannot_reject)').toBeUndefined();
  });

  it('FX16_1_GivenAnotherAdministrator_WhenTheDetailOpens_ThenRejectIsOfferedAndWithdrawIsNot', async () => {
    // FX16-1 control (green today): Omar decides Rhea's request; Withdraw stays requester only
    const { el } = await open('/regulated-records/credential-requests/cr16', UADMIN, { [`${REQS_URL}/cr16`]: REQ() }, OMAR);
    expect(text(el)).toContain('Tessa Marsh');
    expect(button(el, /^Reject$/), 'another administrator may reject').toBeTruthy();
    expect(button(el, /^Withdraw$/), 'only the requester withdraws').toBeUndefined();
  });

  it('FX16_1_GivenADecidedRequestOfTheSignedInPerson_WhenTheDetailOpens_ThenNoDecisionActionIsOffered', async () => {
    // FX16-1 control (green today): the actions exist only while the request is pending
    const { el } = await open('/regulated-records/credential-requests/cr16', UADMIN, { [`${REQS_URL}/cr16`]: REQ({ status: 'withdrawn' }) }, RHEA);
    expect(text(el)).toContain('Tessa Marsh');
    expect(button(el, /^Reject$/)).toBeUndefined();
    expect(button(el, /^Withdraw$/)).toBeUndefined();
  });
});
