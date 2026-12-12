// Run 8 W5 close-out (QA Engineer, tests first, RED): K8-104 OPEN "nothing calls evictAsync yet (under the storage limit /
// Download more)". w5b-photo-evict proves PhotoService.evictAsync at the SERVICE seam; this file proves it is CALLED: a
// download pass of the REAL files module (sync/files downloadFilesAsync, what every sync pass runs - sync/runtime) over the
// SAME store partition as the REAL photo service (media/photoService photoServiceFor), with only the disk, the image
// manipulator and the network faked (exactly as w5b-photo-evict and w1-documents-d7 fake them).
// CONTRACT (MOB-06-AC4, D27, R8-22, K8-93/K8-100; for the implementer):
//   - the device's storage use against the administrator's limit counts the cached downloads AND the sealed files of
//     UPLOADED photos (cached data: the server holds them);
//   - when that use is over the limit, or a file the pass downloads needs space, uploaded photo files are evicted least
//     recently used first (PhotoService.evictAsync) - only as much as needed;
//   - an UNSENT photo (waiting / failed / held ...) is an entry, never evicted, whatever the need (D27).
// Not asserted (left to the Developer, either is allowed): whether an unsent photo's bytes count toward the use, and
// whether the more recently used uploaded photo also goes - the figures are chosen so that only the LEAST recently used
// uploaded photo is certain to go.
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
const mockDocBytes = 4_000; // the size of a document the pass downloads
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
    // the document download (sync/files downloadFilesAsync): a file of mockDocBytes bytes lands at localUri
    downloadAsync: jest.fn(async (_url: string, localUri: string) => {
      mockDisk.set(localUri, Buffer.alloc(mockDocBytes, 0x41).toString('base64'));
      return { uri: localUri, status: 200, headers: { 'Content-Type': 'application/pdf' }, mimeType: 'application/pdf' };
    }),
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

type Row = { clientFileId: string; state: string; localUri: string; bytes: number; evicted?: boolean };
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


const Mb = 1_048_576;

beforeEach(() => {
  mockDisk.clear();
  mockDisk.set(mockLibraryUri, mockJpeg.toString('base64'));
  uploadsOk = true;
});

/** A: uploaded first (least recently used), B: uploaded second, C: unsent (no connection). */
async function threePhotosAsync(store: MemoryStore, documents: { id: string; name: string }[]): Promise<{ svc: Svc; a: Row; b: Row; c: Row }> {
  await store.open([]);
  await store.put({ collection: 'work_order', id: 'wo-w5b', updatedAt: '2026-11-13T07:00:00.000Z', value: { id: 'wo-w5b', number: 'WO-005005', title: 'W5c evict caller (synthetic)', status: 'in_progress', rowVersion: 1, documents } });
  const svc = service(store);
  await svc.startAsync();
  const a = await untilState(svc, await addAsync(svc), s => s === 'uploaded');
  await new Promise(r => setTimeout(r, 5)); // B is uploaded strictly later than A
  const b = await untilState(svc, await addAsync(svc), s => s === 'uploaded');
  uploadsOk = false;
  const c = await untilState(svc, await addAsync(svc), s => s === 'failed' || s === 'waiting');
  for (const r of [a, b, c]) expect(mockDisk.has(r.localUri)).toBe(true); // precondition: every sealed photo file is on the disk
  return { svc, a, b, c };
}

function files() {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  return require('../sync/files') as typeof import('../sync/files');
}

describe('W5c-J1 K8-104 OPEN: the storage limit CALLS the photo eviction (uploaded LRU, unsent never)', () => {
  test('a download pass with the uploaded photos OVER the limit evicts the least recently used uploaded photo file; the unsent one stays', async () => {
    const store = new MemoryStore();
    const { a, c } = await threePhotosAsync(store, []);
    const p = a.bytes;
    expect(p).toBeGreaterThan(0);
    // limit = 1.5 photos: the two uploaded photos alone (2p) are over it
    await files().downloadFilesAsync(store, { manifest: {}, userId: null, limitMb: (1.5 * p) / Mb });
    expect(mockDisk.has(a.localUri)).toBe(false); // RED today: the least recently used UPLOADED photo file is evicted when over the limit (nothing calls evictAsync)
    expect(mockDisk.has(c.localUri)).toBe(true); // the UNSENT photo is never evicted
  });

  test('a document that needs space: uploaded photo files make room (LRU) and the document downloads; the unsent photo stays', async () => {
    const store = new MemoryStore();
    const { a, c, svc } = await threePhotosAsync(store, [{ id: 'doc-w5c', name: 'Pump P-101 manual.pdf' }]);
    const p = a.bytes;
    // limit = the document + 1.5 photos: the document fits only once at least one uploaded photo is evicted
    const r = await files().downloadFilesAsync(store, { manifest: {}, userId: null, limitMb: (mockDocBytes + 1.5 * p) / Mb });
    expect(mockDisk.has(a.localUri)).toBe(false); // RED today: an uploaded photo file is evicted to make room (least recently used first)
    expect(r.downloaded).toBe(1); // the document downloaded into the space the eviction made
    expect(r.limitReached).toBe(false);
    expect(mockDisk.has(c.localUri)).toBe(true); // the UNSENT photo is never evicted
    const rows = await svc.rows('wo-w5b');
    expect(rows.find(x => x.clientFileId === c.clientFileId)?.state).toMatch(/^(failed|waiting)$/); // still waiting to be sent
    expect(rows.find(x => x.clientFileId === a.clientFileId)?.evicted).toBe(true); // the evicted photo row is marked evicted (the server copy is the record)
  });

  test('control: under the limit nothing is evicted', async () => {
    const store = new MemoryStore();
    const { a, b, c } = await threePhotosAsync(store, []);
    await files().downloadFilesAsync(store, { manifest: {}, userId: null, limitMb: 500 });
    for (const r of [a, b, c]) expect(mockDisk.has(r.localUri)).toBe(true);
  });
});
