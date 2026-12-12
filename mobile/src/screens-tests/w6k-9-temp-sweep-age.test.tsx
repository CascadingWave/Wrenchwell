// Run 8 K8-119 #9 (QA Engineer, tests first, RED): sync/files.ts sweepTempFilesAsync - run fire-and-forget at the root layout's
// mount (app/_layout.tsx calls it with NO arguments) - deletes EVERY ww-send-* / ww-open-* in the cache folder, including a
// temporary this process has just written (a resumed photo upload rewrites the deterministic ww-send-<clientFileId>.jpg between
// the sweep's listing and its delete; the POST then fails). Only the leftovers of a PREVIOUS run are the sweep's business.
// REAL: sync/files (sweepTempFilesAsync, wipeFilesAsync). FAKED (device seams): the disk (expo-file-system/legacy: a uri -> bytes
// map with directory listing and each entry's modificationTime in seconds, as getInfoAsync answers it) and expo-secure-store.
// CONTRACT (for the implementer): the mount sweep (sweepTempFilesAsync() with no arguments) removes only temporaries whose
// modificationTime is older than this process's start, and keeps one created by this process; the WIPE (wipeFilesAsync) still
// removes every temporary whatever its age (K8-113 M6, R8-41) - the control below.
const Cache = 'file:///cache/ww/';
const mockDisk = new Map<string, string>();
const mockMtimeSec = new Map<string, number>();

jest.mock('expo-file-system/legacy', () => {
  const under = (dir: string) => (dir.endsWith('/') ? dir : `${dir}/`);
  return {
    __esModule: true,
    documentDirectory: 'file:///data/ww/',
    cacheDirectory: 'file:///cache/ww/',
    EncodingType: { Base64: 'base64', UTF8: 'utf8' },
    makeDirectoryAsync: jest.fn(async () => undefined),
    downloadAsync: jest.fn(async () => { throw new Error('offline'); }),
    getInfoAsync: jest.fn(async (uri: string) => {
      const file = mockDisk.has(uri);
      const dir = [...mockDisk.keys()].some(k => k.startsWith(under(uri)));
      return {
        exists: file || dir, uri, isDirectory: !file && dir, size: file ? mockDisk.get(uri)!.length : 0,
        modificationTime: mockMtimeSec.get(uri) ?? 0,
      };
    }),
    readDirectoryAsync: jest.fn(async (uri: string) => {
      const names = new Set<string>();
      for (const k of mockDisk.keys()) if (k.startsWith(under(uri))) names.add(k.slice(under(uri).length).split('/')[0]);
      return [...names];
    }),
    readAsStringAsync: jest.fn(async (uri: string) => mockDisk.get(uri) ?? ''),
    writeAsStringAsync: jest.fn(async (uri: string, data: string) => { mockDisk.set(uri, data); }),
    deleteAsync: jest.fn(async (uri: string) => {
      for (const k of [...mockDisk.keys()]) if (k === uri || k.startsWith(under(uri))) mockDisk.delete(k);
    }),
    moveAsync: jest.fn(async () => undefined),
    copyAsync: jest.fn(async () => undefined),
  };
}, { virtual: true });
jest.mock('expo-file-system', () => jest.requireMock('expo-file-system/legacy'), { virtual: true });
jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

import { sweepTempFilesAsync, wipeFilesAsync } from '../sync/files';

const nowSec = () => Math.floor(Date.now() / 1000);
const Old = `${Cache}ww-send-left-by-a-crash.jpg`;
const OldOpen = `${Cache}ww-open-leftover.pdf`;
const Fresh = `${Cache}ww-send-0193a1b2-photo.jpg`;
const FreshOpen = `${Cache}ww-open-just-opened.pdf`;

function seed(uri: string, mtimeSec: number): void {
  mockDisk.set(uri, 'plaintext');
  mockMtimeSec.set(uri, mtimeSec);
}

beforeEach(() => {
  mockDisk.clear();
  mockMtimeSec.clear();
  seed(Old, nowSec() - 3_600); // a previous run's leftovers (an hour before this process started)
  seed(OldOpen, nowSec() - 86_400);
  seed(Fresh, nowSec() + 1); // written by THIS process after it started (a resumed upload, an open document). K8-121 (disclosed): Was: nowSec() + 5 - the inclusive edge of the new future bound
  seed(FreshOpen, nowSec() + 1); // Was: nowSec() + 5
});

describe('K8-119 #9: the mount sweep removes only temporaries older than this process', () => {
  test('a previous run\'s ww-send-/ww-open- leftovers go; the ones this process created stay', async () => {
    await sweepTempFilesAsync();

    expect(mockDisk.has(Old)).toBe(false);
    expect(mockDisk.has(OldOpen)).toBe(false);
    expect(mockDisk.has(Fresh)).toBe(true); // RED today: every ww-send-* is deleted, whatever its age
    expect(mockDisk.has(FreshOpen)).toBe(true);
  });

  test('control: the device WIPE still removes every temporary, whatever its age (R8-41, K8-113 M6)', async () => {
    await wipeFilesAsync();

    expect([Old, OldOpen, Fresh, FreshOpen].filter(u => mockDisk.has(u))).toEqual([]);
  });
});
