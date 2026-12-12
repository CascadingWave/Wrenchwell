// Run 8 WIRING ROUND W3b (QA Engineer, tests first, RED; register K8-91 items 6 and 7):
//   W3b-Q  MOB-11-AC5 (K8-35, R8-35, D29): the daily photo upload quota is CLIENT-side accounting. With the day's
//          uploaded bytes at the quota, a new upload is PAUSED with exactly "Photo upload paused: daily limit", the queue
//          keeps it (nothing discarded, survives an app restart), and the next day it is sent under its SAME clientFileId.
//          The quota number is the SERVED upload_quota_mb_per_day (GET /api/v1/mobile/config uploadQuotaMbPerDay), 500 when
//          none is served (R8-35). Q1 proves the rule on the modules (fake clock); Q2 proves the user sees it on scr-mob-camera.
//   W3b-R  MR8-19-AC1 device half: scr-mob-request-new in Request mode offers adding photos; saving offline queues the
//          request op FIRST (the only queue op - photos ride the upload queue, SQ-6, never a queue op of their own), and
//          the two photos are posted to /api/v1/requests/{id}/attachments (id = the request's CLIENT id, which the server
//          keeps, REUSE client Id) only once the request op has been APPLIED on the server - the attachment route is
//          reachable all along here, so the gate is the parent op, not connectivity.
//
// CONTRACT the implementer meets (names are QA's; a difference is ruled by the Developer and edited HERE only):
//   Q-a  NEW module src/media/dailyQuota.ts:
//          export function createDailyQuota(o: { store: LocalStore; quotaMb: () => number; now?: () => number }): DailyQuota
//          DailyQuota = { loadAsync(): Promise<void>;               // reads the persisted day + used bytes (restart-safe)
//                         check(): 'ok' | 'paused';                 // paused when usedTodayBytes() >= quotaMb() * 1 048 576
//                         message(): string | null;                 // 'Photo upload paused: daily limit' when paused, else null
//                         usedTodayBytes(): number;                 // 0 again on a new day
//                         recordAsync(bytes: number): Promise<void>; // counts a CONFIRMED upload, persisted in the store
//                         metered<P extends { bytes: number }>(send: (p: P) => Promise<R>): (p: P) => Promise<R> }
//                                                                   // wraps an upload sender: an 'ok' result records p.bytes
//        It plugs into the EXISTING createUploadQueue({ quota: q.check, send: q.metered(send) }) (uploadQueue.ts unchanged).
//        Day boundary (UTC or device-local) is a ruling; these tests are boundary-agnostic (same day = +5 min, next = +24 h 1 min).
//   Q-b  the photo service (media/photoService) applies the quota to every upload; scr-mob-camera shows q.message().
//   R-a  scr-mob-request-new (app/request-new.tsx), Request mode: a control "Add photo" (label from the spec's form-level
//        photo control, scr-mob-step; scr-mob-request-new draws NO photo control - label RULING owed). It either offers the
//        scr-mob-camera sources "Take photo" / "From library" or opens the library directly (both accepted below). The
//        form then reads "N photo(s)" as scr-mob-camera does ("1 photo", "2 photos").
//   R-b  photos added before Save carry the request op as their parent (uploadQueue recordOpId = the request op id), are
//        compressed and sealed exactly as the work-order photos (W3), and POST multipart {file, clientFileId (v7)} to
//        /api/v1/requests/{requestClientId}/attachments through the shared ApiClient (or FileSystem.uploadAsync).
// Device fakes only (as w3-photos-device.test.tsx): an in-memory disk behind expo-file-system/legacy, the picker, the
// manipulator, fetch. The world (store, queue, engine) is REAL MemoryStore + REAL createQueue, served by sync/runtime.
import { act, render, screen, userEvent, waitFor } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { createQueue, type SendResult } from '../queue';
import { createUploadQueue, type UploadPhoto } from '../media/uploadQueue';
import { MemoryStore } from '../store/memory';
import type { LocalStore, QueueOp } from '../store/types';

const mockVault = new Map<string, string>();
jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async (k: string) => mockVault.get(k) ?? null),
  setItemAsync: jest.fn(async (k: string, v: string) => { mockVault.set(k, v); }),
  deleteItemAsync: jest.fn(async (k: string) => { mockVault.delete(k); }),
}));

