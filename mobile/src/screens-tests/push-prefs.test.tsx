// Run 8 R4b scr-mob-push-prefs (MOB-14, WOM-33-R8, R8-46, K8-61 6/8; QA Engineer, tests first, RED). Route
// settings/notifications.tsx over the REAL server contract GET/PUT /api/v1/notifications/preferences (PreferencesView,
// NotificationContracts.cs line 100). Push is offered for the FIVE WOM-33-R8 types only; emergency is always on and not
// switchable; the screen renders the SERVER's values (status change OFF by R8-46 - the mockup's ticked box yields, SA-4);
// when the organization has push off, no push switch is offered and the server's note is shown. Quiet hours display.
// AMENDED by K8-62(7)/K8-63(1): "push off" is the BOOLEAN pushEnabled in PreferencesView, never the pushNote text -
// the fixtures pair each boolean with the OTHER sentence, so a screen that parses the note fails.
import { fireEvent, render, screen, userEvent, waitFor } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { load, PushNoteDisabled, PushNoteEnabled, PushTypeCodes } from '../testing/r4Contract';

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

jest.mock('expo-notifications', () => ({
  __esModule: true,
  getPermissionsAsync: jest.fn(async () => ({ status: 'granted', granted: true })),
  requestPermissionsAsync: jest.fn(async () => ({ status: 'granted', granted: true })),
  getExpoPushTokenAsync: jest.fn(),
  getDevicePushTokenAsync: jest.fn(),
  addPushTokenListener: jest.fn(() => ({ remove: jest.fn() })),
  setBadgeCountAsync: jest.fn(),
}));

type Call = { method: string; path: string; body?: unknown };
const mockCalls: Call[] = [];
let mockPrefs: unknown;
jest.mock('../auth/session', () => ({
  __esModule: true,
  ...jest.requireActual('../auth/session'),
  hasAccess: () => true,
  client: () => ({
    get: async (path: string) => { mockCalls.push({ method: 'GET', path }); return { kind: 'ok', status: 200, body: mockPrefs, replayed: false }; },
    put: async (path: string, body?: unknown) => { mockCalls.push({ method: 'PUT', path, body }); return { kind: 'ok', status: 200, body: mockPrefs, replayed: false }; },
    send: async (method: string, path: string, o?: { body?: unknown }) => { mockCalls.push({ method, path, body: o?.body }); return { kind: 'ok', status: 200, body: mockPrefs, replayed: false }; },
    post: async (path: string, body?: unknown) => { mockCalls.push({ method: 'POST', path, body }); return { kind: 'ok', status: 200, body: {}, replayed: false }; },
  }),
}));

const row = (typeCode: string, typeName: string, push: boolean, emergency = false) =>
  ({ typeCode, typeName, emergency, inApp: true, email: true, push, defaultChannels: ['in_app', 'email', 'push'] });

function prefs(pushEnabled: boolean, pushNote: string) {
  return {
    types: [
      row('work_order_assigned', 'Assigned to me', true),
      row('work_order_status_changed', 'Status changes on my jobs', false), // R8-46: OFF (the mockup ticks it)
      row('work_order_approval_needed', 'Approval needed', true),
      row('work_order_overdue', 'Overdue', false),
      row('work_order_emergency', 'Emergency', true, true),
      { typeCode: 'request_submitted', typeName: 'Request submitted', emergency: false, inApp: true, email: false, push: false, defaultChannels: ['in_app'] },
    ],
    quietHours: { start: '22:00', end: '06:00', days: [0, 1, 2, 3, 4, 5, 6] },
    digest: 'none', timeZone: 'America/Chicago', version: 4, locked: false, pushNote, pushEnabled,
  };
}

const screenOf = () => load<{ default: ComponentType }>('../app/settings/notifications', 'MOB-14 / WOM-33-R8').default;

beforeEach(() => { mockCalls.length = 0; });

