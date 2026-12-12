// Run 8 W6-H mobile pass C (Developer, DISCLOSED - the implementer pins its own fix, RED first): K8-114 ruling (3) - the
// status "Reason needed" step's "When did this happen" EDIT control (scr-mob-wo-status s2: "Today 08:40", hint "Change if
// you are entering this later."). The chosen time is the op's occurredAt; a time in the future is refused with the time
// screen's own rule and wording (domain/handTime: now + the server's 2 min clock tolerance). ww-status-reason and
// "Save status" stay. REAL builders and queue (r3bWorld); only Date is faked (timers stay real for userEvent).
import { render, screen, userEvent, waitFor } from '@testing-library/react-native';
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

import WorkOrderStatus from '../app/wo/[id]/status';

const Now = new Date(2026, 10, 13, 10, 0, 0); // device local 10:00

beforeEach(() => {
  jest.useFakeTimers({
    doNotFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'setImmediate', 'clearImmediate',
      'nextTick', 'queueMicrotask', 'requestAnimationFrame', 'cancelAnimationFrame', 'requestIdleCallback',
      'cancelIdleCallback', 'performance', 'hrtime'],
  });
  jest.setSystemTime(Now);
});

afterEach(() => { jest.useRealTimers(); });

async function holdStepAsync() {
  mockWorld = await createWorldAsync([wo('wo-1', { status: 'in_progress', allowedTransitions: ['hold'] })]);
  await render(<WorkOrderStatus />);
  const user = userEvent.setup();
  await user.press(await screen.findByText('On hold'));
  await user.type(await screen.findByTestId('ww-status-reason'), 'Waiting for the vibration meter');
  return user;
}

describe('K8-114 (3): "When did this happen" on the status reason step', () => {
  test('the control is editable and starts at "Today HH:MM" of now, with the mockup hint', async () => {
    await holdStepAsync();
    const when = await screen.findByTestId('ww-status-when'); // RED before the fix: a static text, no input
    expect(when.props.value).toBe('Today 10:00');
    expect(screen.getByText('When did this happen')).toBeTruthy();
    expect(screen.getByText('Change if you are entering this later.')).toBeTruthy();
  });

  test('an earlier time today is the op\'s occurredAt', async () => {
    const user = await holdStepAsync();
    const when = await screen.findByTestId('ww-status-when');
    await user.clear(when);
    await user.type(when, 'Today 08:40');
    await user.press(screen.getByText('Save status'));
    await waitFor(async () => expect(await queuedAsync(mockWorld)).toHaveLength(1));
    const op = (await queuedAsync(mockWorld))[0];
    const at = new Date(2026, 10, 13, 8, 40).toISOString();
    expect((op.body as { occurredAt?: string; reasonText?: string }).occurredAt).toBe(at);
    expect((op.body as { reasonText?: string }).reasonText).toBe('Waiting for the vibration meter');
    expect(op.occurredAt).toBe(at);
  });

  test('a full date and time (YYYY-MM-DD HH:MM) is read too', async () => {
    const user = await holdStepAsync();
    const when = await screen.findByTestId('ww-status-when');
    await user.clear(when);
    await user.type(when, '2026-11-12 16:05');
    await user.press(screen.getByText('Save status'));
    await waitFor(async () => expect(await queuedAsync(mockWorld)).toHaveLength(1));
    expect((await queuedAsync(mockWorld))[0].occurredAt).toBe(new Date(2026, 10, 12, 16, 5).toISOString());
  });

  test('a time in the future is refused in words and nothing is queued', async () => {
    const user = await holdStepAsync();
    const when = await screen.findByTestId('ww-status-when');
    await user.clear(when);
    await user.type(when, 'Today 11:30');
    await user.press(screen.getByText('Save status'));
    expect(await screen.findByText('The time cannot be in the future.')).toBeTruthy();
    expect(await queuedAsync(mockWorld)).toHaveLength(0);
    expect(screen.getByTestId('ww-status-reason')).toBeTruthy(); // still on the reason step
  });

  test('a time that is not a time is refused in words and nothing is queued', async () => {
    const user = await holdStepAsync();
    const when = await screen.findByTestId('ww-status-when');
    await user.clear(when);
    await user.type(when, 'this morning');
    await user.press(screen.getByText('Save status'));
    expect(await screen.findByText('Enter the time as Today HH:MM or YYYY-MM-DD HH:MM.')).toBeTruthy();
    expect(await queuedAsync(mockWorld)).toHaveLength(0);
  });

  test('control: left as it is, the op carries now', async () => {
    const user = await holdStepAsync();
    await user.press(screen.getByText('Save status'));
    await waitFor(async () => expect(await queuedAsync(mockWorld)).toHaveLength(1));
    expect((await queuedAsync(mockWorld))[0].occurredAt).toBe(new Date(2026, 10, 13, 10, 0).toISOString());
  });
});
