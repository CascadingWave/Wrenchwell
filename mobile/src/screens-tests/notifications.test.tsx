// Run 8 R4b scr-mob-notifications + the notification detail (MOB-14-AC2/AC3, R8-48; QA Engineer, tests first, RED).
// Routes notifications/index.tsx (GET /api/v1/notifications -> InboxPage, NotificationContracts.cs line 92) and
// notifications/[id].tsx (GET /api/v1/notifications/{id}; an unknown id reads EXACTLY "Notification not found").
// The detail is fetched over the authenticated API by the opaque id - payload text is never the content.
// Phone permission denied: the list says "Push is off on this phone" and the notices still show (mockup state 2).
import { act, render, screen, userEvent } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { load } from '../testing/r4Contract';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

let mockParams: Record<string, string> = {};
const mockPush = jest.fn();
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { push: (...a: unknown[]) => mockPush(...a), back: jest.fn(), replace: jest.fn() },
  useLocalSearchParams: () => mockParams,
  useFocusEffect: jest.fn(),
  Link: () => null,
}));

const mockPermission = jest.fn(async () => ({ status: 'granted', granted: true }));
jest.mock('expo-notifications', () => ({
  __esModule: true,
  getPermissionsAsync: () => mockPermission(),
  requestPermissionsAsync: jest.fn(async () => ({ status: 'granted', granted: true })),
  addPushTokenListener: jest.fn(() => ({ remove: jest.fn() })),
  addNotificationResponseReceivedListener: jest.fn(() => ({ remove: jest.fn() })),
  setNotificationHandler: jest.fn(),
  setBadgeCountAsync: jest.fn(),
}));

const N1 = '0193a1b2-c3d4-7e5f-8a9b-000000000001';
const N2 = '0193a1b2-c3d4-7e5f-8a9b-000000000002';
const item = (id: string, subject: string, emergency: boolean) => ({
  id, typeCode: emergency ? 'work_order_emergency' : 'work_order_assigned', typeName: emergency ? 'Emergency' : 'Assigned to me',
  subject, body: `${subject} - details`, subjectRecordType: 'work_order', subjectRecordId: '0193a1b2-0000-7000-8000-0000000000aa',
  createdAt: '2026-11-12T07:02:00Z', readAt: null, acknowledgedAt: null, acknowledgedByName: null, emergency, requiresAcknowledgement: emergency,
});

const mockGet = jest.fn();
jest.mock('../auth/session', () => ({
  __esModule: true,
  ...jest.requireActual('../auth/session'),
  hasAccess: () => true,
  client: () => ({
    get: (...a: unknown[]) => mockGet(...a),
    post: jest.fn(async () => ({ kind: 'ok', status: 200, body: {}, replayed: false })),
    send: jest.fn(async () => ({ kind: 'ok', status: 200, body: {}, replayed: false })),
  }),
}));

const list = () => load<{ default: ComponentType }>('../app/notifications/index', 'MOB-14').default;
const detail = () => load<{ default: ComponentType }>('../app/notifications/[id]', 'MOB-14').default;

beforeEach(() => {
  mockParams = {};
  mockPush.mockClear();
  mockGet.mockReset();
  mockPermission.mockReset().mockResolvedValue({ status: 'granted', granted: true });
});

describe('scr-mob-notifications: the list', () => {
  beforeEach(() => {
    mockGet.mockImplementation(async (path: string) => (path.startsWith('/api/v1/notifications')
      ? { kind: 'ok', status: 200, body: { items: [item(N1, 'WO-001284 assigned to you', true), item(N2, 'WO-001290 moved to 15:00', false)], total: 2, pageNumber: 1, pageSize: 25, unread: 2 }, replayed: false }
      : { kind: 'ok', status: 200, body: {}, replayed: false }));
  });

  test('renders the server\'s notices with the emergency in words', async () => {
    const L = list();
    await render(<L />);

    expect(await screen.findByText(/WO-001284 assigned to you/)).toBeTruthy();
    expect(screen.getByText(/WO-001290 moved to 15:00/)).toBeTruthy();
    expect(screen.getAllByText(/Emergency/).length).toBeGreaterThanOrEqual(1);
    expect(mockGet.mock.calls.some(c => String(c[0]).startsWith('/api/v1/notifications'))).toBe(true);
  });

  test('tapping a notice opens its detail by id only', async () => {
    const L = list();
    await render(<L />);
    const user = userEvent.setup();
    await user.press(await screen.findByText(/WO-001290 moved to 15:00/));

    expect(mockPush).toHaveBeenCalled();
    expect(JSON.stringify(mockPush.mock.calls.at(-1))).toContain(N2);
  });

  test('push permission denied on the phone: "Push is off on this phone", notices still listed', async () => {
    mockPermission.mockResolvedValue({ status: 'denied', granted: false });
    const L = list();
    await render(<L />);

    expect(await screen.findByText('Push is off on this phone')).toBeTruthy();
    expect(screen.getByText(/WO-001284 assigned to you/)).toBeTruthy();
  });
});

describe('MOB-14-AC2/AC3: the detail is fetched by id after unlock', () => {
  test('GET /api/v1/notifications/{id} renders the server\'s subject and body', async () => {
    mockParams = { id: N1 };
    mockGet.mockResolvedValue({ kind: 'ok', status: 200, body: item(N1, 'WO-001284 assigned to you', true), replayed: false });
    const D = detail();
    await render(<D />);

    expect(await screen.findByText(/WO-001284 assigned to you - details/)).toBeTruthy();
    expect(mockGet).toHaveBeenCalledWith(`/api/v1/notifications/${N1}`);
  });

  test('an unknown id shows exactly "Notification not found"', async () => {
    mockParams = { id: N2 };
    mockGet.mockResolvedValue({ kind: 'problem', status: 404, problem: { status: 404 }, replayed: false });
    const D = detail();
    await render(<D />);

    expect(await screen.findByText('Notification not found')).toBeTruthy();
  });

  test('a forged id (not a UUID) never reaches the API and reads "Notification not found"', async () => {
    mockParams = { id: '../admin/devices' };
    const D = detail();
    const r = await render(<D />);

    expect(await screen.findByText('Notification not found')).toBeTruthy();
    expect(mockGet.mock.calls.some(c => String(c[0]).includes('admin'))).toBe(false);
    await act(async () => { r.unmount(); }); // K8-37: settle-and-unmount inside one act()
  });
});
