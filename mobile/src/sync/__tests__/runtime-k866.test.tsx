// Run 8 R4b review fix K8-66 (1) + S1 (QA Engineer, tests first, RED against 80bec08): ATTRIBUTION on a shared device.
// An engine sends ONLY with the bearer of the user whose partition it is. A user switch first stops the previous
// user's engine AND waits for its in-flight pass before the next user's tokens are accepted; the previous user's
// unsent ops stay in their own partition and go out when they sign back in.
// verify_80bec08 #1/S1: A's drain loop keeps running after B's badge sign-in and client() reads B's token, so A's op
// is sent with B's bearer (a regulated signature or reading recorded as B's - Tier-1 class).
// End-to-end on purpose: the REAL session, the REAL runtime + queue + engine, the REAL workstation module and the REAL
// scr-mob-workstation screen; only the network (a fetch router), the keystore and the store files are faked. The
// assertion is the Authorization header of EVERY op send, grouped by the partition the op came from - so the fix
// passes wherever the Developer places the stop-and-await (session seam, screen or runtime).
// One module registry (a component re-required after resetModules would load a second React).
// DISCLOSED EDIT (QA Engineer, Run 8 Gate 4, R8-24 / K8-114 (2)): the workstation badge PIN is 6 digits minimum, so the
// fixture PIN is now 6 digits; the attribution assertions are unchanged.
import { act, render, screen, userEvent, waitFor } from '@testing-library/react-native';
import { MemoryStore } from '../../store/memory';
import { entry, newOp } from '../../testing/r2Contract';
import type { LocalStore } from '../../store/types';

const mockVault = new Map<string, string>();
jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async (k: string) => mockVault.get(k) ?? null),
  setItemAsync: jest.fn(async (k: string, v: string) => { mockVault.set(k, v); }),
  deleteItemAsync: jest.fn(async (k: string) => { mockVault.delete(k); }),
}));

const mockReplace = jest.fn();
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { replace: (...a: unknown[]) => mockReplace(...a), push: jest.fn(), back: jest.fn() },
  useLocalSearchParams: () => ({}),
  useFocusEffect: jest.fn(),
  Link: () => null,
  Redirect: () => null,
}));

jest.mock('expo-camera', () => ({ __esModule: true, CameraView: () => null, useCameraPermissions: () => [{ granted: false }, jest.fn()] }));
jest.mock('expo-device', () => ({ __esModule: true, modelName: 'Shop tablet', osVersion: '16' }));

const mockStores = new Map<string, MemoryStore>();
jest.mock('../../store/factory', () => ({
  __esModule: true,
  createStoreAsync: async (o?: { userId?: string }) => {
    const key = o?.userId ?? 'personal';
    let s = mockStores.get(key);
    if (s === undefined) { s = new ((jest.requireActual('../../store/memory') as typeof import('../../store/memory')).MemoryStore)(); mockStores.set(key, s); }
    return s;
  },
}));

const DeviceRow = '01935a6e-1b2c-7d3e-8f90-abcdefabcdef';
const A = { id: '0193a1b2-0000-7000-8000-00000000000a', name: 'Tess Technician', code: '7K3QH9M2XR4TV8N6PB5W', token: 'tok-A' };
const B = { id: '0193a1b2-0000-7000-8000-00000000000b', name: 'Rex Operator', code: '00000111112222233333', token: 'tok-B' };
const Pin = '482913'; // Was: '4829' - R8-24 / K8-114 (2): a 4-digit badge PIN no longer signs in on a workstation

function json(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
}

function tokensFor(u: typeof A) {
  const iat = Math.floor(Date.now() / 1000);
  const payload = Buffer.from(JSON.stringify({ u: u.id, d: DeviceRow, iat, exp: iat + 48 * 3600 }), 'utf8')
    .toString('base64').replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
  return {
    status: 'signed_in',
    tokens: {
      accessToken: u.token, accessExpiresAt: new Date(Date.now() + 900_000).toISOString(),
      refreshToken: `refresh-${u.token}`, refreshExpiresAt: new Date(Date.now() + 14 * 86_400_000).toISOString(),
      offlineGrant: payload + '.sig', offlineGrantExpiresAt: new Date(Date.now() + 48 * 3_600_000).toISOString(),
      deviceId: DeviceRow,
    },
  };
}

function header(init: RequestInit | undefined, name: string): string | undefined {
  const h = init?.headers;
  if (h === undefined) return undefined;
  if (typeof Headers !== 'undefined' && h instanceof Headers) return h.get(name) ?? undefined;
  const rec = h as Record<string, string>;
  const k = Object.keys(rec).find(x => x.toLowerCase() === name.toLowerCase());
  return k !== undefined ? rec[k] : undefined;
}

type OpSend = { opId: string | undefined; auth: string | undefined; path: string };
const opSends: OpSend[] = [];
let holdNextOp = false;
let releaseHeld: (() => void) | null = null;
let heldArrived = false;

