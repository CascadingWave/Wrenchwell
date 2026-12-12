// Run 12 R4 (SAF-58-AC1, AC2; S28: the existing pre-use screen, no new screen; Builder B19): the out-of-service banner of the pre-use check.
// The asset read (online, when the check opens) names status, outOfServiceReason and outOfServiceSince; the banner shows "OUT OF SERVICE:
// <reason>" and the since in the site zone. A submit the server refuses 409 asset_out_of_service shows that banner instead of the generic
// saved words (the REAL queue and ledger keep the refusal; the engine's pass is a REAL drain of the queue). A failed item is still submitted.
import { act, fireEvent, render, screen } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import type { SendResult } from '../queue';
import { createWorldAsync, type World } from './r3bWorld';
import { outOfServiceOfAsset, outOfServiceWords, reasonOfRefusal, sinceText } from '../domain/outOfService';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

const CYCLE = '01a1d6fa-0000-7000-8000-0000000000c1';
const ASSET = '01a1d6fa-0000-7000-8000-0000000000a1';

jest.mock('expo-router', () => ({
  __esModule: true,
  router: { push: jest.fn(), back: jest.fn(), replace: jest.fn() },
  useLocalSearchParams: () => ({ cycleId: '01a1d6fa-0000-7000-8000-0000000000c1' }),
  useNavigation: () => ({ setOptions: jest.fn() }),
  useFocusEffect: jest.fn(),
  Link: () => null,
}));

const mockGet = jest.fn();
jest.mock('../auth/session', () => ({
  __esModule: true,
  ...jest.requireActual('../auth/session'),
  client: () => ({ get: mockGet, post: jest.fn(), send: jest.fn() }),
  hasAccess: () => true,
}));

let mockWorld: World;
jest.mock('../sync/runtime', () => ({
  __esModule: true,
  syncWorldAsync: async () => mockWorld,
}));

const SINCE = '2027-03-08T12:10:00Z';
const CHECK = {
  cycleId: CYCLE, pmName: 'Truck pre-use', pmNumber: 'PM-000214', assetId: ASSET, assetLabel: 'T-014 Forklift', siteTzId: 'America/Chicago',
  steps: [{ stepId: 's1', sequence: 1, label: 'Horn works', safety: true }],
};
const REFUSAL = 'OUT OF SERVICE: Failed pre-use: Overheating. This asset cannot be checked as passed until it is returned to service.';

function answer(asset: Record<string, unknown> | null): void {
  mockGet.mockImplementation(async (path: string) => {
    if (path.startsWith('/api/v1/scheduling/inspections/preuse/')) return { kind: 'ok', status: 200, body: CHECK };
    if (path.startsWith('/api/v1/assets/')) return asset === null ? { kind: 'network', error: 'offline' } : { kind: 'ok', status: 200, body: asset };
    return { kind: 'network', error: 'offline' };
  });
}

async function renderScreen(send: SendResult | null): Promise<void> {
  mockWorld = await createWorldAsync([]);
  if (send !== null) {
    mockWorld.send.mockImplementation(async () => send);
    mockWorld.engine.syncNow.mockImplementation(async () => { await mockWorld.queue.drainOnce({ skipBackoff: true }); });
  }
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const Screen = (require('../app/preuse/[cycleId]') as { default: ComponentType }).default;
  await act(async () => { render(<Screen />); });
  await screen.findByText('Horn works');
}

async function submitWith(result: 'Pass' | 'Fail'): Promise<void> {
  await act(async () => { fireEvent.press(screen.getByText('Horn works')); });
  const choice = await screen.findByText(result);
  await act(async () => { fireEvent.press(choice); });
  await act(async () => { fireEvent.press(screen.getByText('Submit')); });
}

beforeEach(() => mockGet.mockReset());

