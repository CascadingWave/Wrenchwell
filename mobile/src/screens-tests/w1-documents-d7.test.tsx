// Run 8 WIRING ROUND W1 (QA Engineer, tests first, RED): D7 per-file encryption of DOWNLOADED DOCUMENTS (K8-85 item 2,
// K8-86 open item; audit MR8-11-AC2, MR8-14-AC4: sync/files.ts writes fs.downloadAsync output raw to documentDirectory;
// store/keys.ts encryptFile/decryptFile have no production caller). e2e cannot see a phone's disk, so this file fakes the
// FILE SYSTEM ONLY - an in-memory disk behind the 'expo-file-system/legacy' API that sync/files.ts already uses - and drives
// the REAL download (sync/files downloadFilesAsync) and the REAL viewer screen (app/wo/[id]/doc/[docId]):
//   (1) after a download, NO file on the disk holds the document's plaintext (AES-GCM per D7: encryptFile under the
//       store key), and the 'document' record still points at the file it keeps;
//   (2) "Open document" decrypts to a TEMPORARY file whose bytes are the plaintext, hands THAT uri to expo-sharing (never
//       the stored ciphertext), and the temporary plaintext file is DELETED once sharing returns.
// Contract the implementer meets (stated, not guessed at in code): file I/O through 'expo-file-system/legacy'
// (downloadAsync, readAsStringAsync / writeAsStringAsync with EncodingType.Base64, deleteAsync, getInfoAsync,
// makeDirectoryAsync, moveAsync / copyAsync allowed), keys from store/keys.ts (encryptFile/decryptFile under the store key).
import { act, render, screen, userEvent, waitFor } from '@testing-library/react-native';
import { MemoryStore } from '../store/memory';
import type { LocalStore } from '../store/types';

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
  Link: () => null,
}));

let mockWorld: { store: LocalStore };
jest.mock('../sync/runtime', () => ({ __esModule: true, syncWorldAsync: async () => mockWorld }));

/** The phone's disk: uri -> base64 bytes. */
const mockDisk = new Map<string, string>();
const PlainText = '%PDF-1.7 Pump P-101 manual (synthetic) PLAINTEXT-MARKER-W1-D7';
const plainOf = (base64: string) => Buffer.from(base64, 'base64').toString('latin1');

jest.mock('expo-file-system/legacy', () => {
  const enc = (o?: { encoding?: string }) => (o?.encoding ?? 'utf8').toLowerCase();
  return {
    __esModule: true,
    documentDirectory: 'file:///data/ww/',
    cacheDirectory: 'file:///cache/ww/',
    EncodingType: { Base64: 'base64', UTF8: 'utf8' },
    makeDirectoryAsync: jest.fn(async () => undefined),
    downloadAsync: jest.fn(async (_url: string, localUri: string) => {
      mockDisk.set(localUri, Buffer.from(PlainText, 'utf8').toString('base64'));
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

/** What the sharing sheet received, with the disk content of that uri AT THE MOMENT it was handed over. */
const shared: { uri: string; contentAtShare: string | undefined }[] = [];
jest.mock('expo-sharing', () => ({
  __esModule: true,
  isAvailableAsync: jest.fn(async () => true),
  shareAsync: jest.fn(async (uri: string) => { shared.push({ uri, contentAtShare: mockDisk.get(uri) }); }),
}), { virtual: true });

// eslint-disable-next-line import/first
import { downloadFilesAsync } from '../sync/files';
// eslint-disable-next-line import/first
import DocumentViewer from '../app/wo/[id]/doc/[docId]';

function diskHoldsPlaintext(): string[] {
  return [...mockDisk.entries()].filter(([, v]) => plainOf(v).includes('PLAINTEXT-MARKER-W1-D7')).map(([k]) => k);
}

async function downloadedWorldAsync(): Promise<MemoryStore> {
  const store = new MemoryStore();
  await store.open([]);
  await store.put({
    collection: 'work_order', id: 'wo-d7', updatedAt: '2026-11-13T07:00:00.000Z',
    value: { id: 'wo-d7', number: 'WO-001290', documents: [{ id: 'doc-d7', name: 'Pump P-101 manual.pdf' }] },
  });
  const r = await downloadFilesAsync(store, { manifest: {}, userId: null, limitMb: 500 });
  expect(r.downloaded).toBe(1); // the order's attachment was fetched (control)
  mockWorld = { store };
  return store;
}

beforeEach(() => { mockDisk.clear(); shared.length = 0; mockParams = {}; });

describe('D7: a downloaded document is AES-GCM encrypted at rest', () => {
  test('after the download no file on the disk holds the plaintext, and the record keeps its (encrypted) file', async () => {
    const store = await downloadedWorldAsync();
    const rec = (await store.get('document', 'doc-d7'))?.value as { localUri?: string } | undefined;
    expect(typeof rec?.localUri).toBe('string');
    expect(mockDisk.has(rec!.localUri!)).toBe(true);
    expect(diskHoldsPlaintext()).toEqual([]); // RED today: the raw download sits at localUri (sync/files.ts downloadAsync)
  });
});

describe('D7: the viewer decrypts to a temporary file that is removed after sharing', () => {
  test('"Open document" shares a decrypted temp copy (plaintext bytes), never the stored file, and deletes it afterwards', async () => {
    const store = await downloadedWorldAsync();
    const stored = ((await store.get('document', 'doc-d7'))?.value as { localUri: string }).localUri;
    mockParams = { id: 'wo-d7', docId: 'doc-d7' };
    const r = await render(<DocumentViewer />);
    const user = userEvent.setup();
    await user.press(await screen.findByText('Open document'));
    await waitFor(() => expect(shared).toHaveLength(1));
    const [handed] = shared;
    expect(handed.uri).not.toBe(stored); // RED today: the stored file itself is shared
    expect(handed.contentAtShare).toBeDefined();
    expect(plainOf(handed.contentAtShare!)).toBe(PlainText); // the viewer decrypted it
    await waitFor(() => expect(mockDisk.has(handed.uri)).toBe(false)); // the temp plaintext is gone after sharing
    expect(diskHoldsPlaintext()).toEqual([]);
    await act(async () => { r.unmount(); });
  });
});
