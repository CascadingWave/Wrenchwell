// Run 8 MR8-05 / MOB-21 (QA Engineer, tests-first): single-flight refresh (F8, the Run 1 idle-gap lesson applied to
// tokens), refresh-failure clearing, offline-grant expiry parsing and log hygiene (no secret in diagnostics).
// jest-expo runs as ios, so the session module stores secrets through expo-secure-store - mocked here in memory.

jest.mock('expo-secure-store', () => {
  const vault = new Map<string, string>();
  return {
    __esModule: true,
    WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
    getItemAsync: jest.fn(async (k: string) => vault.get(k) ?? null),
    setItemAsync: jest.fn(async (k: string, v: string) => { vault.set(k, v); }),
    deleteItemAsync: jest.fn(async (k: string) => { vault.delete(k); }),
    __vault: vault,
  };
});

type SessionModule = typeof import('../session');
type DiagModule = typeof import('../../diag/log');

const AccessToken = 'access-token-7731-secret';
const RefreshToken = 'refresh-token-7731-secret';

function tokensBody(suffix = '') {
  return {
    status: 'signed_in',
    tokens: {
      accessToken: AccessToken + suffix,
      accessExpiresAt: new Date(Date.now() + 900_000).toISOString(),
      refreshToken: RefreshToken + suffix,
      refreshExpiresAt: new Date(Date.now() + 14 * 86_400_000).toISOString(),
      offlineGrant: grantValue(3600),
      offlineGrantExpiresAt: new Date(Date.now() + 3_600_000).toISOString(),
      deviceId: '01935a6e-1b2c-7d3e-8f90-abcdefabcdef',
    },
  };
}

function grantValue(secondsFromNow: number): string {
  const payload = JSON.stringify({ u: 'u1', d: 'd1', iat: Math.floor(Date.now() / 1000), exp: Math.floor(Date.now() / 1000) + secondsFromNow });
  const b64 = Buffer.from(payload, 'utf8').toString('base64').replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
  return b64 + '.server-signature-part';
}

function jsonResponse(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
}

/** Fresh module state per test: the access token and the single-flight promise are module-level. */
async function freshSessionAsync(fetchImpl: jest.Mock, routeRegistration = true): Promise<{ session: SessionModule; diag: DiagModule }> {
  jest.resetModules();
  // Developer adjustment (R1b fix round, review #5): registration now runs INSIDE the session seam right after
  // sign-in, so the device-registration POST is answered here by a router and never consumes a test's queued
  // response; tests that assert registration use their own fetch mock directly (F5 block).
  const routed: typeof fetch = ((url: RequestInfo | URL, init?: RequestInit) => {
    if (routeRegistration && String(url).includes('/api/v1/mobile/devices')) {
      return Promise.resolve(new Response(JSON.stringify({ deviceId: 'dev-1' }), { status: 200, headers: { 'Content-Type': 'application/json' } }));
    }

    return fetchImpl(url, init);
  }) as typeof fetch;
  (globalThis as { fetch: unknown }).fetch = routed;
  const session = require('../session') as SessionModule; // CJS require: Jest's vm has no dynamic-import callback
  const diag = require('../../diag/log') as DiagModule;
  return { session, diag };
}

async function signedInAsync(fetchImpl: jest.Mock): Promise<{ session: SessionModule; diag: DiagModule }> {
  // sign-in (no MFA for the test org) consumes the first stubbed response
  const made = await freshSessionAsync(fetchImpl);
  const step = await made.session.signInAsync('acme', 'toni@acme.test', 'correct horse');
  expect(step.status).toBe('signed_in');
  return made;
}

