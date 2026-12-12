// Run 8 R3b MOB-18 (QA Engineer, tests first, RED): the sign screen. PIN re-entry rides the unlock module
// (../auth/appLock, P13) and the queued op is the REAL P6 buildSignatureOp - its serialised form NEVER contains a
// PIN value (G9). Part 11 + offline reads EXACTLY "Needs a connection to sign" and creates NO op (AC3).
// Workstation mode demands that user's OWN entry per signature - never a device unlock (AC2).
//
// CONTRACT CORRECTION, R3 review (verify_779a03b, 2026-11-12, QA - disclosed): the signature op was pinned only on
// kind, path, attestation method and "no PIN", so an op the server can NEVER accept passed here. POST /signatures
// signs a checklist signature STEP (subjectType 'work_order_step', subjectId = the step id), the attestation's
// deviceId must be the session's DEVICE ROW id (auth/session deviceRowIdAsync - not the install id), and an offline
// signature is always late at sync so it carries a lateReason. All three are now pinned (r3Contract P7R; proven
// accepted by backend Run8/R3ContractTests and R3aSignatureTests). The seeded work order therefore carries a
// signature step and the suite answers a device row id. STILL no PIN value anywhere (G9) - unchanged.
import { render, screen, userEvent } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { load } from '../testing/r3Contract';
import { createWorldAsync, queuedAsync, lookup, wo, type World } from './r3bWorld';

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
  // contract correction, R3 review: the DEVICE ROW id the sign-in returned (tokens.deviceId), as the screen reads it
  deviceRowIdAsync: async () => 'dev-row-77',
  installIdAsync: async () => 'install-id-never-attested',
  client: () => ({ get: (...a: unknown[]) => mockGet(...a), post: (...a: unknown[]) => mockGet(...a), send: (...a: unknown[]) => mockGet(...a) }),
  hasAccess: () => true,
}));

// P13: the re-auth seam is the unlock module - a platform biometric NEVER stands in for it here
const mockUnlock = jest.fn(async (..._a: unknown[]) => ({ ok: true as const }));
// Developer amendment (K8-66 (5), disclosed): a workstation signature needs a SIGNED-IN workstation user and only THAT user's
// own PIN verifies it (never the device app-lock PIN). The MOB-18-AC2 test below signs one in; every other test keeps none.
let mockWsCurrent: { userId: string; displayName: string } | null = null;
const mockWsVerify = jest.fn(async (..._a: unknown[]) => true);
jest.mock('../workstation', () => ({
  __esModule: true,
  ...jest.requireActual('../workstation'),
  workstation: () => ({ current: () => mockWsCurrent, verifyPinAsync: (...a: unknown[]) => mockWsVerify(...a) }),
}));
jest.mock('../auth/appLock', () => ({
  __esModule: true,
  unlockWithPinAsync: (...a: unknown[]) => mockUnlock(...a),
  hasPinAsync: async () => true,
  appLock: () => ({ locked: () => false }),
}));

let mockWorld: World;
jest.mock('../sync/runtime', () => ({
  __esModule: true,
  syncWorldAsync: async () => mockWorld,
}));

const sign = () => load<{ default: ComponentType }>('../app/wo/[id]/sign', 'MOB-18').default;

const settings = (part11: boolean, workstation: boolean) =>
  lookup('signature_settings', { part11, workstation });

// contract correction, R3 review: the signed subject is a checklist signature STEP of the work order
const signable = () => wo('wo-1', {
  steps: [
    { id: 'st-1', title: 'Guard refitted', required: true, safety: false, rowVersion: 1, stepType: 'check' },
    { id: 'st-sig', title: 'Technician sign-off', required: true, safety: false, rowVersion: 1, stepType: 'signature' },
  ],
});

beforeEach(() => {
  mockParams = { id: 'wo-1' };
  mockUnlock.mockClear();
  mockUnlock.mockResolvedValue({ ok: true });
});

