// Run 8 R3b MOB-24-R8 (QA Engineer, tests first, RED): the closeout screen walks the REAL P8 threeTapPlan.
// EXACTLY 3 presses from the work order screen reach "Saved on this device" when routine (R8-32 - the test COUNTS
// them); a required failure code appears BEFORE Send with the why text (AC2); photos still uploading NEVER gate
// the Send and the closeout body never references one (AC3, D38). Pins: r3Contract P5, P8, P11, P15.
//
// CONTRACT CORRECTION, R3 review (verify_779a03b, 2026-11-12, QA - disclosed): the closeout body was never pinned beyond
// kind and path, so {finding: <template free text>, workDone, failureCodeId} passed here and was refused at sync.
// CompleteCloseoutRequest takes finding nothing_found | found and whatWasDone; it has no workDone and no
// failureCodeId member. Now pinned: routine = {finding 'nothing_found', whatWasDone = the template's usual work};
// the failure-code path = finding 'found' (the earlier "body contains fc-1" pin is REMOVED: the server has no member
// to carry a bare failure code id on the closeout - see the QA report). r3Contract P7R; backend Run8/R3ContractTests.
// QA NOTE (reported, not pinned here): the server also requires the completer's `signature` on EVERY closeout
// (R3ContractTests C2), which no device body carries yet - an Orchestrator ruling (regulated record), not a pin.
import { act, render, screen, userEvent } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { load } from '../testing/r3Contract';
import { createUploadQueue } from '../media/uploadQueue';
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

let mockWorld: World & { uploads?: unknown };
jest.mock('../sync/runtime', () => ({
  __esModule: true,
  syncWorldAsync: async () => mockWorld,
}));

const detail = () => load<{ default: ComponentType }>('../app/wo/[id]', 'MOB-24-R8').default;
const closeout = () => load<{ default: ComponentType }>('../app/wo/[id]/closeout', 'MOB-24-R8').default;

function routineWo(extra: Record<string, unknown> = {}) {
  return wo('wo-1', {
    routine: true,
    template: { defaultFinding: 'No defect found', defaultWork: 'Routine PM done' },
    closeoutRules: { failureCodeRequired: false, selfCertReason: false },
    ...extra,
  });
}

beforeEach(() => {
  mockParams = { id: 'wo-1' };
  mockPush.mockClear();
});

describe('MOB-24-R8-AC1: exactly 3 taps, counted', () => {
  test('Closeout -> Use usual result -> Send reaches "Saved on this device" in EXACTLY 3 presses and queues the closeout op', async () => {
    mockWorld = await createWorldAsync([routineWo()]);
    const user = userEvent.setup();
    let presses = 0;
    const pressAsync = async (el: Awaited<ReturnType<typeof screen.findByText>>) => { presses += 1; await user.press(el); };

    // tap 1: the work order screen's Close out action navigates to the closeout route
    const D = detail();
    const d = await render(<D />);
    await pressAsync(await screen.findByText('Close out'));
    expect(mockPush).toHaveBeenCalledWith(expect.stringContaining('closeout'));
    // Developer tooling note (disclosed, RNTL async idiom): settle and unmount the detail screen inside one act() so
    // its async mount effect does not overlap the closeout render's act (the tap count and assertions are unchanged).
    await act(async () => { await Promise.resolve(); d.unmount(); });

    // taps 2 and 3 on the closeout screen (routine: NO heavy detail appears anywhere on the way)
    const C = closeout();
    await act(async () => { render(<C />); });
    await pressAsync(await screen.findByText('Use usual result'));
    expect(screen.queryByText(/failure code/i)).toBeNull();
    await pressAsync(await screen.findByText('Send'));

    expect(presses).toBe(3);
    expect(await screen.findByText(/Saved on this device/)).toBeTruthy();
    // WIRING: the real closeout op, queued
    const ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(1);
    expect(ops[0].kind).toBe('closeout');
    expect(ops[0].method).toBe('POST');
    expect(ops[0].path).toBe('/api/v1/work-orders/wo-1/closeout');
    // contract correction, R3 review: the server vocabulary and member names
    const body = ops[0].body as { finding?: string; whatWasDone?: string; occurredAt?: string; signature?: { meaning?: string } };
    expect(body.finding).toBe('nothing_found');
    // Developer amendment (K8-67 (1) / K8-69, disclosed): no text is ever invented into a regulated closeout. A routine order
    // does not require what was done (closeoutRules.whatWasDoneRequired false), so the body carries none - not template text.
    expect(body).not.toHaveProperty('whatWasDone');
    expect(body.occurredAt).toBeTruthy();
    // C2 (regulated): the server requires a signature on EVERY closeout; the 3-tap Confirm IS that signature, carried as
    // CloseoutSignatureInput{meaning} with NO credential (none travels offline, G9)
    expect(body.signature?.meaning).toBe('Completed');
    expect(JSON.stringify(body).toLowerCase()).not.toContain('credential');
    for (const gone of ['workDone', 'failureCodeId']) expect(ops[0].body).not.toHaveProperty(gone);
    expect(ops[0].body).not.toHaveProperty('selfCertReason'); // routine: rides only when the rules demand it
  });
});

