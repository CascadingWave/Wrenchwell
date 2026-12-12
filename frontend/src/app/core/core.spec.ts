import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Api, ApiError } from './api';
import { Session } from './session';
import { en, fmt } from './i18n';

describe('fmt (C4: named placeholders, no concatenation)', () => {
  it('replaces every named placeholder', () => {
    expect(fmt(en.common.of, { from: 1, to: 25, total: 70 })).toBe('1 - 25 of 70');
  });
  it('leaves unknown placeholders empty rather than undefined', () => {
    expect(fmt('{a}-{b}', { a: 'x' })).toBe('x-');
  });
});

describe('ApiError.kind maps HTTP status to the ui-spec section 5 states', () => {
  const cases: [number, string][] = [
    [0, 'unavailable'], [503, 'unavailable'], [422, 'validation'], [401, 'unauthenticated'],
    [403, 'denied'], [404, 'not-found'], [409, 'conflict'], [412, 'conflict'], [500, 'error'],
  ];
  for (const [status, kind] of cases) {
    it(`${status} -> ${kind}`, () => expect(new ApiError(status, null, null).kind).toBe(kind));
  }
  it('exposes the first message per field', () => {
    const e = new ApiError(422, { type: 't', title: 'x', status: 422, detail: 'd', errors: { email: ['bad', 'worse'] } }, null);
    expect(e.fieldErrors()).toEqual({ email: 'bad' });
  });
});

describe('Session', () => {
  let http: HttpTestingController;
  let session: Session;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
    http = TestBed.inject(HttpTestingController);
    session = TestBed.inject(Session);
  });

  afterEach(() => session.clear());

  it('grants only the permissions the server returned (the UI never invents access)', async () => {
    const p = session.load();
    http.expectOne('/api/v1/auth/me').flush({
      user: { id: 'u', name: 'Avery Admin', email: 'a@example.test' },
      organization: { id: 'o', code: 'acme', name: 'Acme', defaultTimeZone: 'America/Chicago' },
      permissions: ['users.view'], sites: [],
      session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
    });
    await p;
    expect(session.can('users.view')).toBe(true);
    expect(session.can('users.administer')).toBe(false);
  });

  it('treats 401 from /auth/me as signed out, not as an error', async () => {
    const p = session.load();
    http.expectOne('/api/v1/auth/me').flush({ status: 401, title: 'Not signed in', type: 'x', detail: 'd' }, { status: 401, statusText: 'Unauthorized' });
    expect(await p).toBeNull();
    expect(session.me()).toBeNull();
  });

  it('turns on the timeout warning inside the configured warning window (C7)', async () => {
    vi.useFakeTimers();
    const p = session.load();
    http.expectOne('/api/v1/auth/me').flush({
      user: { id: 'u', name: 'n', email: 'e' }, organization: { id: 'o', code: 'c', name: 'n', defaultTimeZone: 'UTC' }, permissions: [], sites: [],
      session: { idleExpiresAt: new Date(Date.now() + 100_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 999_000).toISOString(), warningSeconds: 120 },
    });
    await p;
    vi.advanceTimersByTime(1100);
    expect(session.warning()).toBe(true);
    vi.useRealTimers();
  });
});

describe('Api', () => {
  it('wraps HTTP failures as ApiError carrying the problem body', async () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    const api = TestBed.inject(Api);
    const http = TestBed.inject(HttpTestingController);
    const p = api.get('/users/x');
    http.expectOne('/api/v1/users/x').flush({ type: 'urn:wrenchwell:problem:not-found', title: 'Not found', status: 404, detail: 'The record was not found.' }, { status: 404, statusText: 'Not Found' });
    await expect(p).rejects.toMatchObject({ status: 404, kind: 'not-found' });
  });
});
