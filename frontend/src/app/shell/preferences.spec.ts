import { computed } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Session } from '../core/session';
import { Preferences } from './preferences';

/**
 * UX1 Round A: the per-person preferences client (UI Standard v2 rule 9.12; contract "shell/preferences.ts"):
 * load() GETs /me/preferences; set() changes the value locally at once and PUTs it with the known version after 300 ms
 * (debounced per key); a 412 reloads and retries once; a localStorage copy ww.prefs.<org>.<user> serves the first paint.
 *
 * contract assumption: get(key, fallback) returns the plain current value and reads a signal inside, so it can be used
 * in computed() and templates ("signal-friendly"); load() returns a promise.
 */
const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };
const STORE_KEY = 'ww.prefs.o1.u-me';

function signIn(): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Pat Planner', email: 'pat@acme.test' }, organization: ORG, permissions: [], sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

async function micro(): Promise<void> {
  for (let i = 0; i < 30; i++) await Promise.resolve();
}

/** The pending request to url (method), waiting through microtasks only (safe with fake timers). */
async function pending(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 30; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await micro();
  }
  throw new Error(`no ${method} request to ${url}`);
}

const ITEMS = { items: [{ key: 'view.theme', value: 'dark', version: 3 }, { key: 'menu.groups', value: ['assets'], version: 1 }] };