describe('MOB-18-AC1: simple signature offline', () => {
  test('PIN re-entry through the unlock module, then a queued signature op with the attestation and NO pin value anywhere', async () => {
    mockWorld = await createWorldAsync([signable(), settings(false, false)]);
    const S = sign();
    await render(<S />);
    const user = userEvent.setup();
    await user.type(await screen.findByTestId('ww-sign-pin'), '482915');
    await user.press(screen.getByText('Confirm signature'));

    expect(mockUnlock).toHaveBeenCalledWith('482915');
    // WIRING: the REAL op in the REAL queue
    const ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(1);
    expect(ops[0].kind).toBe('signature');
    expect(ops[0].path).toBe('/api/v1/signatures');
    const body = ops[0].body as {
      id?: string; subjectType?: string; subjectId?: string; meaning?: string; occurredAt?: string; lateReason?: string;
      deviceAttestation?: { method?: string; deviceId?: string; verifiedAt?: string };
    };
    expect(body.deviceAttestation?.method).toBe('device_pin');
    expect(body.deviceAttestation?.verifiedAt).toBeTruthy();
    expect(body.meaning).toBeTruthy();
    expect(body.occurredAt).toBeTruthy();
    // contract correction, R3 review: a signature STEP is signed (never the whole work order), on the session's
    // DEVICE ROW id (never the install id), and the op carries the late reason an offline signature needs at sync
    expect(body.subjectType).toBe('work_order_step');
    expect(body.subjectId).toBe('st-sig');
    expect(body.deviceAttestation?.deviceId).toBe('dev-row-77');
    expect(JSON.stringify(ops[0])).not.toContain('install-id-never-attested');
    expect(body.lateReason).toBeTruthy();
    expect(body.id).toBe(ops[0].opId); // the client id a replay resolves to one signature by
    // G9: the WHOLE serialised op carries no credential - not the typed PIN, not a pin/password/credential key
    const serialised = JSON.stringify(ops[0]);
    expect(serialised).not.toContain('482915');
    expect(serialised.toLowerCase()).not.toMatch(/"pin"|password|credential|secondfactor/);
  });
});

describe('MOB-18-AC3: Part 11 style refused offline (negative)', () => {
  test('the screen reads EXACTLY "Needs a connection to sign" and NO op is created', async () => {
    mockWorld = await createWorldAsync([wo('wo-1', {}), settings(true, false)]);
    const S = sign();
    await render(<S />);
    expect(await screen.findByText('Needs a connection to sign')).toBeTruthy();
    const user = userEvent.setup();
    // even a tap on the action creates nothing while offline
    const confirm = screen.queryByText('Confirm signature');
    if (confirm !== null) await user.press(confirm);
    expect(await queuedAsync(mockWorld)).toHaveLength(0);
    expect(mockUnlock).not.toHaveBeenCalled();
  });
});

describe('MOB-18-AC2: workstation mode re-authenticates EVERY signature with that user\'s own entry', () => {
  test('no own-PIN entry means no op (a device unlock never counts); each signature needs a fresh entry', async () => {
    mockWorld = await createWorldAsync([signable(), settings(false, true)]); // contract correction, R3 review: a signable step
    mockWsCurrent = { userId: 'u-tess', displayName: 'Tess Technician' }; // K8-66 (5): the signed-in workstation user
    mockWsVerify.mockClear(); mockUnlock.mockClear();
    const S = sign();
    await render(<S />);
    const user = userEvent.setup();
    // the shared-device rule is stated and no biometric path is offered
    expect(await screen.findByText(/[Pp]hone unlock cannot be used/)).toBeTruthy();

    // Confirm WITHOUT typing an own PIN: nothing queues, the unlock module is not consulted with an empty entry
    await user.press(screen.getByText('Confirm signature'));
    expect(await queuedAsync(mockWorld)).toHaveLength(0);

    // first signature with the user's own PIN
    await user.type(screen.getByTestId('ww-sign-pin'), '482915');
    await user.press(screen.getByText('Confirm signature'));
    expect(await queuedAsync(mockWorld)).toHaveLength(1);
    expect(mockWsVerify).toHaveBeenCalledTimes(1); // THAT user's own PIN

    // the second signature demands a SECOND entry: the field cleared, Confirm alone queues nothing more
    await user.press(screen.getByText('Confirm signature'));
    expect(await queuedAsync(mockWorld)).toHaveLength(1);

    await user.type(screen.getByTestId('ww-sign-pin'), '482915');
    await user.press(screen.getByText('Confirm signature'));
    expect(await queuedAsync(mockWorld)).toHaveLength(2);
    expect(mockWsVerify).toHaveBeenCalledTimes(2);
    expect(mockUnlock).not.toHaveBeenCalled(); // the device app-lock PIN never verifies a workstation signature
    mockWsCurrent = null;
  });
});
