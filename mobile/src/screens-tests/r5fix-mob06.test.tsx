// Run 8 R5 review fix round (QA Engineer, tests first, RED) - MOB-06 reopened (K8-83; ACs 1, 3, 4; R8-22; D27) on the
// screens and the file store (the runtime download half is r5fix-runtime.test.tsx):
//   AC1  my day offline shows "Downloaded through 18 Nov, last updated 07:12" (from the download state).
//   M5   scr-mob-download shows the REAL storage used against the admin limit ("212 of 500 MB used" - mockup wording),
//        the mockup's Storage full state at the limit (R8-22), and Download more adds what fits: "Limit reached: 4 of 7
//        days added" - evicting nothing that is not a cached download (AC3).
//   AC4  ../sync/files evictAsync removes cached downloads ONLY, least recently used first; unsent photos and the queue
//        stay.
//   M7   the viewer's "Open document" hands the file to expo-sharing shareAsync - never Linking.openURL on file:// - and
//        stamps lastUsedMs (the LRU clock).
// expo-file-system and expo-sharing are mocked VIRTUALLY (K8-83 installs them). REAL MemoryStore + queue (r3bWorld).
// Pins: r5fixContract F-M6 M3-M7.
import { act, render, screen, userEvent, waitFor } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { Linking } from 'react-native';
import { newOp } from '../testing/r2Contract';
import {
  DownloadStateId, StorageFullCopy, downloadedThrough, load, usedLine, type DocumentFile, type DownloadState, type FilesModule,
} from '../testing/r5fixContract';
import { DocViewerId } from '../testing/r5bContract';
import { createWorldAsync, queuedAsync, wo, type World } from './r3bWorld';
import type { StoredRecord } from '../store/types';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

let mockParams: Record<string, string> = {};
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { push: jest.fn(), back: jest.fn(), replace: jest.fn() },
  useLocalSearchParams: () => mockParams,
  useFocusEffect: jest.fn(),
  Link: () => null,
}));

const mockGet = jest.fn();
jest.mock('../auth/session', () => ({
  __esModule: true,
  ...jest.requireActual('../auth/session'),
  hasAccess: () => true,
  sessionKind: () => 'password',
  client: () => ({
    get: (...a: unknown[]) => mockGet(...a),
    post: jest.fn(async () => ({ kind: 'network', error: 'offline' })),
    send: jest.fn(async () => ({ kind: 'network', error: 'offline' })),
  }),
}));

let mockWorld: World;
jest.mock('../sync/runtime', () => ({ __esModule: true, syncWorldAsync: async () => mockWorld }));

jest.mock('expo-file-system', () => ({
  __esModule: true,
  documentDirectory: 'file:///data/ww/',
  cacheDirectory: 'file:///cache/ww/',
  makeDirectoryAsync: jest.fn(async () => undefined),
  downloadAsync: jest.fn(async (_u: string, localUri: string) => ({ uri: localUri, status: 200, headers: {} })),
  getInfoAsync: jest.fn(async (localUri: string) => ({ exists: true, isDirectory: false, uri: localUri, size: 1_048_576 })),
  deleteAsync: jest.fn(async () => undefined),
}), { virtual: true });
jest.mock('expo-file-system/legacy', () => jest.requireMock('expo-file-system'), { virtual: true });
jest.mock('expo-sharing', () => ({
  __esModule: true,
  isAvailableAsync: jest.fn(async () => true),
  shareAsync: jest.fn(async () => undefined),
}), { virtual: true });

const fs = () => jest.requireMock('expo-file-system') as { deleteAsync: jest.Mock; downloadAsync: jest.Mock };
const sharing = () => jest.requireMock('expo-sharing') as { shareAsync: jest.Mock };

const myDay = () => load<{ default: ComponentType }>('../app/my-day', 'MOB-06-AC1').default;
const download = () => load<{ default: ComponentType }>('../app/settings/download', 'MOB-06-AC3 / R8-22').default;
const viewer = () => load<{ default: ComponentType }>('../app/wo/[id]/doc/[docId]', 'MOB-06 / d0850a7 #3').default;
const files = () => load<FilesModule>('../sync/files', 'MOB-06-AC4 (K8-83)');

