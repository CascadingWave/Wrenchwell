// Run 8 WIRING ROUND W3 (QA Engineer, tests first, RED): the PHOTO hops e2e cannot see - the phone's disk and the native
// upload (K8-85 item 3; audit MOB-11 AC1/AC2/AC4: camera.tsx is a text-only shell, expo-image-manipulator is never
// imported, the upload queue holds no bytes and has no real sender, store/keys.ts encryptFile has no photo caller).
// Drives the REAL scr-mob-camera screen (app/camera) with fakes for the DEVICE ONLY: an in-memory disk behind
// 'expo-file-system/legacy' (the API sync/files.ts already uses), the picker, the image manipulator, and fetch.
//   W3-J1 D7 + MOB-11-AC1: "From library" -> the photo is compressed by expo-image-manipulator to a 1600 px long edge at
//         JPEG 0.7, the screen shows it, and NO file the app wrote holds the photo's plaintext (AES-GCM per file, D7);
//         the user's library original is not the app's to touch.
//   W3-J2 MR8-10 / MOB-11-AC3: online, the upload starts on its own and POSTs multipart to
//         /api/v1/work-orders/{id}/attachments with a "file" part holding the COMPRESSED photo (decrypted for sending)
//         and a "clientFileId" UUID v7; after the first send is interrupted, an APP RESTART (fresh modules, same disk and
//         store) resumes it with the SAME clientFileId, and nothing plaintext is left on the disk afterwards.
// Markup burn-in is NOT asserted here: a pixel check needs a real raster (canvas / Skia / view-shot), none of which runs
// in Jest - it is w3-photos.spec.ts W3-4 (decoded in a browser), and the technique is a W3 ruling.
// Contract the implementer meets: the screen reads ?recordId= (wo/[id].tsx pushes it); the picker is expo-image-picker
// launchImageLibraryAsync (web: a file input) - a NEW dependency, ruling owed; file I/O through 'expo-file-system/legacy';
// the upload goes through the shared ApiClient (fetch with FormData) OR FileSystem.uploadAsync (multipart) - both are
// observed here; the world comes from sync/runtime syncWorldAsync (store, queue, engine).
import { act, render, screen, userEvent, waitFor } from '@testing-library/react-native';
import { createQueue, type SendResult } from '../queue';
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
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { push: jest.fn(), back: jest.fn(), replace: jest.fn() },
  useLocalSearchParams: () => mockParams,
  useFocusEffect: jest.fn(),
  useRouter: () => ({ push: jest.fn(), back: jest.fn(), replace: jest.fn() }),
  Link: () => null,
}));

type MockWorld = { store: MemoryStore; queue: ReturnType<typeof createQueue>; engine: Record<string, unknown> };
let mockWorld: MockWorld;
jest.mock('../sync/runtime', () => ({ __esModule: true, syncWorldAsync: async () => mockWorld }));

/** The phone's disk: uri -> base64 bytes. */
const mockDisk = new Map<string, string>();
const mockMarker = 'PHOTO-PLAINTEXT-MARKER-W3-D7';
const mockLibraryUri = 'file:///library/DCIM/IMG_0001.jpg'; // the user's photo library: not the app's file
const mockJpegWith = (tag: string) => Buffer.concat([Buffer.from([0xff, 0xd8, 0xff, 0xe0]), Buffer.from(`${mockMarker} ${tag} synthetic`, 'latin1'), Buffer.from([0xff, 0xd9])]);
const mockCompressedBytes = mockJpegWith('compressed-1600');
const plainOf = (b64: string) => Buffer.from(b64, 'base64').toString('latin1');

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
    // a native multipart upload: what the server would receive is the file AT CALL TIME plus the parameters
    uploadAsync: jest.fn(async (url: string, fileUri: string, o?: { fieldName?: string; parameters?: Record<string, string> }) =>
      mockUploadAsync(url, fileUri, o)),
  };
}, { virtual: true });
jest.mock('expo-file-system', () => jest.requireMock('expo-file-system/legacy'), { virtual: true });

/** The picker (a NEW dependency, ruling owed): one 4032x3024 / 6.2 MB photo from the library. */
jest.mock('expo-image-picker', () => ({
  __esModule: true,
  MediaTypeOptions: { Images: 'Images' },
  requestMediaLibraryPermissionsAsync: jest.fn(async () => ({ granted: true, status: 'granted' })),
  getMediaLibraryPermissionsAsync: jest.fn(async () => ({ granted: true, status: 'granted' })),
  requestCameraPermissionsAsync: jest.fn(async () => ({ granted: true, status: 'granted' })),
  launchImageLibraryAsync: jest.fn(async () => ({
    canceled: false,
    assets: [{ uri: mockLibraryUri, width: 4032, height: 3024, fileSize: 6_501_171, mimeType: 'image/jpeg', fileName: 'IMG_0001.jpg', type: 'image' }],
  })),
  launchCameraAsync: jest.fn(async () => ({ canceled: true, assets: null })),
}), { virtual: true });
jest.mock('expo-camera', () => ({
  __esModule: true,
  CameraView: () => null,
  useCameraPermissions: () => [{ granted: true }, jest.fn()],
}));

