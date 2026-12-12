// Run 8 R5 review fix round (QA Engineer, tests first, RED) - a8 (verify_c3bc098 #8, register K8-82): an offline Release
// shows the order's PRIOR status locally (the server returns to PriorStatus ?? approved - WorkOrderService), never
// in_progress. The downloaded detail carries priorStatus (merged onto the stored value like every detail field).
// REAL builders and queue (r3bWorld). Pins: r5fixContract F-a8.
import { render, screen, userEvent, waitFor } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { load } from '../testing/r5fixContract';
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

let mockWorld: World;
jest.mock('../sync/runtime', () => ({ __esModule: true, syncWorldAsync: async () => mockWorld }));

const statusScreen = () => load<{ default: ComponentType }>('../app/wo/[id]/status', 'a8 / WOM-36').default;

async function releaseAsync(): Promise<{ status?: string }> {
  const S = statusScreen();
  await render(<S />);
  const user = userEvent.setup();
  await user.press(await screen.findByText('Resume work'));
  await waitFor(async () => expect(await queuedAsync(mockWorld)).toHaveLength(1));
  const ops = await queuedAsync(mockWorld);
  expect((ops[0].body as { transition?: string }).transition).toBe('release'); // the CODE is queued (K8-69 2)
  return (await mockWorld.store.get('work_order', 'wo-1'))?.value as { status?: string };
}

describe('a8: an offline Release returns the local status to the prior status', () => {
  test('held from scheduled: the local status is scheduled, not in_progress', async () => {
    mockWorld = await createWorldAsync([wo('wo-1', { status: 'on_hold', priorStatus: 'scheduled', allowedTransitions: ['release', 'cancel'] })]);
    const v = await releaseAsync();
    expect(v.status).toBe('scheduled'); // RED today: StatusAfter.release = 'in_progress'
    expect(await screen.findByText('Status: Scheduled')).toBeTruthy();
    expect(screen.queryByText('Status: In progress')).toBeNull();
  });

  test('no priorStatus downloaded: the local status is approved (the server\'s own fallback)', async () => {
    mockWorld = await createWorldAsync([wo('wo-1', { status: 'on_hold', allowedTransitions: ['release'] })]);
    const v = await releaseAsync();
    expect(v.status).toBe('approved'); // RED today: in_progress
    expect(await screen.findByText('Status: Approved')).toBeTruthy();
  });

  test('control: held from in_progress returns to in_progress', async () => {
    mockWorld = await createWorldAsync([wo('wo-1', { status: 'on_hold', priorStatus: 'in_progress', allowedTransitions: ['release'] })]);
    const v = await releaseAsync();
    expect(v.status).toBe('in_progress');
  });
});
