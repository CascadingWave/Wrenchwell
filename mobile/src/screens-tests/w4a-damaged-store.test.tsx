// Run 8 WIRING ROUND W4a (QA Engineer, tests first, RED): a DAMAGED local store is shown, kept and reported - never a blank
// list (MR8-11-AC5; K8-85 audit item 9: "a damaged database is ignored: runtime.ts buildAsync checks only .busy").
// Jest, not Playwright (K8-87: Jest only where a browser cannot reach): a truncated database file cannot be produced
// through the live web export.
//
// REAL: sync/runtime (the signed-in person's world is built at sign-in, K8-94), the store factory (the Jest per-user
// MemoryStore partition, whose F12 seam simulateDamage makes open() answer {damaged: true}), the queue, the Sync screen.
// FAKED (mock* factories only): the session seam (sign-in = the session-started listeners), the device-secret client,
// keystore, router, camera, workstation (personal phone).
//
// Contract (MR8-11-AC5): "the damage is detected, the file is kept, a device error is reported and counted, and the user
// sees 'Local data damaged: contact your administrator' instead of a blank list". No mobile mockup draws this state - the
// AC's words are the contract. Asserted here: the words on the Sync screen (and no "All sent."), and the file kept (the
// partition is never wiped and its unsent entry is still there). The device-error report/count has no contracted route
// yet (device/report.ts has no field) - ruling owed; not asserted.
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

test('MR8-11-AC5: a damaged store shows "Local data damaged: contact your administrator" on the Sync screen, never a blank list, and the file is kept', async () => {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const rtl = require('@testing-library/react-native') as typeof import('@testing-library/react-native');
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const { createStoreAsync } = require('../store/factory') as typeof import('../store/factory');
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const { newOp, entry } = require('../testing/r2Contract') as typeof import('../testing/r2Contract');

  // the person's partition holds one unsent entry, then the file is damaged (truncated) before the next app start
  const partition = await createStoreAsync({ userId: UserId }) as MemoryStore;
  await partition.open([]);
  const op = newOp('op-kept', 'wo-1', 'note');
  await partition.saveEntry(entry('e-kept'), { ...op, seq: 1, state: 'queued', attempts: 0 },
    { opId: op.opId, at: '2026-11-13T07:00:00.000Z', fromState: 'new', toState: 'queued' });
  partition.simulateDamage = true;
  const wipe = jest.spyOn(partition, 'wipe');

  // sign-in on a fresh app start (auth/session signInAsync: beforeSessionChange, user known, sessionStarted)
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  require('../sync/runtime');
  for (const cb of mockBeforeChange) await cb();
  mockUser.id = UserId;
  for (const cb of mockStarted) await cb();

  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const SyncScreen = (require('../app/sync/index') as { default: ComponentType }).default;
  const r = await rtl.render(<SyncScreen />);
  unmount = r.unmount;
  await rtl.act(async () => { await new Promise(res => setTimeout(res, 200)); });

  // RED today: buildAsync ignores opened.damaged and carries on - the screen shows an ordinary (empty) list
  expect(await rtl.screen.findByText(/Local data damaged: contact your administrator/)).toBeTruthy();
  expect(rtl.screen.queryByText('All sent.')).toBeNull();
  // the file is KEPT (preserve-and-report): never wiped, the unsent entry still there for the administrator
  expect(wipe).not.toHaveBeenCalled();
  expect((await partition.getOp('op-kept'))?.state).toBe('queued');
}, 30_000);
