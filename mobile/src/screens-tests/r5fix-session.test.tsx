// Run 8 R5 review fix round (QA Engineer, tests first, RED) over the REAL session module (memory vault, fresh module
// registry per test - the session-r4.test.ts shape):
//   b1 (verify_d0850a7 #1): eraseDeviceKeysAsync also erases 'ww.bio.enabled' and 'ww.config.late_margin_minutes'
//      (MOB-20-AC4 / R8-41: no 'ww.' keystore entry survives a wipe).
//   a9 (verify_c3bc098 #9): a deep link held while signed out is cleared once signOutAsync resolves - wired at the
//      session seam, so it holds with ONLY the session and deepLink modules loaded.
// Pins: r5fixContract F-b1, F-a9.
import { fn } from '../testing/r5fixContract';

jest.mock('expo-secure-store', () => {
  const mockVault = new Map<string, string>();
  return {
    __esModule: true,
    WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
    getItemAsync: jest.fn(async (k: string) => mockVault.get(k) ?? null),
    setItemAsync: jest.fn(async (k: string, v: string) => { mockVault.set(k, v); }),
    deleteItemAsync: jest.fn(async (k: string) => { mockVault.delete(k); }),
    __vault: mockVault,
  };
});

type SessionModule = typeof import('../auth/session');
type DeepLinkModule = typeof import('../domain/deepLink');

const vault = () => (jest.requireMock('expo-secure-store') as { __vault: Map<string, string> }).__vault;
const savedFetch = (globalThis as { fetch?: unknown }).fetch;

function fresh(): { session: SessionModule; deepLink: DeepLinkModule } {
  jest.resetModules();
  vault().clear();
  (globalThis as { fetch: unknown }).fetch = (async () =>
    new Response('{}', { status: 200, headers: { 'Content-Type': 'application/json' } })) as typeof fetch;
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const deepLink = require('../domain/deepLink') as DeepLinkModule;
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const session = require('../auth/session') as SessionModule;
  return { session, deepLink };
}

afterAll(() => { (globalThis as { fetch?: unknown }).fetch = savedFetch; });

const HeldWo = '0192f3a0-7b2e-7c11-9d4a-5e6f7a8b9c0d';

describe('b1: the wipe erases the biometric choice and the late margin', () => {
  test("eraseDeviceKeysAsync leaves neither 'ww.bio.enabled' nor 'ww.config.late_margin_minutes'", async () => {
    const { session } = fresh();
    vault().set('ww.bio.enabled', '1');
    vault().set('ww.config.late_margin_minutes', '15');
    vault().set('ww.pin.verifier', 'v1'); // control: already erased today

    await fn<() => Promise<void>>(session, 'eraseDeviceKeysAsync', 'MOB-20 / b1')();

    expect(vault().has('ww.pin.verifier')).toBe(false);
    // RED today: OtherDeviceKeys lists neither key, so both survive the wipe in the native keystore
    expect(vault().has('ww.bio.enabled')).toBe(false);
    expect(vault().has('ww.config.late_margin_minutes')).toBe(false);
    expect([...vault().keys()].filter(k => k.startsWith('ww.'))).toEqual([]);
  });
});

describe('a9: sign-out clears the held deep link', () => {
  test('a work-order link held while locked is gone after signOutAsync', async () => {
    const { session, deepLink } = fresh();
    expect(deepLink.routeDeepLink(`wrenchwell://wo/${HeldWo}`, { locked: true })).toBe('/'); // held
    await session.signOutAsync();
    // RED today: nothing clears the module-global hold; the next unlock (maybe another person) opens it
    expect(deepLink.takePendingLink()).toBeNull();
  });

  test('control: without a sign-out the held link is answered once', async () => {
    const { deepLink } = fresh();
    deepLink.routeDeepLink(`wrenchwell://wo/${HeldWo}`, { locked: true });
    expect(deepLink.takePendingLink()).toBe(`/wo/${HeldWo}`);
    expect(deepLink.takePendingLink()).toBeNull();
  });
});
