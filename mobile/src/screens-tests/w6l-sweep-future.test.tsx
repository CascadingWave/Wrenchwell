// Run 8 K8-121 (QA Engineer, tests first, RED; disclosed: setup copied from w6k-9-temp-sweep-age.test.tsx): verify_9d8f151 #2.
// A ww-open-/ww-send- temporary written while the device clock ran AHEAD carries a modificationTime in the future; once the clock
// is corrected it still reads ">= this process's start", so the mount sweep spares it and its decrypted plaintext lingers.
// CONTRACT: a modificationTime later than "now" (beyond a few seconds of skew) is NOT this process's; the mount sweep removes it,
// and still keeps a temporary stamped now.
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

import { sweepTempFilesAsync } from '../sync/files';

const nowSec = () => Math.floor(Date.now() / 1000);

function seed(uri: string, mtimeSec: number): void {
  mockDisk.set(uri, 'plaintext');
  mockMtimeSec.set(uri, mtimeSec);
}

const Future = `${Cache}ww-open-x`;
const Now = `${Cache}ww-send-now.jpg`;

beforeEach(() => {
  mockDisk.clear();
  mockMtimeSec.clear();
  seed(Future, nowSec() + 3_600); // written under a clock an hour ahead, from a previous run
  seed(Now, nowSec()); // written by this process
});

test('K8-121: a temporary stamped in the future is swept; one stamped now stays', async () => {
  await sweepTempFilesAsync();

  expect(mockDisk.has(Future)).toBe(false);
  expect(mockDisk.has(Now)).toBe(true);
});

test('K8-121: the future bound is a few seconds of skew - +4 s stays, +10 s is swept', async () => {
  const Skew = `${Cache}ww-send-skew4.jpg`;
  const Ahead = `${Cache}ww-open-ahead10.pdf`;
  seed(Skew, nowSec() + 4);
  seed(Ahead, nowSec() + 10);

  await sweepTempFilesAsync();

  expect(mockDisk.has(Skew)).toBe(true);
  expect(mockDisk.has(Ahead)).toBe(false);
});
