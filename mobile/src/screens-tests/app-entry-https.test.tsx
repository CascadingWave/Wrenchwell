// Run 8 R4b MOB-29-AC2 / R8-49 / K8-54(c) (QA Engineer, tests first, RED): a RELEASE build configured with
// http://10.0.0.5:5420 STARTS, shows EXACTLY "This build needs an https server address" and does nothing else - no
// redirect into the app, no request sent. The check runs at app start, not at module load: this whole FILE imports
// the session under the release configuration, so today's load-time throw fails every test here (red for the right
// reason). The development-build control (http localhost allowed) is session-r4.test.ts (apiBaseProblem null).
// One module registry on purpose (a resetModules + require of a component would load a second React).
import { act, render, screen } from '@testing-library/react-native';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

const mockRedirect = jest.fn();
jest.mock('expo-router', () => ({
  __esModule: true,
  Redirect: (p: { href: string }) => { mockRedirect(p.href); return null; },
  router: { replace: jest.fn(), push: jest.fn() },
  Stack: Object.assign(() => null, { Screen: () => null }),
}));

// the release configuration is in place BEFORE the session module first loads (the factory runs at first require)
jest.mock('../auth/session', () => {
  (globalThis as { __DEV__?: boolean }).__DEV__ = false;
  process.env.EXPO_PUBLIC_API_BASE = 'http://10.0.0.5:5420';
  return jest.requireActual('../auth/session');
});

const mockFetch = jest.fn(async () => new Response('{}', { status: 200, headers: { 'Content-Type': 'application/json' } }));
(globalThis as { fetch: unknown }).fetch = mockFetch;

// eslint-disable-next-line import/first
import Entry from '../app/index';

const Message = 'This build needs an https server address';

describe('MOB-29-AC2: https only in release', () => {
  test('the start shows exactly the refusal, redirects nowhere and sends nothing', async () => {
    const r = await render(<Entry />);
    await act(async () => { await new Promise(res => setTimeout(res, 0)); });

    expect(await screen.findByText(Message)).toBeTruthy();
    expect(mockRedirect).not.toHaveBeenCalled();
    expect(mockFetch).not.toHaveBeenCalled();
    await act(async () => { r.unmount(); });
  });

  test('the refusal is the ONLY text on the screen (it does nothing else)', async () => {
    const r = await render(<Entry />);
    await act(async () => { await new Promise(res => setTimeout(res, 0)); });
    await screen.findByText(Message);

    const texts: string[] = [];
    const walk = (node: unknown): void => {
      if (typeof node === 'string') { texts.push(node); return; }
      if (Array.isArray(node)) { node.forEach(walk); return; }
      if (node !== null && typeof node === 'object') walk((node as { children?: unknown }).children ?? null);
    };
    walk(screen.toJSON());
    expect(texts.filter(t => t.trim().length > 0 && t !== Message)).toEqual([]);
    expect(mockFetch).not.toHaveBeenCalled();
    await act(async () => { r.unmount(); });
  });
});
