// DISCLOSED EDIT, W5 close-out QA: the asset case follows K8-89 (3) / K8-104 (Scan opens the Asset screen) - see the note at the case.
// Run 8 R3b MOB-12 (QA Engineer, tests first, RED): the scan screen over the REAL P2 parse/index modules. Typed
// fallback is ALWAYS rendered; an offline hit resolves from the LOCAL index (built from the store's asset records)
// and opens the asset; an unknown code and a hostile payload each answer the pinned wording, navigate nowhere and
// create nothing. Wiring here is store-grounded resolve + an empty queue: the scan screen owns no save path.
import { act, fireEvent, render, screen, userEvent, waitFor } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { load } from '../testing/r3Contract';
import { createWorldAsync, queuedAsync, asset, type World } from './r3bWorld';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

let mockCameraGranted = true;
jest.mock('expo-camera', () => ({
  __esModule: true,
  CameraView: () => null,
  useCameraPermissions: () => [{ granted: mockCameraGranted }, jest.fn(async () => ({ granted: mockCameraGranted }))],
}));

const mockPush = jest.fn();
let mockParams: Record<string, string> = {};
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

const scan = () => load<{ default: ComponentType }>('../app/scan', 'MOB-12').default;

beforeEach(() => {
  mockParams = {};
  mockPush.mockClear();
  mockGet.mockClear();
  mockCameraGranted = true;
});

describe('MOB-12-AC3: typed fallback is ALWAYS rendered', () => {
  test('the typed field is on screen with the camera available AND with the camera denied', async () => {
    mockWorld = await createWorldAsync([asset('a-142', 'AST-000142', 'Transfer pump 2')]);
    const S = scan();
    const first = await render(<S />);
    expect(await screen.findByTestId('ww-scan-code')).toBeTruthy();
    // Developer tooling note (disclosed, RNTL async idiom): settle and unmount the async screen inside one act() so
    // its mount effect does not overlap the next render's act (the assertions are unchanged).
    await act(async () => { await Promise.resolve(); first.unmount(); });

    mockCameraGranted = false;
    await act(async () => { render(<S />); });
    expect(await screen.findByTestId('ww-scan-code')).toBeTruthy();
    await waitFor(() => expect(screen.getByText(/Look up/)).toBeTruthy());
  });
});

describe('MOB-12-AC1: offline resolve from the local index', () => {
  // CONTRACT CORRECTION, R3 review (verify_779a03b #3): the old RouteOf mapped asset -> 'wo', so a scanned ASSET pushed
  // /wo/{assetId} - a work-order route carrying an asset id, a dead link (and part/location mapped to routes that do not
  // exist). Only a WORK ORDER has a mobile detail screen. A scanned work order routes to it; a resolved asset/part/location
  // is NAMED (no mobile screen to open) rather than pushed to a dead route. The id still resolves offline with no network.
  test('a downloaded WORK ORDER code opens its detail screen from the store-built index with NO network call', async () => {
    mockWorld = await createWorldAsync([
      asset('a-142', 'AST-000142', 'Transfer pump 2'),
      { collection: 'work_order', id: 'wo-77', value: { code: 'WO-2026-0077' }, updatedAt: '2026-11-12T06:58:00.000Z' },
    ]);
    const S = scan();
    await render(<S />);
    const user = userEvent.setup();
    await user.type(await screen.findByTestId('ww-scan-code'), 'WO-2026-0077');
    await user.press(screen.getByText(/Look up/));
    expect(mockPush).toHaveBeenCalledWith('/wo/wo-77'); // the ONLY kind with a mobile detail route
    expect(mockGet).not.toHaveBeenCalled();
  });

  // DISCLOSED EDIT, W5 close-out QA (K8-89 (3), K8-104): the mobile Asset screen (scr-mob-asset, app/asset/[id].tsx) now
  // exists, so a resolved ASSET opens it. Was: "an ASSET code is NAMED, not pushed" - asserted the text "Asset AST-000142
  // found. Open it from its work order." and mockPush NOT called. Kept: resolved offline, NO network call, and the push is
  // to the asset's own screen by its downloaded id (never a work-order route carrying an asset id).
  test('a downloaded ASSET code opens its Asset screen from the store-built index with NO network call', async () => {
    mockWorld = await createWorldAsync([asset('a-142', 'AST-000142', 'Transfer pump 2')]);
    const S = scan();
    await render(<S />);
    const user = userEvent.setup();
    await user.type(await screen.findByTestId('ww-scan-code'), 'AST-000142');
    await user.press(screen.getByText(/Look up/));
    await waitFor(() => expect(mockPush).toHaveBeenCalledWith('/asset/a-142'));
    expect(mockPush).not.toHaveBeenCalledWith('/wo/a-142');
    expect(mockGet).not.toHaveBeenCalled();
  });
});

describe('MOB-12-AC4: unknown code', () => {
  test('a well-formed code not in the index reads the pinned wording and creates nothing', async () => {
    mockWorld = await createWorldAsync([asset('a-142', 'AST-000142', 'Transfer pump 2')]);
    const S = scan();
    await render(<S />);
    const user = userEvent.setup();
    await user.type(await screen.findByTestId('ww-scan-code'), 'AST-999999');
    await user.press(screen.getByText(/Look up/));
    expect(await screen.findByText('Not downloaded. Connect to look it up or pick from your list')).toBeTruthy();
    expect(mockPush).not.toHaveBeenCalled();
    expect(await queuedAsync(mockWorld)).toHaveLength(0);
  });
});

describe('MOB-12-AC2: hostile payloads are untrusted text (negative)', () => {
  test.each([
    ['a URL', 'https://evil.example/x'],
    ['oversize junk', 'A'.repeat(5000)],
    ['a malformed deep link', 'wrenchwell://wo/not-a-uuid'],
  ])('%s shows the pinned refusal, never navigates and never writes', async (_name, payload) => {
    mockWorld = await createWorldAsync([asset('a-142', 'AST-000142', 'Transfer pump 2')]);
    const S = scan();
    await render(<S />);
    const user = userEvent.setup();
    fireEvent.changeText(await screen.findByTestId('ww-scan-code'), payload); // one change, not 5000 key presses
    await user.press(screen.getByText(/Look up/));
    expect(await screen.findByText('Not a Wrenchwell label. Type the code or pick from the list')).toBeTruthy();
    expect(mockPush).not.toHaveBeenCalled();
    expect(await queuedAsync(mockWorld)).toHaveLength(0);
  });
});