/** The manipulator writes its output to the CACHE in plaintext (as the native module does); both API shapes are faked. */
const mockManip: { resize?: { width?: number; height?: number }; compress?: number; format?: string }[] = [];
jest.mock('expo-image-manipulator', () => {
  const out = async (resize: { width?: number; height?: number } | undefined, save: { compress?: number; format?: string } | undefined) => {
    mockManip.push({ resize, compress: save?.compress, format: save?.format });
    const uri = `file:///cache/ww/ImageManipulator/${mockManip.length}.jpg`;
    mockDisk.set(uri, mockCompressedBytes.toString('base64'));
    const w = resize?.width ?? (resize?.height !== undefined ? Math.round((resize.height * 4032) / 3024) : 4032);
    const h = resize?.height ?? (resize?.width !== undefined ? Math.round((resize.width * 3024) / 4032) : 3024);
    return { uri, width: w, height: h };
  };
  return {
    __esModule: true,
    SaveFormat: { JPEG: 'jpeg', PNG: 'png', WEBP: 'webp' },
    manipulateAsync: jest.fn(async (_uri: string, actions: { resize?: { width?: number; height?: number } }[] = [], save?: { compress?: number; format?: string }) =>
      out(actions.find(a => a.resize)?.resize, save)),
    ImageManipulator: {
      manipulate: jest.fn(() => {
        let resize: { width?: number; height?: number } | undefined;
        const ctx = {
          resize: (r: { width?: number; height?: number }) => { resize = r; return ctx; },
          rotate: () => ctx,
          crop: () => ctx,
          renderAsync: async () => ({ saveAsync: async (save?: { compress?: number; format?: string }) => out(resize, save) }),
        };
        return ctx;
      }),
    },
    useImageManipulator: jest.fn(),
  };
});

// ---------------------------------------------------------------- the network: fetch (ApiClient) and uploadAsync, observed alike
type Sent = { url: string; clientFileId: string | null; fileBase64: string | null };
const sent: Sent[] = [];
let failUploads = true;

function attachmentPath(url: string): boolean { return /\/api\/v1\/work-orders\/wo-w3\/attachments$/.test(url.split('?')[0]); }

function answer(ok: boolean, cid: string | null) {
  if (!ok) throw new TypeError('Network request failed');
  const body = JSON.stringify({ id: `att-${cid}`, workOrderId: 'wo-w3', fileName: 'photo.jpg', contentType: 'image/jpeg', sizeBytes: mockCompressedBytes.length, photo: true });
  return body;
}

async function mockUploadAsync(url: string, fileUri: string, o?: { fieldName?: string; parameters?: Record<string, string> }) {
  if (!attachmentPath(url)) return { status: 404, body: '{}', headers: {} };
  const cid = o?.parameters?.clientFileId ?? null;
  sent.push({ url, clientFileId: cid, fileBase64: o?.fieldName === 'file' || o?.fieldName === undefined ? (mockDisk.get(fileUri) ?? null) : null });
  return { status: 201, body: answer(!failUploads, cid), headers: {} };
}

/** Reads a FormData (React Native's getParts() or the WHATWG entries()) into { clientFileId, file bytes }. */
function readForm(body: unknown): { clientFileId: string | null; fileBase64: string | null } {
  const f = body as { getParts?: () => { fieldName: string; string?: string; uri?: string }[]; get?: (k: string) => unknown };
  if (typeof f?.getParts === 'function') {
    const parts = f.getParts();
    const cid = parts.find(p => p.fieldName === 'clientFileId')?.string ?? null;
    const file = parts.find(p => p.fieldName === 'file');
    return { clientFileId: cid, fileBase64: file?.uri !== undefined ? (mockDisk.get(file.uri) ?? null) : null };
  }
  if (typeof f?.get === 'function') {
    const cid = f.get('clientFileId');
    const file = f.get('file') as { uri?: string } | string | null;
    const uri = typeof file === 'object' && file !== null ? file.uri : undefined;
    return { clientFileId: typeof cid === 'string' ? cid : null, fileBase64: uri !== undefined ? (mockDisk.get(uri) ?? null) : null };
  }
  return { clientFileId: null, fileBase64: null };
}

(globalThis as { fetch: unknown }).fetch = jest.fn(async (url: string, init?: { method?: string; body?: unknown }) => {
  if ((init?.method ?? 'GET') === 'POST' && attachmentPath(String(url))) {
    const form = readForm(init?.body);
    sent.push({ url: String(url), ...form });
    const body = answer(!failUploads, form.clientFileId);
    return { ok: true, status: 201, headers: { get: () => null }, text: async () => body, json: async () => JSON.parse(body) };
  }
  throw new TypeError('Network request failed'); // nothing else is reachable in this test
});

