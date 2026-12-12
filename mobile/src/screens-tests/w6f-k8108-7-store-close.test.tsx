// Run 8 GATE 4 FIX ROUND W6-F (QA Engineer, tests first, RED): K8-108 #7 (Confirmed on the web target, verify_882af6a #7). A
// DAMAGED store is opened and never closed before StoreDamagedError is thrown (sync/runtime.ts buildAsync ~:197-202; the same at
// otherPartitionsAsync ~:350-352), and the web store's IndexedDB connection has no onversionchange handler (store/web.ts openDb).
// So the wipe's deleteDatabase (deleteWebPartitionAsync) is BLOCKED, resolves on onblocked, and the partition - with its key in
// its own meta - survives the wipe until the tab closes, while the app shows the removed screen.
// REAL: store/web (WebStore, deleteWebPartitionAsync) over fake-indexeddb; sync/runtime buildAsync with the Jest store factory's
// per-user MemoryStore partition (its F12 seam simulateDamage makes open() answer damaged). FAKED: the session seam, the device
// secret client, the keystore, the workstation (personal phone).
// CONTRACT (for the implementer): (1) every connection openDb hands out closes itself on `versionchange`, so no leaked or still-open
// connection can block a deletion; (2) buildAsync (and otherPartitionsAsync) close the store BEFORE throwing StoreDamagedError /
// StoreBusyError / "partition not usable".
import 'fake-indexeddb/auto';

const mockUser: { id: string | null } = { id: null };
jest.mock('../auth/session', () => ({
  __esModule: true,
  client: () => ({ get: async () => ({ kind: 'network' }), post: async () => ({ kind: 'network' }), put: async () => ({ kind: 'network' }), send: async () => ({ kind: 'network' }) }),
  refreshAsync: async () => 'unreachable',
  hasAccess: () => mockUser.id !== null,
  currentUserId: () => mockUser.id,
  signedInUserIdAsync: async () => mockUser.id,
  lastUserAsync: async () => null,
  personalUsersAsync: async () => (mockUser.id !== null ? [mockUser.id] : []),
  onSignedIn: () => () => undefined,
  onSignedOut: () => () => undefined,
  onSessionStarted: () => () => undefined,
  onBeforeSessionChange: () => () => undefined,
  deviceRowIdAsync: async () => 'dev-row-w6f',
  requestContext: () => ({ appVersion: '1.2.0', platform: 'web', deviceId: 'dev-row-w6f' }),
  eraseDeviceKeysAsync: async () => undefined,
  uuidV7: () => '01a1d6f7-0000-7000-8000-000000000001',
}));
jest.mock('../device/secretClient', () => ({ __esModule: true, deviceSecretSendAsync: async () => ({ kind: 'network' }) }), { virtual: true });
jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));
jest.mock('expo-device', () => ({ __esModule: true, modelName: 'Pixel 9', osVersion: '16' }), { virtual: true });
jest.mock('../workstation', () => ({
  __esModule: true,
  MaxProfiles: 20,
  deviceModeCached: () => 'personal',
  workstation: () => ({ current: () => null }),
}));

const UserId = '01a1d6f7-688c-7e3a-a371-58f2464f1e7d';

async function databaseNames(): Promise<string[]> {
  return (await indexedDB.databases()).map(d => d.name ?? '');
}

describe('W6f K8-108 #7: an open or damaged store never blocks the wipe\'s delete', () => {
  test('web store: a connection still open when the wipe deletes the partition closes on versionchange, so the delete completes', async () => {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const { WebStore, deleteWebPartitionAsync } = require('../store/web') as typeof import('../store/web');
    const store = new WebStore({ userId: 'w6fX' });
    expect((await store.open([])).damaged).toBe(false);
    await store.put({ collection: 'note', id: 'n1', value: { text: 'synthetic' }, updatedAt: '2026-11-13T07:00:00.000Z' });
    expect(await databaseNames()).toContain('wrenchwell-web-store-w6fX'); // precondition

    // the store is NOT closed (the leaked connection of a damaged / unusable partition) - the wipe deletes it
    try {
      await deleteWebPartitionAsync('w6fX');
      await new Promise(r => setTimeout(r, 100));
      expect(await databaseNames()).not.toContain('wrenchwell-web-store-w6fX'); // RED today: the delete is blocked - the partition and its key survive
    } finally {
      await store.close(); // test hygiene: release the connection so a blocked delete finishes and Jest can exit
      await new Promise(r => setTimeout(r, 50));
    }
  });

  test('runtime: a damaged partition is closed before StoreDamagedError is thrown', async () => {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const { createStoreAsync } = require('../store/factory') as typeof import('../store/factory');
    const partition = await createStoreAsync({ userId: UserId }) as import('../store/memory').MemoryStore;
    partition.simulateDamage = true;
    const close = jest.spyOn(partition, 'close');
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const runtime = require('../sync/runtime') as typeof import('../sync/runtime');
    mockUser.id = UserId;
    await expect(runtime.syncWorldAsync()).rejects.toThrow(); // the damage is reported (W4a), the file kept
    expect(close).toHaveBeenCalled(); // RED today: buildAsync throws without store.close() - the connection leaks
  });
});