describe('R4 SAF-58-AC1: the out-of-service banner on the pre-use screen', () => {
  test('an out-of-service asset shows "OUT OF SERVICE: <reason>" and the since in the site zone, as an alert', async () => {
    answer({ id: ASSET, status: 'out_of_service', outOfServiceReason: 'Failed pre-use: Overheating', outOfServiceSince: SINCE });
    await renderScreen(null);
    const banner = await screen.findByTestId('ww-preuse-oos');
    expect(banner.props.accessibilityRole).toBe('alert');
    expect(screen.getByText('OUT OF SERVICE: Failed pre-use: Overheating')).toBeTruthy();
    expect(screen.getByTestId('ww-preuse-oos-since').props.children).toBe(`Out of service since ${sinceText(SINCE, 'America/Chicago')}.`);
    expect(sinceText(SINCE, 'America/Chicago')).toMatch(/^2027-03-08 06:10 (CST|GMT-6)$/);
  });

  test('negative: an asset in service shows no banner', async () => {
    answer({ id: ASSET, status: 'in_service', outOfServiceReason: null, outOfServiceSince: null });
    await renderScreen(null);
    expect(screen.queryByTestId('ww-preuse-oos')).toBeNull();
  });

  test('a pass refused 409 asset_out_of_service shows the banner with the reason instead of the saved words', async () => {
    answer(null); // offline asset read: the banner comes only from the refusal
    await renderScreen({ kind: 'problem', status: 409, problem: { code: 'asset_out_of_service', detail: REFUSAL } });
    expect(screen.queryByTestId('ww-preuse-oos')).toBeNull();
    await submitWith('Pass');
    expect(await screen.findByText('OUT OF SERVICE: Failed pre-use: Overheating')).toBeTruthy();
    expect(screen.queryByText('Saved on this device, not yet sent.')).toBeNull();
    expect(screen.queryByText('Submitted.')).toBeNull();
    const ops = await mockWorld.queue.all();
    expect(ops.map(o => [o.state, o.lastErrorCode])).toEqual([['rejected', 'asset_out_of_service']]);
    expect(screen.getByText('Submit')).toBeTruthy(); // a failed item can still be recorded (SAF-58-AC2)
  });

  test('control: a check the server takes at once reads Submitted (no banner); offline it stays Saved on this device', async () => {
    answer({ id: ASSET, status: 'in_service' });
    await renderScreen({ kind: 'ok', status: 200, body: {} });
    await submitWith('Fail');
    expect(await screen.findByText('Submitted.')).toBeTruthy();
    expect(screen.queryByTestId('ww-preuse-oos')).toBeNull();

    answer({ id: ASSET, status: 'in_service' });
    await renderScreen(null); // the world's send answers offline; syncNow does nothing
    await submitWith('Pass');
    expect(await screen.findByText('Saved on this device, not yet sent.')).toBeTruthy();
  });

  test('a refusal kept from an earlier visit shows the banner when the check opens again', async () => {
    answer(null);
    await renderScreen({ kind: 'problem', status: 409, problem: { code: 'asset_out_of_service', detail: REFUSAL } });
    await submitWith('Pass');
    const world = mockWorld;
    // reopen on the same world (the queue keeps the rejected op and its ledger detail)
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const Screen = (require('../app/preuse/[cycleId]') as { default: ComponentType }).default;
    screen.unmount();
    mockWorld = world;
    await act(async () => { render(<Screen />); });
    expect(await screen.findByText('OUT OF SERVICE: Failed pre-use: Overheating')).toBeTruthy();
  });
});

describe('R4 SAF-58: outOfService helpers', () => {
  test('the asset read gives the banner only while out of service', () => {
    expect(outOfServiceOfAsset({ status: 'out_of_service', outOfServiceReason: 'Damaged', outOfServiceSince: SINCE })).toEqual({ reason: 'Damaged', since: SINCE });
    expect(outOfServiceOfAsset({ status: 'standby', outOfServiceReason: 'Damaged' })).toBeNull();
    expect(outOfServiceOfAsset(null)).toBeNull();
  });

  test('the refusal text names the reason; any other text names none', () => {
    expect(reasonOfRefusal(REFUSAL)).toBe('Failed pre-use: Overheating');
    expect(reasonOfRefusal('Something else')).toBeNull();
    expect(reasonOfRefusal(undefined)).toBeNull();
  });

  test('a banner without a reason or since says so and leaves the since out', () => {
    expect(outOfServiceWords({ reason: null, since: null })).toEqual({
      title: 'OUT OF SERVICE: reason not recorded', since: null,
      body: 'This check cannot be submitted as passed until the return to service is recorded. A failed item is still recorded.',
    });
  });
});
