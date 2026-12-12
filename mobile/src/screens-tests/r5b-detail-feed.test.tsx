// Run 8 R5b MOB-06-AC2 + MOB-10-AC4 (QA Engineer, tests first, RED): the SERVER's detail reaches the screens. The
// work_order changes row's detail carries documents [{id, name}], timeEntries [{..., recordedAt, enteredBy}] and the
// site's time zone (backend pin R5bDetailFeedTests.cs D1-D4); the apply marks each document offline when its file is
// on the device, and the work order screen shows each time entry's server time of record and who entered it.
// REAL MemoryStore (r3bWorld). Pins: r5bContract B7 (with B1 and B3).
import { render, screen } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { applyChanges } from '../sync/pull';
import { serverWorkOrderRow, WoId } from '../testing/r5Contract';
import { load, withDetailExtras, type ServerTimeEntry } from '../testing/r5bContract';
import { createWorldAsync, wo, type World } from './r3bWorld';
import type { StoredRecord } from '../store/types';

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
  router: { push: (...a: unknown[]) => mockPush(...a), back: jest.fn(), replace: jest.fn() },
  useLocalSearchParams: () => mockParams,
  useFocusEffect: jest.fn(),
  Link: () => null,
}));

let mockWorld: World;
jest.mock('../sync/runtime', () => ({
  __esModule: true,
  syncWorldAsync: async () => mockWorld,
}));

const detail = () => load<{ default: ComponentType }>('../app/wo/[id]', 'MOB-10-AC4').default;

const Manual = { id: 'att-1', name: 'Pump manual P2-SM.pdf' };
const Drawing = { id: 'att-2', name: 'Seal drawing.pdf' };
const Sheet = { id: 'att-3', name: 'Inspection sheet.pdf' };

function file(id: string, localUri: string | undefined): StoredRecord {
  return { collection: 'document', id, value: { name: id, mime: 'application/pdf', ...(localUri === undefined ? {} : { localUri }) }, updatedAt: '2026-11-12T06:58:00.000Z' };
}

// 2026-11-12 is CST (UTC-6) in America/Chicago: 16:15Z = 10:15, 22:40Z = 16:40, 14:05Z = 08:05, 15:30Z = 09:30
const Tess: ServerTimeEntry = {
  id: 'te-1', occurredAt: '2026-11-12T16:15:00.000Z', recordedAt: '2026-11-12T22:40:00.000Z', enteredBy: 'Tess Technician',
  hours: 1.5, late: true, lateReason: 'Entered after the night shift',
};
const Sam: ServerTimeEntry = {
  id: 'te-2', occurredAt: '2026-11-12T14:05:00.000Z', recordedAt: '2026-11-12T15:30:00.000Z', enteredBy: 'Sam Supervisor',
  hours: 0.5, late: false, lateReason: null,
};

beforeEach(() => {
  mockPush.mockClear();
  mockParams = { id: 'wo-1' };
});

describe('B7 apply: the server detail lands on the stored work order', () => {
  test('value.documents = detail.documents in server order, offline true only where the file is on the device', async () => {
    const w = await createWorldAsync([file(Manual.id, 'file:///docs/att-1.pdf'), file(Sheet.id, undefined)]);
    const row = withDetailExtras(serverWorkOrderRow(), { documents: [Manual, Drawing, Sheet] });
    await applyChanges(w.store, 'work_order', [row]);

    const v = (await w.store.get('work_order', WoId))?.value as { documents?: unknown };
    // RED today: the merge copies detail.documents as served - no offline flag on any document
    expect(v.documents).toEqual([
      { id: Manual.id, name: Manual.name, offline: true },
      { id: Drawing.id, name: Drawing.name, offline: false }, // no 'document' record
      { id: Sheet.id, name: Sheet.name, offline: false }, // a record with no localUri is not downloaded (B1)
    ]);
  });

  test('guard: timeEntries and siteTimeZone merge unchanged onto the value', async () => {
    const w = await createWorldAsync();
    const row = withDetailExtras(serverWorkOrderRow(), { timeEntries: [Tess, Sam], siteTimeZone: 'America/Chicago', documents: [] });
    await applyChanges(w.store, 'work_order', [row]);
    const v = (await w.store.get('work_order', WoId))?.value as { timeEntries?: unknown; siteTimeZone?: unknown; documents?: unknown };
    expect(v.timeEntries).toEqual([Tess, Sam]);
    expect(v.siteTimeZone).toBe('America/Chicago');
    expect(v.documents).toEqual([]);
  });
});

describe('B7 screen: the work order shows each time entry with the server time of record and who entered it', () => {
  test('each entry reads "Time of record HH:MM (server)" and "Occurred HH:MM as entered by <name>" in the site zone', async () => {
    mockWorld = await createWorldAsync([wo('wo-1', { timeEntries: [Tess, Sam], siteTimeZone: 'America/Chicago' })]);
    const D = detail();
    await render(<D />);
    // RED today: wo/[id] renders no time entries
    expect(await screen.findByText('Time of record 16:40 (server)')).toBeTruthy();
    expect(screen.getByText('Occurred 10:15 as entered by Tess Technician')).toBeTruthy();
    expect(screen.getByText('Time of record 09:30 (server)')).toBeTruthy();
    expect(screen.getByText('Occurred 08:05 as entered by Sam Supervisor')).toBeTruthy();
  });

  test('the SITE zone governs: the same entries in Europe/London', async () => {
    mockWorld = await createWorldAsync([wo('wo-1', { timeEntries: [Tess], siteTimeZone: 'Europe/London' })]);
    const D = detail();
    await render(<D />);
    expect(await screen.findByText('Time of record 22:40 (server)')).toBeTruthy();
    expect(screen.getByText('Occurred 16:15 as entered by Tess Technician')).toBeTruthy();
  });

  test('negative: no time entries -> nothing labelled "Time of record" or "(server)"', async () => {
    mockWorld = await createWorldAsync([wo('wo-1', { siteTimeZone: 'America/Chicago' })]);
    const D = detail();
    await render(<D />);
    expect(await screen.findByText(/WO-001284/)).toBeTruthy();
    expect(screen.queryByText(/Time of record/)).toBeNull();
    expect(screen.queryByText(/\(server\)/)).toBeNull();
  });
});
