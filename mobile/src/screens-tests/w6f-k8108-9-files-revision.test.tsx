// Run 8 GATE 4 FIX ROUND W6-F (QA Engineer, tests first, RED): K8-108 #9 (Confirmed, verify_882af6a #9). For a NEW REVISION of a
// document already held, the storage-limit checks in downloadFilesAsync (sync/files.ts ~:403-408) still count the OLD file's size -
// it is subtracted only after the checks (~:421). Near the limit the new revision is refused (and uploaded photos may be evicted
// for nothing): the device keeps the OUTDATED revision marked offline - a superseded SDS or procedure shown as current.
// REAL: sync/files downloadFilesAsync (sealing, the record, the limit), the MemoryStore. FAKED (device seams, as w5b-evict-caller
// fakes them): the disk (expo-file-system/legacy), the keystore, the network (the download lands DocBytes bytes).
// CONTRACT (for the implementer): the old revision's size is freed BEFORE both limit checks (and before any eviction amount):
// used - old + new <= limit -> the new revision downloads, the old file is deleted, limitReached stays false and nothing is evicted.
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

const mockDocBytes = 4_000;
const mockDisk = new Map<string, string>();
jest.mock('expo-file-system/legacy', () => {
  const enc = (o?: { encoding?: string }) => (o?.encoding ?? 'utf8').toLowerCase();
  return {
    __esModule: true,
    documentDirectory: 'file:///data/ww/',
    cacheDirectory: 'file:///cache/ww/',
    EncodingType: { Base64: 'base64', UTF8: 'utf8' },
    makeDirectoryAsync: jest.fn(async () => undefined),
    downloadAsync: jest.fn(async (_url: string, localUri: string) => {
      mockDisk.set(localUri, Buffer.alloc(mockDocBytes, 0x42).toString('base64'));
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
    moveAsync: jest.fn(async () => undefined),
    copyAsync: jest.fn(async () => undefined),
  };
}, { virtual: true });
jest.mock('expo-file-system', () => jest.requireMock('expo-file-system/legacy'), { virtual: true });

const Mb = 1_048_576;
const DocId = '01a1d6f9-0000-7000-8000-0000000000d9';
const OldUri = `file:///data/ww/ww-docs/_personal/${DocId.replace(/[^A-Za-z0-9-]/g, '')}-r1.pdf.enc`;

describe('W6f K8-108 #9: the old revision is subtracted before the storage-limit check', () => {
  test('near the limit, a same-size new revision of a held SDS downloads and replaces the old one', async () => {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const files = require('../sync/files') as typeof import('../sync/files');
    const store = new MemoryStore();
    await store.open([]);
    mockDisk.set(OldUri, Buffer.alloc(mockDocBytes, 0x41).toString('base64'));
    await store.put({
      collection: 'document', id: DocId, updatedAt: '2026-11-12T07:00:00.000Z',
      value: { name: 'SDS acetone.pdf', mime: 'application/pdf', localUri: OldUri, mb: mockDocBytes / Mb, lastUsedMs: 1, revision: 1 },
    });
    // the limit holds the old revision plus 500 bytes: the new revision fits once the old one's space is counted as freed
    const limitMb = (mockDocBytes + 500) / Mb;

    const r = await files.downloadFilesAsync(store, {
      manifest: { documents: [{ documentId: DocId, title: 'SDS acetone.pdf', currentRevision: 2 }] } as never, userId: null, limitMb,
    });

    expect(r.limitReached).toBe(false); // RED today: used(old) + new > limit -> the new revision is deleted and the limit "reached"
    expect(r.downloaded).toBe(1);
    const held = (await store.get('document', DocId))?.value as { revision?: number; localUri?: string };
    expect(held.revision).toBe(2); // the device holds the CURRENT revision, never the superseded one
    expect(mockDisk.has(OldUri)).toBe(false); // the old revision's file is gone
    expect(mockDisk.has(held.localUri!)).toBe(true);
  });
});
