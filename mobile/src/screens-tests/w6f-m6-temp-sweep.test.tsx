// Run 8 GATE 4 FIX ROUND W6-F (QA Engineer, tests first, RED): K8-109 M6 (CSE MR8-26, Low). Decrypted TEMPORARY copies go to the
// cache folder - a photo being sent (media/photoService.ts:427-446 "ww-send-<id>.jpg"), an opened document (sync/files.ts:127-133
// "ww-open-<n>.<ext>") and the image manipulator's plaintext output (photoService.ts:241, "<cache>ImageManipulator/"). Each is
// deleted in a `finally`, so a crash or kill in between leaves the plaintext behind, and the wipe removes only <documents>ww-docs/
// (sync/files.ts:237-245): a decrypted photo stays on the phone after a remote wipe.
// REAL: sync/files (wipeFilesAsync) and the root layout (app/_layout). FAKED (device seams): the disk (expo-file-system/legacy:
// a uri -> bytes map with directory listing), and for the start test the router, session, app lock, push and workstation.
// CONTRACT (for the implementer): the app's temporary plaintext is swept (1) at app START (the root layout's mount, or anything
// it runs) and (2) by the WIPE (wipeFilesAsync): every "ww-" entry in the cache folder (ww-send-*, ww-open-*, or one ww- temp
// folder if the temp files move into one) and the manipulator's cache folder. Other apps' or other cache entries are untouched.
import { act, render } from '@testing-library/react-native';
import type { ComponentType } from 'react';

const Cache = 'file:///cache/ww/';
const Docs = 'file:///data/ww/';
const mockDisk = new Map<string, string>();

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
      return { exists: file || dir, uri, isDirectory: !file && dir, size: file ? mockDisk.get(uri)!.length : 0 };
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

jest.mock('expo-router', () => {
  const Stack = Object.assign(() => null, { Screen: () => null });
  return {
    __esModule: true,
    router: { replace: jest.fn(), push: jest.fn(), back: jest.fn() },
    usePathname: () => '/',
    useSegments: () => [],
    useLocalSearchParams: () => ({}),
    Stack,
    Slot: () => null,
  };
});
jest.mock('../auth/appLock', () => ({
  __esModule: true,
  appLock: () => ({ locked: () => false, tick: jest.fn(), touch: jest.fn(), background: jest.fn() }),
}));
jest.mock('../auth/session', () => ({
  __esModule: true,
  hasAccess: () => false,
  currentUserId: () => null,
  ApiBase: '',
  apiBaseProblem: () => null,
  onSessionStarted: () => () => undefined,
  onBeforeSignOut: () => () => undefined,
  signOutAsync: async () => undefined,
}));
jest.mock('../push/router', () => ({
  __esModule: true,
  createNotificationRouter: () => ({ handle: jest.fn(), unlocked: jest.fn() }),
  foregroundBehavior: () => ({ shouldSetBadge: false }),
  installAppNotificationRouter: jest.fn(),
  appNotificationRouter: () => null,
}));
jest.mock('../push/registration', () => ({
  __esModule: true,
  registerPushAsync: async () => ({ status: 'not_requested' }),
  unregisterPushAsync: async () => undefined,
  watchPushToken: () => () => undefined,
}));
jest.mock('../workstation', () => ({
  __esModule: true,
  setWorkstationIdleHandler: jest.fn(),
  workstation: () => ({ tick: jest.fn(), touch: jest.fn(), current: () => null }),
}));
jest.mock('expo-notifications', () => ({ __esModule: true }), { virtual: true });

/** What a crash left behind: decrypted temporaries, the manipulator's plaintext output, and unrelated files that must stay. */
function seedLeftovers(): void {
  mockDisk.clear();
  mockDisk.set(`${Cache}ww-send-0193a1b20000.jpg`, 'PLAIN-PHOTO');
  mockDisk.set(`${Cache}ww-open-k3x9a1.pdf`, 'PLAIN-SDS');
  mockDisk.set(`${Cache}ImageManipulator/5d1e.jpg`, 'PLAIN-COMPRESSED');
  mockDisk.set(`${Cache}fonts/Inter.ttf`, 'not ours to remove');
  mockDisk.set(`${Docs}ww-docs/_personal/doc-1.pdf.enc`, 'SEALED');
}

function plaintextLeft(): string[] {
  return [...mockDisk.keys()].filter(k => k.startsWith(`${Cache}ww-`) || k.startsWith(`${Cache}ImageManipulator/`));
}

describe('W6f M6: decrypted temporary files are swept at the wipe and at app start (K8-109 M6)', () => {
  test('the wipe (wipeFilesAsync) removes the decrypted temporaries as well as the files root', async () => {
    seedLeftovers();
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const files = require('../sync/files') as typeof import('../sync/files');
    await files.wipeFilesAsync();
    expect(mockDisk.has(`${Docs}ww-docs/_personal/doc-1.pdf.enc`)).toBe(false); // control: the files root goes today
    expect(plaintextLeft()).toEqual([]); // RED today: only <documents>ww-docs/ is removed - the plaintext copies survive the wipe
    expect(mockDisk.has(`${Cache}fonts/Inter.ttf`)).toBe(true); // nothing else in the cache is touched
  });

  test('an app start (the root layout mounting) clears what a crash left behind', async () => {
    seedLeftovers();
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const L = (require('../app/_layout') as { default: ComponentType }).default;
    await act(async () => { render(<L />); });
    await act(async () => { await new Promise(r => setTimeout(r, 50)); });
    expect(plaintextLeft()).toEqual([]); // RED today: nothing sweeps the cache at start
    expect(mockDisk.has(`${Cache}fonts/Inter.ttf`)).toBe(true);
    expect(mockDisk.has(`${Docs}ww-docs/_personal/doc-1.pdf.enc`)).toBe(true); // a start never touches the sealed files
  });
});