describe('scr-mob-push-prefs: org push ON (pushEnabled true)', () => {
  beforeEach(() => { mockPrefs = prefs(true, PushNoteDisabled); }); // the boolean governs; the sentence contradicts it on purpose

  test('a push switch for EACH of the five types and none for another type; values are the server\'s', async () => {
    const S = screenOf();
    await render(<S />);

    for (const code of PushTypeCodes) expect(await screen.findByTestId(`ww-push-toggle-${code}`)).toBeTruthy();
    expect(screen.queryByTestId('ww-push-toggle-request_submitted')).toBeNull();

    expect(screen.getByTestId('ww-push-toggle-work_order_assigned').props.value).toBe(true);
    expect(screen.getByTestId('ww-push-toggle-work_order_status_changed').props.value).toBe(false); // R8-46
    expect(screen.getByTestId('ww-push-toggle-work_order_overdue').props.value).toBe(false);
    expect(screen.getByText('Approval needed')).toBeTruthy(); // the mockup omits it; WOM-33-R8 names five types
    expect(mockCalls.some(c => c.method === 'GET' && c.path === '/api/v1/notifications/preferences')).toBe(true);
  });

  test('emergency is always on and cannot be switched off, with the words saying so', async () => {
    const S = screenOf();
    await render(<S />);
    const emergency = await screen.findByTestId('ww-push-toggle-work_order_emergency');

    expect(emergency.props.value).toBe(true);
    expect(emergency.props.disabled === true || emergency.props.accessibilityState?.disabled === true).toBe(true);
    expect(screen.getByText(/Always on/)).toBeTruthy();
  });

  test('quiet hours are shown with the emergency override', async () => {
    const S = screenOf();
    await render(<S />);
    expect(await screen.findByText(/22:00 to 06:00/)).toBeTruthy();
    expect(screen.getByText(/overrides quiet hours|still reach you/i)).toBeTruthy();
  });

  test('switching Overdue on and saving PUTs the preferences with push true for overdue and the version', async () => {
    const S = screenOf();
    await render(<S />);
    const overdue = await screen.findByTestId('ww-push-toggle-work_order_overdue');
    fireEvent(overdue, 'valueChange', true);
    const user = userEvent.setup();
    await user.press(screen.getByText('Save'));

    await waitFor(() => expect(mockCalls.some(c => c.method === 'PUT')).toBe(true));
    const put = mockCalls.find(c => c.method === 'PUT')!;
    expect(put.path).toBe('/api/v1/notifications/preferences');
    const body = put.body as { types: { typeCode: string; inApp: boolean; email: boolean; push?: boolean | null }[]; version: number };
    expect(body.version).toBe(4);
    const overdueRow = body.types.find(t => t.typeCode === 'work_order_overdue');
    expect(overdueRow?.push).toBe(true);
    expect(overdueRow?.inApp).toBe(true); // in-app is kept (WOM-33-R8-AC2)
    expect(body.types.find(t => t.typeCode === 'work_order_status_changed')?.push).not.toBe(true);
    // emergency push is never turned off by the screen
    expect(body.types.find(t => t.typeCode === 'work_order_emergency')?.push).not.toBe(false);
  });
});

describe('scr-mob-push-prefs: org push OFF (pushEnabled false; WOM-33-R8-AC4, K8-61 8)', () => {
  beforeEach(() => { mockPrefs = prefs(false, PushNoteEnabled); }); // the boolean governs; the sentence contradicts it on purpose

  test('no push switch is offered and the server\'s note is shown', async () => {
    const S = screenOf();
    await render(<S />);

    expect(await screen.findByText(PushNoteEnabled)).toBeTruthy(); // the server's note, whatever its sentence says
    for (const code of PushTypeCodes) {
      const t = screen.queryByTestId(`ww-push-toggle-${code}`);
      expect(t === null || t.props.disabled === true || t.props.accessibilityState?.disabled === true).toBe(true);
    }
  });

  test('saving with push off never sends push true (the server would refuse it 422)', async () => {
    const S = screenOf();
    await render(<S />);
    await screen.findByText(PushNoteEnabled);
    const save = screen.queryByText('Save');
    if (save !== null) {
      const user = userEvent.setup();
      await user.press(save);
    }
    const puts = mockCalls.filter(c => c.method === 'PUT');
    for (const p of puts) {
      expect((p.body as { types: { push?: boolean | null }[] }).types.some(t => t.push === true)).toBe(false);
    }
  });
});
