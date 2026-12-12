// Run 8 R5 review fix round (QA Engineer, tests first, RED) over the RUNNING runtime (src/sync/runtime.ts: a REAL
// MemoryStore under the REAL queue/engine/pull; the session client mocked - the runtime-a3.test.ts shape):
//   a2 (verify_c3bc098 #2): every manifest id of work_order, asset and count the device does not hold is fetched
//      (POST /api/v1/mobile/sync/fetch) - an order assigned, or an asset/count granted, WITHOUT its own row changing
//      still reaches the device. An id already held is never asked.
//   a3 (verify_c3bc098 #3): asset and count records no longer named by their manifest leave the device (site scope).
//   MOB-06 (K8-83, R8-22): after the pass the marked documents, the jobs' SDS and the order attachments are files on the
//      device ('document' records {name, mime, localUri, mb, lastUsedMs}); the download state records the horizon; at
//      the storage limit downloading stops.
// expo-file-system is mocked VIRTUALLY on both its main and its '/legacy' path (SDK 58: downloadAsync lives in legacy).
// Pins: r5fixContract F-a2, F-a3, F-M6 M1-M3.
import { MemoryStore } from '../store/memory';
import type { LocalStore } from '../store/types';
import { WoId, serverAssetRow, serverCountRow, serverWorkOrderRow } from '../testing/r5Contract';
import { DownloadStateId, Mb, type DocumentFile, type DownloadState, type ManifestBody } from '../testing/r5fixContract';

type Call = { method: string; path: string; body?: unknown };
const mockCalls: Call[] = [];
const mockSignedOutCbs: Array<() => unknown> = [];
const mockServer: {
  manifest: ManifestBody;
  changes: Record<string, unknown[]>;
  fetchable: Record<string, Record<string, unknown>>;
  config: Record<string, unknown>;
} = { manifest: {} as ManifestBody, changes: {}, fetchable: {}, config: {} };

function mockAnswer(method: string, path: string, body?: unknown): unknown {
  mockCalls.push({ method, path, body });
  const ok = (b: unknown) => ({ kind: 'ok', status: 200, body: b, replayed: false });
  if (path.includes('/sync/manifest')) return ok(mockServer.manifest);
  if (path.includes('/sync/changes')) {
    const collection = /[?&]collection=([a-z_]+)/.exec(path)?.[1] ?? '';
    return ok({ items: mockServer.changes[collection] ?? [], cursor: `c-${collection}` });
  }
  if (path.includes('/sync/fetch')) {
    const b = body as { collection?: string; ids?: string[] } | undefined;
    const pool = mockServer.fetchable[b?.collection ?? ''] ?? {};
    return ok({ items: (b?.ids ?? []).filter(id => pool[id] !== undefined).map(id => pool[id]) });
  }
  if (path.includes('/mobile/config')) return ok(mockServer.config);
  if (path.includes('/sync/reconcile')) return ok({ items: [] });
  return ok({});
}

jest.mock('../auth/session', () => ({
  __esModule: true,
  client: () => ({
    get: async (path: string) => mockAnswer('GET', path),
    post: async (path: string, body?: unknown) => mockAnswer('POST', path, body),
    put: async (path: string, body?: unknown) => mockAnswer('PUT', path, body),
    send: async (method: string, path: string, o?: { body?: unknown }) => mockAnswer(method, path, o?.body),
  }),
  refreshAsync: async () => 'renewed',
  accessToken: () => 'access-1',
  currentAccessToken: () => 'access-1',
  onSignedIn: jest.fn(),
  onSignedOut: (cb: () => unknown) => { mockSignedOutCbs.push(cb); },
  deviceRowIdAsync: async () => 'dev-row-9',
  requestContext: () => ({ appVersion: '1.2.0', platform: 'ios', deviceId: 'dev-row-9' }),
  eraseDeviceKeysAsync: async () => undefined,
  hasAccess: () => true,
}));

jest.mock('../device/secretClient', () => ({
  __esModule: true,
  deviceSecretSendAsync: async (method: string, path: string) =>
    method === 'GET' && path.endsWith('/status')
      ? { kind: 'ok', status: 200, body: { status: 'ok', finalSync: false, finalSyncWindowSeconds: 0 } }
      : { kind: 'ok', status: 200, body: {} },
}), { virtual: true });

jest.mock('expo-device', () => ({ __esModule: true, modelName: 'Pixel 9', osVersion: '16' }), { virtual: true });
jest.mock('expo-router', () => ({ __esModule: true, router: { replace: jest.fn(), push: jest.fn() } }));

