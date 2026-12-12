// Run 8 GATE 4 FIX ROUND W6-F (QA Engineer, tests first, RED): K8-108 #1 (Plausible, verify_882af6a #1 - "cheap, worth fixing").
// "Mark up" saves a NEW photo row by spreading the old one (media/photoService.ts replaceOneAsync ~:529-534): only attachmentId and
// lastError are reset, so the copy inherits evicted / uploadedAt / lastUsedAt / heldByParent. In the race where the original was
// evicted while the person drew, the copy is born `evicted: true`: after it uploads it is never an eviction candidate, its bytes
// stay counted, and after a restart its thumbnail throws photo_evicted although the bytes exist.
// REAL: media/photoService (photoServiceFor, replaceAsync), the MemoryStore. FAKED (device seams): the disk, the keystore, the
// network (no connection: the copy stays unsent).
// CONTRACT (for the implementer): the marked-up copy is a NEW photo - evicted, uploadedAt, lastUsedAt and heldByParent start unset
// (heldByParent is set again only by the parent hold, when the copy has a parentOpId).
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
const mockDisk = new Map<string, string>();
jest.mock('expo-file-system/legacy', () => ({
  __esModule: true,
  documentDirectory: 'file:///data/ww/',
  cacheDirectory: 'file:///cache/ww/',
  EncodingType: { Base64: 'base64', UTF8: 'utf8' },
  makeDirectoryAsync: jest.fn(async () => undefined),
  downloadAsync: jest.fn(async () => { throw new Error('offline'); }),
  getInfoAsync: jest.fn(async (uri: string) => ({ exists: mockDisk.has(uri), uri, isDirectory: false, size: (mockDisk.get(uri) ?? '').length })),
  readAsStringAsync: jest.fn(async (uri: string) => { const v = mockDisk.get(uri); if (v === undefined) throw new Error(`no file ${uri}`); return v; }),
  writeAsStringAsync: jest.fn(async (uri: string, data: string) => { mockDisk.set(uri, data); }),
  deleteAsync: jest.fn(async (uri: string) => { mockDisk.delete(uri); }),
  moveAsync: jest.fn(async () => undefined),
  copyAsync: jest.fn(async () => undefined),
}), { virtual: true });
jest.mock('expo-file-system', () => jest.requireMock('expo-file-system/legacy'), { virtual: true });
(globalThis as { fetch: unknown }).fetch = jest.fn(async () => { throw new TypeError('Network request failed'); });

const OldId = '01a1d6f1-0000-7000-8000-0000000000e1';
const Jpeg = Buffer.concat([Buffer.from([0xff, 0xd8, 0xff, 0xe0]), Buffer.from('W6F marked-up synthetic bytes', 'latin1'), Buffer.from([0xff, 0xd9])]).toString('base64');

describe('W6f K8-108 #1: the Mark up copy starts as a new photo (fields reset)', () => {
  test('marking up an uploaded photo that was evicted meanwhile: the copy is not evicted, not uploaded, not held, never used', async () => {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const { photoServiceFor, PhotoCollection } = require('../media/photoService') as typeof import('../media/photoService');
    const store = new MemoryStore();
    await store.open([]);
    // the original: uploaded, then evicted by a sync pass while the person was drawing (the race of verify #1)
    await store.put({
      collection: PhotoCollection, id: OldId, updatedAt: '2026-11-13T07:00:00.000Z',
      value: {
        clientFileId: OldId, recordId: 'wo-w6f-1', fileName: 'photo-1.jpg', mime: 'image/jpeg', width: 1600, height: 1200, bytes: 2_000,
        localUri: 'file:///data/ww/ww-photos/old.enc', state: 'uploaded', attempts: 1, createdAt: '2026-11-13T06:00:00.000Z',
        attachmentId: 'att-1', uploadedAt: '2026-11-13T06:05:00.000Z', lastUsedAt: '2026-11-13T06:30:00.000Z', evicted: true, heldByParent: true,
      },
    });
    const svc = photoServiceFor(store);
    const out = await svc.replaceAsync(OldId, Jpeg, { width: 1600, height: 1200 });
    expect('clientFileId' in out).toBe(true); // precondition: the marked-up copy was saved
    const copyId = (out as { clientFileId: string }).clientFileId;
    const copy = (await store.get(PhotoCollection, copyId))?.value as Record<string, unknown>;
    expect(copy.clientFileId).toBe(copyId);
    // RED today: the copy inherits every one of these from the old row (`...old`)
    expect(copy.evicted).toBeUndefined();
    expect(copy.uploadedAt).toBeUndefined();
    expect(copy.lastUsedAt).toBeUndefined();
    expect(copy.heldByParent).toBeUndefined();
    expect(copy.attachmentId).toBeUndefined(); // control: already reset today
  });
});
