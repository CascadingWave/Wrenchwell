// Run 8 R4b scr-mob-device (MOB-23, MOB-20, D32) and scr-mob-wipe (MOB-20, R8-41; QA Engineer, tests first, RED).
// settings/device.tsx shows this install (name defaulting to the model, app version, the REAL unsynced count from the
// queue) and offers "Remove data from this phone" ONLY after a confirmed empty queue, saying why otherwise (mockup
// state 2). The device never offers a mode switch (K8-57 1: mode is administrator-set). wipe.tsx shows ONLY the R8-41
// wording - the mockup's "1 entry could not be sent and was not saved" yields (SA-4): unsent work goes to the
// quarantine intake (K8-60), it is never "not saved".
import { act, render, screen } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { load } from '../testing/r4Contract';
import { newOp } from '../testing/r2Contract';
import { createWorldAsync, wo, type World } from './r3bWorld';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

jest.mock('expo-router', () => ({
  __esModule: true,
  router: { push: jest.fn(), back: jest.fn(), replace: jest.fn() },
  useLocalSearchParams: () => ({}),
  useFocusEffect: jest.fn(),
  Link: () => null,
}));

jest.mock('expo-device', () => ({ __esModule: true, modelName: 'Pixel 9', osVersion: '16' }));

jest.mock('../auth/session', () => ({
  __esModule: true,
  ...jest.requireActual('../auth/session'),
  hasAccess: () => true,
  deviceRowIdAsync: async () => 'dev-row-9',
  requestContext: () => ({ appVersion: '1.0.3', platform: 'android', deviceId: 'dev-row-9' }),
  client: () => ({
    get: jest.fn(async () => ({ kind: 'network', error: 'offline' })),
    post: jest.fn(async () => ({ kind: 'network', error: 'offline' })),
    put: jest.fn(async () => ({ kind: 'network', error: 'offline' })),
    send: jest.fn(async () => ({ kind: 'network', error: 'offline' })),
  }),
}));

let mockWorld: World;
jest.mock('../sync/runtime', () => ({ __esModule: true, syncWorldAsync: async () => mockWorld }));

const device = () => load<{ default: ComponentType }>('../app/settings/device', 'MOB-23 / MOB-20').default;
const wipeScreen = () => load<{ default: ComponentType }>('../app/wipe', 'MOB-20 / R8-41').default;

async function worldWithQueuedAsync(n: number): Promise<World> {
  const w = await createWorldAsync([wo('wo-1', {})]);
  for (let i = 0; i < n; i++) {
    await w.queue.enqueue({ collection: 'note', id: `n${i}`, value: { text: 'x' }, updatedAt: '2026-11-12T07:00:00.000Z' }, newOp(`op-${i}`, `wo-${i}`));
  }
  return w;
}

describe('scr-mob-device', () => {
  test('3 entries waiting: the unsynced count is 3 and Remove data is disabled with the reason', async () => {
    mockWorld = await worldWithQueuedAsync(3);
    const D = device();
    const r = await render(<D />);

    expect(await screen.findByText('Send your 3 waiting entries first. Removing data would lose them.')).toBeTruthy();
    expect(screen.getByText(/Unsynced/)).toBeTruthy();
    expect(screen.getAllByText(/\b3\b/).length).toBeGreaterThanOrEqual(1);
    const remove = screen.getByTestId('ww-device-remove');
    expect(remove.props.accessibilityState?.disabled === true || remove.props.disabled === true).toBe(true);
    await act(async () => { r.unmount(); }); // K8-37
  });

  test('an empty queue: Unsynced 0, Remove data enabled; the name is the model and the app version is shown', async () => {
    mockWorld = await worldWithQueuedAsync(0);
    const D = device();
    const r = await render(<D />);

    expect(await screen.findByText(/Pixel 9/)).toBeTruthy();
    expect(screen.getByText(/1\.0\.3/)).toBeTruthy();
    const remove = screen.getByTestId('ww-device-remove');
    expect(remove.props.accessibilityState?.disabled === true || remove.props.disabled === true).toBe(false);
    expect(screen.queryByText(/Send your \d+ waiting entr/)).toBeNull();
    await act(async () => { r.unmount(); });
  });

  test('the device never offers a mode switch (administrator-set, K8-57 1)', async () => {
    mockWorld = await worldWithQueuedAsync(0);
    const D = device();
    const r = await render(<D />);
    await screen.findByText(/Pixel 9/);

    expect(screen.queryByRole('switch')).toBeNull();
    expect(screen.queryByText(/Switch to workstation|Set mode|Change mode/i)).toBeNull();
    await act(async () => { r.unmount(); });
  });
});

describe('scr-mob-wipe (R8-41)', () => {
  test('shows "This device was removed by your administrator" and nothing from the work', async () => {
    mockWorld = await worldWithQueuedAsync(0);
    const W = wipeScreen();
    const r = await render(<W />);

    expect(await screen.findByText('This device was removed by your administrator')).toBeTruthy();
    expect(screen.queryByText(/WO-\d+/)).toBeNull();
    expect(screen.queryByText(/Transfer pump/)).toBeNull();
    // unsent work went to the quarantine intake (K8-60): never told as lost
    expect(screen.queryByText(/not saved|was lost|were lost/i)).toBeNull();
    await act(async () => { r.unmount(); });
  });
});