describe('single-flight refresh (F8, idle-gap)', () => {
  test('two concurrent refresh() calls make ONE network call and resolve to the same token', async () => {
    const fetchImpl = jest.fn()
      .mockResolvedValueOnce(jsonResponse(200, tokensBody()))      // sign-in
      .mockResolvedValueOnce(jsonResponse(200, tokensBody('-r2'))); // the one refresh
    const { session } = await signedInAsync(fetchImpl);

    const [a, b] = await Promise.all([session.refreshAsync(), session.refreshAsync()]);
    expect(a).toBe(AccessToken + '-r2');
    expect(b).toBe(a);
    const refreshCalls = fetchImpl.mock.calls.filter(c => String(c[0]).includes('/mobile/auth/refresh'));
    expect(refreshCalls).toHaveLength(1);
  });

  test('a second refresh AFTER the first settled makes its own call (the flight is not cached forever)', async () => {
    const fetchImpl = jest.fn()
      .mockResolvedValueOnce(jsonResponse(200, tokensBody()))
      .mockResolvedValueOnce(jsonResponse(200, tokensBody('-r2')))
      .mockResolvedValueOnce(jsonResponse(200, tokensBody('-r3')));
    const { session } = await signedInAsync(fetchImpl);

    expect(await session.refreshAsync()).toBe(AccessToken + '-r2');
    expect(await session.refreshAsync()).toBe(AccessToken + '-r3');
  });

  test('a refused refresh resolves null and clears the access token (blocked_auth is the queue state, not a crash)', async () => {
    const fetchImpl = jest.fn()
      .mockResolvedValueOnce(jsonResponse(200, tokensBody()))
      .mockResolvedValueOnce(jsonResponse(401, { title: 'Sign in to continue.', status: 401 }));
    const { session } = await signedInAsync(fetchImpl);
    expect(session.hasAccess()).toBe(true);

    expect(await session.refreshAsync()).toBeNull();
    expect(session.hasAccess()).toBe(false);
  });
});

describe('offline grant (MOB-21, D4)', () => {
  test('the expiry is read from the base64url json part', async () => {
    const fetchImpl = jest.fn().mockResolvedValueOnce(jsonResponse(200, tokensBody()));
    const { session } = await signedInAsync(fetchImpl);
    const expiry = await session.offlineGrantExpiryAsync();
    expect(expiry).not.toBeNull();
    expect(expiry!.getTime()).toBeGreaterThan(Date.now() + 3_000_000);
  });

  test('an expired grant reports a past expiry (the lock screen decides from it)', async () => {
    const body = tokensBody();
    body.tokens.offlineGrant = grantValue(-60);
    const fetchImpl = jest.fn().mockResolvedValueOnce(jsonResponse(200, body));
    const { session } = await freshSessionAsync(fetchImpl);
    await session.signInAsync('acme', 'toni@acme.test', 'pw');
    const expiry = await session.offlineGrantExpiryAsync();
    expect(expiry).not.toBeNull();
    expect(expiry!.getTime()).toBeLessThan(Date.now());
  });

  test('no grant stored answers null, never a throw', async () => {
    const fetchImpl = jest.fn();
    const { session } = await freshSessionAsync(fetchImpl);
    expect(await session.offlineGrantExpiryAsync()).toBeNull();
  });
});

describe('log hygiene (R8-03, D42)', () => {
  test('no token or password string reaches the diagnostics ring buffer through a sign-in and refresh', async () => {
    const fetchImpl = jest.fn()
      .mockResolvedValueOnce(jsonResponse(200, tokensBody()))
      .mockResolvedValueOnce(jsonResponse(200, tokensBody('-r2')));
    const { session, diag } = await signedInAsync(fetchImpl);
    await session.refreshAsync();

    const dump = JSON.stringify(diag.diagnostics());
    expect(dump).not.toContain(AccessToken);
    expect(dump).not.toContain(RefreshToken);
    expect(dump).not.toContain('correct horse');
  });
});

