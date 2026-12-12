// Run 8 WIRING ROUND W5b (QA Engineer, tests first, RED): K8-93 OWED / K8-100 "uploaded photos become evictable cached
// data". Jest, because the hop is the PHONE'S DISK - a browser on the web target has no file system (photos there live in
// a store record), so only the native path (expo-file-system/legacy, faked here exactly as w3-photos-device does) can show
// which sealed files are removed.
//
// Today an uploaded photo stays sealed on the device for ever (photoService has no cleanup) - the 'cached' kind of
// domain evictionPlan (MOB-06-AC4, D27) is never applied to photos.
//
// CONTRACT (for the implementer; ruling asked only where marked):
//   photoServiceFor(store).evictAsync(needBytes: number): Promise<string[]>
//     - removes the SEALED FILES of photos already UPLOADED (state 'uploaded': the server holds them), least recently
//       used first (no use recorded = the earliest uploaded first), until at least `needBytes` are freed or none is left;
//     - NEVER touches a photo that is not uploaded ('waiting' / 'uploading' / 'failed' / 'held' / 'refused'): an unsent
//       photo is an entry, not a cache (D27; MOB-06-AC4 "unsent_photo" stays);
//     - answers the evicted clientFileIds; the row may stay (the server copy is the record).
//   Who calls it (Download more / storage pressure) is the Developer's wiring - asserted here only at the service seam.
import { MemoryStore } from '../store/memory';

jest.mock('expo-secure-store', () => {
  const vault = new Map<string, string>();
  return {
    __esModule: true,
    WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
    getItemAsync: jest.fn(async (k: string) => vault.get(k) ?? null),
    setItemAsync: jest.fn(async (k: string, v: string) => { vault.set(k, v); }),
    deleteItemAsync: jest.fn(async (k: string) => { vault.delete(k); }),
  };
});

/** The phone's disk: uri -> base64 bytes. */
const mockDisk = new Map<string, string>();
const mockLibraryUri = 'file:///library/DCIM/IMG_0005.jpg';
const mockJpeg = Buffer.concat([Buffer.from([0xff, 0xd8, 0xff, 0xe0]), Buffer.from('W5B-EVICT synthetic photo bytes', 'latin1'), Buffer.from([0xff, 0xd9])]);

jest.mock('expo-file-system/legacy', () => {
  const enc = (o?: { encoding?: string }) => (o?.encoding ?? 'utf8').toLowerCase();
  return {
    __esModule: true,
    documentDirectory: 'file:///data/ww/',
    cacheDirectory: 'file:///cache/ww/',
    EncodingType: { Base64: 'base64', UTF8: 'utf8' },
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
  };
}, { virtual: true });
jest.mock('expo-file-system', () => jest.requireMock('expo-file-system/legacy'), { virtual: true });

jest.mock('expo-image-manipulator', () => {
  let n = 0;
  const out = async () => {
    n += 1;
    const uri = `file:///cache/ww/ImageManipulator/${n}.jpg`;
    mockDisk.set(uri, mockJpeg.toString('base64'));
    return { uri, width: 1600, height: 1200 };
  };
  return {
    __esModule: true,
    SaveFormat: { JPEG: 'jpeg', PNG: 'png', WEBP: 'webp' },
    manipulateAsync: jest.fn(async () => out()),
    ImageManipulator: {
      manipulate: jest.fn(() => {
        const ctx = { resize: () => ctx, rotate: () => ctx, crop: () => ctx, renderAsync: async () => ({ saveAsync: async () => out() }) };
        return ctx;
      }),
    },
    useImageManipulator: jest.fn(),
  };
});

// the network: the attachment route answers 201 while `uploadsOk`, else the connection fails
let uploadsOk = true;
(globalThis as { fetch: unknown }).fetch = jest.fn(async (url: string, init?: { method?: string }) => {
  if ((init?.method ?? 'GET') === 'POST' && /\/api\/v1\/work-orders\/wo-w5b\/attachments$/.test(String(url).split('?')[0])) {
    if (!uploadsOk) throw new TypeError('Network request failed');
    const body = JSON.stringify({ id: `att-${Math.random().toString(36).slice(2)}`, workOrderId: 'wo-w5b', fileName: 'photo.jpg', contentType: 'image/jpeg', sizeBytes: mockJpeg.length, photo: true });
    return { ok: true, status: 201, headers: { get: () => null }, text: async () => body, json: async () => JSON.parse(body) };
  }
  throw new TypeError('Network request failed');
});

