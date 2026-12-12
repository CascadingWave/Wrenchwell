// Run 8 R5a MR8-22-AC1 (QA Engineer, tests first, RED): the deep-link ROUTER TABLE (K8-67 4 narrows MR8-22's list to
// work-order detail by UUID plus the sign-in/unlock routes). One strict allow-list; ids must be UUIDs; nothing else
// is parsed; a link only NAVIGATES - it never carries an action, a query or a sub-route; a locked app holds the
// work-order target until unlock. Pins: r5Contract S5.
import { NotFoundHref, WoId, load, type DeepLinkModule } from '../../testing/r5Contract';

function mod(): DeepLinkModule {
  let m: DeepLinkModule | undefined;
  jest.isolateModules(() => { m = load<DeepLinkModule>('../deepLink', 'MR8-22'); });
  return m as DeepLinkModule;
}

const open = { locked: false };

describe('MR8-22-AC1: allow-listed links only', () => {
  test.each([
    [`wrenchwell://wo/${WoId}`],
    [`/wo/${WoId}`],
    [`wrenchwell:///wo/${WoId}`],
    [`wrenchwell://wo/${WoId.toUpperCase()}`],
  ])('%s opens the work order detail, nothing else carried', url => {
    expect(mod().routeDeepLink(url, open)).toBe(`/wo/${WoId}`);
  });

  test('a query on an allowed link is never carried (no action rides a link)', () => {
    const href = mod().routeDeepLink(`wrenchwell://wo/${WoId}?action=complete&token=abc`, open);
    expect([`/wo/${WoId}`, NotFoundHref]).toContain(href);
    expect(href).not.toContain('?');
  });

  test.each([
    ['wrenchwell://sign-in', '/sign-in'],
    ['wrenchwell://unlock', '/unlock'],
    ['/sign-in', '/sign-in'],
    ['wrenchwell://', '/'],
  ])('%s -> %s (the entry routes K8-67 allows)', (url, href) => {
    expect(mod().routeDeepLink(url, open)).toBe(href);
  });

  test.each([
    ['wrenchwell://wo/not-a-uuid'],
    ['wrenchwell://wo/12345'],
    ['wrenchwell://wo/../admin'],
    ['wrenchwell://wo/%2e%2e%2fadmin'],
    [`wrenchwell://wo/${WoId}/closeout`], // a sub-route is an ACTION screen
    [`wrenchwell://wo/${WoId}/sign`],
    ['wrenchwell://run?cmd=wipe'],
    ['wrenchwell://wipe'],
    ['/wipe'],
    ['wrenchwell://settings/device'],
    ['/settings/device'],
    [`wrenchwell://asset/${WoId}`], // MR8-22 listed asset/<uuid>; K8-67(4) does not - refused (finding)
    ['wrenchwell://scan'],
    ['wrenchwell://unknown/path'],
    ['https://evil.example'],
    [`https://evil.example/wo/${WoId}`],
    [`otherapp://wo/${WoId}`],
    [''],
  ])('%s is refused to the not-found screen', url => {
    expect(mod().routeDeepLink(url, open)).toBe(NotFoundHref);
  });
});

describe('MR8-22-AC1: a locked app navigates only after unlock', () => {
  test('locked + a work-order link: NOT the work order now; held, and answered ONCE after unlock', () => {
    const m = mod();
    const href = m.routeDeepLink(`wrenchwell://wo/${WoId}`, { locked: true });
    expect(href).not.toContain('/wo/');
    expect(['/unlock', '/']).toContain(href);
    expect(m.takePendingLink()).toBe(`/wo/${WoId}`);
    expect(m.takePendingLink()).toBeNull(); // consumed once
  });

  test('locked + a refused link: not-found and NOTHING is held (negative)', () => {
    const m = mod();
    expect(m.routeDeepLink('wrenchwell://wipe', { locked: true })).toBe(NotFoundHref);
    expect(m.takePendingLink()).toBeNull();
  });

  test('an open app holds nothing', () => {
    const m = mod();
    m.routeDeepLink(`wrenchwell://wo/${WoId}`, open);
    expect(m.takePendingLink()).toBeNull();
  });
});
