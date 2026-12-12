// Run 8 WIRING ROUND W4b (QA Engineer, tests first, RED): MOB-23-AC1 "a first sign-in on an iPhone 15 running app 1.2.0 ...
// a mobile_device row exists with ... app version 1.2.0" (audit item 16: "the app version is always 0.1.0"). Jest, because
// the web export cannot show a native app version (a browser has no installed-app version; the live sign-in would carry the
// web build's own value either way).
// MECHANISM today: auth/session.ts requestContext() -> process.env.EXPO_PUBLIC_APP_VERSION ?? '0.1.0' - a build-time variable
// nobody sets, so every request, the sign-in's device info and the device report say 0.1.0 whatever app is installed.
// Contract: with no EXPO_PUBLIC_APP_VERSION the version comes from the APP'S OWN CONFIG (expo-constants: expoConfig.version,
// the app.json "version"; nativeApplicationVersion on a store build) - here mocked as 1.2.0 (the AC's value) - and reaches
// requestContext(), the X-App-Version header and the device facts (scr-mob-device "App").
// REAL: auth/session (requestContext, client), device/report (deviceFacts), api/client. FAKED: expo-constants (the installed
// app's config), expo-secure-store, expo-device.

jest.mock('expo-constants', () => {
  const constants = {
    expoConfig: { name: 'Wrenchwell Technician', slug: 'wrenchwell-technician', version: '1.2.0' },
    nativeApplicationVersion: '1.2.0',
    nativeAppVersion: '1.2.0',
    manifest: null,
  };
  return { __esModule: true, default: constants, ...constants };
});
jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));
jest.mock('expo-device', () => ({ __esModule: true, modelName: 'iPhone 15', osVersion: '18.1' }), { virtual: true });

const saved = process.env.EXPO_PUBLIC_APP_VERSION;
beforeEach(() => { delete process.env.EXPO_PUBLIC_APP_VERSION; jest.resetModules(); });
afterAll(() => { if (saved !== undefined) process.env.EXPO_PUBLIC_APP_VERSION = saved; });

describe('W4b MOB-23-AC1: the real app version from the app config, never the 0.1.0 placeholder', () => {
  test('requestContext().appVersion is the installed app version (1.2.0)', () => {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const session = require('../auth/session') as typeof import('../auth/session');
    // RED today: '0.1.0' (process.env.EXPO_PUBLIC_APP_VERSION ?? '0.1.0')
    expect(session.requestContext().appVersion).toBe('1.2.0');
  });

  test('the X-App-Version header and the device facts carry 1.2.0', async () => {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const session = require('../auth/session') as typeof import('../auth/session');
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const { ApiClient } = require('../api/client') as typeof import('../api/client');
    const headers: Record<string, string>[] = [];
    const fetchImpl = (async (_url: RequestInfo | URL, init?: RequestInit) => {
      headers.push({ ...(init?.headers as Record<string, string>) });
      return new Response('{}', { status: 200, headers: { 'Content-Type': 'application/json' } });
    }) as typeof fetch;
    await new ApiClient('http://x', () => session.requestContext(), { access: () => null, refresh: async () => null }, fetchImpl).get('/api/v1/mobile/config');
    /* X-App-Version on every call (MR8-02-AC2) */ expect(headers[0]['X-App-Version']).toBe('1.2.0');

    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const { deviceFacts } = require('../device/report') as typeof import('../device/report');
    /* the device report / scr-mob-device "App" row */ expect(deviceFacts().appVersion).toBe('1.2.0');
  });
});
