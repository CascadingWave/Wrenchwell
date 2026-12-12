// Run 8 R3b WOM-36 (QA Engineer, tests first, RED): the work order DETAIL (action bar), LIST (local store only)
// and STATUS screens over the R3a modules. Contract pins: r3Contract P11. The screens do not exist yet - load()
// turns each missing route into the named red "not implemented: ../app/wo/[id] arrives in R3 (WOM-36)".
//
// CONTRACT CORRECTION, R3 review (verify_779a03b, 2026-11-12, QA - disclosed): the transition op body was pinned as
// {toStatus, occurredAt}, which the server refuses (TransitionRequest takes a NAMED transition and the work order's
// rowVersion). The pin is now {transition: 'start', rowVersion, occurredAt} (r3Contract P7R; proven accepted by
// backend Run8/R3ContractTests). The test's intent - Start work queues ONE real transition op and says so - is unchanged.
import { render, screen, userEvent } from '@testing-library/react-native';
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

const mockPush = jest.fn();
let mockParams: Record<string, string> = { id: 'wo-1' };
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { push: (...a: unknown[]) => mockPush(...a), back: jest.fn(), replace: jest.fn() },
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

const detail = () => load<{ default: ComponentType }>('../app/wo/[id]', 'WOM-36').default;
const list = () => load<{ default: ComponentType }>('../app/wo/index', 'WOM-36').default;
const status = () => load<{ default: ComponentType }>('../app/wo/[id]/status', 'WOM-36').default;

beforeEach(() => {
  mockPush.mockClear();
  mockGet.mockClear();
  mockParams = { id: 'wo-1' };
});

describe('WOM-36 detail: status, sections and the action bar from the local store', () => {
  test('the detail screen shows number, status and every action-bar section', async () => {
    mockWorld = await createWorldAsync([wo('wo-1', {})]);
    const D = detail();
    await render(<D />);
    expect(await screen.findByText(/WO-001284/)).toBeTruthy();
    expect(screen.getByText(/In progress/)).toBeTruthy();
    expect(screen.getByText(/AST-000142/)).toBeTruthy();
    // the action bar rows of scr-mob-wo-detail: each reachable in one tap
    for (const section of ['Change status', 'Checklist', 'Time', 'Readings', 'Parts', 'Notes', 'Photos', 'Close out']) {
      expect(screen.getByText(new RegExp(section))).toBeTruthy();
    }
    // nothing was fetched: the screen reads the local store only
    expect(mockGet).not.toHaveBeenCalled();
  });
});

describe('WOM-36 status change offline (AC2)', () => {
  test('Start work on a planned order queues a REAL transition op and says "Saved on this device, not yet sent"', async () => {
    mockWorld = await createWorldAsync([
      wo('wo-1', { status: 'planned', allowedTransitions: ['in_progress', 'on_hold', 'cancelled'] }),
    ]);
    const S = status();
    await render(<S />);
    const user = userEvent.setup();
    await user.press(await screen.findByText(/Start work/));
    // WIRING: the op is REAL in the queue, not a called mock
    const ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(1);
    expect(ops[0].kind).toBe('transition');
    expect(ops[0].method).toBe('POST');
    expect(ops[0].path).toBe('/api/v1/work-orders/wo-1/transitions');
    // contract correction, R3 review: the NAMED transition (start, never the target status in_progress) and the
    // work order's current rowVersion (the seeded record carries 3) - without both the server answers 422 / 412
    const body = ops[0].body as { transition?: string; rowVersion?: number; occurredAt?: string };
    expect(body.transition).toBe('start');
    expect(body.rowVersion).toBe(3);
    expect(body.occurredAt).toBeTruthy();
    expect(ops[0].body).not.toHaveProperty('toStatus');
    expect(await screen.findByText('Saved on this device, not yet sent')).toBeTruthy();
    expect(screen.getByText(/In progress/)).toBeTruthy();
  });

  test('no Complete transition is ever offered - closeout is the route - even when the cache lists completed', async () => {
    mockWorld = await createWorldAsync([
      wo('wo-1', { status: 'in_progress', allowedTransitions: ['on_hold', 'completed', 'cancelled'] }),
    ]);
    const S = status();
    await render(<S />);
    expect(await screen.findByText(/On hold/)).toBeTruthy();
    expect(screen.queryByText(/work complete/i)).toBeNull();
    expect(screen.queryByText(/^Complete/i)).toBeNull();
    expect(screen.queryByText(/^Completed/i)).toBeNull();
  });
});

describe('WOM-36 list: renders from the local store only, sorted by scheduled time', () => {
  test('the downloaded orders render offline in scheduled order with the downloaded-through time', async () => {
    mockWorld = await createWorldAsync([
      wo('wo-2', { number: 'WO-001290', title: 'Monthly PM: air handler 4', scheduledAt: '2026-11-12T10:00:00.000Z' }),
      wo('wo-1', { number: 'WO-001284', scheduledAt: '2026-11-12T08:00:00.000Z' }),
    ]);
    const L = list();
    await render(<L />);
    expect(await screen.findByText(/WO-001284/)).toBeTruthy();
    expect(screen.getByText(/WO-001290/)).toBeTruthy();
    // sorted by scheduled time: 08:00 (WO-001284) renders before 10:00 (WO-001290) - getAllByText is tree order
    const rows = screen.getAllByText(/WO-0012(84|90)/);
    expect(JSON.stringify(rows[0].props.children)).toContain('84');
    // downloaded-through / as-of wording and NO network dependence
    expect(screen.getByText(/[Dd]ownloaded|as of/)).toBeTruthy();
    expect(mockGet).not.toHaveBeenCalled();
  });
});
