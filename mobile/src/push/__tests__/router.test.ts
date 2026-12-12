// Run 8 R4b MOB-14 / R8-48 / R8-45 (QA Engineer, tests first, RED): the notification router (r4Contract Q2). A push is
// a HINT: only the opaque notification id is used, nothing in the payload steers navigation (a forged url, route or
// deep link is ignored, AC3), a locked app shows the lock screen first and opens the detail only after unlock (AC2),
// and the app icon badge is never set (R8-45).
import { load, type Href, type PushRouterModule } from '../../testing/r4Contract';

jest.mock('expo-notifications', () => ({
  __esModule: true,
  setBadgeCountAsync: jest.fn(),
  addNotificationResponseReceivedListener: jest.fn(() => ({ remove: jest.fn() })),
  setNotificationHandler: jest.fn(),
}));

const router = () => load<PushRouterModule>('../router', 'MOB-14');

const N = '0193a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b';

/** The expo-notifications NotificationResponse shape: response.notification.request.content.data. */
function response(data: Record<string, unknown>, text = 'You have a new notice'): unknown {
  return {
    actionIdentifier: 'expo.modules.notifications.actions.DEFAULT',
    notification: { date: Date.now(), request: { identifier: 'req-1', content: { title: 'Wrenchwell', body: text, data } } },
  };
}

const forged = () => response({
  notificationId: N,
  url: 'https://evil.example.test/steal',
  route: '/admin/devices',
  deepLink: 'wrenchwell://admin/users',
  screen: 'settings/device',
  link: 'wrenchwell://wipe',
}, 'Open admin now');

describe('MOB-14-AC3 / R8-48: nothing navigates from payload data', () => {
  test('notificationIdOf reads ONLY the notification id', () => {
    expect(router().notificationIdOf(forged())).toBe(N);
  });

  test('a non-UUID id (a path, a link) is not an id', () => {
    const r = router();
    expect(r.notificationIdOf(response({ notificationId: '../admin' }))).toBeNull();
    expect(r.notificationIdOf(response({ notificationId: 'https://evil.example.test' }))).toBeNull();
    expect(r.notificationIdOf(response({ url: 'https://evil.example.test', route: '/admin' }))).toBeNull();
    expect(r.notificationIdOf(response({}))).toBeNull();
    expect(r.notificationIdOf(null)).toBeNull();
  });

  test('a forged payload with a link and a route opens ONLY the notification detail by id', async () => {
    const navigate = jest.fn<void, [Href]>();
    const r = router().createNotificationRouter({ isLocked: () => false, navigate });
    await r.handle(forged());

    expect(navigate).toHaveBeenCalledTimes(1);
    expect(navigate).toHaveBeenCalledWith({ pathname: '/notifications/[id]', params: { id: N } });
    const everything = JSON.stringify(navigate.mock.calls);
    for (const hostile of ['evil', 'admin', 'wipe', 'settings/device', 'wrenchwell://']) expect(everything).not.toContain(hostile);
  });

  test('a payload with no usable id never opens a detail and never navigates to a payload value', async () => {
    const navigate = jest.fn<void, [Href]>();
    const r = router().createNotificationRouter({ isLocked: () => false, navigate });
    await r.handle(response({ url: 'https://evil.example.test', route: '/admin/devices' }));

    const everything = JSON.stringify(navigate.mock.calls);
    expect(everything).not.toContain('/notifications/[id]');
    expect(everything).not.toContain('evil');
    expect(everything).not.toContain('admin');
  });
});

describe('MOB-14-AC2: a locked app shows the lock screen first, then the detail by id', () => {
  test('locked: /unlock first and no detail; after unlocked() the detail opens with id N', async () => {
    let locked = true;
    const navigate = jest.fn<void, [Href]>();
    const r = router().createNotificationRouter({ isLocked: () => locked, navigate });
    await r.handle(response({ notificationId: N }));

    expect(navigate).toHaveBeenCalledTimes(1);
    expect(navigate).toHaveBeenLastCalledWith('/unlock');

    locked = false;
    await r.unlocked();
    expect(navigate).toHaveBeenLastCalledWith({ pathname: '/notifications/[id]', params: { id: N } });
  });

  test('unlocked() with nothing pending navigates nowhere', async () => {
    const navigate = jest.fn<void, [Href]>();
    const r = router().createNotificationRouter({ isLocked: () => false, navigate });
    await r.unlocked();
    expect(navigate).not.toHaveBeenCalled();
  });

  test('a second push while locked replaces the pending one (only the latest id opens, once)', async () => {
    const other = '0193a1b2-c3d4-7e5f-8a9b-ffffffffffff';
    let locked = true;
    const navigate = jest.fn<void, [Href]>();
    const r = router().createNotificationRouter({ isLocked: () => locked, navigate });
    await r.handle(response({ notificationId: N }));
    await r.handle(response({ notificationId: other }));
    locked = false;
    await r.unlocked();
    await r.unlocked();

    const details = navigate.mock.calls.filter(c => typeof c[0] === 'object');
    expect(details).toEqual([[{ pathname: '/notifications/[id]', params: { id: other } }]]);
  });
});

describe('R8-45: the app icon badge count is off', () => {
  test('foregroundBehavior never sets the badge', () => {
    expect(router().foregroundBehavior().shouldSetBadge).toBe(false);
  });

  test('handling a push never sets a badge count', async () => {
    const r = router().createNotificationRouter({ isLocked: () => false, navigate: jest.fn() });
    await r.handle(response({ notificationId: N, badge: 7 }));
    const n = jest.requireMock('expo-notifications') as { setBadgeCountAsync: jest.Mock };
    expect(n.setBadgeCountAsync.mock.calls.every(c => c[0] === 0)).toBe(true);
  });
});
