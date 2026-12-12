// Run 8 R5 review fix round (QA Engineer, tests first, RED) - b8 (verify_d0850a7 #8, register K8-82; a regulated time
// record): "Add time by hand" refuses a start OR an end later than now + 2 minutes with a visible message and queues
// nothing. The variant that matters most: a past start with a future end (the server only sees occurredAt + hours and
// would accept hours that have not happened). REAL builders and queue (r3bWorld). Pins: r5fixContract F-b8.
import { render, screen, userEvent } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { TimeIds, localInput, minuteFloor, type LateMarginModule } from '../testing/r5bContract';
import { ClockToleranceMs, FutureTimeText, load } from '../testing/r5fixContract';
import { createWorldAsync, queuedAsync, wo, type World } from './r3bWorld';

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
  useLocalSearchParams: () => ({ id: 'wo-1' }),
  useFocusEffect: jest.fn(),
  Link: () => null,
}));

const mockNet = jest.fn(async (..._a: unknown[]) => ({ kind: 'network' as const, error: 'offline' }));
jest.mock('../auth/session', () => ({
  __esModule: true,
  ...jest.requireActual('../auth/session'),
  client: () => ({ get: (...a: unknown[]) => mockNet(...a), post: (...a: unknown[]) => mockNet(...a), send: (...a: unknown[]) => mockNet(...a) }),
  hasAccess: () => true,
}));

let mockWorld: World;
jest.mock('../sync/runtime', () => ({ __esModule: true, syncWorldAsync: async () => mockWorld }));

const time = () => load<{ default: ComponentType }>('../app/wo/[id]/time', 'b8 / MOB-10').default;
const margin = () => load<LateMarginModule>('../config/lateMargin', 'b8 / R8-23');

beforeEach(async () => {
  mockWorld = await createWorldAsync([wo('wo-1', {})]);
  margin().setLateMarginMinutes(60);
});

async function saveHandTimeAsync(start: Date, end: Date, reason?: string): Promise<void> {
  const T = time();
  await render(<T />);
  const user = userEvent.setup();
  await user.press(await screen.findByText('Add time by hand'));
  await user.type(await screen.findByTestId(TimeIds.start), localInput(start));
  await user.type(screen.getByTestId(TimeIds.end), localInput(end));
  if (reason !== undefined) {
    const field = screen.queryByTestId(TimeIds.reason); // the late reason field shows from the typed start (R5b B2)
    if (field !== null) await user.type(field, reason);
  }
  await user.press(screen.getByText('Save time'));
}

describe('b8: a hand time entry may not start or end in the future', () => {
  test('a start AND end later than now + 2 min: refused with the message, nothing queued', async () => {
    const start = minuteFloor(Date.now() + 60 * 60_000);
    const end = new Date(start.getTime() + 60 * 60_000);
    await saveHandTimeAsync(start, end);
    expect(await screen.findByText(FutureTimeText)).toBeTruthy(); // RED today: no future check, the op is queued
    expect(await queuedAsync(mockWorld)).toHaveLength(0);
  });

  test('a PAST start with a FUTURE end (3 h not yet worked): refused, nothing queued', async () => {
    const start = minuteFloor(Date.now() - 30 * 60_000);
    const end = minuteFloor(Date.now() + 3 * 3_600_000);
    await saveHandTimeAsync(start, end);
    expect(await screen.findByText(FutureTimeText)).toBeTruthy(); // RED today: queued as 3.5 hours of labour
    expect(await queuedAsync(mockWorld)).toHaveLength(0);
  });

  test('a late past start with a future end is refused even with a late reason typed', async () => {
    const start = minuteFloor(Date.now() - 3 * 3_600_000);
    const end = minuteFloor(Date.now() + 2 * 3_600_000);
    await saveHandTimeAsync(start, end, 'Forgot to log it');
    expect(await screen.findByText(FutureTimeText)).toBeTruthy();
    expect(await queuedAsync(mockWorld)).toHaveLength(0);
  });

  test('control: an end within the 2-minute tolerance (the current minute) is accepted and queued once', async () => {
    const end = minuteFloor(Date.now() + ClockToleranceMs - 60_000);
    const start = new Date(end.getTime() - 30 * 60_000);
    await saveHandTimeAsync(start, end);
    expect(screen.queryByText(FutureTimeText)).toBeNull();
    expect(await queuedAsync(mockWorld)).toHaveLength(1);
  });
});