// K8-83: expo-file-system (legacy API) - downloadAsync writes nothing real; getInfoAsync answers the mocked size
// W1 D7 disclosed edit (QA, K8-88 round): the download is now sealed (download -> <file>.enc.part -> AES-GCM -> <file>.enc),
// which reads and writes the bytes. The fake disk therefore also keeps CONTENT (base64) next to the mocked size:
// downloadAsync writes a small synthetic payload, readAsStringAsync / writeAsStringAsync move base64 in and out (the
// w1-documents-d7.test.tsx shape), a written file's size is its byte length, and deleteAsync drops both. The size the
// pass measures is still the mocked one (it is read from the downloaded .part before sealing). No assertion changed.
jest.mock('expo-file-system', () => {
  const mockFiles = new Map<string, number>();
  const mockContent = new Map<string, string>();
  const enc = (o?: { encoding?: string }) => (o?.encoding ?? 'utf8').toLowerCase();
  return {
    __esModule: true,
    documentDirectory: 'file:///data/ww/',
    cacheDirectory: 'file:///cache/ww/',
    EncodingType: { Base64: 'base64', UTF8: 'utf8' },
    __files: mockFiles,
    __nextSize: { bytes: 2 * 1_048_576 },
    makeDirectoryAsync: jest.fn(async () => undefined),
    downloadAsync: jest.fn(async (_url: string, localUri: string) => {
      const size = (jest.requireMock('expo-file-system') as { __nextSize: { bytes: number } }).__nextSize.bytes;
      mockFiles.set(localUri, size);
      mockContent.set(localUri, Buffer.from('%PDF-1.7 synthetic manual', 'utf8').toString('base64'));
      return { uri: localUri, status: 200, headers: {}, mimeType: 'application/pdf', md5: undefined };
    }),
    getInfoAsync: jest.fn(async (localUri: string) =>
      mockFiles.has(localUri) ? { exists: true, isDirectory: false, uri: localUri, size: mockFiles.get(localUri), modificationTime: 0 } : { exists: false, isDirectory: false, uri: localUri }),
    readAsStringAsync: jest.fn(async (localUri: string, o?: { encoding?: string }) => {
      const v = mockContent.get(localUri);
      if (v === undefined) throw new Error(`no file ${localUri}`);
      return enc(o) === 'base64' ? v : Buffer.from(v, 'base64').toString('utf8');
    }),
    writeAsStringAsync: jest.fn(async (localUri: string, data: string, o?: { encoding?: string }) => {
      const b64 = enc(o) === 'base64' ? data : Buffer.from(data, 'utf8').toString('base64');
      mockContent.set(localUri, b64);
      mockFiles.set(localUri, Buffer.from(b64, 'base64').length);
    }),
    deleteAsync: jest.fn(async (localUri: string) => { mockFiles.delete(localUri); mockContent.delete(localUri); }),
  };
}, { virtual: true });
jest.mock('expo-file-system/legacy', () => jest.requireMock('expo-file-system'), { virtual: true });

const mockCreateStore = jest.fn<Promise<LocalStore>, [({ userId?: string } | undefined)?]>();
jest.mock('../store/factory', () => ({ __esModule: true, createStoreAsync: (...a: [({ userId?: string } | undefined)?]) => mockCreateStore(...a) }));

jest.mock('../workstation', () => ({
  __esModule: true,
  MaxProfiles: 20,
  workstation: () => ({ current: () => null }),
}), { virtual: true });

type Fs = {
  downloadAsync: jest.Mock; deleteAsync: jest.Mock; getInfoAsync: jest.Mock;
  __files: Map<string, number>; __nextSize: { bytes: number };
};
const fs = () => jest.requireMock('expo-file-system') as Fs;

function runtime(): typeof import('../sync/runtime') {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  return require('../sync/runtime') as typeof import('../sync/runtime');
}

const AsOf = '2026-11-12T07:12:00.000Z';
let store: MemoryStore;

function baseManifest(o: Partial<ManifestBody> = {}): ManifestBody {
  return { asOf: AsOf, horizonDays: 7, workOrders: [{ id: WoId, rowVersion: 4 }], documents: [], sds: [], assets: [], counts: [], ...o };
}

