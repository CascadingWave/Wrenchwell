// Run 8 MR8-02 (QA Engineer, tests-first): the typed client's header contract, problem mapping, replay flag,
// captive-portal handling (F6) and the single 401-refresh-retry.
import { ApiClient, pathTemplate, type RequestContext, type TokenSource } from '../client';

const Context: RequestContext = { appVersion: '1.2.3', platform: 'android', deviceId: 'install-abc' };

type Call = { url: string; method: string; headers: Record<string, string>; body?: string };

function fetchStub(responses: Array<() => Response>): { fetch: typeof fetch; calls: Call[] } {
  const calls: Call[] = [];
  let i = 0;
  const impl = (async (url: RequestInfo | URL, init?: RequestInit) => {
    calls.push({
      url: String(url),
      method: init?.method ?? 'GET',
      headers: Object.fromEntries(Object.entries((init?.headers ?? {}) as Record<string, string>)),
      body: typeof init?.body === 'string' ? init.body : undefined,
    });
    const make = responses[Math.min(i, responses.length - 1)];
    i += 1;
    return make();
  }) as typeof fetch;
  return { fetch: impl, calls };
}

function json(status: number, body: unknown, headers?: Record<string, string>): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json', ...headers } });
}

function tokens(access: string | null, refresh: () => Promise<string | null>): TokenSource {
  return { access: () => access, refresh };
}

describe('request headers (MR8-02 / MR8-06 client side)', () => {
  test('every request carries X-App-Version, X-Client-Platform and the device id; bearer when present', async () => {
    const { fetch, calls } = fetchStub([() => json(200, { ok: true })]);
    const client = new ApiClient('http://x', Context, tokens('tok-1', async () => null), fetch);
    await client.get('/api/v1/work/my');

    expect(calls[0].headers['X-App-Version']).toBe('1.2.3');
    expect(calls[0].headers['X-Client-Platform']).toBe('android');
    expect(calls[0].headers['X-Device-Id']).toBe('install-abc');
    expect(calls[0].headers.Authorization).toBe('Bearer tok-1');
  });

  test('operation id and client time ride along when given; no bearer header without a token', async () => {
    const { fetch, calls } = fetchStub([() => json(201, {})]);
    const client = new ApiClient('http://x', Context, tokens(null, async () => null), fetch);
    await client.post('/api/v1/work-orders/w/time', { hours: 1 }, 'op-123', '2026-11-11T07:00:00Z');

    expect(calls[0].headers['X-Client-Operation-Id']).toBe('op-123');
    expect(calls[0].headers['X-Client-Time']).toBe('2026-11-11T07:00:00Z');
    expect(calls[0].headers.Authorization).toBeUndefined();
    expect(calls[0].body).toBe(JSON.stringify({ hours: 1 }));
  });

  test('the Date response header updates offsetMs (server minus device) and is sent on the next call', async () => {
    const serverDate = new Date(Date.now() + 120_000).toUTCString(); // server two minutes ahead
    const { fetch, calls } = fetchStub([() => json(200, {}, { Date: serverDate }), () => json(200, {})]);
    const client = new ApiClient('http://x', Context, tokens(null, async () => null), fetch);
    await client.get('/a');
    expect(client.offsetMs).toBeDefined();
    expect(client.offsetMs!).toBeGreaterThan(100_000);
    expect(client.offsetMs!).toBeLessThan(140_000);

    await client.get('/b');
    expect(Number(calls[1].headers['X-Client-Clock-Offset-Ms'])).toBeGreaterThan(100_000);
  });
});

