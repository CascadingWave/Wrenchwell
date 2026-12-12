// Run 8 R4b review fix K8-66 (5)+S2, (6)+S3, (8)+S7 (QA Engineer, tests first, RED against 80bec08).
//   (5)+S2 the active workstation user is PERSISTED in the keystore and restored at start (verify_80bec08 #5: module
//          memory only - after a restart B's work fell into the shared personal store); signOut() clears it for good;
//          a session on a workstation-mode device (badge OR email) sets it from GET /api/v1/auth/me (S2: an email
//          sign-in never set it, so the next person inherited A's partition).
//   (6)+S3 the idle sign-out is never disabled: the last known server value is persisted and used when the config
//          cannot be read (S3: the picker's failed read set it to null); with none ever read, 5 minutes (the seed).
//   (8)    removing a profile erases that profile's store key ww.store.key.<id>; a wipe erases every one (session).
// Real workstation module + real session over a memory keystore; the store factory is the Jest memory path.
// Every "restart" is jest.resetModules() + a fresh require over the SAME keystore (no React here).
import { load, memoryKeyValue, type WorkstationModule } from '../../testing/r4Contract';

const mockVault = new Map<string, string>();
jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async (k: string) => mockVault.get(k) ?? null),
  setItemAsync: jest.fn(async (k: string, v: string) => { mockVault.set(k, v); }),
  deleteItemAsync: jest.fn(async (k: string) => { mockVault.delete(k); }),
}));

const A = { userId: '0193a1b2-0000-7000-8000-00000000000a', displayName: 'Tess Technician' };
const B = { userId: '0193a1b2-0000-7000-8000-00000000000b', displayName: 'Rex Operator' };
const DeviceRow = '01935a6e-1b2c-7d3e-8f90-abcdefabcdef';

const fresh = () => {
  jest.resetModules();
  return load<WorkstationModule>('../index', 'K8-66');
};

function restoreOf(w: ReturnType<WorkstationModule['workstation']>): () => Promise<unknown> {
  const f = (w as { restoreAsync?: () => Promise<unknown> }).restoreAsync;
  if (typeof f !== 'function') throw new Error('not implemented: workstation().restoreAsync arrives in the K8-66 fix (5)');
  return () => f.call(w);
}

beforeEach(() => {
  mockVault.clear();
  jest.useRealTimers();
});

describe('K8-66 (5): the active workstation user survives a restart', () => {
  test('A signs in; after a restart the restored current user is A', async () => {
    await fresh().workstation().signIn(A);

    const w = fresh().workstation();
    await restoreOf(w)();
    expect(w.current()?.userId).toBe(A.userId);
  });

  test('a createWorkstation over the same storage restores the active user too', async () => {
    const storage = memoryKeyValue();
    // Developer fix (disclosed): this Jest config cannot run a dynamic import(), so the fixture requires the module instead
    const openStore = async () => { const { MemoryStore } = require('../../store/memory') as typeof import('../../store/memory'); const s = new MemoryStore(); await s.open([]); return s; };
    const m = fresh();
    await m.createWorkstation({ openStore, storage, idleMinutes: 5 }).signIn(B);

    const again = m.createWorkstation({ openStore, storage, idleMinutes: 5 });
    await restoreOf(again)();
    expect(again.current()?.userId).toBe(B.userId);
  });

  test('signOut() is persistent: after a restart nobody is restored', async () => {
    const w1 = fresh().workstation();
    await w1.signIn(A);
    const so = (w1 as { signOut?: () => unknown }).signOut;
    expect(typeof so).toBe('function');
    await so!.call(w1);
    await new Promise(r => setTimeout(r, 0));

    const w2 = fresh().workstation();
    await restoreOf(w2)();
    expect(w2.current()).toBeNull();
  });
});