beforeEach(async () => {
  jest.resetModules();
  jest.useFakeTimers({ now: Date.parse('2026-11-12T08:00:00Z') });
  mockCalls.length = 0;
  mockSignedOutCbs.length = 0;
  store = new MemoryStore();
  await store.open([]);
  mockCreateStore.mockReset().mockImplementation(async () => store);
  mockServer.manifest = baseManifest();
  mockServer.changes = { work_order: [serverWorkOrderRow()], lookup: [], asset: [], count: [] };
  mockServer.fetchable = {};
  mockServer.config = { storageLimitMb: 500, horizonDays: 7 };
  fs().__files.clear();
  fs().__nextSize.bytes = 2 * Mb;
  fs().downloadAsync.mockClear();
  fs().deleteAsync.mockClear();
});

afterEach(async () => {
  for (const cb of mockSignedOutCbs) await cb();
  jest.useRealTimers();
});

async function settleAsync(): Promise<void> {
  for (let i = 0; i < 25; i++) await jest.advanceTimersByTimeAsync(1);
}

async function passAsync(): Promise<void> {
  const world = await runtime().syncWorldAsync();
  await settleAsync();
  await world.engine.syncNow();
  await settleAsync();
}

const fetchCalls = () => mockCalls
  .filter(c => c.method === 'POST' && c.path.startsWith('/api/v1/mobile/sync/fetch'))
  .map(c => c.body as { collection: string; ids: string[] });
const fetchedIds = (collection: string) => fetchCalls().filter(b => b.collection === collection).flatMap(b => b.ids);

async function put(collection: string, id: string, value: unknown): Promise<void> {
  await store.put({ collection, id, value, updatedAt: '2026-11-11T06:00:00.000Z' });
}

describe('a2: the manifest ids the device lacks are fetched', () => {
  beforeEach(async () => {
    await put('asset', 'a-held', { code: 'AST-000050', name: 'Held asset' });
    mockServer.manifest = baseManifest({
      workOrders: [{ id: WoId, rowVersion: 4 }, { id: 'wo-2', rowVersion: 7 }],
      assets: ['a-held', 'a-91', 'a-92'],
      counts: ['cc-31', 'cc-32'],
    });
    mockServer.changes = {
      work_order: [serverWorkOrderRow()], lookup: [],
      asset: [serverAssetRow('a-91', 'AST-000091', 'Conveyor 3', 'site-1', 'loc-9')],
      count: [serverCountRow('cc-31')],
    };
    mockServer.fetchable = {
      work_order: { 'wo-2': serverWorkOrderRow({ id: 'wo-2', rowVersion: 7 }) },
      asset: {
        'a-92': serverAssetRow('a-92', 'AST-000092', 'Conveyor 4', 'site-1', 'loc-9'),
        'a-held': serverAssetRow('a-held', 'AST-000050', 'Held asset', 'site-1', 'loc-9'),
      },
      count: { 'cc-32': { ...serverCountRow('cc-32'), code: 'CC-000032' } },
    };
  });

  test('an order assigned without changing (in the manifest, never in a changes page) is fetched with its detail', async () => {
    await passAsync();
    expect(fetchedIds('work_order')).toContain('wo-2'); // RED today: nothing calls /sync/fetch for missing ids
    const v = (await store.get('work_order', 'wo-2'))?.value as { steps?: unknown[]; rowVersion?: number } | undefined;
    expect(v?.steps).toHaveLength(3);
    expect(v?.rowVersion).toBe(7);
  });

  test('an asset and a count sheet granted without changing are fetched and stored', async () => {
    await passAsync();
    expect(fetchedIds('asset')).toContain('a-92');
    expect(fetchedIds('count')).toContain('cc-32');
    expect(((await store.get('asset', 'a-92'))?.value as { code?: string })?.code).toBe('AST-000092');
    expect(((await store.get('count', 'cc-32'))?.value as { code?: string })?.code).toBe('CC-000032');
  });

  test('an id the device already holds is never asked; no call asks more than 200 ids', async () => {
    await passAsync();
    expect(fetchCalls().length).toBeGreaterThan(0); // RED today
    expect(fetchedIds('asset')).not.toContain('a-held');
    for (const b of fetchCalls()) expect(b.ids.length).toBeLessThanOrEqual(200);
  });
});

describe('a3: asset and count records that left their manifest leave the device', () => {
  test('a-old and cc-old (not named) are removed; a-held (named) stays', async () => {
    await put('asset', 'a-old', { code: 'AST-000001', name: 'Revoked site asset' });
    await put('asset', 'a-held', { code: 'AST-000050', name: 'Held asset' });
    await put('count', 'cc-old', { code: 'CC-000001', storeroom: 'Revoked', lines: [] });
    mockServer.manifest = baseManifest({ assets: ['a-held'], counts: [] });
    await passAsync();
    // RED today: applyManifest runs for work_order only
    expect(await store.get('asset', 'a-old')).toBeUndefined();
    expect(await store.get('count', 'cc-old')).toBeUndefined();
    expect(await store.get('asset', 'a-held')).toBeDefined();
  });
});

