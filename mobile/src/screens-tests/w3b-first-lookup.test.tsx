// DISCLOSED EDIT, W5 close-out QA: the asset case follows K8-89 (3) / K8-104 (Scan opens the Asset screen) - see the note at the case.
// Run 8 WIRING ROUND W3b finding (QA Engineer, tests first, RED): the FIRST of Scan or New opened after a fresh sign-in
// sees no downloaded assets ("Not downloaded" / "Not in your downloaded list"); the next screen opened finds them.
// Live evidence (dev_scratch/w3bqa/first-lookup.probe.log, the web target on 8082): 15 s after My day showed, the
// browser held NO store database at all and the phone had made no /mobile/sync call; the first sync pass started at the
// moment the first store-reading screen opened (trace: New tapped 14:08:58, first /sync/manifest 14:08:57.8).
// MECHANISM (sync/runtime.ts + app/scan.tsx + app/request-new.tsx, K8-88 W1 personal partitions):
//   (a) nothing builds the signed-in person's partition world at sign-in on a fresh app start: the session-started seam
//       only restarts a world when one already exists ("if (worlds.size > 0 ...) syncWorldAsync()"), and My day online
//       reads GET /scheduling/my-day, not the store. So the partition (and its engine, and the download) is first built by
//       whichever screen first calls syncWorldAsync() - Scan or New;
//   (b) that screen builds its asset code index ONCE, in its mount effect, from store.list('asset') right after
//       syncWorldAsync() resolves - while the brand-new engine's first pass is still downloading - and never re-reads it
//       (no engine.onPass subscription). The index stays empty; every lookup on that screen misses. The next screen
//       mounts after the pass landed and finds the asset.
// CONTRACT (either fix discharges it): after sign-in and a COMPLETED asset download into the signed-in person's partition,
// the first lookup screen opened resolves a downloaded asset code.
// REAL: sync/runtime (worlds, engine, pull), store/factory (the Jest per-user MemoryStore partitions), queue, the screens.
// FAKED (mock* factories only): the session seam (the API client answers like the server; sign-in = the session-started
// listeners awaited, exactly as auth/session signInAsync does), the device-secret client, keystore, router, camera, files.
import type { ComponentType } from 'react';
import type { LocalStore } from '../store/types';

// the testing library is required INSIDE each test (one React per fresh app start, after jest.resetModules); its own
// auto-cleanup hooks cannot register there, so this file unmounts in afterEach itself
process.env.RNTL_SKIP_AUTO_CLEANUP = 'true';

const mockUser: { id: string | null } = { id: null };
const mockStarted: Array<() => unknown> = [];
const mockBeforeChange: Array<() => unknown> = [];
const mockCalls: string[] = [];

const mockAsset = {
  id: '01a1cc78-790b-7161-b83c-9e90ed60f08e', rowVersion: 1, updatedAt: '2026-11-11T21:16:49.381Z',
  code: 'AST-000005', tag: 'AHU-01', name: 'Air handling unit 1',
  siteId: '01a1cc78-6589-7846-83b7-c9e935de3c83', locationId: '01a1cc78-754d-78de-8d89-363fa72f511b', status: 'in_service',
};

function mockAnswer(method: string, path: string): unknown {
  mockCalls.push(`${method} ${path}`);
  const ok = (b: unknown) => ({ kind: 'ok', status: 200, body: b, replayed: false });
  if (path.includes('/sync/manifest')) return ok({ workOrders: [], assets: [mockAsset.id], counts: [] });
  if (path.includes('/sync/changes')) {
    const collection = /[?&]collection=([a-z_]+)/.exec(path)?.[1] ?? '';
    return ok({ items: collection === 'asset' ? [mockAsset] : [], cursor: `c-${collection}` });
  }
  if (path.includes('/sync/fetch')) return ok({ items: [] });
  if (path.includes('/sync/reconcile')) return ok({ items: [] });
  return ok({});
}

