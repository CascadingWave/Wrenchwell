// Run 8 R5b (QA Engineer, tests first, RED) scr-mob-time over the REAL builders and the REAL queue (send answers
// offline, so every save stays queued):
//   MOB-10-AC1 + R8-23: a hand-entered time older than the late margin asks ONCE for a reason (one field), Save is
//     refused until it is given, and the op carries the USER's reason - not the fixed OfflineLate. Before the margin is
//     downloaded the app prompts beyond 5 minutes (fail toward more prompting).
//   MOB-25-R8-AC2: after Stop / Save time with no network the screen shows "Saved on this device, not yet sent", stays
//     where it is and shows no error.
// Pins: r5bContract B2 + B6.
import { render, screen, userEvent, waitFor } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { OfflineLate } from '../ops/builders';
import {
  LateBanner, LateFallbackMinutes, SavedNotSent, TimeIds, load, localInput, minuteFloor, type LateMarginModule,
} from '../testing/r5bContract';
import { createWorldAsync, queuedAsync, wo, type World } from './r3bWorld';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

const mockPush = jest.fn();
const mockReplace = jest.fn();
const mockBack = jest.fn();
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { push: (...a: unknown[]) => mockPush(...a), back: (...a: unknown[]) => mockBack(...a), replace: (...a: unknown[]) => mockReplace(...a) },
  useLocalSearchParams: () => ({ id: 'wo-1' }),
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

const time = () => load<{ default: ComponentType }>('../app/wo/[id]/time', 'MOB-10 / MOB-25-R8').default;
const margin = () => load<LateMarginModule>('../config/lateMargin', 'MOB-10 R8-23');

const ErrorWords = /error|could not|couldn't|failed|try again/i;

beforeEach(async () => {
  mockPush.mockClear();
  mockReplace.mockClear();
  mockBack.mockClear();
  mockWorld = await createWorldAsync([wo('wo-1', {})]);
});

async function openAddTimeAsync(start: Date, end: Date) {
  const T = time();
  await render(<T />);
  const user = userEvent.setup();
  await user.press(await screen.findByText('Add time by hand')); // scr-mob-time "Timer running" state
  await user.type(await screen.findByTestId(TimeIds.start), localInput(start));
  await user.type(screen.getByTestId(TimeIds.end), localInput(end));
  return user;
}