describe('Preferences (Standard 9.12)', () => {
  let http: HttpTestingController;
  let prefs: Preferences;

  beforeEach(() => {
    localStorage.clear();
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
    http = TestBed.inject(HttpTestingController);
    signIn();
    prefs = TestBed.inject(Preferences);
  });

  afterEach(() => {
    vi.useRealTimers();
    localStorage.clear();
  });

  async function loaded(body: unknown = ITEMS): Promise<void> {
    const p = prefs.load();
    (await pending(http, '/api/v1/me/preferences')).flush(body as object);
    await p;
  }

  it('load() GETs /me/preferences; get() returns stored values and the fallback for a key not stored', async () => {
    await loaded();
    expect(prefs.get('view.theme', 'light')).toBe('dark');
    expect(prefs.get<string[]>('menu.groups', [])).toEqual(['assets']);
    expect(prefs.get('view.density', 'comfortable')).toBe('comfortable');
  });

  it('get() is signal-friendly: a computed() follows set()', async () => {
    await loaded();
    const theme = TestBed.runInInjectionContext(() => computed(() => prefs.get('view.theme', 'light')));
    expect(theme()).toBe('dark');
    vi.useFakeTimers();
    prefs.set('view.theme', 'light');
    expect(theme()).toBe('light');
    await vi.advanceTimersByTimeAsync(300);
    (await pending(http, '/api/v1/me/preferences/view.theme', 'PUT')).flush({ key: 'view.theme', value: 'light', version: 4 });
  });

  it('set() updates locally at once and PUTs after 300 ms with the known version', async () => {
    await loaded();
    vi.useFakeTimers();
    prefs.set('view.theme', 'light');
    expect(prefs.get('view.theme', 'x')).toBe('light');
    await vi.advanceTimersByTimeAsync(299);
    http.expectNone((r) => r.method === 'PUT');
    await vi.advanceTimersByTimeAsync(1);
    const put = await pending(http, '/api/v1/me/preferences/view.theme', 'PUT');
    expect(put.request.body).toEqual({ value: 'light', version: 3 });
    put.flush({ key: 'view.theme', value: 'light', version: 4 });
    await micro();
    http.verify();
  });

  it('debounces per key: two quick sets of one key make one PUT with the last value', async () => {
    await loaded();
    vi.useFakeTimers();
    prefs.set('view.theme', 'light');
    await vi.advanceTimersByTimeAsync(200);
    prefs.set('view.theme', 'device');
    await vi.advanceTimersByTimeAsync(299);
    http.expectNone((r) => r.method === 'PUT');
    await vi.advanceTimersByTimeAsync(1);
    const puts = http.match((r) => r.method === 'PUT');
    expect(puts.length).toBe(1);
    expect(puts[0].request.url).toBe('/api/v1/me/preferences/view.theme');
    expect(puts[0].request.body).toEqual({ value: 'device', version: 3 });
    puts[0].flush({ key: 'view.theme', value: 'device', version: 4 });
  });

  it('different keys are saved independently (one PUT each)', async () => {
    await loaded();
    vi.useFakeTimers();
    prefs.set('view.theme', 'light');
    prefs.set('menu.groups', ['assets', 'admin']);
    await vi.advanceTimersByTimeAsync(300);
    const theme = await pending(http, '/api/v1/me/preferences/view.theme', 'PUT');
    const groups = await pending(http, '/api/v1/me/preferences/menu.groups', 'PUT');
    expect(groups.request.body).toEqual({ value: ['assets', 'admin'], version: 1 });
    theme.flush({ key: 'view.theme', value: 'light', version: 4 });
    groups.flush({ key: 'menu.groups', value: ['assets', 'admin'], version: 2 });
  });

  it('the first write of a key sends version null; the next write sends the version the server returned', async () => {
    await loaded();
    vi.useFakeTimers();
    prefs.set('view.density', 'compact');
    await vi.advanceTimersByTimeAsync(300);
    const first = await pending(http, '/api/v1/me/preferences/view.density', 'PUT');
    expect(first.request.body).toEqual({ value: 'compact', version: null });
    first.flush({ key: 'view.density', value: 'compact', version: 1 });
    await micro();

    prefs.set('view.density', 'comfortable');
    await vi.advanceTimersByTimeAsync(300);
    const second = await pending(http, '/api/v1/me/preferences/view.density', 'PUT');
    expect(second.request.body).toEqual({ value: 'comfortable', version: 1 });
    second.flush({ key: 'view.density', value: 'comfortable', version: 2 });
  });

  it('a 412 reloads the preferences and retries once with the fresh version', async () => {
    await loaded();
    vi.useFakeTimers();
    prefs.set('view.theme', 'light');
    await vi.advanceTimersByTimeAsync(300);
    (await pending(http, '/api/v1/me/preferences/view.theme', 'PUT')).flush(
      { type: 'x', title: 'Changed', status: 412, detail: 'This record was changed by someone else.' }, { status: 412, statusText: 'Precondition Failed' });
    (await pending(http, '/api/v1/me/preferences')).flush({ items: [{ key: 'view.theme', value: 'dark', version: 7 }, { key: 'menu.groups', value: ['assets'], version: 1 }] });
    await vi.advanceTimersByTimeAsync(300);
    const retry = await pending(http, '/api/v1/me/preferences/view.theme', 'PUT');
    expect(retry.request.body).toEqual({ value: 'light', version: 7 });
    retry.flush({ key: 'view.theme', value: 'light', version: 8 });
    await micro();
    expect(prefs.get('view.theme', 'x')).toBe('light');
  });

  it('retries only once: a second 412 makes no third PUT', async () => {
    await loaded();
    vi.useFakeTimers();
    prefs.set('view.theme', 'light');
    await vi.advanceTimersByTimeAsync(300);
    const conflict = { type: 'x', title: 'Changed', status: 412, detail: 'd' };
    (await pending(http, '/api/v1/me/preferences/view.theme', 'PUT')).flush(conflict, { status: 412, statusText: 'Precondition Failed' });
    (await pending(http, '/api/v1/me/preferences')).flush({ items: [{ key: 'view.theme', value: 'dark', version: 7 }] });
    await vi.advanceTimersByTimeAsync(300);
    (await pending(http, '/api/v1/me/preferences/view.theme', 'PUT')).flush(conflict, { status: 412, statusText: 'Precondition Failed' });
    for (let i = 0; i < 3; i++) {
      await micro();
      await vi.advanceTimersByTimeAsync(1000);
      const reload = http.match((r) => r.method === 'GET' && r.url === '/api/v1/me/preferences');
      reload.forEach((r) => r.flush({ items: [{ key: 'view.theme', value: 'dark', version: 9 }] }));
    }
    expect(http.match((r) => r.method === 'PUT').length).toBe(0);
  });

  it('keeps a localStorage copy under ww.prefs.<org>.<user> and uses it for the first paint before load returns', async () => {
    await loaded();
    const copy = localStorage.getItem(STORE_KEY);
    expect(copy).not.toBeNull();
    expect(copy).toContain('dark');

    // a fresh page: a new service instance reads the copy before the server answers
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
    const http2 = TestBed.inject(HttpTestingController);
    signIn();
    const fresh = TestBed.inject(Preferences);
    const p = fresh.load();
    expect(fresh.get('view.theme', 'light')).toBe('dark');
    (await pending(http2, '/api/v1/me/preferences')).flush({ items: [{ key: 'view.theme', value: 'device', version: 4 }] });
    await p;
    expect(fresh.get('view.theme', 'light')).toBe('device'); // the server is the record
  });

  it('never reads another person\'s copy (key includes organization and user)', async () => {
    localStorage.setItem('ww.prefs.o1.someone-else', JSON.stringify({ 'view.theme': { value: 'dark', version: 1 } }));
    const p = prefs.load();
    expect(prefs.get('view.theme', 'light')).toBe('light');
    (await pending(http, '/api/v1/me/preferences')).flush({ items: [] });
    await p;
    expect(prefs.get('view.theme', 'light')).toBe('light');
  });
});
