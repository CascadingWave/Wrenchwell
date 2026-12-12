// Run 8 R3b MOB-04 + the MOB-17 screen half (QA Engineer, tests first, RED): the readings screen uses P3
// validateReading INLINE (out-of-range blocks the save with the module's EXACT message), the notes screen carries
// the live counter against the 4000-char server limit (P7 buildNoteOp). Pins: r3Contract P3, P7, P11.
//
// CONTRACT CORRECTION, R3 review (verify_779a03b, 2026-11-12, QA - disclosed): the reading body was pinned with a
// 'unit' member and no observedAt. RecordReading has no unit and takes the time the reading was TAKEN as observedAt
// (an occurredAt is ignored and the server stamps the sync time). Now: {value, observedAt, sourceRef}, no unit, no
// occurredAt (r3Contract P7R; proven by backend Run8/R3ContractTests). Value still never converted (R8-37).
// DISCLOSED EDIT (QA Engineer, Run 8 Gate 4, K8-107 (2) / K8-112 MOB-17-AC3 / K8-114): the reading op now carries the
// meter's unit unchanged ('mm/s'); the "no unit" pin is inverted, every other assertion kept.
import { fireEvent, render, screen, userEvent } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { load } from '../testing/r3Contract';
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

const readings = () => load<{ default: ComponentType }>('../app/wo/[id]/readings', 'MOB-04').default;
const notes = () => load<{ default: ComponentType }>('../app/wo/[id]/notes', 'MOB-04').default;

const meter = { id: 'm-1', name: 'Vibration, drive end', unit: 'mm/s', min: 0, max: 25, lastValue: 3.8 };

beforeEach(() => { mockParams = { id: 'wo-1' }; });

describe('MOB-17 screen half: validateReading inline on the readings screen', () => {
  test('an out-of-range value blocks the save with the module message until corrected; the corrected save queues the P7 reading op', async () => {
    mockWorld = await createWorldAsync([wo('wo-1', { meters: [meter] })]);
    const R = readings();
    await render(<R />);
    const user = userEvent.setup();
    const field = await screen.findByTestId('ww-reading-value');
    await user.type(field, '42');
    await user.press(screen.getByText(/Save reading/));
    // P3's EXACT wording - the mockup's prose is illustrative (SA-4)
    expect(await screen.findByText(/Expected 0 to 25 mm\/s/)).toBeTruthy();
    expect(await queuedAsync(mockWorld)).toHaveLength(0);

    await user.clear(field);
    await user.type(field, '4.2');
    await user.press(screen.getByText(/Save reading/));
    // WIRING: the corrected save lands the REAL P7 op - value and unit UNCHANGED, deterministic sourceRef
    const ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(1);
    expect(ops[0].kind).toBe('reading');
    expect(ops[0].path).toBe('/api/v1/meters/m-1/readings');
    const body = ops[0].body as { value?: number; observedAt?: string; sourceRef?: string };
    expect(body.value).toBe(4.2);
    // contract correction, R3 review: the time taken rides observedAt; no unit and no occurredAt member exist server-side
    expect(body.observedAt).toBeTruthy();
    expect(body.observedAt).toBe(ops[0].occurredAt);
    expect(ops[0].body).not.toHaveProperty('occurredAt');
    expect((ops[0].body as { unit?: string }).unit).toBe('mm/s'); // Was: expect(ops[0].body).not.toHaveProperty('unit') - K8-107 (2)
    expect(body.sourceRef).toMatch(/^mob:m-1:.*:4\.2$/);
  });
});

describe('MOB-04 notes with the live counter', () => {
  test('600 typed characters show "600 / 4000" and Save queues ONE real note op carrying the text', async () => {
    mockWorld = await createWorldAsync([wo('wo-1', {})]);
    const N = notes();
    await render(<N />);
    const user = userEvent.setup();
    await user.press(await screen.findByText(/Add note/));
    const text = 'x'.repeat(600);
    fireEvent.changeText(await screen.findByTestId('ww-note-text'), text); // 600 chars in one change, not 600 key presses
    // Developer tooling note (disclosed, RNTL async idiom): under jest-expo 58 the re-render from fireEvent.changeText
    // is not flushed synchronously, so the counter is awaited with findByText rather than read with a sync getByText.
    expect(await screen.findByText(/600\s*\/\s*4000/)).toBeTruthy();
    await user.press(screen.getByText(/Save note/));
    // WIRING
    const ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(1);
    expect(ops[0].kind).toBe('note');
    expect(ops[0].path).toBe('/api/v1/work-orders/wo-1/comments');
    expect((ops[0].body as { body?: string }).body).toHaveLength(600);
  });
});
