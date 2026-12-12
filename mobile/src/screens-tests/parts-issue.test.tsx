// Run 8 R3b MOB-04 + R8-29 (QA Engineer, tests first, RED): the parts screen. Stock figures are ADVISORY and wear
// "as of <time>" (R8-29); an issue decrements the LOCAL view only and queues EXACTLY ONE op under its operationId
// (the P7 builder throws without one - a scan tap must never double-issue). Pins: r3Contract P7, P11.
import { render, screen, userEvent } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { load } from '../testing/r3Contract';
import { createWorldAsync, queuedAsync, wo, type World } from './r3bWorld';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

let mockParams: Record<string, string> = { id: 'wo-1' };
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { push: jest.fn(), back: jest.fn(), replace: jest.fn() },
  useLocalSearchParams: () => mockParams,
  useFocusEffect: jest.fn(),
  Link: () => null,
}));

const mockGet = jest.fn(async (..._a: unknown[]) => ({ kind: 'network' as const, error: 'offline' }));
jest.mock('../auth/session', () => ({
  __esModule: true,
  ...jest.requireActual('../auth/session'),
  client: () => ({ get: (...a: unknown[]) => mockGet(...a), post: (...a: unknown[]) => mockGet(...a), send: (...a: unknown[]) => mockGet(...a) }),
  hasAccess: () => true,
}));

let mockWorld: World;
jest.mock('../sync/runtime', () => ({
  __esModule: true,
  syncWorldAsync: async () => mockWorld,
}));

const parts = () => load<{ default: ComponentType }>('../app/wo/[id]/parts', 'MOB-04').default;

const partLine = {
  // Developer amendment (K8-68 S2, disclosed): a part line carries the bin's display CODE (bin) and its id (binId); the issue
  // route takes the id, the screen shows the code.
  id: 'pl-1', part: 'Grease cartridge 400 g', code: 'PRT-000532', bin: 'C-02', binId: '0193b2c4-d5e6-7f80-9a1b-0000000000c2',
  onHand: 12, asOf: '2026-11-12T06:58:00.000Z',
};

beforeEach(() => { mockParams = { id: 'wo-1' }; });

describe('MOB-04 parts issue offline (R8-29)', () => {
  test('stock shows with its "as of" label; an issue of 2 decrements the LOCAL view to 10 and queues ONE stock_issue op with its operationId', async () => {
    mockWorld = await createWorldAsync([wo('wo-1', { partLines: [partLine] })]);
    const P = parts();
    await render(<P />);
    const user = userEvent.setup();
    expect(await screen.findByText(/Grease cartridge 400 g/)).toBeTruthy();
    // R8-29: the advisory label BEFORE any issue
    expect(screen.getByText(/as of/)).toBeTruthy();
    expect(screen.getByText(/12/)).toBeTruthy();

    await user.press(screen.getByText(/Grease cartridge 400 g/));
    await user.press(await screen.findByText('+')); // 1 -> 2 on the stepper
    await user.press(screen.getByText(/Issue 2/));

    // WIRING: exactly ONE real op, under the operation id the route replays by
    const ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(1);
    expect(ops[0].kind).toBe('stock_issue');
    expect(ops[0].path).toBe('/api/v1/work-orders/wo-1/part-lines/pl-1/issue');
    expect(ops[0].opId.length).toBeGreaterThan(0);
    const body = ops[0].body as { quantity?: number; binId?: string };
    expect(body.quantity).toBe(2);
    expect(body.binId).toBe('0193b2c4-d5e6-7f80-9a1b-0000000000c2'); // the bin's ID, never its display code

    // the LOCAL view decrements (10) and keeps the as-of label; the device never invents a confirmed figure
    expect(await screen.findByText(/10/)).toBeTruthy();
    expect(screen.getByText(/as of/)).toBeTruthy();
    // the queued confirmation wording of scr-mob-parts: stock is confirmed when the entry is sent
    expect(screen.getByText(/Saved on this device/)).toBeTruthy();
  });
});