describe('K8-66 S2: a session on a workstation-mode device sets the active user (badge or email)', () => {
  function json(status: number, body: unknown): Response {
    return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
  }

  function tokens(u: typeof A) {
    const iat = Math.floor(Date.now() / 1000);
    const payload = Buffer.from(JSON.stringify({ u: u.userId, d: DeviceRow, iat, exp: iat + 48 * 3600 }), 'utf8')
      .toString('base64').replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
    return { status: 'signed_in', tokens: {
      accessToken: `tok-${u.userId}`, accessExpiresAt: new Date(Date.now() + 900_000).toISOString(),
      refreshToken: 'r', refreshExpiresAt: new Date(Date.now() + 86_400_000).toISOString(),
      offlineGrant: payload + '.sig', offlineGrantExpiresAt: new Date(Date.now() + 86_400_000).toISOString(), deviceId: DeviceRow } };
  }

  test('an EMAIL sign-in on a workstation-mode device makes that user current (the next person never inherits A)', async () => {
    const m = fresh();
    await m.workstation().signIn(A);
    (m.workstation() as { signOut?: () => void }).signOut?.(); // A signed out from Settings
    (globalThis as { fetch: unknown }).fetch = (async (url: RequestInfo | URL) => {
      const u = String(url);
      if (u.includes('/mobile/auth/sign-in')) return json(200, tokens(B));
      if (u.endsWith('/api/v1/mobile/devices')) return json(200, { deviceId: DeviceRow, deviceSecret: 's' });
      if (u.includes('/api/v1/mobile/config')) return json(200, { mode: 'workstation', workstationIdleMinutes: 5, pushProvider: null });
      if (u.includes('/api/v1/auth/me')) return json(200, { user: { id: B.userId, name: B.displayName } });
      return json(200, {});
    }) as typeof fetch;
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const session = require('../../auth/session') as typeof import('../../auth/session');

    expect((await session.signInAsync('acme', 'rex@acme.test', 'correct horse')).status).toBe('signed_in');
    await new Promise(r => setTimeout(r, 10));

    expect(m.workstation().current()?.userId).toBe(B.userId); // RED at 80bec08: still null (or A)
  });
});

describe('K8-66 (6)+S3: the idle sign-out is never disabled', () => {
  test('with no config ever read the idle value is 5 minutes (never null)', () => {
    const w = fresh().workstation() as { idleMinutes?: () => number | null };
    expect(w.idleMinutes?.()).toBe(5);
  });

  test('a failed config read (null) keeps the last known value', async () => {
    const m = fresh();
    await m.setWorkstationIdleMinutes?.(7);
    await m.setWorkstationIdleMinutes?.(null);
    expect((m.workstation() as { idleMinutes?: () => number | null }).idleMinutes?.()).toBe(7);
  });

  test('after a restart, WITHOUT opening the picker, the restored user is signed out at the persisted minutes', async () => {
    jest.useFakeTimers({ now: Date.parse('2026-11-12T08:00:00Z') });
    const m1 = fresh();
    await m1.setWorkstationIdleMinutes?.(7);
    await m1.workstation().signIn(A);
    await jest.advanceTimersByTimeAsync(1);

    const m2 = fresh(); // restart: no picker, no config read
    const w = m2.workstation();
    await restoreOf(w)();
    expect(w.current()?.userId).toBe(A.userId);
    w.touch();
    jest.setSystemTime(Date.now() + 6 * 60_000 + 59_000);
    w.tick();
    expect(w.current()?.userId).toBe(A.userId);
    jest.setSystemTime(Date.now() + 1_000);
    w.tick();
    expect(w.current()).toBeNull(); // RED at 80bec08: minutes null after a restart -> tick() returns early
  });
});

describe('K8-66 (8)+S7: per-partition store keys never outlive their data', () => {
  const keyOf = (userId: string) => `ww.store.key.${userId.replace(/[^A-Za-z0-9-]/g, '')}`;

  test('removing a profile erases that profile\'s ww.store.key.<id>', async () => {
    const w = fresh().workstation();
    await w.signIn(B);
    mockVault.set(keyOf(B.userId), 'cd'.repeat(32)); // the partition's own key (native keystore)
    await w.signIn(A); // B is no longer the signed-in user
    const out = await w.removeProfile(B.userId);

    expect(out.ok).toBe(true);
    expect(mockVault.has(keyOf(B.userId))).toBe(false); // RED at 80bec08: the key stays
  });

  test('a wipe (eraseDeviceKeysAsync) erases EVERY ww.store.key.<id>', async () => {
    const w = fresh().workstation();
    await w.signIn(A);
    await w.signIn(B);
    mockVault.set(keyOf(A.userId), 'aa'.repeat(32));
    mockVault.set(keyOf(B.userId), 'bb'.repeat(32));
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const session = require('../../auth/session') as typeof import('../../auth/session');
    await session.eraseDeviceKeysAsync();

    expect([...mockVault.keys()].filter(k => k.startsWith('ww.store.key.'))).toEqual([]); // RED at 80bec08
  });
});
