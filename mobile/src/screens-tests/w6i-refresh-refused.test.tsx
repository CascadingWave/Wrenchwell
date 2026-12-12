// Run 8 W6-I (K8-116 (2), MOB-21-AC4) - Developer's own red-first test, DISCLOSED: a refused refresh (the server's 401 on
// /mobile/auth/refresh - a deactivated user, an ended session) must STOP: the refresh is never asked again with the same
// refused token (no loop), and the queue hands EVERY unsent entry to the quarantine intake (the server records the reason,
// user_deactivated) instead of parking it - the person reads "<n> entries are held for administrator review".
import { MemoryStore } from '../store/memory';
import { entry, newOp, type SendResult } from '../testing/r2Contract';
import type { IntakeOutcome } from '../queue';
import type { QueueOp } from '../store/types';

jest.mock('expo-secure-store', () => {
  const mockVault = new Map<string, string>();
  return {
    __esModule: true,
    WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
    getItemAsync: jest.fn(async (k: string) => mockVault.get(k) ?? null),
    setItemAsync: jest.fn(async (k: string, v: string) => { mockVault.set(k, v); }),
    deleteItemAsync: jest.fn(async (k: string) => { mockVault.delete(k); }),
  };
});

type SessionModule = typeof import('../auth/session');

function json(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
}

function tokens(suffix: string) {
  const now = Math.floor(Date.now() / 1000);
  const grant = Buffer.from(JSON.stringify({ u: 'u1', d: 'd1', iat: now, exp: now + 3600 })).toString('base64').replace(/=+$/, '');
  return {
    status: 'signed_in',
    tokens: {
      accessToken: `access-${suffix}`, accessExpiresAt: new Date(Date.now() + 900_000).toISOString(),
      refreshToken: `refresh-${suffix}`, refreshExpiresAt: new Date(Date.now() + 86_400_000).toISOString(),
      offlineGrant: `${grant}.sig`, offlineGrantExpiresAt: new Date(Date.now() + 3_600_000).toISOString(),
      deviceId: '01935a6e-1b2c-7d3e-8f90-abcdefabcdef',
    },
  };
}

async function signedInAsync(fetchImpl: jest.Mock): Promise<SessionModule> {
  jest.resetModules();
  (globalThis as { fetch: unknown }).fetch = ((url: RequestInfo | URL, init?: RequestInit) =>
    (String(url).includes('/api/v1/mobile/devices') ? Promise.resolve(json(200, { deviceId: 'dev-1' })) : fetchImpl(url, init))) as typeof fetch;
  const session = require('../auth/session') as SessionModule;
  expect((await session.signInAsync('acme', 'toni@acme.test', 'pw')).status).toBe('signed_in');
  return session;
}

const refreshCalls = (f: jest.Mock) => f.mock.calls.filter(c => String(c[0]).includes('/mobile/auth/refresh')).length;

describe('MOB-21-AC4: a refused refresh stops - no loop', () => {
  test('after the server refuses the refresh, later refreshes do not ask the server again with the refused token', async () => {
    const fetchImpl = jest.fn()
      .mockResolvedValueOnce(json(200, tokens('a')))
      .mockResolvedValue(json(401, { title: 'Sign in to continue.', status: 401 }));
    const session = await signedInAsync(fetchImpl);

    expect(await session.refreshAsync()).toBeNull();
    for (let i = 0; i < 5; i++) expect(await session.refreshAsync()).toBeNull();

    expect(refreshCalls(fetchImpl)).toBe(1);
    expect(session.refreshRefused()).toBe(true);
  });

  test('a new sign-in ends the refusal: its own refresh token is asked again', async () => {
    const fetchImpl = jest.fn()
      .mockResolvedValueOnce(json(200, tokens('a')))
      .mockResolvedValueOnce(json(401, { status: 401 }))
      .mockResolvedValueOnce(json(200, tokens('b')))
      .mockResolvedValueOnce(json(200, tokens('c')));
    const session = await signedInAsync(fetchImpl);
    expect(await session.refreshAsync()).toBeNull();
    expect((await session.signInAsync('acme', 'toni@acme.test', 'pw')).status).toBe('signed_in');
    expect(session.refreshRefused()).toBe(false);
    expect(await session.refreshAsync()).toBe('access-c');
    expect(refreshCalls(fetchImpl)).toBe(2);
  });
});

describe('MOB-21-AC4: a refused session hands EVERY unsent entry to the quarantine intake', () => {
  const unauthorized: SendResult = { kind: 'problem', status: 401, problem: { code: 'unauthenticated' } };

  test('three notes on one order (and one elsewhere) all reach the intake once; none is parked behind another', async () => {
    const { createQueue, heldForReviewWords } = require('../queue') as typeof import('../queue');
    const store = new MemoryStore();
    await store.open([]);
    let refreshes = 0;
    const intake = jest.fn(async (ops: QueueOp[]): Promise<IntakeOutcome> => ({ sent: ops.map(o => o.opId), failed: [] }));
    const q = createQueue({
      store, send: async () => unauthorized, intake, random: () => 0,
      refresh: async () => { refreshes++; return 'session_refused'; },
    });
    for (const id of ['n1', 'n2', 'n3']) await q.enqueue(entry(`e-${id}`), newOp(id, 'wo-1', 'note'));
    await q.enqueue(entry('e-t'), newOp('t1', 'wo-2', 'time_entry'));

    while ((await q.drainOnce()).sent > 0) { /* drain */ }

    expect(refreshes).toBe(1); // ONE refusal, never a loop
    expect(intake).toHaveBeenCalledTimes(1);
    expect(intake.mock.calls[0][0].map(o => o.opId).sort()).toEqual(['n1', 'n2', 'n3', 't1']);
    const all = await q.all();
    expect(all.every(o => o.state === 'quarantined')).toBe(true);
    expect(all.every(o => o.lastErrorCode === 'session_refused')).toBe(true);
    expect(heldForReviewWords(all)).toBe('4 entries are held for administrator review');
    expect(heldForReviewWords(all.slice(0, 1))).toBe('1 entry is held for administrator review');
    expect(heldForReviewWords([])).toBeNull();
  });
});
