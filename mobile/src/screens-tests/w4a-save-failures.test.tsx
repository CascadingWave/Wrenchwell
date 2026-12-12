// Run 8 WIRING ROUND W4a (QA Engineer, tests first, RED): a save that FAILS is shown on the entry screen (K8-85 audit item 9:
// "9 entry screens await enqueue without try/catch, so a failed save or QueueFullError at 5000 is never shown" -
// readings.tsx:57, parts.tsx:39, checklist.tsx:48, closeout.tsx:63, sign.tsx:82, status.tsx:80, time.tsx:77/132,
// request-new.tsx:78, countsheet/[id].tsx:50; only notes.tsx shows a message).
// Jest, not Playwright (Owner's ruling K8-87: Jest only where a browser cannot reach): a store write failure between the
// entry write and the op write, and a queue holding 5000 unsent entries, cannot be produced through the live web export.
//
// REAL: each screen, the queue (createQueue), the MemoryStore (its atomic saveEntry + the failNextWrite seam, MR8-11-AC3).
// FAKED: the router, the keystore, the session's network client (offline), the unlock/workstation seams of the sign screen.
//
// Contract:
//   MR8-11-AC3 - a failure injected between the entry write and the op write: NEITHER row exists (no entry, no op, no ledger
//     row) and the screen says the entry was NOT saved (matched /not saved/i); it never says "Saved on this device".
//   OS3 / queue/index.ts QueueFullError - at 5000 unsent entries a new save is refused BEFORE any write and the screen
//     shows the queue's own words: "The queue holds 5000 unsent entries. Send your entries first; nothing new was saved."
//     (no mobile mockup draws this state - ruling owed on the final wording; the test matches "Send your entries first").
import { render, screen, userEvent, waitFor } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { load } from '../testing/r3Contract';
import { newOp } from '../testing/r2Contract';
import { asset, createWorldAsync, lookup, steps, wo, type World } from './r3bWorld';
import type { MemoryStore } from '../store/memory';
import type { QueueOp, StoredRecord } from '../store/types';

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
  deviceRowIdAsync: async () => 'dev-row-77',
  installIdAsync: async () => 'install-id-never-attested',
  client: () => ({ get: (...a: unknown[]) => mockGet(...a), post: (...a: unknown[]) => mockGet(...a), send: (...a: unknown[]) => mockGet(...a) }),
  hasAccess: () => true,
}));

jest.mock('../workstation', () => ({
  __esModule: true,
  ...jest.requireActual('../workstation'),
  workstation: () => ({ current: () => null, verifyPinAsync: async () => true }),
}));
jest.mock('../auth/appLock', () => ({
  __esModule: true,
  unlockWithPinAsync: async () => ({ ok: true as const }),
  hasPinAsync: async () => true,
  appLock: () => ({ locked: () => false }),
}));

let mockWorld: World;
jest.mock('../sync/runtime', () => ({
  __esModule: true,
  syncWorldAsync: async () => mockWorld,
}));

type User = ReturnType<typeof userEvent.setup>;
type Case = { name: string; module: string; params: Record<string, string>; seed: () => StoredRecord[]; drive: (user: User) => Promise<void> };

const meter = { id: 'm-1', name: 'Vibration, drive end', unit: 'mm/s', min: 0, max: 25, lastValue: 3.8 };
const partLine = {
  id: 'pl-1', part: 'Grease cartridge 400 g', code: 'PRT-000532', bin: 'C-02', binId: '0193b2c4-d5e6-7f80-9a1b-0000000000c2',
  onHand: 12, asOf: '2026-11-12T06:58:00.000Z',
};
const signable = () => wo('wo-1', {
  steps: [
    { id: 'st-1', title: 'Guard refitted', required: true, safety: false, rowVersion: 1, stepType: 'check' },
    { id: 'st-sig', title: 'Technician sign-off', required: true, safety: false, rowVersion: 1, stepType: 'signature' },
  ],
});
const routineWo = () => wo('wo-1', {
  routine: true,
  template: { defaultFinding: 'No defect found', defaultWork: 'Routine PM done' },
  closeoutRules: { failureCodeRequired: false, selfCertReason: false },
});
const countSheet: StoredRecord = {
  collection: 'count', id: 'cc-31',
  value: { code: 'CC-0031', storeroom: 'Main storeroom', lines: [{ id: 'l-1', part: 'Bearing 6309-2RS', bin: 'B-14' }] },
  updatedAt: '2026-11-12T06:58:00.000Z',
};