describe('MOB-06 (K8-83): the pass downloads the files to the device', () => {
  const marked = { documentId: 'doc-m1', title: 'Pump manual P2-SM.pdf' };
  const sds = { partAttachmentId: 'pa-1', partId: 'part-6205' };
  const attachment = { id: 'att-1', name: 'Wiring diagram.pdf' };

  beforeEach(() => {
    mockServer.manifest = baseManifest({ documents: [marked], sds: [sds] });
    mockServer.changes.work_order = [serverWorkOrderRow({ detail: { documents: [attachment] } as never })];
  });

  const doc = async (id: string) => (await store.get('document', id))?.value as DocumentFile | undefined;

  test('marked document, job SDS and order attachment become document records with a local file', async () => {
    await passAsync();
    // RED today: no file is ever downloaded and nothing writes a 'document' record
    expect(fs().downloadAsync).toHaveBeenCalledTimes(3);
    const urls = fs().downloadAsync.mock.calls.map(c => String(c[0]));
    expect(urls.some(u => u.includes('doc-m1'))).toBe(true);
    expect(urls.some(u => u.includes(`/api/v1/parts/part-6205/attachments/pa-1/content`))).toBe(true);
    expect(urls.some(u => u.includes(`/api/v1/work-orders/${WoId}/attachments/att-1/content`))).toBe(true);
    for (const id of ['doc-m1', 'pa-1', 'att-1']) {
      const d = await doc(id);
      expect(typeof d?.localUri).toBe('string');
      expect(d!.localUri.length).toBeGreaterThan(0);
      expect(d!.mb).toBeCloseTo(2, 5); // getInfoAsync size / 1 048 576
      expect(typeof d!.lastUsedMs).toBe('number');
      expect(typeof d!.mime).toBe('string');
    }
    expect((await doc('doc-m1'))?.name).toBe(marked.title);
    expect((await doc('att-1'))?.name).toBe(attachment.name);
  });

  test('a file already on the device is not downloaded again', async () => {
    await put('document', 'att-1', { name: attachment.name, mime: 'application/pdf', localUri: 'file:///data/ww/att-1.pdf', mb: 1, lastUsedMs: 1 });
    await passAsync();
    const urls = fs().downloadAsync.mock.calls.map(c => String(c[0]));
    expect(urls.some(u => u.includes('att-1'))).toBe(false);
    expect(fs().downloadAsync).toHaveBeenCalledTimes(2); // RED today: 0
  });

  test('AC1 state: the download state records the horizon end and the time of the download', async () => {
    await passAsync();
    const s = (await store.get(DownloadStateId.collection, DownloadStateId.id))?.value as DownloadState | undefined;
    expect(s?.through).toBe('2026-11-19'); // RED today: no download state is kept
    expect(s?.lastUpdatedAt).toBe(AsOf);
    expect(s?.horizonDays).toBe(7);
  });

  test('R8-22: at the limit (500 of 500 MB) nothing more downloads and the state says the limit was reached', async () => {
    await put('document', 'old-1', { name: 'Old manual.pdf', mime: 'application/pdf', localUri: 'file:///data/ww/old-1.pdf', mb: 500, lastUsedMs: 1 });
    await passAsync();
    expect(fs().downloadAsync).not.toHaveBeenCalled();
    const s = (await store.get(DownloadStateId.collection, DownloadStateId.id))?.value as DownloadState | undefined;
    expect(s?.limitReached).toBe(true); // RED today
    expect(await store.get('document', 'old-1')).toBeDefined(); // nothing is evicted to make room silently
  });

  test('R8-22: a file that would cross the limit is not kept and downloading stops', async () => {
    await put('document', 'old-1', { name: 'Old manual.pdf', mime: 'application/pdf', localUri: 'file:///data/ww/old-1.pdf', mb: 499, lastUsedMs: 1 });
    await passAsync();
    expect(fs().downloadAsync).toHaveBeenCalledTimes(1); // RED today: 0 (nothing downloads at all)
    const docs = await store.list('document');
    const used = docs.reduce((n, r) => n + ((r.value as { mb?: number }).mb ?? 0), 0);
    expect(used).toBeLessThanOrEqual(500);
    expect(fs().deleteAsync).toHaveBeenCalled();
    const s = (await store.get(DownloadStateId.collection, DownloadStateId.id))?.value as DownloadState | undefined;
    expect(s?.limitReached).toBe(true);
  });
});