function docRecord(id: string, mb: number, lastUsedMs: number, name = `${id}.pdf`): StoredRecord {
  const value: DocumentFile = { name, mime: 'application/pdf', localUri: `file:///data/ww/${id}.pdf`, mb, lastUsedMs };
  return { collection: 'document', id, value, updatedAt: '2026-11-12T06:58:00.000Z' };
}

function stateRecord(s: DownloadState): StoredRecord {
  return { collection: DownloadStateId.collection, id: DownloadStateId.id, value: s, updatedAt: s.lastUpdatedAt };
}

const photo = (id: string): StoredRecord => ({ collection: 'photo', id, value: { localUri: `file:///data/ww/photos/${id}.jpg`, sent: false }, updatedAt: '2026-11-12T06:58:00.000Z' });
const LastUpdated = '2026-11-12T07:12:00.000Z';
const Horizon: DownloadState = { through: '2026-11-18', lastUpdatedAt: LastUpdated, horizonDays: 7, mbPerDay: 5 };

function configAnswer(limit = 500): void {
  mockGet.mockReset().mockImplementation(async (path: string) => {
    if (path.includes('/mobile/config')) return { kind: 'ok', status: 200, replayed: false, body: { horizonDays: 7, storageLimitMb: limit } };
    if (path.includes('/documents/offline-marked')) return { kind: 'ok', status: 200, replayed: false, body: { items: [] } };
    return { kind: 'network', error: 'offline' };
  });
}

beforeEach(() => {
  mockParams = {};
  fs().deleteAsync.mockClear();
  sharing().shareAsync.mockClear();
  configAnswer();
});

describe('MOB-06-AC1: my day offline says how far the download reaches and how old it is', () => {
  test('"Downloaded through 18 Nov, last updated 07:12" with the downloaded orders', async () => {
    mockGet.mockReset().mockResolvedValue({ kind: 'network', error: 'offline' });
    const orders = Array.from({ length: 11 }, (_, i) => wo(`wo-${i + 1}`, { number: `WO-0012${String(i + 10)}` }));
    mockWorld = await createWorldAsync([...orders, stateRecord(Horizon)]);
    const D = myDay();
    const r = await render(<D />);
    expect(await screen.findByText(/WO-001210/)).toBeTruthy();
    // RED today: my day shows only "as of <time> (downloaded)"
    expect(screen.getByText(downloadedThrough(Horizon.through, LastUpdated))).toBeTruthy();
    await act(async () => { r.unmount(); });
  });
});

describe('MOB-06 scr-mob-download: real storage accounting, the limit and Download more', () => {
  test('used is the sum of the downloaded files: "212 of 500 MB used"', async () => {
    mockWorld = await createWorldAsync([docRecord('d1', 150, 1), docRecord('d2', 62, 2), stateRecord(Horizon)]);
    const S = download();
    await render(<S />);
    expect(await screen.findByText(usedLine(212, 500))).toBeTruthy(); // RED today: storage used is hard-coded 0
  });

  test('R8-22: at the limit the screen says so (mockup Storage full) and that unsent entries are never removed', async () => {
    mockWorld = await createWorldAsync([docRecord('d1', 500, 1), stateRecord({ ...Horizon, limitReached: true })]);
    const S = download();
    await render(<S />);
    expect(await screen.findByText(StorageFullCopy.title)).toBeTruthy();
    expect(screen.getByText(new RegExp(StorageFullCopy.never.replace(/\./g, '\\.')))).toBeTruthy();
    expect(screen.getByText(usedLine(500, 500))).toBeTruthy();
  });

  test('AC3: 480 of 500 MB used, Download more: "Limit reached: 4 of 7 days added"; the queue and photos stay', async () => {
    mockWorld = await createWorldAsync([
      docRecord('d1', 300, 1), docRecord('d2', 180, 2), stateRecord(Horizon), photo('p1'), photo('p2'), photo('p3'),
    ]);
    await mockWorld.queue.enqueue({ collection: 'note', id: 'n1', value: { text: 'x' }, updatedAt: '2026-11-12T07:00:00.000Z' }, newOp('op-1', 'wo-1'));
    const S = download();
    await render(<S />);
    const user = userEvent.setup();
    await user.press(await screen.findByText('Download more work'));
    // RED today: the plan runs on usedMb 0, so all 7 days "fit" and nothing is said about the limit
    expect(await screen.findByText('Limit reached: 4 of 7 days added')).toBeTruthy();
    await waitFor(async () => {
      const s = (await mockWorld.store.get(DownloadStateId.collection, DownloadStateId.id))?.value as DownloadState;
      expect(s.requestedDays).toBe(11); // the horizon is extended by what fits
    });
    expect(await queuedAsync(mockWorld)).toHaveLength(1);
    expect(await mockWorld.store.list('photo')).toHaveLength(3);
    expect(await mockWorld.store.list('document')).toHaveLength(2);
    expect(fs().deleteAsync).not.toHaveBeenCalled();
  });
});