jest.mock('../auth/session', () => ({
  __esModule: true,
  client: () => ({
    get: async (path: string) => mockAnswer('GET', path),
    post: async (path: string) => mockAnswer('POST', path),
    put: async (path: string) => mockAnswer('PUT', path),
    send: async (method: string, path: string) => mockAnswer(method, path),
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

/** The signed-in person's partition, from the REAL store factory (the same Jest MemoryStore the runtime opens). */
async function partitionAsync(): Promise<LocalStore> {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const { createStoreAsync } = require('../store/factory') as typeof import('../store/factory');
  return createStoreAsync({ userId: UserId });
}

async function downloadedAsync(): Promise<boolean> {
  const p = await partitionAsync();
  try {
    return (await p.list('asset')).some(r => r.id === mockAsset.id);
  } catch {
    return false; // not opened by anybody yet
  }
}

/** A fresh app start: no world in memory; the runtime loads at the sign-in submit (app/sign-in.tsx, lazy require). */
async function freshSignInAsync(): Promise<void> {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const runtime = require('../sync/runtime') as typeof import('../sync/runtime');
  expect(await runtime.previousUserWaitingAsync('acme', 'ops@x.test')).toBe(0); // the sign-in gate (nobody before)
  // auth/session signInAsync on success: beforeSessionChange, tokens accepted (the user is known), sessionStarted
  for (const cb of mockBeforeChange) await cb();
  mockUser.id = UserId;
  for (const cb of mockStarted) await cb();
}

/** The person stays on My day (online: it reads the API, not the store) for up to `ms` while a download may run. */
async function onMyDayAsync(ms: number): Promise<void> {
  const until = Date.now() + ms;
  while (Date.now() < until && !(await downloadedAsync())) await new Promise(r => setTimeout(r, 50));
}

let unmount: (() => void) | null = null;
let stopAll: (() => Promise<void>) | null = null;

beforeEach(() => {
  jest.resetModules(); // a fresh app start each test: no world, no partition (one React per test - all required below)
  mockUser.id = null;
  mockStarted.length = 0;
  mockBeforeChange.length = 0;
  mockCalls.length = 0;
});

afterEach(async () => {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const { act } = require('@testing-library/react-native') as typeof import('@testing-library/react-native');
  if (unmount !== null) await act(async () => { unmount!(); });
  unmount = null;
  for (const cb of mockBeforeChange) await cb(); // stops every engine (K8-66 1) so no tick outlives the test
  if (stopAll !== null) await stopAll();
  stopAll = null;
});

describe('W3b finding: the first lookup screen after a fresh sign-in resolves a downloaded asset', () => {
  test.each([
    ['Scan', '../app/scan'],
    ['New', '../app/request-new'],
  ])('%s opened first: after sign-in and a completed asset download, AST-000005 resolves', async (name, path) => {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const rtl = require('@testing-library/react-native') as typeof import('@testing-library/react-native');
    await freshSignInAsync();
    await onMyDayAsync(3_000); // (a) RED cause: today nothing downloads here - no world exists until a store screen opens
    // diagnostic only (never asserted - either fix is allowed): what the phone fetched while on My day
    console.info(`[w3b-first-lookup] ${name}: sync calls before the screen opened: ${mockCalls.filter(c => c.includes('/sync/')).length}; asset downloaded: ${await downloadedAsync()}`);

    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const Screen = (require(path) as { default: ComponentType }).default;
    const r = await rtl.render(<Screen />);
    unmount = r.unmount;
    // the asset download into the signed-in person's partition is COMPLETE before anything is looked up
    await rtl.waitFor(async () => expect(await downloadedAsync()).toBe(true), { timeout: 10_000 });
    await rtl.act(async () => { await new Promise(res => setTimeout(res, 100)); });

    const user = rtl.userEvent.setup();
    if (name === 'Scan') {
      await user.type(rtl.screen.getByTestId('ww-scan-code'), mockAsset.code);
      await user.press(rtl.screen.getByText('Look up'));
      // (b) RED today: "Not downloaded. Connect to look it up or pick from your list" - the index was read once, empty
      // DISCLOSED EDIT, W5 close-out QA (K8-89 (3), K8-104): a resolved asset now OPENS the Asset screen. Was:
      // findByText(`Asset ${code} found. Open it from its work order.`). Kept: it resolves (no "Not downloaded").
      const { router } = require('expo-router') as { router: { push: jest.Mock } }; // eslint-disable-line @typescript-eslint/no-require-imports
      await rtl.waitFor(() => expect(router.push).toHaveBeenCalledWith(`/asset/${mockAsset.id}`));
      expect(rtl.screen.queryByText(/Not downloaded/)).toBeNull();
    } else {
      await user.type(rtl.screen.getByTestId('ww-request-asset'), mockAsset.code);
      // (b) RED today: "Not in your downloaded list. Pick from list or type the details."
      expect(await rtl.screen.findByText(`${mockAsset.code} ${mockAsset.name}`)).toBeTruthy();
      expect(rtl.screen.queryByText(/Not in your downloaded list/)).toBeNull();
    }
  }, 30_000);
});