// ---------------------------------------------------------------- R1b-delta review fix round (appended, RED first)
// verify_3c8e7e6.md section 2: a NETWORK failure on refresh is not a refusal. Contract encoded here (one of the two
// options the verifier offers, chosen for both layers): refreshAsync resolves the literal 'unreachable' and KEEPS the
// access token; only a 400/401/403 problem answer clears it.
describe('F2: a network failure on refresh is not a refusal (SQ-5/F6/F8)', () => {
  test('fetch rejecting during refresh keeps the access token and signals unreachable, not a refusal', async () => {
    const fetchImpl = jest.fn()
      .mockResolvedValueOnce(jsonResponse(200, tokensBody()))
      .mockRejectedValueOnce(new TypeError('Network request failed'));
    const { session } = await signedInAsync(fetchImpl);
    expect(session.hasAccess()).toBe(true);

    const outcome = await session.refreshAsync(); // RED today: returns null and clears the token
    expect(outcome).toBe('unreachable');
    expect(session.hasAccess()).toBe(true); // the session survives a dead zone; the queue retries, never blocked_auth
  });

  test('Sibling_F2: a captive-portal HTML answer on refresh behaves as a network failure', async () => {
    const fetchImpl = jest.fn()
      .mockResolvedValueOnce(jsonResponse(200, tokensBody()))
      .mockResolvedValueOnce(new Response('<html>hotel wifi</html>', { status: 200, headers: { 'Content-Type': 'text/html' } }));
    const { session } = await signedInAsync(fetchImpl);

    const outcome = await session.refreshAsync();
    expect(outcome).toBe('unreachable');
    expect(session.hasAccess()).toBe(true);
  });

  test('Sibling_F2: a 500 problem on refresh keeps the token (the server will come back)', async () => {
    const fetchImpl = jest.fn()
      .mockResolvedValueOnce(jsonResponse(200, tokensBody()))
      .mockResolvedValueOnce(jsonResponse(500, { title: 'Server error', status: 500 }));
    const { session } = await signedInAsync(fetchImpl);

    const outcome = await session.refreshAsync();
    expect(outcome).toBe('unreachable');
    expect(session.hasAccess()).toBe(true);
  });

  // the 401-clears case stays as the existing green test above ('a refused refresh resolves null and clears...')
});

// verify_3c8e7e6.md section 5: the device secret is the quarantine-intake credential (D13, F2/F9), so BOTH sign-in
// paths must complete registration. Contract encoded at the session/network seam (the report's preferred fix:
// registration lives in session.ts, shared by the non-MFA and the MFA path).
describe('F5: every signed_in path completes device registration (D13/R8-40)', () => {
  const Registration = '/api/v1/mobile/devices';

  function registrationBody() {
    return { deviceId: '01935a6e-1b2c-7d3e-8f90-abcdefabcdef', deviceSecret: 'device-secret-7731-once' };
  }

  test('a non-MFA signed_in sign-in POSTs the registration and stores the secret', async () => {
    const fetchImpl = jest.fn(async (url: RequestInfo | URL) => {
      if (String(url).includes(Registration)) return jsonResponse(200, registrationBody());
      return jsonResponse(200, tokensBody());
    });
    const { session } = await freshSessionAsync(fetchImpl, false); // this block asserts the registration call itself

    const step = await session.signInAsync('acme', 'toni@acme.test', 'pw');
    expect(step.status).toBe('signed_in');
    // RED today: no registration call follows the non-MFA path, so the secret never reaches the keystore
    const regCalls = fetchImpl.mock.calls.filter(c => String(c[0]).includes(Registration));
    expect(regCalls).toHaveLength(1);
    const vault = (require('expo-secure-store') as { __vault: Map<string, string> }).__vault;
    expect(vault.get('ww.device.secret')).toBe('device-secret-7731-once');
  });

  test('Sibling_F5: the MFA verify path registers exactly once at the session seam', async () => {
    const fetchImpl = jest.fn(async (url: RequestInfo | URL) => {
      if (String(url).includes(Registration)) return jsonResponse(200, registrationBody());
      return jsonResponse(200, tokensBody());
    });
    const { session } = await freshSessionAsync(fetchImpl, false); // this block asserts the registration call itself

    const step = await session.verifyMfaAsync('ticket-1', '123456');
    expect(step.status).toBe('signed_in');
    const regCalls = fetchImpl.mock.calls.filter(c => String(c[0]).includes(Registration));
    expect(regCalls).toHaveLength(1); // RED today: mfa.tsx registers at the screen, not the session, so this seam sees none
  });

  test('Sibling_F5: a registration failure does not lose the signed-in state and a retry succeeds', async () => {
    let registrationAttempts = 0;
    const fetchImpl = jest.fn(async (url: RequestInfo | URL) => {
      if (String(url).includes(Registration)) {
        registrationAttempts += 1;
        if (registrationAttempts === 1) throw new TypeError('Network request failed');
        return jsonResponse(200, registrationBody());
      }

      return jsonResponse(200, tokensBody());
    });
    const { session } = await freshSessionAsync(fetchImpl, false); // this block asserts the registration call itself

    const step = await session.signInAsync('acme', 'toni@acme.test', 'pw');
    expect(step.status).toBe('signed_in'); // a registration miss is never a failed sign-in
    expect(session.hasAccess()).toBe(true);
    const vault = (require('expo-secure-store') as { __vault: Map<string, string> }).__vault;
    expect(vault.get('ww.device.secret')).toBeUndefined(); // the miss is real, not silently papered over

    await session.registerDeviceAsync(); // the explicit retry completes it
    expect(vault.get('ww.device.secret')).toBe('device-secret-7731-once');
  });
});

