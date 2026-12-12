// Run 8 WIRING ROUND W4b (QA Engineer, tests first, RED): MOB-17-AC4 "a part quantity of -2 and of 1.5 for a unit that allows
// whole numbers only ... both are refused inline" (audit item 16: "the quantity check is never called"). Jest, because the
// web export's parts screen cannot be given -2 or 1.5 by a person (a +/- stepper from 1), and a count sheet needs a
// storeroom user with a downloaded open count - the check itself is device-side and screen-local.
// MECHANISM today: domain/measure.ts validateQuantity exists and is imported by NO screen: the count sheet queues
// Number(typed) as typed (a -2 count line op is stored), the parts issue never asks.
// Contract: the count sheet refuses -2 INLINE with validateQuantity's words ("Enter a quantity above zero.") and queues
// nothing for that line; the parts screen's Issue calls validateQuantity (the domain/measure module's export) before queueing.
// REAL: the screens, the queue over a MemoryStore (r3bWorld), domain/measure (wrapped in a spy that calls the real function).
import { render, screen, userEvent } from '@testing-library/react-native';
import type { ComponentType } from 'react';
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

jest.mock('../auth/session', () => ({
  __esModule: true,
  ...jest.requireActual('../auth/session'),
  client: () => ({ get: async () => ({ kind: 'network', error: 'offline' }), post: async () => ({ kind: 'network', error: 'offline' }), send: async () => ({ kind: 'network', error: 'offline' }) }),
  hasAccess: () => true,
}));

let mockWorld: World;
jest.mock('../sync/runtime', () => ({ __esModule: true, syncWorldAsync: async () => mockWorld }));

// the REAL check, observed: every call goes through to the real validateQuantity
jest.mock('../domain/measure', () => {
  const actual = jest.requireActual('../domain/measure');
  return { __esModule: true, ...actual, validateQuantity: jest.fn(actual.validateQuantity) };
});

// eslint-disable-next-line @typescript-eslint/no-require-imports
const measure = require('../domain/measure') as { validateQuantity: jest.Mock };
// eslint-disable-next-line @typescript-eslint/no-require-imports
const CountSheet = (require('../app/countsheet/[id]') as { default: ComponentType }).default;
// eslint-disable-next-line @typescript-eslint/no-require-imports
const Parts = (require('../app/wo/[id]/parts') as { default: ComponentType }).default;

beforeEach(() => { measure.validateQuantity.mockClear(); });

describe('W4b MOB-17-AC4: the quantity check is called on the count sheet and parts screens', () => {
  test('count sheet: -2 is refused inline and nothing is queued for it', async () => {
    mockParams = { id: 'cc-31' };
    mockWorld = await createWorldAsync([
      { collection: 'count', id: 'cc-31', value: { code: 'CC-0031', storeroom: 'Main storeroom', lines: [{ id: 'l-1', part: 'Bearing 6309-2RS', bin: 'B-14' }] }, updatedAt: '2026-11-12T06:58:00.000Z' },
      { collection: 'lookup', id: 'auth_me', value: { permissions: ['inventory.count'] }, updatedAt: '2026-11-12T06:58:00.000Z' },
    ]);
    await render(<CountSheet />);
    const user = userEvent.setup();
    expect(await screen.findByText(/CC-0031/)).toBeTruthy();
    await user.type(screen.getByTestId('ww-count-l-1'), '-2');
    await user.press(screen.getByText('Save'));
    // RED today: the count line op {countedQuantity: -2} is queued and "Saved on this device" shows
    /* the count sheet asks the quantity check */ expect(measure.validateQuantity).toHaveBeenCalled();
    /* refused INLINE with the check's words */ expect(await screen.findByText('Enter a quantity above zero.')).toBeTruthy();
    /* nothing queued for a refused quantity */ expect(await queuedAsync(mockWorld)).toHaveLength(0);
    expect(screen.queryByText(/Saved on this device/)).toBeNull();
  });

  test('parts: Issue asks the quantity check before queueing', async () => {
    mockParams = { id: 'wo-1' };
    mockWorld = await createWorldAsync([wo('wo-1', {
      partLines: [{ id: 'pl-1', part: 'Grease cartridge 400 g', code: 'PRT-000532', bin: 'C-02', binId: '0193b2c4-d5e6-7f80-9a1b-0000000000c2', onHand: 12, asOf: '2026-11-12T06:58:00.000Z' }],
    })]);
    await render(<Parts />);
    const user = userEvent.setup();
    await user.press(await screen.findByText(/Grease cartridge 400 g/));
    await user.press(await screen.findByText(/Issue 1/));
    // RED today: parts.tsx never imports domain/measure
    /* the parts issue asks the quantity check */ expect(measure.validateQuantity).toHaveBeenCalled();
    expect(measure.validateQuantity.mock.calls[0][0]).toBe(1);
  });
});
