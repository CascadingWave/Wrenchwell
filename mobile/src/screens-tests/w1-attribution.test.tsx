// Run 8 WIRING ROUND W1 (QA Engineer, tests first, RED): attribution on a PERSONAL phone (K8-85 item 3; audit MR8-17-AC3,
// MOB-18 note; ops/builders.ts baseOp userId 'me', sign.tsx signer 'me', runtime.ts createStoreAsync() with no userId).
// The live half is e2e-mobile/w1-shared-phone.spec.ts; this file pins what the e2e cannot see from outside the phone:
//   (1) every queued op carries the REAL signed-in user's id (the offline grant's `u` / GET /auth/me), never 'me' -
//       driven through the REAL scr-mob-signin, the REAL scr-mob-notes and scr-mob-closeout screens;
//   (2) a personal phone gives each signed-in person their OWN store partition (createStoreAsync({userId})), so A's
//       queue and records are never B's.
// End-to-end inside the app on purpose (runtime-k866.test.tsx pattern): the REAL session, runtime, queue and screens;
// only the network (a fetch router), the keystore and the store files are faked. Personal mode (mobile/config).
import { act, render, screen, userEvent, waitFor } from '@testing-library/react-native';
import { MemoryStore } from '../store/memory';

const mockVault = new Map<string, string>();
jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async (k: string) => mockVault.get(k) ?? null),
  setItemAsync: jest.fn(async (k: string, v: string) => { mockVault.set(k, v); }),
  deleteItemAsync: jest.fn(async (k: string) => { mockVault.delete(k); }),
}));

let mockParams: Record<string, string> = {};
const mockReplace = jest.fn();
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { replace: (...a: unknown[]) => mockReplace(...a), push: jest.fn(), back: jest.fn() },
  useLocalSearchParams: () => mockParams,
  useFocusEffect: jest.fn(),
  Link: () => null,
  Redirect: () => null,
}));

jest.mock('expo-camera', () => ({ __esModule: true, CameraView: () => null, useCameraPermissions: () => [{ granted: false }, jest.fn()] }));
jest.mock('expo-device', () => ({ __esModule: true, modelName: 'Pixel 9', osVersion: '16' }));

const mockStoreCalls: (string | null)[] = [];
const mockStores = new Map<string, MemoryStore>();
jest.mock('../store/factory', () => ({
  __esModule: true,
  createStoreAsync: async (o?: { userId?: string }) => {
    mockStoreCalls.push(o?.userId ?? null);
    const key = o?.userId ?? 'personal';
    let s = mockStores.get(key);
    if (s === undefined) { s = new ((jest.requireActual('../store/memory') as typeof import('../store/memory')).MemoryStore)(); mockStores.set(key, s); }
    return s;
  },
}));

const DeviceRow = '01935a6e-1b2c-7d3e-8f90-abcdefabcd01';
const A = { id: '0193a1b2-0000-7000-8000-0000000000a1', name: 'Tess Technician', email: 'tess@northgate.example', token: 'tok-A' };
const B = { id: '0193a1b2-0000-7000-8000-0000000000b2', name: 'Rex Fitter', email: 'rex@northgate.example', token: 'tok-B' };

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

let workOrdersReachable = false; // the op routes answer only when a test lets them (otherwise the ops stay queued)

(globalThis as { fetch: unknown }).fetch = (async (url: RequestInfo | URL, init?: RequestInit) => {
  const u = String(url);
  const auth = header(init, 'Authorization');
  if (u.includes('/api/v1/work-orders/') || u.includes('/api/v1/signatures')) {
    if (!workOrdersReachable) throw new TypeError('Network request failed');
    return json(201, {});
  }

  if (u.includes('/mobile/auth/sign-in')) {
    const body = JSON.parse(String(init?.body ?? '{}')) as { email?: string };
    return json(200, tokensFor(body.email === B.email ? B : A));
  }

  if (u.includes('/api/v1/auth/me')) {
    const who = auth === `Bearer ${B.token}` ? B : auth === `Bearer ${A.token}` ? A : null;
    return who === null ? json(401, {}) : json(200, { user: { id: who.id, name: who.name } });
  }

  if (u.endsWith('/api/v1/mobile/devices')) return json(200, { deviceId: DeviceRow, deviceSecret: 'secret-personal' });
  if (u.includes('/api/v1/mobile/config')) return json(200, { mode: 'personal', pushProvider: null, autoLockSeconds: 300, pinFailures: 5, offlineSignInHours: 48 });
  if (u.includes('/sync/manifest')) return json(200, { workOrders: [] });
  if (u.includes('/sync/changes')) return json(200, { items: [], cursor: 'c0' });
  if (u.includes('/sync/reconcile')) return json(200, { items: [] });
  if (u.endsWith('/status') && (init?.method ?? 'GET') === 'GET') return json(200, { status: 'ok', finalSync: false, finalSyncWindowSeconds: 0 });
  return json(200, {});
}) as typeof fetch;