// ---------------------------------------------------------------- review fix round 2 (appended, RED first)
// verify_f3f6ad0.md finding 4: retryDeviceRegistrationAsync guards on the in-memory registrationPending flag, which
// is false after an app restart and never consulted by any caller - the retry is dead code. Contract encoded here:
// the retry decides from the STORED secret's absence (never the memory flag), and the seams that exist call it -
// a successful refresh completes a missed registration. freshSessionAsync's jest.resetModules IS the app-restart
// simulation: module state (the flag) is gone while the secure-store mock is what the test plants.
describe('FR2-4: a missed registration is retried from STORED state, not a memory flag (finding 4)', () => {
  const Registration = '/api/v1/mobile/devices';

  function registrationBody() {
    return { deviceId: '01935a6e-1b2c-7d3e-8f90-abcdefabcdef', deviceSecret: 'device-secret-7731-once' };
  }

  function routedFetch(onRegistration: () => Response | Promise<Response> | never): jest.Mock {
    return jest.fn(async (url: RequestInfo | URL) => {
      if (String(url).includes(Registration)) return onRegistration();
      return jsonResponse(200, tokensBody()); // sign-in and refresh both answer tokens
    });
  }

  test('register fails at sign-in; a later successful refresh completes registration and stores the secret', async () => {
    let registrationAttempts = 0;
    const fetchImpl = routedFetch(() => {
      registrationAttempts += 1;
      if (registrationAttempts === 1) throw new TypeError('Network request failed');
      return jsonResponse(200, registrationBody());
    });
    const { session } = await freshSessionAsync(fetchImpl, false); // this block asserts the registration call itself

    const step = await session.signInAsync('acme', 'toni@acme.test', 'pw');
    expect(step.status).toBe('signed_in'); // a registration miss is never a failed sign-in
    const vault = (require('expo-secure-store') as { __vault: Map<string, string> }).__vault;
    expect(vault.get('ww.device.secret')).toBeUndefined(); // the miss is real

    const refreshed = await session.refreshAsync();
    expect(typeof refreshed).toBe('string'); // the refresh itself succeeded
    // RED today: nothing retries registration after a successful refresh, so the device secret never exists
    const regCalls = fetchImpl.mock.calls.filter(c => String(c[0]).includes(Registration));
    expect(regCalls.length).toBeGreaterThanOrEqual(2);
    expect(vault.get('ww.device.secret')).toBe('device-secret-7731-once');
  });

  test('after an app restart (module reset) retryDeviceRegistrationAsync registers when NO secret is stored', async () => {
    const fetchImpl = routedFetch(() => jsonResponse(200, registrationBody()));
    // fresh module = app restart: registrationPending is false again, the (fresh) vault holds no device secret
    const { session } = await freshSessionAsync(fetchImpl, false);

    await session.retryDeviceRegistrationAsync();
    // RED today: the guard is the dead in-memory flag, so the entry-point retry never POSTs
    const regCalls = fetchImpl.mock.calls.filter(c => String(c[0]).includes(Registration));
    expect(regCalls).toHaveLength(1);
    const vault = (require('expo-secure-store') as { __vault: Map<string, string> }).__vault;
    expect(vault.get('ww.device.secret')).toBe('device-secret-7731-once');
  });

  test('Sibling_FR2-4: with a device secret already stored, the retry never calls the register endpoint', async () => {
    const fetchImpl = routedFetch(() => jsonResponse(200, registrationBody()));
    const { session } = await freshSessionAsync(fetchImpl, false);
    const store = require('expo-secure-store') as typeof import('expo-secure-store');
    await store.setItemAsync('ww.device.secret', 'already-stored-secret');

    await session.retryDeviceRegistrationAsync();
    expect(fetchImpl.mock.calls.filter(c => String(c[0]).includes(Registration))).toHaveLength(0);
  });

  test('Sibling_FR2-4: a register answer without deviceSecret never overwrites a stored secret', async () => {
    const fetchImpl = routedFetch(() => jsonResponse(200, { deviceId: '01935a6e-1b2c-7d3e-8f90-abcdefabcdef' }));
    const { session } = await freshSessionAsync(fetchImpl, false);
    const store = require('expo-secure-store') as typeof import('expo-secure-store');
    await store.setItemAsync('ww.device.secret', 'already-stored-secret');

    await session.registerDeviceAsync(); // a repeat registration answers without a secret (R8-40: once only)
    const vault = (store as unknown as { __vault: Map<string, string> }).__vault;
    expect(vault.get('ww.device.secret')).toBe('already-stored-secret');
  });
});