(globalThis as { fetch: unknown }).fetch = (async (url: RequestInfo | URL, init?: RequestInit) => {
  const u = String(url);
  const auth = header(init, 'Authorization');
  if (u.includes('/api/v1/work-orders/')) {
    opSends.push({ opId: header(init, 'X-Client-Operation-Id'), auth, path: u });
    if (holdNextOp) {
      holdNextOp = false;
      heldArrived = true;
      await new Promise<void>(res => { releaseHeld = res; });
    }

    return json(201, {});
  }

  if (u.includes('/mobile/auth/badge')) {
    const body = JSON.parse(String(init?.body ?? '{}')) as { code?: string; pin?: string };
    if (body.pin !== Pin) return json(401, { status: 'failed' });
    return json(200, tokensFor(body.code === B.code ? B : A));
  }

  if (u.includes('/api/v1/auth/me')) {
    const who = auth === `Bearer ${B.token}` ? B : auth === `Bearer ${A.token}` ? A : null;
    return who === null ? json(401, {}) : json(200, { user: { id: who.id, name: who.name } });
  }

  if (u.endsWith('/api/v1/mobile/devices')) return json(200, { deviceId: DeviceRow, deviceSecret: 'secret-ws' });
  if (u.includes('/api/v1/mobile/config')) return json(200, { workstationIdleMinutes: 5, mode: 'workstation', pushProvider: null, autoLockSeconds: 120, pinFailures: 5, offlineSignInHours: 48 });
  if (u.includes('/sync/manifest')) return json(200, { workOrders: [] });
  if (u.includes('/sync/changes')) return json(200, { items: [], cursor: 'c0' });
  if (u.includes('/sync/reconcile')) return json(200, { items: [] });
  if (u.endsWith('/status') && (init?.method ?? 'GET') === 'GET') return json(200, { status: 'ok', finalSync: false, finalSyncWindowSeconds: 0 });
  return json(200, {});
}) as typeof fetch;

// eslint-disable-next-line import/first
import WorkstationScreen from '../../app/workstation';
// eslint-disable-next-line import/first
import { syncWorldAsync } from '../runtime';

afterAll(async () => {
  // stop every engine the scenario started (sign-out stops the loops; the queues are kept)
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  await (require('../../auth/session') as typeof import('../../auth/session')).signOutAsync().catch(() => undefined);
});

async function badgeInAsync(u: typeof A): Promise<void> {
  const before = mockReplace.mock.calls.filter(c => c[0] === '/my-day').length;
  const user = userEvent.setup();
  await user.type(await screen.findByTestId('ww-badge-code'), u.code);
  const next = screen.queryByText('Next');
  if (next !== null) await user.press(next);
  await user.type(await screen.findByTestId('ww-badge-pin'), Pin);
  await user.press(await screen.findByText('Continue'));
  return waitFor(() => expect(mockReplace.mock.calls.filter(c => c[0] === '/my-day').length).toBe(before + 1), { timeout: 10_000 });
}

describe('K8-66 (1)+S1: no op from A\'s partition is ever sent with B\'s bearer', () => {
  test('A badges in and queues 3; A\'s pass is in flight when B badges in; every A send carries A\'s bearer; A\'s rest goes out when A returns', async () => {
    const r = await render(<WorkstationScreen />);

    // A signs in through the real screen; a technician screen asks for the world
    await badgeInAsync(A);
    const worldA = await syncWorldAsync();
    const aOps = ['op-a-1', 'op-a-2', 'op-a-3'];
    for (const [i, id] of aOps.entries()) await worldA.queue.enqueue(entry(`e-${id}`), newOp(id, `wo-a${i}`));

    // A's pass is IN FLIGHT (its first send is held by the network) ...
    holdNextOp = true;
    const passA = worldA.engine.syncNow();
    await waitFor(() => expect(heldArrived).toBe(true), { timeout: 10_000 });

    // ... when B badges in at the same device
    const bSignIn = badgeInAsync(B);
    await act(async () => { await new Promise(res => setTimeout(res, 20)); });
    releaseHeld?.(); // the held send now answers; whatever A's pass does next must still be A's
    await bSignIn;
    await passA.catch(() => undefined);
    const worldB = await syncWorldAsync(); // B's screens ask for B's world
    await act(async () => { await new Promise(res => setTimeout(res, 50)); });

    const aSends = opSends.filter(s => s.opId !== undefined && aOps.includes(s.opId));
    expect(aSends.length).toBeGreaterThanOrEqual(1);
    for (const s of aSends) expect(s.auth).toBe(`Bearer ${A.token}`); // RED at 80bec08: A's drain continues on tok-B
    expect(worldB.store).not.toBe(worldA.store);
    expect((await worldB.queue.all()).map(op => op.opId).filter(id => aOps.includes(id))).toEqual([]);

    // A's unsent ops stay in A's partition ...
    const aLeft = (await worldA.queue.all()).filter(op => op.state !== 'applied').map(op => op.opId);
    for (const id of aLeft) expect(aOps).toContain(id);

    // ... and go out with A's bearer when A signs back in
    await badgeInAsync(A);
    const worldA2 = await syncWorldAsync();
    expect(worldA2.store).toBe(worldA.store); // A's own partition again
    await worldA2.engine.syncNow();
    await waitFor(async () => {
      const states = (await worldA2.queue.all()).filter(op => aOps.includes(op.opId)).map(op => op.state);
      expect(states.every(s => s === 'applied')).toBe(true);
    }, { timeout: 10_000 });
    for (const s of opSends.filter(x => x.opId !== undefined && aOps.includes(x.opId))) expect(s.auth).toBe(`Bearer ${A.token}`);

    await act(async () => { r.unmount(); });
  }, 60_000);
});
