import { Component } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { Me, Session } from '../core/session';
import { SessionWarning } from './session-warning';

/**
 * UX1 Round B, contract C (UI Standard v2 rule 9.5): the session warning band `ww-session-warning` on the staff Session.
 * Shown when the seconds left are at most warningSeconds (from /auth/me, 120 here), with "You will be signed out in {s}
 * seconds because of inactivity." updated every second; a polite live region (.ww-session-live) changed only at the start
 * and at 60, 30 and 10 seconds; Stay signed in posts /auth/keep-alive once and then reloads /auth/me, and the band hides;
 * a failure shows the failure sentence and Try again and never signs out; at zero the app goes to the sign-in route with
 * reason=timeout and return=<current url>.
 *
 * contract assumptions: the component is exported as SessionWarning from shell/session-warning.ts and, with no input,
 * reads the staff Session (me().session.warningSeconds and expiresAt()); the seconds shown are whole seconds left; the
 * live region's text at the start is the announce sentence with the seconds at that moment ("... in 120 seconds.");
 * a second click while the keep-alive is in flight sends nothing more.
 */
@Component({ template: '' })
class Blank {}

const T0 = new Date('2026-11-01T15:00:00Z');
const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };

function me(idleExpiresAt: Date, warningSeconds = 120): Me {
  return {
    user: { id: 'u1', name: 'Avery Admin', email: 'admin@acme.test' }, organization: ORG, permissions: [], sites: [],
    session: { idleExpiresAt: idleExpiresAt.toISOString(), absoluteExpiresAt: new Date(idleExpiresAt.getTime() + 3600_000).toISOString(), warningSeconds },
  };
}

