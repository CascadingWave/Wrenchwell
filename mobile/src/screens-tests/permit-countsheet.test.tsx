// Run 8 R3b MOB-05 (QA Engineer, tests first, RED): the permit gate WIRED on Start (the REAL P1 module decides and
// its message renders - blocked means NO transition op), the count sheet queues counted quantities ONLY (variance
// is the server's), and a safety-step acknowledgement queues with its occurred-at. Pins: r3Contract P1, P11.
//
// CONTRACT CORRECTION, R3 review (verify_779a03b, 2026-11-12, QA - disclosed): the count op was pinned only as "a path
// containing count", which the bulk POST .../counts/{id}/lines satisfied - a route that does not exist. The real
// route is PUT /api/v1/inventory/counts/{id}/lines/{lineId} with {countedQuantity}, ONE op per counted line, kind
// 'other'. The safety ack body is SafetyAckRequest {occurredAt, lateReason?} - it has no stepId member. Both are
// now pinned (r3Contract P7R; proven accepted by backend Run8/R3ContractTests). Intent unchanged.
import { render, screen, userEvent } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { load } from '../testing/r3Contract';
import { createWorldAsync, queuedAsync, steps, wo, type World } from './r3bWorld';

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

const status = () => load<{ default: ComponentType }>('../app/wo/[id]/status', 'MOB-05').default;
const checklist = () => load<{ default: ComponentType }>('../app/wo/[id]/checklist', 'MOB-05').default;
const countsheet = () => load<{ default: ComponentType }>('../app/countsheet/[id]', 'MOB-05').default;

beforeEach(() => { mockParams = { id: 'wo-1' }; });

describe('MOB-05-AC1: permit gate wired on Start', () => {
  test('an expired cached permit hard-stops Start with the P1 message and as-of time; NOTHING is queued', async () => {
    mockWorld = await createWorldAsync([
      wo('wo-1', {
        status: 'planned',
        allowedTransitions: ['in_progress'],
        permitRequired: true,
        // validTo is firmly in the past against the REAL clock - no fake timers needed for the gate to answer no
        permit: { number: 'HW-0412', validTo: '2026-11-11T09:00:00.000Z', cachedAt: '2026-11-11T07:12:00.000Z' },
      }),
    ]);
    const S = status();
    await render(<S />);
    const user = userEvent.setup();
    await user.press(await screen.findByText(/Start work/));
    expect(await screen.findByText(/Permit expired or missing: connect to check/)).toBeTruthy();
    expect(screen.getByText(/as of/)).toBeTruthy();
    // WIRING (negative half): the job is NOT started - no transition op reached the real queue
    expect(await queuedAsync(mockWorld)).toHaveLength(0);
  });
});

describe('MOB-05-AC3: safety step acknowledged offline', () => {
  test('Acknowledge queues ONE safety_ack op carrying its occurred-at', async () => {
    mockWorld = await createWorldAsync([wo('wo-1', { steps: steps(3, { safetyFirst: true }) })]);
    const C = checklist();
    await render(<C />);
    const user = userEvent.setup();
    await user.press(await screen.findByText('Lock out pump 2'));
    await user.press(await screen.findByText('Acknowledge'));
    // WIRING
    const ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(1);
    expect(ops[0].kind).toBe('safety_ack');
    expect(ops[0].path).toBe('/api/v1/work-orders/wo-1/safety-ack');
    expect((ops[0].body as { occurredAt?: string }).occurredAt).toBeTruthy();
    expect(ops[0].occurredAt).toBeTruthy();
    // contract correction, R3 review: the body is the server DTO - occurredAt (and a late reason), no step id
    expect(ops[0].method).toBe('POST');
    expect(ops[0].body).not.toHaveProperty('stepId');
  });
});

describe('MOB-05-AC4: cycle count queues counted quantities only', () => {
  test('entered counts queue with NO variance computed on the device', async () => {
    mockParams = { id: 'cc-31' };
    mockWorld = await createWorldAsync([{
      collection: 'count', id: 'cc-31',
      value: {
        code: 'CC-0031', storeroom: 'Main storeroom',
        lines: [
          { id: 'l-1', part: 'Bearing 6309-2RS', bin: 'B-14' },
          { id: 'l-2', part: 'Grease cartridge 400 g', bin: 'C-02' },
        ],
      },
      updatedAt: '2026-11-12T06:58:00.000Z',
    }, {
      // C5: counting needs inventory.count (a Storeroom user holds it; a baseline Technician does not). The downloaded
      // auth_me carries the caller's permissions; this world is a storeroom user.
      collection: 'lookup', id: 'auth_me', value: { permissions: ['inventory.count'] }, updatedAt: '2026-11-12T06:58:00.000Z',
    }]);
    const C = countsheet();
    await render(<C />);
    const user = userEvent.setup();
    expect(await screen.findByText(/CC-0031/)).toBeTruthy();
    await user.type(screen.getByTestId('ww-count-l-1'), '12');
    await user.press(screen.getByText('Save'));
    // WIRING: the counted quantity is queued; the body carries NO variance key anywhere (server territory)
    const ops = await queuedAsync(mockWorld);
    expect(ops.length).toBeGreaterThanOrEqual(1);
    expect(ops[0].path).toMatch(/count/);
    // contract correction, R3 review: ONE PUT per counted line on the line's own route, body {countedQuantity} only
    const line1 = ops.filter(o => o.path === '/api/v1/inventory/counts/cc-31/lines/l-1');
    expect(line1).toHaveLength(1);
    expect(line1[0].method).toBe('PUT');
    expect(line1[0].kind).toBe('other');
    expect(line1[0].body).toEqual({ countedQuantity: 12 });
    // every queued op is a line PUT (no bulk POST .../lines), and the line never typed into (l-2) queues no count
    for (const o of ops) {
      expect(o.method).toBe('PUT');
      expect(o.path).toMatch(/^\/api\/v1\/inventory\/counts\/cc-31\/lines\/l-[12]$/);
    }
    expect(ops.filter(o => o.path.endsWith('/l-2'))).toHaveLength(0);
    const serialised = JSON.stringify(ops.map(o => o.body));
    expect(serialised).toContain('12');
    expect(serialised.toLowerCase()).not.toContain('variance');
  });

  // C5 gate: a caller without inventory.count (a baseline Technician) is told plainly and cannot queue a count
  test('without inventory.count the Save control is withheld and nothing can be queued', async () => {
    mockParams = { id: 'cc-31' };
    mockWorld = await createWorldAsync([{
      collection: 'count', id: 'cc-31',
      value: { code: 'CC-0031', storeroom: 'Main storeroom', lines: [{ id: 'l-1', part: 'Bearing 6309-2RS', bin: 'B-14' }] },
      updatedAt: '2026-11-12T06:58:00.000Z',
    }, {
      collection: 'lookup', id: 'auth_me', value: { permissions: ['inventory.view'] }, updatedAt: '2026-11-12T06:58:00.000Z',
    }]);
    const C = countsheet();
    await render(<C />);
    expect(await screen.findByText(/do not have permission to count/)).toBeTruthy();
    expect(screen.queryByText('Save')).toBeNull();
    expect(await queuedAsync(mockWorld)).toHaveLength(0);
  });
});