let mockParams: Record<string, string> = {};
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { push: jest.fn(), back: jest.fn(), replace: jest.fn() },
  useLocalSearchParams: () => mockParams,
  useFocusEffect: jest.fn(),
  useRouter: () => ({ push: jest.fn(), back: jest.fn(), replace: jest.fn() }),
  Link: () => null,
}));

type MockWorld = {
  store: MemoryStore;
  queue: ReturnType<typeof createQueue>;
  engine: { start: jest.Mock; stop: jest.Mock; syncNow: () => Promise<void>; onPass: (l: () => void) => () => void; state: () => Promise<unknown> };
};
let mockWorld: MockWorld;
jest.mock('../sync/runtime', () => ({ __esModule: true, syncWorldAsync: async () => mockWorld }));

/** The phone's disk: uri -> base64 bytes. */
const mockDisk = new Map<string, string>();
const mockCompressed = Buffer.concat([Buffer.from([0xff, 0xd8, 0xff, 0xe0]), Buffer.from('W3B synthetic compressed photo', 'latin1'), Buffer.from([0xff, 0xd9])]);
let mockPicks = 0;

jest.mock('expo-file-system/legacy', () => {
  const enc = (o?: { encoding?: string }) => (o?.encoding ?? 'utf8').toLowerCase();
  return {
    __esModule: true,
    documentDirectory: 'file:///data/ww/',
    cacheDirectory: 'file:///cache/ww/',
    EncodingType: { Base64: 'base64', UTF8: 'utf8' },
    FileSystemUploadType: { BINARY_CONTENT: 0, MULTIPART: 1 },
    makeDirectoryAsync: jest.fn(async () => undefined),
    getInfoAsync: jest.fn(async (uri: string) => {
      const v = mockDisk.get(uri);
      return v === undefined ? { exists: false, uri, isDirectory: false } : { exists: true, uri, isDirectory: false, size: Buffer.from(v, 'base64').length };
    }),
    readAsStringAsync: jest.fn(async (uri: string, o?: { encoding?: string }) => {
      const v = mockDisk.get(uri);
      if (v === undefined) throw new Error(`no file ${uri}`);
      return enc(o) === 'base64' ? v : Buffer.from(v, 'base64').toString('utf8');
    }),
    writeAsStringAsync: jest.fn(async (uri: string, data: string, o?: { encoding?: string }) => {
      mockDisk.set(uri, enc(o) === 'base64' ? data : Buffer.from(data, 'utf8').toString('base64'));
    }),
    deleteAsync: jest.fn(async (uri: string) => {
      for (const k of [...mockDisk.keys()]) if (k === uri || k.startsWith(uri.endsWith('/') ? uri : `${uri}/`)) mockDisk.delete(k);
    }),
    moveAsync: jest.fn(async ({ from, to }: { from: string; to: string }) => {
      const v = mockDisk.get(from);
      if (v === undefined) throw new Error(`no file ${from}`);
      mockDisk.set(to, v);
      mockDisk.delete(from);
    }),
    copyAsync: jest.fn(async ({ from, to }: { from: string; to: string }) => {
      const v = mockDisk.get(from);
      if (v === undefined) throw new Error(`no file ${from}`);
      mockDisk.set(to, v);
    }),
    uploadAsync: jest.fn(async (url: string, fileUri: string, o?: { fieldName?: string; parameters?: Record<string, string> }) =>
      mockUploadAsync(url, fileUri, o)),
  };
}, { virtual: true });
jest.mock('expo-file-system', () => jest.requireMock('expo-file-system/legacy'), { virtual: true });