describe('SessionWarning band (Standard 9.5)', () => {
  let f: ComponentFixture<SessionWarning>;
  let el: HTMLElement;
  let http: HttpTestingController;
  let router: Router;
  let elapsed = 0;

  /** Seconds left at the start: 130, so the band appears after 10 s (120 left). */
  const START_LEFT = 130;

  beforeEach(async () => {
    vi.useFakeTimers();
    vi.setSystemTime(T0);
    elapsed = 0;
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'sign-in', component: Blank }, { path: '**', component: Blank }])],
    });
    http = TestBed.inject(HttpTestingController);
    router = TestBed.inject(Router);
    const nav = router.navigateByUrl('/assets/a1');
    await vi.advanceTimersByTimeAsync(0);
    await nav;
    const session = TestBed.inject(Session);
    const expires = new Date(T0.getTime() + START_LEFT * 1000);
    session.me.set(me(expires));
    session.expiresAt.set(expires);
    f = TestBed.createComponent(SessionWarning);
    el = f.nativeElement;
    document.body.appendChild(el);
    f.detectChanges();
  });

  afterEach(() => {
    el?.remove();
    vi.useRealTimers();
  });

  /** Advance the clock until exactly `left` seconds remain. */
  async function at(left: number): Promise<void> {
    const target = (START_LEFT - left) * 1000;
    await vi.advanceTimersByTimeAsync(target - elapsed);
    elapsed = target;
    f.detectChanges();
  }

  async function flush(): Promise<void> {
    for (let i = 0; i < 5; i++) await vi.advanceTimersByTimeAsync(0);
    f.detectChanges();
  }

  const text = () => el.textContent ?? '';
  const shown = () => text().includes('because of inactivity') || text().includes('We could not keep you signed in');
  const live = () => (el.querySelector('.ww-session-live') as HTMLElement | null)?.textContent?.trim() ?? '';
  const button = (name: string) => [...el.querySelectorAll('button')].find((b) => b.textContent?.trim() === name) as HTMLButtonElement | undefined;
  const keepAlives = () => http.match((r) => r.method === 'POST' && r.url === '/api/v1/auth/keep-alive');

  it('is hidden while more than warningSeconds are left (130 s, 121 s)', async () => {
    expect(shown()).toBe(false);
    await at(121);
    expect(shown()).toBe(false);
    expect(button('Stay signed in')).toBeUndefined();
  });

  it('shows at warningSeconds with the countdown sentence, updated every second', async () => {
    await at(120);
    expect(shown()).toBe(true);
    expect(text()).toContain('You will be signed out in 120 seconds because of inactivity.');
    expect(button('Stay signed in')).toBeDefined();
    await at(119);
    expect(text()).toContain('You will be signed out in 119 seconds because of inactivity.');
    await at(75);
    expect(text()).toContain('You will be signed out in 75 seconds because of inactivity.');
  });

  it('the polite live region is set only at the start and at 60, 30 and 10 seconds, never every second', async () => {
    await at(120);
    const region = el.querySelector('.ww-session-live') as HTMLElement;
    expect(region).not.toBeNull();
    expect(region.getAttribute('aria-live')).toBe('polite');
    const start = live();
    expect(start).toContain('120');
    for (const s of [119, 90, 61]) {
      await at(s);
      expect(live()).toBe(start);
    }
    await at(60);
    expect(live()).toBe('You will be signed out in 60 seconds.');
    for (const s of [59, 45, 31]) {
      await at(s);
      expect(live()).toBe('You will be signed out in 60 seconds.');
    }
    await at(30);
    expect(live()).toBe('You will be signed out in 30 seconds.');
    await at(11);
    expect(live()).toBe('You will be signed out in 30 seconds.');
    await at(10);
    expect(live()).toBe('You will be signed out in 10 seconds.');
    await at(5);
    expect(live()).toBe('You will be signed out in 10 seconds.');
  });

  it('Stay signed in posts /auth/keep-alive exactly once, then reloads /auth/me; the band hides and stays hidden', async () => {
    await at(100);
    button('Stay signed in')!.click();
    await flush();
    const posts = keepAlives();
    expect(posts.length).toBe(1);
    posts[0].flush({ idleExpiresAt: new Date(Date.now() + 3600_000).toISOString() });
    await flush();
    const meReq = http.expectOne((r) => r.method === 'GET' && r.url === '/api/v1/auth/me');
    meReq.flush(me(new Date(Date.now() + 3600_000)));
    await flush();
    expect(shown()).toBe(false);
    expect(keepAlives().length).toBe(0);
    await vi.advanceTimersByTimeAsync(10_000);
    f.detectChanges();
    expect(shown()).toBe(false);
    expect(router.url).toBe('/assets/a1');
  });

  it('a second click while the keep-alive is in flight sends nothing more', async () => {
    await at(100);
    button('Stay signed in')!.click();
    await flush();
    button('Stay signed in')?.click();
    await flush();
    const posts = keepAlives();
    expect(posts.length).toBe(1);
    posts[0].flush({});
    await flush();
    for (const r of http.match((x) => x.url === '/api/v1/auth/me')) r.flush(me(new Date(Date.now() + 3600_000)));
  });

  it('on failure shows the failure sentence and Try again, never signs out or navigates; Try again posts again', async () => {
    await at(100);
    button('Stay signed in')!.click();
    await flush();
    keepAlives()[0].flush({ title: 'Unavailable' }, { status: 503, statusText: 'Service Unavailable' });
    await flush();
    expect(text()).toMatch(/We could not keep you signed in\. You will be signed out in \d+ seconds\. Try again, or copy any unsaved text\./);
    expect(button('Try again')).toBeDefined();
    expect(http.match((r) => r.url === '/api/v1/auth/me').length).toBe(0);
    expect(http.match((r) => r.url === '/api/v1/auth/sign-out').length).toBe(0);

    await at(90);
    expect(router.url).toBe('/assets/a1');
    expect(text()).toContain('We could not keep you signed in. You will be signed out in 90 seconds.');

    button('Try again')!.click();
    await flush();
    const again = keepAlives();
    expect(again.length).toBe(1);
    again[0].flush({});
    await flush();
    http.expectOne((r) => r.method === 'GET' && r.url === '/api/v1/auth/me').flush(me(new Date(Date.now() + 3600_000)));
    await flush();
    expect(shown()).toBe(false);
  });

  it('at zero goes to the sign-in route with reason=timeout and return=<current url>', async () => {
    await at(1);
    expect(router.url).toBe('/assets/a1');
    await at(0);
    await flush();
    await vi.advanceTimersByTimeAsync(1000);
    await flush();
    const tree = router.parseUrl(router.url);
    expect(router.url.startsWith('/sign-in')).toBe(true);
    expect(tree.queryParams['reason']).toBe('timeout');
    expect(tree.queryParams['return']).toBe('/assets/a1');
    expect(keepAlives().length).toBe(0);
    for (const r of http.match((x) => x.url === '/api/v1/auth/sign-out')) r.flush(null);
  });
});