describe('MOB-10-AC1: a late hand entry asks once for a reason; the op carries the user\'s reason', () => {
  test('margin 60, occurred-at 3 hours ago: ONE reason field, Save refused while empty or blank, then the reason is sent', async () => {
    margin().setLateMarginMinutes(60);
    const start = minuteFloor(Date.now() - 3 * 3_600_000);
    const end = new Date(start.getTime() + 60 * 60_000);
    const user = await openAddTimeAsync(start, end);

    await user.press(screen.getByText('Save time'));
    expect(await screen.findByText('Late entry')).toBeTruthy();
    expect(screen.getByText(LateBanner(60))).toBeTruthy();
    expect(screen.getAllByTestId(TimeIds.reason)).toHaveLength(1); // a single field, not a form
    expect(screen.getByText('Required.')).toBeTruthy();
    expect(await queuedAsync(mockWorld)).toHaveLength(0); // refused without a reason

    await user.type(screen.getByTestId(TimeIds.reason), '   ');
    await user.press(screen.getByText('Save time'));
    expect(await queuedAsync(mockWorld)).toHaveLength(0); // whitespace is not a reason

    await user.clear(screen.getByTestId(TimeIds.reason));
    await user.type(screen.getByTestId(TimeIds.reason), 'Written up after the dead zone at the river pumps');
    await user.press(screen.getByText('Save time'));
    await waitFor(async () => expect(await queuedAsync(mockWorld)).toHaveLength(1));
    const [op] = await queuedAsync(mockWorld);
    expect(op.kind).toBe('time_entry');
    expect(op.path).toBe('/api/v1/work-orders/wo-1/time');
    const body = op.body as { hours?: number; occurredAt?: string; lateReason?: string; id?: string };
    expect(body.lateReason).toBe('Written up after the dead zone at the river pumps');
    expect(body.lateReason).not.toBe(OfflineLate);
    expect(body.occurredAt).toBe(start.toISOString());
    expect(body.hours).toBe(1);
    expect(body.id).toBeTruthy();
  });

  test('margin 60, occurred-at 10 minutes ago: not late - no reason field, Save queues straight away', async () => {
    margin().setLateMarginMinutes(60);
    const start = minuteFloor(Date.now() - 10 * 60_000);
    const user = await openAddTimeAsync(start, minuteFloor(Date.now()));
    await user.press(screen.getByText('Save time'));
    await waitFor(async () => expect(await queuedAsync(mockWorld)).toHaveLength(1));
    expect(screen.queryByTestId(TimeIds.reason)).toBeNull();
    expect(screen.queryByText('Late entry')).toBeNull();
  });

  test('R8-23: margin NOT downloaded yet - 10 minutes ago is late against the 5-minute fallback', async () => {
    margin().setLateMarginMinutes(null);
    const start = minuteFloor(Date.now() - 10 * 60_000);
    const user = await openAddTimeAsync(start, minuteFloor(Date.now()));
    await user.press(screen.getByText('Save time'));
    expect(await screen.findByText(LateBanner(LateFallbackMinutes))).toBeTruthy();
    expect(screen.getAllByTestId(TimeIds.reason)).toHaveLength(1);
    expect(await queuedAsync(mockWorld)).toHaveLength(0);
  });

  test('R8-23 control: margin not downloaded, 3 minutes ago - inside the fallback, no reason asked', async () => {
    margin().setLateMarginMinutes(null);
    const start = minuteFloor(Date.now() - 3 * 60_000);
    const user = await openAddTimeAsync(start, minuteFloor(Date.now()));
    await user.press(screen.getByText('Save time'));
    await waitFor(async () => expect(await queuedAsync(mockWorld)).toHaveLength(1));
    expect(screen.queryByTestId(TimeIds.reason)).toBeNull();
  });
});

describe('MOB-25-R8-AC2: saving with no network stays on the screen, says "not yet sent", no error', () => {
  test('Stop timer offline: one op queued, the not-yet-sent line shows, no navigation, no error', async () => {
    const T = time();
    await render(<T />);
    const user = userEvent.setup();
    await user.press(await screen.findByText('Start timer'));
    await user.press(await screen.findByText('Stop timer'));
    await waitFor(async () => expect(await queuedAsync(mockWorld)).toHaveLength(1));
    expect(await screen.findByText(SavedNotSent)).toBeTruthy(); // RED today: Stop shows only "Start timer" again
    expect(screen.getByText('Time')).toBeTruthy(); // still the time screen
    expect(mockPush).not.toHaveBeenCalled();
    expect(mockReplace).not.toHaveBeenCalled();
    expect(mockBack).not.toHaveBeenCalled();
    expect(screen.queryByText(ErrorWords)).toBeNull();
  });

  test('Save time offline (not late): the same not-yet-sent line, no navigation, no error', async () => {
    margin().setLateMarginMinutes(60);
    const start = minuteFloor(Date.now() - 20 * 60_000);
    const user = await openAddTimeAsync(start, minuteFloor(Date.now()));
    await user.press(screen.getByText('Save time'));
    await waitFor(async () => expect(await queuedAsync(mockWorld)).toHaveLength(1));
    expect(await screen.findByText(SavedNotSent)).toBeTruthy();
    expect(mockPush).not.toHaveBeenCalled();
    expect(mockReplace).not.toHaveBeenCalled();
    expect(mockBack).not.toHaveBeenCalled();
    expect(screen.queryByText(ErrorWords)).toBeNull();
  });
});