/** The library: a fresh 4032 x 3024 photo on each pick. */
jest.mock('expo-image-picker', () => {
  const pick = async () => {
    mockPicks += 1;
    const uri = `file:///library/DCIM/IMG_${String(mockPicks).padStart(4, '0')}.jpg`;
    mockDisk.set(uri, Buffer.from(`library original ${mockPicks}`, 'latin1').toString('base64'));
    return { canceled: false, assets: [{ uri, width: 4032, height: 3024, fileSize: 6_501_171, mimeType: 'image/jpeg', fileName: `IMG_${mockPicks}.jpg`, type: 'image' }] };
  };
  return {
    __esModule: true,
    MediaTypeOptions: { Images: 'Images' },
    requestMediaLibraryPermissionsAsync: jest.fn(async () => ({ granted: true, status: 'granted' })),
    getMediaLibraryPermissionsAsync: jest.fn(async () => ({ granted: true, status: 'granted' })),
    requestCameraPermissionsAsync: jest.fn(async () => ({ granted: true, status: 'granted' })),
    launchImageLibraryAsync: jest.fn(pick),
    launchCameraAsync: jest.fn(pick),
  };
}, { virtual: true });
jest.mock('expo-camera', () => ({
  __esModule: true,
  CameraView: () => null,
  useCameraPermissions: () => [{ granted: true }, jest.fn()],
}));

jest.mock('expo-image-manipulator', () => {
  let n = 0;
  const out = async (resize: { width?: number; height?: number } | undefined) => {
    n += 1;
    const uri = `file:///cache/ww/ImageManipulator/w3b-${n}.jpg`;
    mockDisk.set(uri, mockCompressed.toString('base64'));
    return { uri, width: resize?.width ?? 1600, height: resize?.height ?? 1200 };
  };
  return {
    __esModule: true,
    SaveFormat: { JPEG: 'jpeg', PNG: 'png', WEBP: 'webp' },
    manipulateAsync: jest.fn(async (_uri: string, actions: { resize?: { width?: number; height?: number } }[] = []) => out(actions.find(a => a.resize)?.resize)),
    ImageManipulator: {
      manipulate: jest.fn(() => {
        let resize: { width?: number; height?: number } | undefined;
        const ctx = {
          resize: (r: { width?: number; height?: number }) => { resize = r; return ctx; },
          rotate: () => ctx,
          crop: () => ctx,
          renderAsync: async () => ({ saveAsync: async () => out(resize) }),
        };
        return ctx;
      }),
    },
    useImageManipulator: jest.fn(),
  };
});

// ---------------------------------------------------------------- the network (fetch through ApiClient, or uploadAsync)
type Sent = { url: string; path: string; clientFileId: string | null; fileBase64: string | null };
const mockSent: Sent[] = [];
const mockTimeline: string[] = [];
let mockServedQuotaMb: number | null = null;

const attachmentRoute = /\/api\/v1\/(requests|work-orders)\/([^/]+)\/attachments$/;

function okBody(cid: string | null): string {
  return JSON.stringify({ id: `att-${cid}`, fileId: `file-${cid}`, ordinal: 1, sniffedType: 'image/jpeg', sizeBytes: mockCompressed.length, scanStatus: 'clean', held: false });
}

async function mockUploadAsync(url: string, fileUri: string, o?: { fieldName?: string; parameters?: Record<string, string> }) {
  const path = url.split('?')[0];
  if (!attachmentRoute.test(path)) return { status: 404, body: '{}', headers: {} };
  const cid = o?.parameters?.clientFileId ?? null;
  mockSent.push({ url, path, clientFileId: cid, fileBase64: mockDisk.get(fileUri) ?? null });
  mockTimeline.push(`attachment ${path}`);
  return { status: 201, body: okBody(cid), headers: {} };
}

function readForm(body: unknown): { clientFileId: string | null; fileBase64: string | null } {
  const f = body as { getParts?: () => { fieldName: string; string?: string; uri?: string }[]; get?: (k: string) => unknown };
  if (typeof f?.getParts === 'function') {
    const parts = f.getParts();
    const file = parts.find(p => p.fieldName === 'file');
    return { clientFileId: parts.find(p => p.fieldName === 'clientFileId')?.string ?? null, fileBase64: file?.uri !== undefined ? (mockDisk.get(file.uri) ?? null) : null };
  }
  if (typeof f?.get === 'function') {
    const cid = f.get('clientFileId');
    const file = f.get('file') as { uri?: string } | string | null;
    const uri = typeof file === 'object' && file !== null ? file.uri : undefined;
    return { clientFileId: typeof cid === 'string' ? cid : null, fileBase64: uri !== undefined ? (mockDisk.get(uri) ?? null) : null };
  }
  return { clientFileId: null, fileBase64: null };
}