describe('MOB-06-AC4: eviction removes cached downloads only, least recently used first', () => {
  test('evictAsync(store, 40) removes doc-old then doc-mid; the 3 unsent photos and the queue remain', async () => {
    mockWorld = await createWorldAsync([
      docRecord('doc-old', 30, 10), docRecord('doc-new', 30, 99), docRecord('doc-mid', 30, 50),
      photo('p1'), photo('p2'), photo('p3'), wo('wo-1', {}),
    ]);
    await mockWorld.queue.enqueue({ collection: 'note', id: 'n1', value: { text: 'x' }, updatedAt: '2026-11-12T07:00:00.000Z' }, newOp('op-1', 'wo-1'));

    const evicted = await files().evictAsync(mockWorld.store, 40); // RED today: no file-storage module exists
    expect(evicted).toEqual(['doc-old', 'doc-mid']);
    expect(fs().deleteAsync.mock.calls.map(c => String(c[0])).sort()).toEqual(['file:///data/ww/doc-mid.pdf', 'file:///data/ww/doc-old.pdf']);
    expect(await mockWorld.store.get('document', 'doc-old')).toBeUndefined();
    expect(await mockWorld.store.get('document', 'doc-mid')).toBeUndefined();
    expect(await mockWorld.store.get('document', 'doc-new')).toBeDefined();
    expect(await mockWorld.store.list('photo')).toHaveLength(3);
    expect(await mockWorld.store.get('work_order', 'wo-1')).toBeDefined();
    expect(await queuedAsync(mockWorld)).toHaveLength(1);
  });

  test('when the cache cannot free enough, only cached downloads go - never a photo or an entry', async () => {
    mockWorld = await createWorldAsync([docRecord('doc-1', 5, 1), photo('p1'), photo('p2'), photo('p3')]);
    await mockWorld.queue.enqueue({ collection: 'note', id: 'n1', value: { text: 'x' }, updatedAt: '2026-11-12T07:00:00.000Z' }, newOp('op-1', 'wo-1'));
    expect(await files().evictAsync(mockWorld.store, 500)).toEqual(['doc-1']);
    expect(await mockWorld.store.list('photo')).toHaveLength(3);
    expect(await queuedAsync(mockWorld)).toHaveLength(1);
  });
});

describe('MOB-06 viewer (d0850a7 #3): Open document hands the file to the phone through expo-sharing', () => {
  test('shareAsync(localUri) is called - never Linking.openURL on file:// - and lastUsedMs is stamped', async () => {
    const openUrl = jest.spyOn(Linking, 'openURL').mockResolvedValue(undefined);
    mockWorld = await createWorldAsync([
      wo('wo-1', { documents: [{ id: 'doc-2', name: 'SDS bearing grease.pdf', offline: true }] }),
      docRecord('doc-2', 1, 1, 'SDS bearing grease.pdf'),
    ]);
    mockParams = { id: 'wo-1', docId: 'doc-2' };
    const V = viewer();
    await render(<V />);
    await screen.findByTestId(DocViewerId);
    const user = userEvent.setup();
    const before = Date.now();
    await user.press(screen.getByText('Open document'));

    await waitFor(() => expect(sharing().shareAsync).toHaveBeenCalled()); // RED today: Linking.openURL(file://...)
    expect(sharing().shareAsync.mock.calls[0][0]).toBe('file:///data/ww/doc-2.pdf');
    expect(openUrl).not.toHaveBeenCalled();
    await waitFor(async () => {
      const v = (await mockWorld.store.get('document', 'doc-2'))?.value as DocumentFile;
      expect(v.lastUsedMs).toBeGreaterThanOrEqual(before);
    });
    openUrl.mockRestore();
  });
});
