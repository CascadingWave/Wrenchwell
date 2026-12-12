// Run 8 K8-127 (Developer, red-first; Gate 4 regression e2e-mobile/w6e2-damaged.spec.ts E2-17 failed live): MR8-11-AC5 on
// MY DAY, the screen the person lands on after sign-in. Observed live (dev_scratch/k8127/diagA1.log): the damaged web
// partition IS reopened, the damage IS detected (buildAsync throws StoreDamagedError) and the device report PUT carries
// storeDamaged: true - but My day swallowed the StoreDamagedError and its strip read "All synced, just now" from the
// server's my-day answer. A damaged store is never "All synced": the AC's words must show instead.
//
// REAL: sync/runtime (the world is built at sign-in), the store factory (Jest MemoryStore partition with the F12 seam
// simulateDamage), the My day screen, SyncStrip/StateLine. FAKED (mock* only): the session seam, device-secret client,
// keystore, router, camera, workstation (personal phone). Same scaffold as w4a-damaged-store.test.tsx.
import type { ComponentType } from 'react';
import type { MemoryStore } from '../store/memory';

process.env.RNTL_SKIP_AUTO_CLEANUP = 'true';

const mockUser: { id: string | null } = { id: null };
const mockStarted: Array<() => unknown> = [];
const mockBeforeChange: Array<() => unknown> = [];

function mockAnswer(path: string): unknown {
  const ok = (b: unknown) => ({ kind: 'ok', status: 200, body: b, replayed: false });
  if (path.includes('/sync/manifest')) return ok({ workOrders: [], assets: [], counts: [] });
  if (path.includes('/sync/changes')) return ok({ items: [], cursor: 'c-0' });
  if (path.includes('/sync/fetch') || path.includes('/sync/reconcile')) return ok({ items: [] });
  // the server answers My day: the list itself loads online - the damaged LOCAL store must still be said in words
  if (path.includes('/scheduling/my-day')) return ok({ items: [{ id: 'wo-1', number: 'WO-000001', title: 'Pump check', status: 'in_progress', dueLocalDate: '2026-11-14' }] });
  return ok({});
}

jest.mock('../auth/session', () => ({
  __esModule: true,
  client: () => ({
    get: async (path: string) => mockAnswer(path),
    post: async (path: string) => mockAnswer(path),
    put: async (path: string) => mockAnswer(path),
    send: async (_method: string, path: string) => mockAnswer(path),
  }),
  refreshAsync: async () => 'renewed',
  currentAccessToken: () => 'access-1',
  hasAccess: () => mockUser.id !== null,
  currentUserId: () => mockUser.id,
  signedInUserIdAsync: async () => mockUser.id,
  lastUserAsync: async () => null,
  personalUsersAsync: async () => (mockUser.id !== null ? [mockUser.id] : []),
  onSignedIn: () => () => undefined,
  onSignedOut: () => () => undefined,
  onSessionStarted: (cb: () => unknown) => { mockStarted.push(cb); return () => undefined; },
  onBeforeSessionChange: (cb: () => unknown) => { mockBeforeChange.push(cb); return () => undefined; },
  deviceRowIdAsync: async () => 'dev-row-9',
  requestContext: () => ({ appVersion: '1.2.0', platform: 'web', deviceId: 'dev-row-9' }),
  eraseDeviceKeysAsync: async () => undefined,
  uuidV7: () => '01a1d600-0000-7000-8000-000000000001',
}));
jest.mock('../device/secretClient', () => ({
  __esModule: true,
  deviceSecretSendAsync: async (method: string, path: string) =>
    method === 'GET' && path.endsWith('/status')
      ? { kind: 'ok', status: 200, body: { status: 'ok', finalSync: false, finalSyncWindowSeconds: 0 } }
      : { kind: 'ok', status: 200, body: {} },
}), { virtual: true });
jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { replace: jest.fn(), push: jest.fn(), back: jest.fn() },
  useLocalSearchParams: () => ({}),
  useFocusEffect: jest.fn(),
  Link: () => null,
}));
jest.mock('expo-camera', () => ({ __esModule: true, CameraView: () => null, useCameraPermissions: () => [{ granted: false }, jest.fn()] }));
jest.mock('expo-device', () => ({ __esModule: true, modelName: 'Pixel 9', osVersion: '16' }), { virtual: true });
jest.mock('../workstation', () => ({
  __esModule: true,
  MaxProfiles: 20,
  deviceModeCached: () => 'personal',
  workstation: () => ({ current: () => null }),
}));

const UserId = '01a1cc78-688c-7e3a-a371-58f2464f1e1d';
let unmount: (() => void) | null = null;

beforeEach(() => {
  jest.resetModules(); // a fresh app start: no world, no partition
  mockUser.id = null;
  mockStarted.length = 0;
  mockBeforeChange.length = 0;
});

afterEach(async () => {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const { act } = require('@testing-library/react-native') as typeof import('@testing-library/react-native');
  if (unmount !== null) await act(async () => { unmount!(); });
  unmount = null;
  for (const cb of mockBeforeChange) await cb(); // stops every engine (K8-66 1)
});

test('K8-127 MR8-11-AC5: My day with a damaged store says "Local data damaged: contact your administrator", never "All synced", and the file is kept', async () => {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const rtl = require('@testing-library/react-native') as typeof import('@testing-library/react-native');
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const { createStoreAsync } = require('../store/factory') as typeof import('../store/factory');
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const { newOp, entry } = require('../testing/r2Contract') as typeof import('../testing/r2Contract');

  const partition = await createStoreAsync({ userId: UserId }) as MemoryStore;
  await partition.open([]);
  const op = newOp('op-kept', 'wo-1', 'note');
  await partition.saveEntry(entry('e-kept'), { ...op, seq: 1, state: 'queued', attempts: 0 },
    { opId: op.opId, at: '2026-11-13T07:00:00.000Z', fromState: 'new', toState: 'queued' });
  partition.simulateDamage = true;
  const wipe = jest.spyOn(partition, 'wipe');

  // eslint-disable-next-line @typescript-eslint/no-require-imports
  require('../sync/runtime');
  for (const cb of mockBeforeChange) await cb();
  mockUser.id = UserId;
  for (const cb of mockStarted) await cb();

  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const MyDay = (require('../app/my-day') as { default: ComponentType }).default;
  const r = await rtl.render(<MyDay />);
  unmount = r.unmount;
  await rtl.act(async () => { await new Promise(res => setTimeout(res, 300)); });

  expect(await rtl.screen.findByText('WO-000001 - Pump check')).toBeTruthy(); // the server's list loaded (precondition)
  // RED before the fix: the strip read "All synced, just now" and the words were nowhere on the screen
  expect(rtl.screen.getAllByText(/Local data damaged: contact your administrator/).length).toBeGreaterThan(0);
  expect(rtl.screen.queryByText(/All synced/)).toBeNull();
  expect(wipe).not.toHaveBeenCalled();
  expect((await partition.getOp('op-kept'))?.state).toBe('queued');
}, 30_000);