// ---------------------------------------------------------------- the world and the screen
async function worldOverAsync(store?: MemoryStore): Promise<MockWorld> {
  const s = store ?? new MemoryStore();
  if (store === undefined) {
    await s.open([]);
    await s.put({
      collection: 'work_order', id: 'wo-w3', updatedAt: '2026-11-13T07:00:00.000Z',
      value: { id: 'wo-w3', number: 'WO-001284', title: 'Transfer pump 2 bearing', status: 'in_progress', rowVersion: 3 },
    });
  }
  const queue = createQueue({ store: s, send: async (): Promise<SendResult> => ({ kind: 'network', error: 'offline' }) });
  const engine = { start: jest.fn(), stop: jest.fn(), syncNow: jest.fn(async () => undefined), onPass: jest.fn(() => () => undefined), state: async () => ({ kind: 'synced', at: 'now' }) };
  return { store: s, queue, engine };
}

function appFilesHoldingPlaintext(): string[] {
  return [...mockDisk.entries()].filter(([k, v]) => k !== mockLibraryUri && plainOf(v).includes(mockMarker)).map(([k]) => k);
}

function cameraScreen(): React.ComponentType {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  return (require('../app/camera') as { default: React.ComponentType }).default;
}

async function addFromLibraryAsync(): Promise<void> {
  const user = userEvent.setup();
  await user.press(await screen.findByText('From library'));
}

beforeEach(() => {
  mockDisk.clear();
  mockDisk.set(mockLibraryUri, mockJpegWith('library-original-4032').toString('base64'));
  sent.length = 0;
  mockManip.length = 0;
  failUploads = true;
  mockParams = { recordId: 'wo-w3' }; // what wo/[id].tsx pushes: /camera?recordId=<id>
});

describe('W3-J1 D7 + MOB-11-AC1: a photo from the library is compressed and stored only encrypted', () => {
  test('"From library": 1600 px long edge at JPEG 0.7 through expo-image-manipulator, shown on screen, and no app file holds its plaintext', async () => {
    mockWorld = await worldOverAsync();
    const Camera = cameraScreen();
    const r = await render(<Camera />);
    expect(await screen.findByText(/WO-001284/)).toBeTruthy(); // the screen names the order (?recordId=, not "undefined")
    await addFromLibraryAsync();
    await waitFor(() => expect(screen.getByText('1 photo', { exact: false })).toBeTruthy(), { timeout: 5_000 });

    expect(mockManip).toHaveLength(1);
    const [m] = mockManip;
    expect(Math.max(m.resize?.width ?? 0, m.resize?.height ?? 0)).toBe(1600); // long edge 1600 (R8-35), from 4032 x 3024
    expect(m.compress).toBe(0.7);
    expect(String(m.format).toLowerCase()).toBe('jpeg');

    await waitFor(() => expect(appFilesHoldingPlaintext()).toEqual([]), { timeout: 5_000 }); // the cache output is sealed then deleted
    const kept = [...mockDisk.keys()].filter(k => k.startsWith('file:///data/ww/'));
    expect(kept.length).toBeGreaterThanOrEqual(1); // the (encrypted) photo is kept until the upload is confirmed
    expect(mockDisk.get(mockLibraryUri)).toBeDefined(); // the library original is the user's: never deleted
    await act(async () => { r.unmount(); });
  });
});

describe('W3-J2 MR8-10 / MOB-11-AC3: the real sender posts multipart with clientFileId and resumes after a restart', () => {
  test('first send interrupted -> app restart -> the SAME clientFileId is sent again with the compressed bytes; nothing plaintext remains', async () => {
    mockWorld = await worldOverAsync();
    let Camera = cameraScreen();
    let r = await render(<Camera />);
    await addFromLibraryAsync();
    // online: the upload starts on its own (no tap), and this first attempt is interrupted
    await waitFor(() => expect(sent.length).toBeGreaterThanOrEqual(1), { timeout: 5_000 });
    const first = sent[0];
    expect(first.clientFileId).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/);
    expect(first.fileBase64).toBe(mockCompressedBytes.toString('base64')); // the server gets the compressed JPEG, decrypted for sending
    await act(async () => { r.unmount(); });

    // APP RESTART: fresh modules (in-memory state is gone), the same disk, keystore and local store
    const store = mockWorld.store;
    jest.resetModules();
    mockWorld = await worldOverAsync(store);
    failUploads = false;
    const before = sent.length;
    Camera = cameraScreen();
    r = await render(<Camera />);
    await waitFor(() => expect(sent.length).toBeGreaterThan(before), { timeout: 5_000 });
    expect(sent.slice(before).map(s => s.clientFileId)).toContain(first.clientFileId); // the SAME id: the server recognises it
    expect(sent.slice(before).find(s => s.clientFileId === first.clientFileId)?.fileBase64).toBe(mockCompressedBytes.toString('base64'));
    await waitFor(() => expect(screen.getByText('1 uploaded', { exact: false })).toBeTruthy(), { timeout: 5_000 });
    expect(appFilesHoldingPlaintext()).toEqual([]); // any decrypted temp copy for sending is gone
    await act(async () => { r.unmount(); });
  });
});
