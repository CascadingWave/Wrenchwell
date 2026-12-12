// Run 8 R5a MR8-19 (QA Engineer, tests first, RED): offline WORK-ORDER create (K8-39 b discharged by K8-67 2). With
// lookup auth_me carrying work_orders.create, scr-mob-request-new offers the kind choice "Request" | "Work order"; the
// work-order form picks type, priority and location from the downloaded lookup wo_lookups (pressed by their names);
// Save queues the REAL buildWorkOrderOp (POST /api/v1/work-orders - CreateWorkOrder {id, title, typeId, priorityId,
// locationId, assetIds}, no siteId) under its client id and shows the provisional draft label. The R3 stop-gap line
// "will be raised from this request when you are back online" is gone. Pins: r5Contract S4.
//
// CONFLICT SURFACED (not edited): request-new.test.tsx test 3 still pins that stop-gap line for a permitted user and
// "no bare 'Work order' text"; under K8-67(2) both are reversed. The Developer/Orchestrator rules; QA did not modify it.
import { act, render, screen, userEvent } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { createWorldAsync, queuedAsync, asset, type World } from './r3bWorld';
import { LookupIds, WoLookupsValue, load, lookupRecord } from '../testing/r5Contract';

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
  useLocalSearchParams: () => ({}),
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
jest.mock('../sync/runtime', () => ({
  __esModule: true,
  syncWorldAsync: async () => mockWorld,
}));

const requestNew = () => load<{ default: ComponentType }>('../app/request-new', 'MR8-19').default;
const conveyor = asset('a-91', 'AST-000091', 'Conveyor 3', { siteId: 'site-1', locationId: 'loc-9' });
const canCreate = lookupRecord(LookupIds.authMe, { permissions: ['requests.create', 'work_orders.create'] });
const requestOnly = lookupRecord(LookupIds.authMe, { permissions: ['requests.create'] });
const woLookups = lookupRecord(LookupIds.woLookups, WoLookupsValue);
const DraftLabel = /Draft [23456789ABCDEFGHJKLMNPQRSTUVWXYZ]{4}/;

async function renderSettled(): Promise<ReturnType<typeof userEvent.setup>> {
  const R = requestNew();
  await act(async () => { render(<R />); });
  await screen.findByTestId('ww-request-asset');
  return userEvent.setup();
}

beforeEach(() => { mockNet.mockClear(); });

describe('MR8-19 offline work-order create', () => {
  test('permitted: "Work order" is offered, the stop-gap line is gone; type/priority/location come from wo_lookups', async () => {
    mockWorld = await createWorldAsync([conveyor, canCreate, woLookups]);
    const user = await renderSettled();
    expect(screen.queryByText(/will be raised from this request/i)).toBeNull(); // RED today: the R3 stop-gap line
    await user.press(screen.getByText('Work order')); // RED today: no kind choice

    // the pickers list the DOWNLOADED labels (types, priorities) and names (locations), nothing hard-coded
    for (const n of ['Corrective', 'Inspection', 'Low', 'Medium', 'Boiler house', 'Packing hall']) {
      expect(await screen.findByText(n)).toBeTruthy();
    }
  });

  test('Save queues ONE real POST /api/v1/work-orders op with the client id and the picked ids, and shows the draft label', async () => {
    mockWorld = await createWorldAsync([conveyor, canCreate, woLookups]);
    const user = await renderSettled();
    await user.press(screen.getByText('Work order'));
    await user.type(screen.getByTestId('ww-request-asset'), 'AST-000091');
    await user.type(screen.getByTestId('ww-request-description'), 'Lube conveyor chain');
    await user.press(await screen.findByText('Corrective'));
    await user.press(screen.getByText('Medium'));
    await user.press(screen.getByText('Boiler house'));
    await user.press(screen.getByText('Save'));

    const ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(1);
    const op = ops[0];
    expect(op.kind).toBe('work_order');
    expect(op.method).toBe('POST');
    expect(op.path).toBe('/api/v1/work-orders');
    const body = op.body as Record<string, unknown>;
    expect(body.id).toBe(op.opId); // the client id: a replay resolves to ONE work order (MR8-19-AC1)
    expect(body.title).toBe('Lube conveyor chain');
    expect(body.typeId).toBe(WoLookupsValue.types[0].valueId); // LookupType.valueId
    expect(body.priorityId).toBe(WoLookupsValue.priorities[1].valueId); // LookupPriority.valueId
    expect(body.locationId).toBe('loc-9');
    expect(body.assetIds).toEqual(['a-91']);
    expect(body).not.toHaveProperty('siteId'); // CreateWorkOrder derives the site from the location
    expect(await screen.findByText(DraftLabel)).toBeTruthy();
    expect(mockNet).not.toHaveBeenCalled(); // offline-first: nothing fetched
  });

  test('no type chosen: Save queues nothing (negative - the server would 422 it)', async () => {
    mockWorld = await createWorldAsync([conveyor, canCreate, woLookups]);
    const user = await renderSettled();
    await user.press(screen.getByText('Work order'));
    await user.type(screen.getByTestId('ww-request-asset'), 'AST-000091');
    await user.type(screen.getByTestId('ww-request-description'), 'Lube conveyor chain');
    await user.press(await screen.findByText('Medium'));
    await user.press(screen.getByText('Boiler house'));
    await user.press(screen.getByText('Save'));
    expect(await queuedAsync(mockWorld)).toHaveLength(0);
    expect(screen.queryByText(DraftLabel)).toBeNull();
  });

  test('without work_orders.create there is no "Work order" choice (control)', async () => {
    mockWorld = await createWorldAsync([conveyor, requestOnly, woLookups]);
    await renderSettled();
    expect(screen.queryByText('Work order')).toBeNull();
  });
});
