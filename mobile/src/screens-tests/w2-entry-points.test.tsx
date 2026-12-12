// Run 8 WIRING ROUND W2 (K8-89): the navigation entry points the live W2 specs (e2e-mobile w2-*.spec.ts) do not reach,
// driven on the REAL screens over a real MemoryStore world (r3bWorld):
//   - scr-mob-wo-detail: the extra "Sign" row is gone; "Close out" is the bottom-bar button and opens closeout;
//     the detail's inline document rows open the document viewer; a missing record waits for one sync pass
//   - scr-mob-settings: the mockup's "Download more work" opens Downloads; "Count sheets" is shown ONLY to a person
//     holding inventory.count and lists the sheets on the device, each opening its sheet
//   - the shell: My day has NO back link even with a screen behind it; a pushed screen has "Back"
import { act, render, screen, userEvent } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { createWorldAsync, lookup, wo, type World } from './r3bWorld';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

const mockPush = jest.fn();
let mockParams: Record<string, string> = { id: 'wo-1' };
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { push: (...a: unknown[]) => mockPush(...a), back: jest.fn(), replace: jest.fn(), canGoBack: () => true },
  useLocalSearchParams: () => mockParams,
  Link: () => null,
}));

jest.mock('react-native-safe-area-context', () => ({
  __esModule: true,
  useSafeAreaInsets: () => ({ top: 0, bottom: 0, left: 0, right: 0 }),
}));

const mockGet = jest.fn(async (..._a: unknown[]) => ({ kind: 'network' as const, error: 'offline' }));
jest.mock('../auth/session', () => ({
  __esModule: true,
  client: () => ({ get: (...a: unknown[]) => mockGet(...a), post: (...a: unknown[]) => mockGet(...a), send: (...a: unknown[]) => mockGet(...a) }),
  signOutAsync: jest.fn(async () => undefined),
  hasAccess: () => true,
}));

let mockWorld: World;
jest.mock('../sync/runtime', () => ({
  __esModule: true,
  syncWorldAsync: async () => mockWorld,
}));

// eslint-disable-next-line @typescript-eslint/no-require-imports
const detail = () => (require('../app/wo/[id]') as { default: ComponentType }).default;
// eslint-disable-next-line @typescript-eslint/no-require-imports
const settings = () => (require('../app/settings/index') as { default: ComponentType }).default;
// eslint-disable-next-line @typescript-eslint/no-require-imports
const shell = () => require('../ui/shell') as typeof import('../ui/shell');

const countSheet = (id: string, code: string) => ({
  collection: 'count', id, value: { code, storeroom: 'Main storeroom', lines: [] }, updatedAt: '2026-11-12T06:58:00.000Z',
});

beforeEach(() => {
  mockPush.mockClear();
  mockParams = { id: 'wo-1' };
});

describe('W2 scr-mob-wo-detail entry points', () => {
  test('no "Sign" row; "Close out" is a bottom-bar button that opens the closeout', async () => {
    mockWorld = await createWorldAsync([wo('wo-1', {})]);
    const D = detail();
    await render(<D />);
    expect(await screen.findByText(/WO-001284/)).toBeTruthy();
    expect(screen.queryByText('Sign')).toBeNull(); // K8-89: Sign is reached through Close out
    const close = screen.getByRole('button', { name: 'Close out' });
    await userEvent.setup().press(close);
    expect(mockPush).toHaveBeenCalledWith('/wo/wo-1/closeout');
  });

  test('an inline document row opens the document viewer', async () => {
    mockWorld = await createWorldAsync([wo('wo-1', { documents: [{ id: 'doc-7', name: 'Pump manual.pdf' }] })]);
    const D = detail();
    await render(<D />);
    await userEvent.setup().press(await screen.findByText('Pump manual.pdf'));
    expect(mockPush).toHaveBeenCalledWith('/wo/wo-1/doc/doc-7');
  });

  test('an order not on the device yet waits for one sync pass, then renders', async () => {
    mockWorld = await createWorldAsync([]);
    mockWorld.engine.syncNow.mockImplementation(async () => { await mockWorld.store.put(wo('wo-1', {})); });
    const D = detail();
    await render(<D />);
    expect(await screen.findByText(/WO-001284/)).toBeTruthy();
    expect(mockWorld.engine.syncNow).toHaveBeenCalledTimes(1);
  });
});

describe('W2 scr-mob-settings entry points', () => {
  test('"Download more work" opens Downloads', async () => {
    mockWorld = await createWorldAsync([]);
    const S = settings();
    await act(async () => { render(<S />); });
    await userEvent.setup().press(screen.getByRole('button', { name: 'Download more work' }));
    expect(mockPush).toHaveBeenCalledWith('/settings/download');
  });

  test('"Count sheets" is NOT offered without inventory.count', async () => {
    mockWorld = await createWorldAsync([lookup('auth_me', { permissions: ['inventory.view'] }), countSheet('cs-1', 'CC-0031')]);
    const S = settings();
    await act(async () => { render(<S />); });
    expect(screen.queryByText('Count sheets')).toBeNull();
  });

  test('"Count sheets" is offered with inventory.count and lists the sheets on the device, each opening its sheet', async () => {
    mockWorld = await createWorldAsync([lookup('auth_me', { permissions: ['inventory.count'] }), countSheet('cs-1', 'CC-0031')]);
    const S = settings();
    await act(async () => { render(<S />); });
    const user = userEvent.setup();
    await user.press(await screen.findByText('Count sheets'));
    await user.press(await screen.findByText('Count CC-0031'));
    expect(mockPush).toHaveBeenCalledWith('/countsheet/cs-1');
  });
});

describe('W2 shell header', () => {
  test('My day has no back link even with a screen behind it (K8-89: My day is the root)', async () => {
    mockWorld = await createWorldAsync([]);
    const { AppHeader } = shell();
    await act(async () => { render(<AppHeader route={{ name: 'my-day' }} options={{ title: 'My day' }} back={{ title: 'Sign in' }} />); });
    expect(screen.queryByTestId('ww-back')).toBeNull();
    expect(screen.getByRole('header', { name: 'My day' })).toBeTruthy();
  });

  test('a pushed screen shows "Back" and the sync strip with "Details"', async () => {
    mockWorld = await createWorldAsync([]);
    const { AppHeader } = shell();
    await act(async () => { render(<AppHeader route={{ name: 'settings/download' }} options={{ title: 'Downloads' }} back={{ title: 'Settings' }} />); });
    expect(screen.getByTestId('ww-back')).toBeTruthy();
    expect(screen.getByRole('link', { name: 'Back' })).toBeTruthy();
    expect(await screen.findByText('Synced 2 min ago')).toBeTruthy();
    await userEvent.setup().press(screen.getByRole('link', { name: 'Details' }));
    expect(mockPush).toHaveBeenCalledWith('/sync');
  });
});