function json(status: number, body: string) {
  return { ok: status < 300, status, headers: { get: () => null }, text: async () => body, json: async () => JSON.parse(body) };
}

(globalThis as { fetch: unknown }).fetch = jest.fn(async (url: string, init?: { method?: string; body?: unknown }) => {
  const path = String(url).replace(/^https?:\/\/[^/]+/, '').split('?')[0];
  const method = init?.method ?? 'GET';
  if (method === 'POST' && attachmentRoute.test(path)) {
    const form = readForm(init?.body);
    mockSent.push({ url: String(url), path, ...form });
    mockTimeline.push(`attachment ${path}`);
    return json(201, okBody(form.clientFileId));
  }
  if (method === 'GET' && path === '/api/v1/mobile/config' && mockServedQuotaMb !== null) {
    return json(200, JSON.stringify({ uploadQuotaMbPerDay: mockServedQuotaMb }));
  }
  throw new TypeError('Network request failed');
});

// ---------------------------------------------------------------- the world
let online = false;
const passListeners = new Set<() => void>();

async function worldAsync(seed: { collection: string; id: string; value: unknown }[]): Promise<MockWorld> {
  const store = new MemoryStore();
  await store.open([]);
  for (const r of seed) await store.put({ ...r, updatedAt: '2026-11-13T07:00:00.000Z' });
  // the server, for queue ops: offline -> network; online -> the request is created under its CLIENT id
  const queue = createQueue({
    store,
    send: async (op: QueueOp): Promise<SendResult> => {
      if (!online) return { kind: 'network', error: 'offline' };
      mockTimeline.push(`op ${op.method} ${op.path}`);
      const id = (op.body as { id?: string }).id;
      return { kind: 'ok', status: 201, body: { id, referenceCode: 'K7QM-2XRA', status: 'submitted' } };
    },
  });
  const engine = {
    start: jest.fn(),
    stop: jest.fn(),
    // a sync pass: drain when online (an offline pass sends nothing and leaves no backoff), then tell every listener
    // the pass ended (SyncEngine.onPass, commit 280a183)
    syncNow: async () => {
      if (online) await queue.drainOnce();
      for (const l of [...passListeners]) l();
    },
    onPass: (l: () => void) => { passListeners.add(l); return () => { passListeners.delete(l); }; },
    state: async () => ({ kind: 'synced', at: 'now' }),
  };
  return { store, queue, engine };
}

// ---------------------------------------------------------------- the contract module (red until it exists)
type DailyQuota = {
  loadAsync(): Promise<void>;
  check(): 'ok' | 'paused';
  message(): string | null;
  usedTodayBytes(): number;
  recordAsync(bytes: number): Promise<void>;
  metered<P extends { bytes: number }, R extends { kind: string }>(send: (p: P) => Promise<R>): (p: P) => Promise<R>;
};
type DailyQuotaModule = { createDailyQuota(o: { store: LocalStore; quotaMb: () => number; now?: () => number }): DailyQuota };

function quotaModule(): DailyQuotaModule {
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    return require('../media/dailyQuota') as DailyQuotaModule;
  } catch (e) {
    const err = e as { code?: string; message?: string };
    if (err.code === 'MODULE_NOT_FOUND' && String(err.message).includes('dailyQuota')) {
      throw new Error('not implemented: src/media/dailyQuota.ts (createDailyQuota) arrives in W3b (MOB-11-AC5, K8-35)');
    }
    throw e;
  }
}

const MiB = 1_048_576;
const PausedText = 'Photo upload paused: daily limit';
const V7 = /^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;

async function settle(ms = 300): Promise<void> {
  await act(async () => { await new Promise(r => setTimeout(r, ms)); });
}

beforeEach(() => {
  mockDisk.clear();
  mockSent.length = 0;
  mockTimeline.length = 0;
  mockPicks = 0;
  mockServedQuotaMb = null;
  online = false;
  passListeners.clear();
  mockParams = {};
});

// =================================================================================================== MOB-11-AC5