describe('answers (problem mapping, replay, captive portal)', () => {
  test('problem+json is parsed with code and extensions; 426 surfaces minVersion and updateUrl', async () => {
    const { fetch } = fetchStub([
      () => json(426, {
        type: 'urn:wrenchwell:problem:app_update_required', title: 'App update required', status: 426,
        minVersion: '1.3.0', updateUrl: 'https://store.example/app',
      }),
    ]);
    const client = new ApiClient('http://x', Context, tokens('t', async () => null), fetch);
    const res = await client.post('/api/v1/work-orders/w/time', { hours: 1 });
    expect(res.kind).toBe('problem');
    if (res.kind === 'problem') {
      expect(res.status).toBe(426);
      expect(res.problem.type).toBe('urn:wrenchwell:problem:app_update_required');
      expect(res.problem.minVersion).toBe('1.3.0');
      expect(res.problem.updateUrl).toBe('https://store.example/app');
    }
  });

  test('Idempotent-Replayed: true marks the result as replayed', async () => {
    const { fetch } = fetchStub([() => json(200, { id: 'a' }, { 'Idempotent-Replayed': 'true' })]);
    const client = new ApiClient('http://x', Context, tokens('t', async () => null), fetch);
    const res = await client.post('/p', {});
    expect(res.kind).toBe('ok');
    if (res.kind === 'ok') expect(res.replayed).toBe(true);
  });

  test('F6: an HTML answer (captive portal) is a network failure, never a server answer', async () => {
    const { fetch } = fetchStub([
      () => new Response('<html><body>Hotel wifi sign-in</body></html>', { status: 200, headers: { 'Content-Type': 'text/html' } }),
    ]);
    const client = new ApiClient('http://x', Context, tokens('t', async () => null), fetch);
    const res = await client.get('/p');
    expect(res).toEqual({ kind: 'network', error: 'captive_portal' });
  });

  test('a thrown fetch is kind network with no retry storm', async () => {
    const calls: number[] = [];
    const failing = (async () => { calls.push(1); throw new TypeError('Network request failed'); }) as unknown as typeof fetch;
    const client = new ApiClient('http://x', Context, tokens('t', async () => null), failing);
    const res = await client.get('/p');
    expect(res.kind).toBe('network');
    expect(calls).toHaveLength(1);
  });
});

describe('401 refresh (F8)', () => {
  test('a 401 triggers exactly ONE refresh then a retry that succeeds', async () => {
    let refreshes = 0;
    let access = 'stale';
    const { fetch, calls } = fetchStub([() => json(401, {}), () => json(200, { ok: true })]);
    const client = new ApiClient('http://x', Context, {
      access: () => access,
      refresh: async () => { refreshes += 1; access = 'fresh'; return access; },
    }, fetch);

    const res = await client.get('/p');
    expect(res.kind).toBe('ok');
    expect(refreshes).toBe(1);
    expect(calls).toHaveLength(2);
    expect(calls[1].headers.Authorization).toBe('Bearer fresh');
  });

  test('a second 401 after the refreshed retry does NOT loop: one refresh, two requests, problem 401', async () => {
    let refreshes = 0;
    const { fetch, calls } = fetchStub([() => json(401, {}), () => json(401, {})]);
    const client = new ApiClient('http://x', Context, {
      access: () => 'tok',
      refresh: async () => { refreshes += 1; return 'tok2'; },
    }, fetch);

    const res = await client.get('/p');
    expect(res.kind).toBe('problem');
    if (res.kind === 'problem') expect(res.status).toBe(401);
    expect(refreshes).toBe(1);
    expect(calls).toHaveLength(2);
  });

  test('a failed refresh answers the original 401 without a retry', async () => {
    const { fetch, calls } = fetchStub([() => json(401, {})]);
    const client = new ApiClient('http://x', Context, tokens('tok', async () => null), fetch);
    const res = await client.get('/p');
    expect(res.kind).toBe('problem');
    expect(calls).toHaveLength(1);
  });
});

describe('log hygiene helper', () => {
  test('pathTemplate strips UUIDs and query strings out of logged paths', () => {
    expect(pathTemplate('/api/v1/work-orders/01935a6e-1b2c-7d3e-8f90-abcdefabcdef/time?x=1'))
      .toBe('/api/v1/work-orders/{id}/time');
  });
});

// ---------------------------------------------------------------- R1b-delta review fix round (appended, RED first)
// verify_3c8e7e6.md section 2, client half: when the refresh path is UNREACHABLE (TokenSource.refresh resolves the
// literal 'unreachable'), the 401 is a connectivity story, and the caller must see a NETWORK result so the queue
// retries (F6) instead of mapping to blocked_auth.
describe('F2 (client): a 401 whose refresh is unreachable surfaces a network result', () => {
  test('refresh unreachable -> kind network, no retry with a bogus bearer', async () => {
    const { fetch, calls } = fetchStub([() => json(401, {})]);
    const client = new ApiClient('http://x', Context, {
      access: () => 'stale',
      refresh: async () => 'unreachable' as unknown as string, // the contract under fix; today treated as a token
    }, fetch);

    const res = await client.get('/p'); // RED today: the client retries with "Bearer unreachable" or answers the 401 problem
    expect(res.kind).toBe('network');
    expect(calls.filter(c => c.headers.Authorization === 'Bearer unreachable')).toHaveLength(0);
  });
});