// eslint-disable-next-line import/first
import SignIn from '../app/sign-in';
// eslint-disable-next-line import/first
import Notes from '../app/wo/[id]/notes';
// eslint-disable-next-line import/first
import Closeout from '../app/wo/[id]/closeout';
// eslint-disable-next-line import/first
import { signOutAsync } from '../auth/session';
// eslint-disable-next-line import/first
import { syncWorldAsync } from '../sync/runtime';

afterAll(async () => { await signOutAsync().catch(() => undefined); });

/** The REAL scr-mob-signin: organization, email, password, Sign in (the fetch router answers signed_in for the email). */
async function signInThroughScreenAsync(u: typeof A): Promise<void> {
  const before = mockReplace.mock.calls.length;
  const r = await render(<SignIn />);
  const user = userEvent.setup();
  await user.type(screen.getByTestId('ww-org'), 'northgate');
  await user.type(screen.getByTestId('ww-email'), u.email);
  await user.type(screen.getByTestId('ww-password'), 'synthetic-pass-1');
  await user.press(screen.getByTestId('ww-sign-in'));
  await waitFor(() => expect(mockReplace.mock.calls.length).toBeGreaterThan(before), { timeout: 10_000 });
  await act(async () => { r.unmount(); });
}

describe('W1 (2): a personal phone gives each signed-in person their own store partition', () => {
  test('A and then B on one install open different stores, each opened for its own user id', async () => {
    await signInThroughScreenAsync(A);
    const worldA = await syncWorldAsync();
    workOrdersReachable = true; // nothing waits for A, so B is not refused (MR8-17-AC3 is the e2e's half)
    await worldA.engine.syncNow().catch(() => undefined);
    await signOutAsync();
    workOrdersReachable = false;

    await signInThroughScreenAsync(B);
    const worldB = await syncWorldAsync();
    expect(mockStoreCalls).toContain(A.id); // RED today: the personal store is opened with no userId (runtime.ts:100)
    expect(mockStoreCalls).toContain(B.id);
    expect(worldB.store).not.toBe(worldA.store);
    await signOutAsync();
  }, 60_000);
});

describe('W1 (1): every queued op carries the real signed-in user id, never the placeholder "me"', () => {
  test('a note saved on scr-mob-notes and a closeout sent on scr-mob-closeout carry A\'s id', async () => {
    await signInThroughScreenAsync(A);
    const user = userEvent.setup();

    mockParams = { id: 'wo-attr-1' };
    const notes = await render(<Notes />);
    await user.press(screen.getByText('Add note'));
    await user.type(screen.getByTestId('ww-note-text'), 'Seal weeping at drive end');
    await user.press(screen.getByText('Save note'));
    expect(await screen.findByText('Saved on this device, not yet sent')).toBeTruthy();
    await act(async () => { notes.unmount(); });

    mockParams = { id: 'wo-attr-2' };
    const closeout = await render(<Closeout />);
    await user.press(await screen.findByText('Use usual result'));
    await user.press(screen.getByText('Send'));
    await waitFor(async () => {
      const { queue } = await syncWorldAsync();
      expect((await queue.all()).some(op => op.recordKey === 'wo-attr-2')).toBe(true);
    }, { timeout: 10_000 });
    await act(async () => { closeout.unmount(); });

    const { queue } = await syncWorldAsync();
    const mine = (await queue.all()).filter(op => op.recordKey === 'wo-attr-1' || op.recordKey === 'wo-attr-2');
    expect(mine.map(op => op.kind).sort()).toEqual(['closeout', 'note']);
    for (const op of mine) expect(op.userId).toBe(A.id); // RED today: 'me' (ops/builders.ts baseOp)
  }, 60_000);
});