describe('MOB-24-R8-AC2: a closeout recording a failure is finished on a connection', () => {
  // CONTRACT CORRECTION, R3 review (verify_779a03b C2): a 'found' closeout needs per-line AssetFailures the server
  // enforces (409 failure_required); that per-line failure data is not downloaded yet (owed, K8-39). So the fast OFFLINE
  // closeout completes the nothing-found path only. A work order that requires a failure be recorded is FAIL-CLOSED on the
  // device - it offers no Send and queues nothing - rather than sending a 'found' the server would reject. (The earlier
  // pin walked a device failure-code picker that cannot produce a server-valid body.)
  test('a failure-required closeout shows the connect-to-finish notice, offers no Send, and queues nothing', async () => {
    mockWorld = await createWorldAsync([routineWo({
      closeoutRules: { failureCodeRequired: true, selfCertReason: false },
    })]);
    const C = closeout();
    await render(<C />);
    const user = userEvent.setup();
    await user.press(await screen.findByText('Use usual result'));
    expect(await screen.findByTestId('ww-failure-online')).toBeTruthy();
    expect(screen.getByText(/Finish it on a connection/)).toBeTruthy();
    expect(screen.queryByText('Send')).toBeNull(); // no offline Send for a failure closeout
    expect(await queuedAsync(mockWorld)).toHaveLength(0);
  });
});

describe('MOB-24-R8-AC3: photos uploading never gate the Send', () => {
  test('with 2 photos mid-upload the Send still queues, and the closeout body references NO photo', async () => {
    mockWorld = await createWorldAsync([routineWo()]);
    // the R3a upload queue, REAL, with 2 uploads started and never finishing
    const uploads = createUploadQueue({
      send: () => new Promise(() => undefined), // in flight forever
      isApplied: () => true,
    });
    await uploads.enqueue({ clientFileId: 'cf-1', recordOpId: 'op-x', bytes: 500_000 });
    await uploads.enqueue({ clientFileId: 'cf-2', recordOpId: 'op-x', bytes: 400_000 });
    await uploads.tick();
    mockWorld.uploads = uploads;

    const C = closeout();
    await render(<C />);
    const user = userEvent.setup();
    await user.press(await screen.findByText('Use usual result'));
    await user.press(screen.getByText('Send'));

    const ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(1);
    expect(ops[0].kind).toBe('closeout');
    const serialised = JSON.stringify(ops[0].body).toLowerCase();
    expect(serialised).not.toContain('clientfileid');
    expect(serialised).not.toContain('photo');
    expect(await screen.findByText(/Saved on this device/)).toBeTruthy();
  });
});