// verify_3c8e7e6.md section 6: the session's client must carry the install's X-Device-Id on every authenticated
// call, and the clock offset learned from one Date header must ride the NEXT call (MR8-06 client half, MB-7) -
// across the per-call client construction, not only inside one ApiClient instance.
describe('F6: the session request context carries the device id and the learned clock offset', () => {
  function headersOf(call: unknown[]): Record<string, string> {
    const init = call[1] as { headers?: Record<string, string> } | undefined;
    return init?.headers ?? {};
  }

  test('after sign-in an authenticated call carries X-Device-Id, and the Date offset rides the next call', async () => {
    const serverDate = new Date(Date.now() + 120_000).toUTCString(); // server two minutes ahead
    const fetchImpl = jest.fn()
      .mockResolvedValueOnce(jsonResponse(200, tokensBody())) // sign-in
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200, headers: { 'Content-Type': 'application/json', Date: serverDate } }))
      .mockResolvedValueOnce(jsonResponse(200, { items: [] }));
    const { session } = await signedInAsync(fetchImpl);

    await session.client().get('/api/v1/scheduling/my-day'); // learns the offset from the Date header
    await session.client().get('/api/v1/work/my'); // a NEW client() per call today: the offset and device id are lost

    const second = headersOf(fetchImpl.mock.calls[1]);
    const third = headersOf(fetchImpl.mock.calls[2]);
    // RED today: requestContext() never fills deviceId, so no call carries the header
    expect(second['X-Device-Id']).toBe('01935a6e-1b2c-7d3e-8f90-abcdefabcdef');
    // RED today: the offset lives on the per-call ApiClient instance and dies with it
    expect(Number(third['X-Client-Clock-Offset-Ms'])).toBeGreaterThan(100_000);
    expect(Number(third['X-Client-Clock-Offset-Ms'])).toBeLessThan(140_000);
  });

  test('Sibling_F6: after a restart (fresh module, secret store intact) the device id header returns', async () => {
    // Developer adjustment (R1b fix round): a Response body is single-use; a reused instance throws "Body is
    // unusable" on the second read - each call gets a fresh Response
    const fetchImpl = jest.fn().mockImplementation(() => Promise.resolve(jsonResponse(200, { items: [] })));
    jest.resetModules();
    (globalThis as { fetch: unknown }).fetch = fetchImpl as unknown as typeof fetch;
    // the restart simulation plants the persisted id through the mock's own API (the vault is fresh after reset)
    const store = require('expo-secure-store') as typeof import('expo-secure-store');
    await store.setItemAsync('ww.auth.device_id', '01935a6e-1b2c-7d3e-8f90-abcdefabcdef');
    const session = require('../session') as SessionModule;

    await session.client().get('/api/v1/work/my');
    // one async hop is allowed for the lazy load; the second call must carry it at the latest
    await session.client().get('/api/v1/work/my');
    const last = headersOf(fetchImpl.mock.calls[fetchImpl.mock.calls.length - 1]);
    expect(last['X-Device-Id']).toBe('01935a6e-1b2c-7d3e-8f90-abcdefabcdef');
  });
});