describe('W3b-Q1 MOB-11-AC5: at the daily quota a new upload waits for the next day, kept in the queue', () => {
  test('500 MB uploaded today -> the next photo is paused with the ruled text and kept (restart included); the next day it is sent under its SAME clientFileId', async () => {
    const { createDailyQuota } = quotaModule();
    const store = new MemoryStore();
    await store.open([]);
    let nowMs = Date.parse('2026-11-13T15:00:00.000Z');
    const now = () => nowMs;
    const quota = createDailyQuota({ store, quotaMb: () => 500, now });
    await quota.loadAsync();

    const sends: string[] = [];
    const send = async (p: UploadPhoto): Promise<{ kind: 'ok' } | { kind: 'network'; error: string }> => { sends.push(p.clientFileId); return { kind: 'ok' }; };
    const uploads = createUploadQueue({ send: quota.metered(send), isApplied: () => true, quota: () => quota.check(), now });

    // one byte under the quota: still open
    await quota.recordAsync(500 * MiB - 1);
    expect(quota.check()).toBe('ok');
    expect(quota.message()).toBeNull();

    // a 1-byte photo goes and is COUNTED (metered): the device has now uploaded exactly 500 MB today
    await uploads.enqueue({ clientFileId: 'cf-under', recordOpId: 'wo-1', bytes: 1 });
    await uploads.tick();
    await waitFor(async () => expect((await uploads.all()).find(r => r.clientFileId === 'cf-under')?.state).toBe('uploaded'));
    expect(quota.usedTodayBytes()).toBe(500 * MiB);
    expect(quota.check()).toBe('paused');
    expect(quota.message()).toBe(PausedText);

    // another photo is queued: it WAITS - not sent, not discarded, original kept
    await uploads.enqueue({ clientFileId: 'cf-over', recordOpId: 'wo-1', bytes: 900_000 });
    await uploads.tick();
    await settle(50);
    expect(sends).toEqual(['cf-under']);
    expect((await uploads.all()).find(r => r.clientFileId === 'cf-over')).toEqual(expect.objectContaining({ state: 'waiting', originalKept: true, attempts: 0 }));

    // an app restart the same day (+5 min) still knows today's total: the accounting is persisted, not in memory
    nowMs += 5 * 60_000;
    const restarted = createDailyQuota({ store, quotaMb: () => 500, now });
    await restarted.loadAsync();
    expect(restarted.usedTodayBytes()).toBe(500 * MiB);
    expect(restarted.check()).toBe('paused');
    expect(restarted.message()).toBe(PausedText);

    // the next day (+24 h 1 min, past any day boundary): open again, and the kept photo goes under its SAME id
    nowMs += 24 * 60 * 60_000 + 60_000;
    expect(quota.check()).toBe('ok');
    expect(quota.message()).toBeNull();
    expect(quota.usedTodayBytes()).toBe(0);
    await uploads.tick();
    await waitFor(async () => expect((await uploads.all()).find(r => r.clientFileId === 'cf-over')?.state).toBe('uploaded'));
    expect(sends).toEqual(['cf-under', 'cf-over']);
    expect(quota.usedTodayBytes()).toBe(900_000); // the new day's count starts with it
  });
});

describe('W3b-Q2 MOB-11-AC5: the user sees the pause on scr-mob-camera, and the photo is kept', () => {
  test('served quota 1 MB, 1 MB already uploaded today -> "From library" adds the photo, nothing is posted, the screen reads the ruled text', async () => {
    mockWorld = await worldAsync([
      { collection: 'work_order', id: 'wo-w3b', value: { id: 'wo-w3b', number: 'WO-001284', title: 'Transfer pump 2 bearing', status: 'in_progress', rowVersion: 3 } },
    ]);
    mockServedQuotaMb = 1; // the SERVED upload_quota_mb_per_day decides (K8-35), not the 500 default
    const { createDailyQuota } = quotaModule();
    await createDailyQuota({ store: mockWorld.store, quotaMb: () => 1 }).recordAsync(1 * MiB);
    mockParams = { recordId: 'wo-w3b' };

    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const Camera = (require('../app/camera') as { default: ComponentType }).default;
    const r = await render(<Camera />);
    const user = userEvent.setup();
    await user.press(await screen.findByText('From library'));
    await waitFor(() => expect(screen.getByText('1 photo', { exact: false })).toBeTruthy(), { timeout: 5_000 });
    await waitFor(() => expect(screen.getByText(PausedText)).toBeTruthy(), { timeout: 5_000 });
    await settle();
    expect(mockSent).toEqual([]); // paused: nothing was posted
    expect(screen.getByText('1 waiting', { exact: false })).toBeTruthy(); // kept in the queue, never discarded
    await act(async () => { r.unmount(); });
  }, 30_000);
});