type Row = { clientFileId: string; state: string; localUri: string; bytes: number };
type Svc = {
  startAsync(): Promise<void>;
  addAsync(recordId: string, source: { uri: string; width?: number; height?: number; fileName?: string | null }): Promise<{ refused: string } | { clientFileId: string; bytes: number }>;
  rows(recordId: string): Promise<Row[]>;
  tick(): void;
  evictAsync?: (needBytes: number) => Promise<unknown>;
};

function service(store: MemoryStore): Svc {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  return (require('../media/photoService') as { photoServiceFor(s: MemoryStore): Svc }).photoServiceFor(store);
}

async function addAsync(svc: Svc): Promise<string> {
  const r = await svc.addAsync('wo-w5b', { uri: mockLibraryUri, width: 4032, height: 3024, fileName: 'IMG_0005.jpg' });
  if ('refused' in r) throw new Error(`precondition: the photo was refused: ${r.refused}`);
  return r.clientFileId;
}

async function untilState(svc: Svc, id: string, ok: (s: string) => boolean): Promise<Row> {
  for (let i = 0; i < 200; i++) {
    svc.tick();
    const row = (await svc.rows('wo-w5b')).find(x => x.clientFileId === id);
    if (row !== undefined && ok(row.state)) return row;
    await new Promise(r => setTimeout(r, 10));
  }
  const row = (await svc.rows('wo-w5b')).find(x => x.clientFileId === id);
  throw new Error(`precondition: photo ${id} never reached the wanted state (last: ${row?.state ?? 'none'})`);
}

beforeEach(() => {
  mockDisk.clear();
  mockDisk.set(mockLibraryUri, mockJpeg.toString('base64'));
  uploadsOk = true;
});

describe('W5b-J1 K8-93/K8-100: an uploaded photo is evictable cached data; an unsent one never is', () => {
  test('two uploaded + one unsent: a small need evicts ONE uploaded file (least recently used); a big need evicts both uploaded, never the unsent', async () => {
    const store = new MemoryStore();
    await store.open([]);
    await store.put({ collection: 'work_order', id: 'wo-w5b', updatedAt: '2026-11-13T07:00:00.000Z', value: { id: 'wo-w5b', number: 'WO-005005', title: 'W5b evict (synthetic)', status: 'in_progress', rowVersion: 1 } });
    const svc = service(store);
    await svc.startAsync();

    // A then B upload (the server holds them); C cannot be sent (no connection) - it is an entry, not a cache
    const a = await untilState(svc, await addAsync(svc), s => s === 'uploaded');
    const b = await untilState(svc, await addAsync(svc), s => s === 'uploaded');
    uploadsOk = false;
    const c = await untilState(svc, await addAsync(svc), s => s === 'failed' || s === 'waiting');
    for (const r of [a, b, c]) expect(mockDisk.has(r.localUri)).toBe(true); // precondition: every sealed file is on the disk today

    expect(typeof svc.evictAsync).toBe('function'); // PhotoService.evictAsync(needBytes) - uploaded photos are evictable (K8-93 owed)

    await svc.evictAsync!(1); // the smallest need: ONE file goes, the least recently used (A: uploaded first, never used since)
    expect(mockDisk.has(a.localUri)).toBe(false); // the least recently used uploaded photo was evicted
    expect(mockDisk.has(b.localUri)).toBe(true); // only as much as needed: the other uploaded photo stays
    expect(mockDisk.has(c.localUri)).toBe(true); // the unsent photo is never evicted

    await svc.evictAsync!(1_000_000_000); // more than everything: every UPLOADED file goes, the unsent one still stays
    expect(mockDisk.has(b.localUri)).toBe(false);
    expect(mockDisk.has(c.localUri)).toBe(true); // the unsent photo is never evicted, whatever the need
    const rows = await svc.rows('wo-w5b');
    expect(rows.find(r => r.clientFileId === c.clientFileId)?.state).toMatch(/^(failed|waiting)$/); // the unsent photo is still waiting to be sent
  });
});
