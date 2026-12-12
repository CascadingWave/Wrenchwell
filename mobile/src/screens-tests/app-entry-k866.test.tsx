// Run 8 R4b review fix K8-66 (5) (QA Engineer, tests first, RED against 80bec08): a WORKSTATION device with a session
// (an offline grant and an enrolled device PIN) but no restorable workstation user FAILS CLOSED - the cold start goes
// to /sign-in, never to /unlock (verify_80bec08 #5: the device PIN unlocked B's refreshed session into the shared
// personal store). Controls: a personal device keeps /unlock; a workstation device whose active user IS restored keeps
// /unlock. The device mode is the last one GET /mobile/config answered (persisted) - pinned as ../workstation
// deviceModeAsync() in r4Contract Q11 (rename there only).
import { act, render } from '@testing-library/react-native';

const mockRedirect = jest.fn();
jest.mock('expo-router', () => ({
  __esModule: true,
  Redirect: (p: { href: string }) => { mockRedirect(p.href); return null; },
  router: { replace: jest.fn(), push: jest.fn() },
}));

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

jest.mock('../auth/session', () => ({
  __esModule: true,
  apiBaseProblem: () => null,
  hasAccess: () => false, // cold start: the access token is memory-only and gone
  offlineGrantPayloadAsync: async () => ({ iat: 1, exp: 4_000_000_000 }),
  retryDeviceRegistrationAsync: async () => undefined,
  keystoreGetAsync: async () => null,
  keystoreSetAsync: async () => undefined,
  keystoreDeleteAsync: async () => undefined,
}));

jest.mock('../auth/appLock', () => ({ __esModule: true, hasPinAsync: async () => true, appLock: () => ({ locked: () => true }) }));

let mockMode: 'personal' | 'workstation' | null = 'workstation';
let mockRestored: { userId: string; displayName: string } | null = null;
jest.mock('../workstation', () => ({
  __esModule: true,
  MaxProfiles: 20,
  deviceModeAsync: async () => mockMode,
  workstation: () => ({ current: () => mockRestored, restoreAsync: async () => mockRestored, touch: jest.fn(), tick: jest.fn() }),
}));

// eslint-disable-next-line import/first
import Entry from '../app/index';

async function targetAsync(): Promise<string | undefined> {
  mockRedirect.mockClear();
  const r = await render(<Entry />);
  await act(async () => { await new Promise(res => setTimeout(res, 20)); });
  const href = mockRedirect.mock.calls.at(-1)?.[0] as string | undefined;
  await act(async () => { r.unmount(); });
  return href;
}

describe('K8-66 (5): a workstation device never unlocks a session it cannot name', () => {
  test('workstation mode + grant + PIN + NO restorable user -> /sign-in', async () => {
    mockMode = 'workstation';
    mockRestored = null;
    expect(await targetAsync()).toBe('/sign-in'); // RED at 80bec08: /unlock
  });

  test('control: a personal device with grant + PIN keeps /unlock', async () => {
    mockMode = 'personal';
    mockRestored = null;
    expect(await targetAsync()).toBe('/unlock');
  });

  test('control: a workstation device whose active user is restored keeps /unlock', async () => {
    mockMode = 'workstation';
    mockRestored = { userId: '0193a1b2-0000-7000-8000-00000000000a', displayName: 'Tess Technician' };
    expect(await targetAsync()).toBe('/unlock');
  });
});
