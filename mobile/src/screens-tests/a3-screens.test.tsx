// Run 8 R5a A3 (QA Engineer, tests first, RED): the R3b technician screens, UNCHANGED read paths, rendered over a store
// filled by the REAL download apply (../sync/pull applyChanges) from the SERVER row shape (r5Contract S1) - never over
// a hand-seeded value. This is the proof K8-39(a) asked for: today the detail sits under value.detail and these screens
// render "No meter", an empty checklist, no transitions. Mocks follow the r3b screen suites.
// DISCLOSED EDIT (QA Engineer, Run 8 Gate 4, K8-112 (2) / K8-114): hold needs a reason - the mockup governs
// (scr-mob-wo-status "Reason needed"). The two tests pressing "On hold" now fill ww-status-reason and press
// "Save status" before reading the queue; their transition/rowVersion assertions are unchanged.
import { act, render, screen, userEvent } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { applyChanges } from '../sync/pull';
import { createWorldAsync, queuedAsync, type World } from './r3bWorld';
import { BinId, LookupIds, WoId, load, serverCountRow, serverLookupRow, serverWorkOrderRow } from '../testing/r5Contract';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

let mockParams: Record<string, string> = { id: WoId };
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

const screenOf = (path: string) => load<{ default: ComponentType }>(path, 'A3 / K8-67').default;

async function downloadedWorldAsync(): Promise<World> {
  const w = await createWorldAsync([]);
  await applyChanges(w.store, 'work_order', [serverWorkOrderRow()]);
  await applyChanges(w.store, 'lookup', [serverLookupRow(LookupIds.authMe, { permissions: ['inventory.count'] })]);
  await applyChanges(w.store, 'count', [serverCountRow('cc-31')]);
  return w;
}

beforeEach(async () => {
  mockParams = { id: WoId };
  mockWorld = await downloadedWorldAsync();
});

async function renderSettled(C: ComponentType): Promise<void> {
  await act(async () => { render(<C />); });
}

describe('A3: the downloaded detail drives the existing screens', () => {
  test('wo detail shows the priority, asset and location names from the detail', async () => {
    await renderSettled(screenOf('../app/wo/[id]'));
    expect(await screen.findByText(/WO-001284 - Transfer pump 2 bearing/)).toBeTruthy();
    expect(screen.getByText(/Emergency/)).toBeTruthy(); // RED: priority is under value.detail today
    expect(screen.getByText('AST-000142 Transfer pump 2')).toBeTruthy();
    expect(screen.getByText('Boiler house')).toBeTruthy();
  });

  test('checklist lists the downloaded steps (required marked; no invented safety flag - K8-68 #1)', async () => {
    await renderSettled(screenOf('../app/wo/[id]/checklist'));
    expect(await screen.findByText('Lock out pump 2')).toBeTruthy();
    expect(screen.getByText('Check bearing temperature')).toBeTruthy();
    expect(screen.getAllByText('Required').length).toBeGreaterThan(0);
    expect(screen.queryByText('Safety step')).toBeNull(); // safety false from the feed: never marked by the device
  });

  test('readings shows the downloaded meter with its unit', async () => {
    await renderSettled(screenOf('../app/wo/[id]/readings'));
    expect(await screen.findByText('Bearing temperature')).toBeTruthy();
    expect(screen.queryByText('No meter on this work order.')).toBeNull();
  });

  test('parts SHOWS the bin code and SENDS the binId GUID (K8-68 S2) - a GUID is never shown', async () => {
    await renderSettled(screenOf('../app/wo/[id]/parts'));
    expect(await screen.findByText('Bearing 6205 (PRT-6205)')).toBeTruthy();
    expect(screen.getByText(/On hand 4 in A-03 - as of/)).toBeTruthy();
    expect(screen.queryByText(new RegExp(BinId))).toBeNull();

    const user = userEvent.setup();
    await user.press(screen.getByText('Bearing 6205 (PRT-6205)'));
    await user.press(await screen.findByText(/^Issue/));
    const ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(1);
    expect((ops[0].body as { binId?: string }).binId).toBe(BinId); // RED today: the screen sends the display bin
    expect(screen.queryByText(new RegExp(BinId))).toBeNull();
  });

  test('status offers the server transition CODES as words, never complete, and queues the CODE with the rowVersion', async () => {
    await renderSettled(screenOf('../app/wo/[id]/status'));
    expect(await screen.findByText('Start work')).toBeTruthy(); // 'start'
    expect(screen.getByText('On hold')).toBeTruthy(); // 'hold'
    expect(screen.queryByText(/^Complete/i)).toBeNull(); // 'complete' is never offered (closeout is the road)

    const user = userEvent.setup();
    await user.press(screen.getByText('On hold'));
    // Was: the op was queued on the "On hold" press alone - K8-112 (2): the reason step comes first
    await user.type(await screen.findByTestId('ww-status-reason'), 'Waiting for parts');
    await user.press(screen.getByText('Save status'));
    const ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(1);
    const body = ops[0].body as { transition?: string; rowVersion?: number };
    expect(body.transition).toBe('hold');
    expect(body.rowVersion).toBe(4);
  });

  test('K8-71: with sync stamp 57 and order version 3, the status transition op sends rowVersion 3', async () => {
    mockWorld = await createWorldAsync([]);
    await applyChanges(mockWorld.store, 'work_order', [serverWorkOrderRow({ rowVersion: 57, detail: { rowVersion: 3 } })]);
    await renderSettled(screenOf('../app/wo/[id]/status'));
    const user = userEvent.setup();
    await user.press(await screen.findByText('On hold'));
    // Was: the op was queued on the "On hold" press alone - K8-112 (2): the reason step comes first
    await user.type(await screen.findByTestId('ww-status-reason'), 'Waiting for parts');
    await user.press(screen.getByText('Save status'));
    const ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(1);
    expect((ops[0].body as { rowVersion?: number }).rowVersion).toBe(3); // never the sync stamp 57
  });

  test('countsheet renders the downloaded count for an inventory.count holder', async () => {
    mockParams = { id: 'cc-31' };
    await renderSettled(screenOf('../app/countsheet/[id]'));
    expect(await screen.findByText('CC-000031 - Main stores')).toBeTruthy();
    expect(screen.getByTestId('ww-count-cl-1')).toBeTruthy();
    // the downloaded auth_me (flat lookup row, value.permissions) carries inventory.count (guard: the flat row already lands)
    expect(screen.queryByText(/You do not have permission to count/)).toBeNull();
  });
});