function localInput(d: Date): string {
  const p = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}`;
}

// the 9 entry screens the audit names (item 9), each driven to its own Save through its real controls
const Cases: Case[] = [
  {
    name: 'readings (scr-mob-reading)', module: '../app/wo/[id]/readings', params: { id: 'wo-1' }, seed: () => [wo('wo-1', { meters: [meter] })],
    drive: async user => { await user.type(await screen.findByTestId('ww-reading-value'), '4.2'); await user.press(screen.getByText(/Save reading/)); },
  },
  {
    name: 'parts (scr-mob-parts)', module: '../app/wo/[id]/parts', params: { id: 'wo-1' }, seed: () => [wo('wo-1', { partLines: [partLine] })],
    drive: async user => {
      await user.press(await screen.findByText(/Grease cartridge 400 g/));
      await user.press(await screen.findByText('+'));
      await user.press(screen.getByText(/Issue 2/));
    },
  },
  {
    name: 'checklist (scr-mob-checklist)', module: '../app/wo/[id]/checklist', params: { id: 'wo-1' }, seed: () => [wo('wo-1', { steps: steps(3) })],
    drive: async user => {
      await user.press(await screen.findByText('Step 2'));
      await user.press(await screen.findByText('Pass'));
      await user.press(screen.getByText(/Save step/));
    },
  },
  {
    name: 'closeout (scr-mob-closeout)', module: '../app/wo/[id]/closeout', params: { id: 'wo-1' }, seed: () => [routineWo()],
    drive: async user => { await user.press(await screen.findByText('Use usual result')); await user.press(screen.getByText('Send')); },
  },
  {
    name: 'sign (scr-mob-signature)', module: '../app/wo/[id]/sign', params: { id: 'wo-1' },
    seed: () => [signable(), lookup('signature_settings', { part11: false, workstation: false })],
    drive: async user => { await user.type(await screen.findByTestId('ww-sign-pin'), '482915'); await user.press(screen.getByText('Confirm signature')); },
  },
  {
    name: 'status (scr-mob-wo-status)', module: '../app/wo/[id]/status', params: { id: 'wo-1' },
    seed: () => [wo('wo-1', { status: 'approved', allowedTransitions: ['start', 'hold'] })],
    drive: async user => { await user.press(await screen.findByText('Start work')); },
  },
  {
    name: 'time by hand (scr-mob-time)', module: '../app/wo/[id]/time', params: { id: 'wo-1' }, seed: () => [wo('wo-1', {})],
    drive: async user => {
      const end = new Date(Date.now() - 30 * 60_000);
      const start = new Date(end.getTime() - 60 * 60_000);
      await user.press(await screen.findByText('Add time by hand'));
      await user.type(await screen.findByTestId('ww-time-start'), localInput(start));
      await user.type(screen.getByTestId('ww-time-end'), localInput(end));
      const reason = screen.queryByTestId('ww-late-reason');
      if (reason !== null) await user.type(reason, 'Written up after the shift');
      await user.press(screen.getByText('Save time'));
    },
  },
  {
    name: 'new request (scr-mob-request-new)', module: '../app/request-new', params: {},
    seed: () => [asset('a-91', 'AST-000091', 'Conveyor 3', { siteId: 'site-1', locationId: 'loc-9' }), lookup('auth_me', { permissions: ['requests.create'] })],
    drive: async user => {
      await user.type(await screen.findByTestId('ww-request-asset'), 'AST-000091');
      await user.type(screen.getByTestId('ww-request-description'), 'Chain dry and noisy');
      await user.press(screen.getByText('Save'));
    },
  },
  {
    name: 'count sheet (scr-mob-countsheet)', module: '../app/countsheet/[id]', params: { id: 'cc-31' },
    seed: () => [countSheet, lookup('auth_me', { permissions: ['inventory.count'] })],
    drive: async user => {
      expect(await screen.findByText(/CC-0031/)).toBeTruthy();
      await user.type(screen.getByTestId('ww-count-l-1'), '12');
      await user.press(screen.getByText('Save'));
    },
  },
];

/** The MemoryStore's three tables, by size (the private maps: read-only use in a test). */
function rows(store: MemoryStore): { records: number; ops: number; ledger: number } {
  const s = store as unknown as { records: Map<string, unknown>; ops: Map<string, unknown>; ledger: unknown[] };
  return { records: s.records.size, ops: s.ops.size, ledger: s.ledger.length };
}

/** A failure injected exactly BETWEEN the entry write and the op write of the next saveEntry (MemoryStore gate 2 of 3). */
function failBetweenEntryAndOp(store: MemoryStore): void {
  const original = store.saveEntry.bind(store);
  store.saveEntry = async (entry, op, ledger) => {
    store.failNextWrite = 2;
    return original(entry, op, ledger);
  };
}

/** 5000 unsent entries already on the device (persisted state, put straight into the store's op table). */
function fillQueue(store: MemoryStore): void {
  const ops = (store as unknown as { ops: Map<string, QueueOp> }).ops;
  for (let i = 0; i < 5000; i++) {
    const op = newOp(`full-${i}`, `wo-full-${i % 50}`, 'note');
    ops.set(op.opId, { ...op, seq: Math.floor(i / 50) + 1, state: 'queued', attempts: 0 });
  }
}

beforeEach(() => { mockParams = { id: 'wo-1' }; });

describe('MR8-11-AC3: a save that fails between the entry write and the op write is shown as NOT saved, and nothing is left', () => {
  test.each(Cases.map(c => [c.name, c]))('%s', async (_name, c) => {
    mockParams = c.params;
    mockWorld = await createWorldAsync(c.seed());
    const before = rows(mockWorld.store);
    failBetweenEntryAndOp(mockWorld.store);
    const Screen = load<{ default: ComponentType }>(c.module, 'MR8-11-AC3').default;
    await render(<Screen />);
    await c.drive(userEvent.setup());

    // the transaction rolled back whole: no entry, no op, no ledger row (atomicity is the store's - wired)
    await waitFor(() => expect(mockWorld.store.failNextWrite).toBe(0)); // the injected failure really fired
    expect(rows(mockWorld.store)).toEqual(before);
    // RED today: the screen awaits enqueue with no try/catch - the rejection is unhandled and the person sees nothing
    expect(await screen.findByText(/not saved/i)).toBeTruthy();
    expect(screen.queryByText(/Saved on this device/)).toBeNull();
  });
});

describe('OS3 queue full: at 5000 unsent entries a new save is refused and the screen says so', () => {
  test.each(Cases.map(c => [c.name, c]))('%s', async (_name, c) => {
    mockParams = c.params;
    mockWorld = await createWorldAsync(c.seed());
    fillQueue(mockWorld.store);
    const before = rows(mockWorld.store);
    const Screen = load<{ default: ComponentType }>(c.module, 'OS3').default;
    await render(<Screen />);
    await c.drive(userEvent.setup());

    // QueueFullError is thrown BEFORE any write (queue/index.ts) - nothing new is stored
    expect(rows(mockWorld.store)).toEqual(before);
    // RED today: the QueueFullError is an unhandled rejection; the person is never told
    expect(await screen.findByText(/Send your entries first/)).toBeTruthy();
    expect(screen.queryByText(/Saved on this device/)).toBeNull();
  });
});
