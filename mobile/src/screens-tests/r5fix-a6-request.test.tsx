// Run 8 R5 review fix round (QA Engineer, tests first, RED) - a6 (verify_c3bc098 #6, R8-30, register K8-82): in Work
// order mode with Safety concern on, Save queues the safety concern FIRST - as the request op with safetyConcern that
// Request mode already uses (kind 'request_safety') - and THEN the work order op; the flag is never dropped.
// Mockup note: scr-mob-request-new shows no Safety concern toggle in EITHER mode, so it does not decide whether the
// toggle shows in Work order mode; the existing toggle (R3b) stays and this suite pins what Save does with it.
// REAL builders and queue (r3bWorld). Pins: r5fixContract F-a6.
import { act, render, screen, userEvent } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { LookupIds, WoLookupsValue, lookupRecord } from '../testing/r5Contract';
import { load } from '../testing/r5fixContract';
import { asset, createWorldAsync, queuedAsync, type World } from './r3bWorld';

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
jest.mock('../sync/runtime', () => ({ __esModule: true, syncWorldAsync: async () => mockWorld }));

const requestNew = () => load<{ default: ComponentType }>('../app/request-new', 'a6 / R8-30').default;
const conveyor = asset('a-91', 'AST-000091', 'Conveyor 3', { siteId: 'site-1', locationId: 'loc-9' });
const canCreate = lookupRecord(LookupIds.authMe, { permissions: ['requests.create', 'work_orders.create'] });
const woLookups = lookupRecord(LookupIds.woLookups, WoLookupsValue);

async function fillWorkOrderAsync(o: { withAsset: boolean; safety: boolean }): Promise<void> {
  const R = requestNew();
  await act(async () => { render(<R />); });
  await screen.findByTestId('ww-request-asset');
  const user = userEvent.setup();
  await user.press(screen.getByText('Work order'));
  if (o.withAsset) await user.type(screen.getByTestId('ww-request-asset'), 'AST-000091');
  await user.type(screen.getByTestId('ww-request-description'), 'Guard missing on conveyor chain');
  await user.press(await screen.findByText('Corrective'));
  await user.press(screen.getByText('Medium'));
  await user.press(screen.getByText('Packing hall'));
  if (o.safety) await user.press(screen.getByTestId('ww-request-safety'));
  await user.press(screen.getByText('Save'));
}

describe('a6: a safety concern raised in Work order mode is queued first, never dropped', () => {
  test('with a resolved asset: the safety request op is queued FIRST, then the work order op', async () => {
    mockWorld = await createWorldAsync([conveyor, canCreate, woLookups]);
    await fillWorkOrderAsync({ withAsset: true, safety: true });

    const ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(2); // RED today: only the work order op - the safety flag silently disappears
    const [first, second] = ops;
    expect(first.kind).toBe('request_safety');
    expect(first.path).toBe('/api/v1/requests');
    const body = first.body as Record<string, unknown>;
    expect(body.safetyConcern).toBe(true);
    expect(body.siteId).toBe('site-1');
    expect(body.locationId).toBe('loc-12'); // the picked location (Packing hall)
    expect(body.assetId).toBe('a-91');
    expect(body.description).toBe('Guard missing on conveyor chain');
    expect(second.kind).toBe('work_order');
    expect(second.path).toBe('/api/v1/work-orders');
  });

  test('with NO asset: the site comes from the picked location; both ops are queued, safety first', async () => {
    mockWorld = await createWorldAsync([conveyor, canCreate, woLookups]);
    await fillWorkOrderAsync({ withAsset: false, safety: true });

    const ops = await queuedAsync(mockWorld);
    expect(ops.map(o => o.kind)).toEqual(['request_safety', 'work_order']);
    const body = ops[0].body as Record<string, unknown>;
    expect(body.siteId).toBe('site-1'); // LookupLocation.siteId of Packing hall
    expect(body.locationId).toBe('loc-12');
    expect(body.safetyConcern).toBe(true);
  });

  test('control: Safety concern off queues ONLY the work order op', async () => {
    mockWorld = await createWorldAsync([conveyor, canCreate, woLookups]);
    await fillWorkOrderAsync({ withAsset: true, safety: false });
    const ops = await queuedAsync(mockWorld);
    expect(ops.map(o => o.kind)).toEqual(['work_order']);
  });
});
