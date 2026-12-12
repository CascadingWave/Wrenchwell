// Run 8 W6-H mobile pass C (Developer, DISCLOSED - the implementer pins its own fix, RED first): K8-114 ruling (4), the
// mobile half of the new feed fields - each read null-safe (an older server, or a row without the field, behaves as today).
//   - SyncRecordRow.scheduledStart drives the offline My day sort: scheduled start, then due, then number;
//   - SyncMeter.unitCode is what a reading op sends as its unit; the meter's label (unit) stays on screen;
//   - SyncPartLine.code (the server falls back to the ItemRef) shows as the part number.
// Rows go through the REAL download apply (../sync/pull applyChanges) in the server's row shape (r5Contract).
import { render, screen, userEvent, waitFor } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { applyChanges } from '../sync/pull';
import { createWorldAsync, queuedAsync, type World } from './r3bWorld';
import { serverWorkOrderRow } from '../testing/r5Contract';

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
  useLocalSearchParams: () => ({ id: mockWoId }),
  useFocusEffect: jest.fn(),
  Link: () => null,
}));

const mockWoId = '0192f3a0-0000-7000-8000-000000000a01';
const mockGet = jest.fn(async () => ({ kind: 'network', error: 'offline' }));
jest.mock('../auth/session', () => ({
  ...jest.requireActual('../auth/session'),
  __esModule: true,
  client: () => ({ get: (...a: unknown[]) => mockGet(...(a as [])) }),
  hasAccess: () => true,
}));

let mockWorld: World;
jest.mock('../sync/runtime', () => ({ __esModule: true, syncWorldAsync: async () => mockWorld }));

type Row = ReturnType<typeof serverWorkOrderRow>;

function row(id: string, number: string, extra: Record<string, unknown>, detail: Partial<Row['detail']> = {}): Row {
  const base = serverWorkOrderRow({ id, detail });
  return { ...base, number, title: `Order ${number}`, ...extra } as Row;
}

describe('K8-114 (4): the new feed fields on the device', () => {
  test('My day (downloaded): scheduled start first, then due, then number', async () => {
    mockWorld = await createWorldAsync([]);
    await applyChanges(mockWorld.store, 'work_order', [
      row('wo-c', 'WO-000003', { scheduledStart: null, dueLocalDate: '2026-11-13' }),
      row('wo-a', 'WO-000001', { scheduledStart: '2026-11-13T13:00:00.000Z', dueLocalDate: '2026-11-12' }),
      row('wo-b', 'WO-000002', { scheduledStart: '2026-11-13T07:30:00.000Z', dueLocalDate: '2026-11-20' }),
      row('wo-e', 'WO-000005', { dueLocalDate: '2026-11-13' }), // an older server: no field at all
      row('wo-d', 'WO-000004', { scheduledStart: null, dueLocalDate: null }),
    ]);
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const MyDay = (require('../app/my-day') as { default: ComponentType }).default;
    await render(<MyDay />);
    await screen.findByText(/WO-000001/);
    const order = screen.getAllByText(/^WO-00000\d - /).map(n => ([] as unknown[]).concat(n.props.children).join('').slice(0, 9));
    expect(order).toEqual(['WO-000002', 'WO-000001', 'WO-000003', 'WO-000005', 'WO-000004']);
  });

  test('a reading op sends the meter\'s unit CODE; the label stays on the screen', async () => {
    mockWorld = await createWorldAsync([]);
    await applyChanges(mockWorld.store, 'work_order', [serverWorkOrderRow({
      id: mockWoId,
      detail: { meters: [{ id: 'm-1', name: 'Run hours', unit: 'Hours', unitCode: 'h', min: null, max: null, lastValue: 18_000, cumulative: true } as never] },
    })]);
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const Readings = (require('../app/wo/[id]/readings') as { default: ComponentType }).default;
    await render(<Readings />);
    const user = userEvent.setup();
    await user.type(await screen.findByTestId('ww-reading-value'), '18450');
    await user.press(screen.getByText('Save reading'));
    await waitFor(async () => expect(await queuedAsync(mockWorld)).toHaveLength(1));
    expect(((await queuedAsync(mockWorld))[0].body as { unit?: string }).unit).toBe('h'); // RED before: 'Hours'
    expect(screen.getAllByText(/Hours/).length).toBeGreaterThan(0);
    expect(screen.queryByText(/^h$/)).toBeNull();
  });

  test('control: a meter without a unit code (an older server) sends its label as today', async () => {
    mockWorld = await createWorldAsync([]);
    await applyChanges(mockWorld.store, 'work_order', [serverWorkOrderRow({
      id: mockWoId,
      detail: { meters: [{ id: 'm-1', name: 'Bearing temperature', unit: 'degC', min: 0, max: 120, lastValue: 61.5, cumulative: false }] },
    })]);
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const Readings = (require('../app/wo/[id]/readings') as { default: ComponentType }).default;
    await render(<Readings />);
    const user = userEvent.setup();
    await user.type(await screen.findByTestId('ww-reading-value'), '62');
    await user.press(screen.getByText('Save reading'));
    await waitFor(async () => expect(await queuedAsync(mockWorld)).toHaveLength(1));
    expect(((await queuedAsync(mockWorld))[0].body as { unit?: string }).unit).toBe('degC');
  });

  test('the part line\'s code shows as the part number; a line with only a code shows the code', async () => {
    mockWorld = await createWorldAsync([]);
    await applyChanges(mockWorld.store, 'work_order', [serverWorkOrderRow({
      id: mockWoId,
      detail: {
        partLines: [
          { id: 'pl-1', part: 'Bearing 6309-2RS', code: 'BRG-6309', bin: 'A-03', binId: null, onHand: 4, asOf: '2026-11-13T06:30:00.000Z' },
          { id: 'pl-2', part: null, code: 'ITEM-REF-77', bin: null, binId: null, onHand: null, asOf: '2026-11-13T06:30:00.000Z' },
        ] as never,
      },
    })]);
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const Parts = (require('../app/wo/[id]/parts') as { default: ComponentType }).default;
    await render(<Parts />);
    expect(await screen.findByText('Bearing 6309-2RS (BRG-6309)')).toBeTruthy();
    expect(screen.getByText('ITEM-REF-77')).toBeTruthy();
  });
});