// =================================================================================================== MR8-19-AC1

async function addPhotoOnFormAsync(user: ReturnType<typeof userEvent.setup>): Promise<void> {
  await user.press(await screen.findByText('Add photo'));
  // R-a: "Add photo" may offer the scr-mob-camera sources, or open the library itself
  const source = await screen.findByText('From library', {}, { timeout: 500 }).catch(() => null);
  if (source !== null) await user.press(source);
}

describe('W3b-R MR8-19-AC1 device half: a request made offline with 2 photos', () => {
  test('Request mode offers "Add photo"; Save queues the request op FIRST and only; after it is applied the 2 photos post to /requests/{clientId}/attachments', async () => {
    mockWorld = await worldAsync([
      { collection: 'asset', id: 'a-1042', value: { code: 'P-1042', name: 'Basement hot water pump', siteId: 'site-1', locationId: 'loc-b1' } },
      { collection: 'lookup', id: 'auth_me', value: { permissions: ['requests.create'] } },
    ]);

    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const RequestNew = (require('../app/request-new') as { default: ComponentType }).default;
    const r = await render(<RequestNew />);
    const user = userEvent.setup();
    await user.type(await screen.findByTestId('ww-request-asset'), 'P-1042');
    expect(await screen.findByText(/Basement hot water pump/)).toBeTruthy();
    await user.type(screen.getByTestId('ww-request-description'), 'Leaking valve in the basement');

    await addPhotoOnFormAsync(user);
    await waitFor(() => expect(screen.getByText('1 photo', { exact: false })).toBeTruthy(), { timeout: 5_000 });
    await addPhotoOnFormAsync(user);
    await waitFor(() => expect(screen.getByText('2 photos', { exact: false })).toBeTruthy(), { timeout: 5_000 });

    await user.press(screen.getByText('Save'));
    // DISCLOSED EDIT, W5b QA (K8-99 (2), K8-100): the anchor follows the mockup's wording (scr-mob-request-new "Created
    // offline": "Saved as Draft A7F3") - it was /^Draft [A-Z0-9]{4} / (the old "Draft XXXX (number assigned when sent)").
    expect(await screen.findByText(/^Saved as Draft [A-Z0-9]{4}$/)).toBeTruthy();

    // the request op is FIRST - and the only queue op: photos ride the upload queue behind it (SQ-6)
    const ops = (await mockWorld.queue.all()).filter(o => o.state === 'queued');
    expect(ops.map(o => `${o.method} ${o.path}`)).toEqual(['POST /api/v1/requests']);
    const requestClientId = (ops[0].body as { id: string }).id;
    expect(requestClientId).toMatch(V7);

    // offline, the request not yet on the server: no photo is posted, though the attachment route answers
    await act(async () => { await mockWorld.engine.syncNow(); });
    await settle();
    expect(mockSent).toEqual([]);

    // back online: the request is applied first, then both photos go to the REQUEST's attachments under its client id
    online = true;
    await act(async () => { await mockWorld.engine.syncNow(); });
    await waitFor(() => expect(mockSent.length).toBeGreaterThanOrEqual(2), { timeout: 5_000 });
    const path = `/api/v1/requests/${requestClientId}/attachments`;
    expect(mockSent.map(s => s.path)).toEqual([path, path]);
    const ids = mockSent.map(s => s.clientFileId);
    expect(ids[0]).toMatch(V7);
    expect(ids[1]).toMatch(V7);
    expect(new Set(ids).size).toBe(2);
    for (const s of mockSent) expect(s.fileBase64).toBe(mockCompressed.toString('base64')); // the compressed JPEG, decrypted for sending
    expect(mockTimeline[0]).toBe('op POST /api/v1/requests'); // the request before any photo
    expect(mockTimeline.filter(t => t.startsWith('attachment'))).toHaveLength(2);
    await act(async () => { r.unmount(); });
  }, 30_000);
});
