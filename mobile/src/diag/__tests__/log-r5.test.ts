// Run 8 R5a MR8-22 / R8-51 / K8-67(5) (QA Engineer, tests first): the local diagnostic ring buffer. Bounded by 200
// entries AND 1 MB (today: entries only - RED); an allow-list of fields with no secret, token, PIN, name, email or
// body ever stored (keys: a guard that passes today; VALUES shaped like an email, a JWT or a bearer: RED); release
// builds print nothing (guard); and the logger has no way to send anything (structural, MR8-22-AC4). Pins: r5Contract S6.
import { DiagMaxBytes, DiagMaxEntries, type DiagModule } from '../../testing/r5Contract';

function fresh(dev = true): DiagModule {
  (globalThis as { __DEV__?: boolean }).__DEV__ = dev;
  let m: DiagModule | undefined;
  jest.isolateModules(() => {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    m = require('../log') as DiagModule;
  });
  return m as DiagModule;
}

// every string in these fixtures is ASCII, so the JSON length IS its UTF-8 byte count
const bytes = (v: unknown) => JSON.stringify(v).length;

afterEach(() => { (globalThis as { __DEV__?: boolean }).__DEV__ = true; jest.restoreAllMocks(); });

describe('R8-51: the buffer is bounded by 200 entries AND 1 MB', () => {
  test('300 entries keep the newest 200 (guard)', () => {
    jest.spyOn(console, 'log').mockImplementation(() => undefined);
    const d = fresh();
    for (let i = 0; i < 300; i++) d.log(`evt.${i}`);
    const all = d.diagnostics();
    expect(all.length).toBeLessThanOrEqual(DiagMaxEntries);
    expect(all.at(-1)?.event).toBe('evt.299');
  });

  test('200 large entries never exceed 1 MB, and the newest entry is kept (RED: no byte bound today)', () => {
    jest.spyOn(console, 'log').mockImplementation(() => undefined);
    const d = fresh();
    const big = 'x'.repeat(8_000);
    for (let i = 0; i < 200; i++) d.log(`sync.big.${i}.${big}`, { path: '/api/v1/mobile/sync/changes', status: 503, code: 'y'.repeat(119) });
    const all = d.diagnostics();
    expect(bytes(all)).toBeLessThanOrEqual(DiagMaxBytes);
    expect(all.length).toBeGreaterThan(0);
    expect(all.at(-1)?.event.startsWith('sync.big.199')).toBe(true);
  });
});

describe('MR8-22-AC3: allow-listed fields only, no secret ever stored', () => {
  const Secrets = {
    token: 'tok-SENTINEL-1', accessToken: 'acc-SENTINEL-2', refreshToken: 'ref-SENTINEL-3', password: 'pw-SENTINEL-4',
    pin: '482915', secret: 'sec-SENTINEL-5', email: 'tess.tech@northgate.example', name: 'Tess Technician',
    body: '{"note":"SENTINEL-NOTE"}', note: 'SENTINEL-NOTE', authorization: 'Bearer SENTINEL-6',
  };

  test('forbidden KEYS never reach an entry (guard)', () => {
    jest.spyOn(console, 'log').mockImplementation(() => undefined);
    const d = fresh();
    d.log('auth.sign_in_failed', { ...Secrets, status: 401 });
    const dump = JSON.stringify(d.diagnostics());
    for (const v of Object.values(Secrets)) expect(dump).not.toContain(v);
    for (const k of Object.keys(Secrets)) expect(dump).not.toContain(`"${k}"`);
    expect(dump).toContain('"status":401');
  });

  test('an ALLOWED field carrying an email, a JWT or a bearer is not stored as such (RED: values pass through today)', () => {
    jest.spyOn(console, 'log').mockImplementation(() => undefined);
    const d = fresh();
    const jwt = 'eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjMifQ.c2lnbmF0dXJlLXNlbnRpbmVs';
    d.log('sync.apply_failed', { reason: 'tess.tech@northgate.example', code: jwt, path: '/api/v1/x?access_token=SENTINEL-7', state: 'Bearer SENTINEL-8' });
    const dump = JSON.stringify(d.diagnostics());
    expect(dump).not.toContain('tess.tech@northgate.example');
    expect(dump).not.toContain(jwt);
    expect(dump).not.toContain('SENTINEL-7');
    expect(dump).not.toContain('SENTINEL-8');
  });

  test('a release build prints nothing to the console (guard)', () => {
    const spy = jest.spyOn(console, 'log').mockImplementation(() => undefined);
    const d = fresh(false);
    d.log('sync.cursor_reset', { collection: 'work_order' });
    expect(spy).not.toHaveBeenCalled();
  });
});

describe('MR8-22-AC4: nothing is sent automatically (structural)', () => {
  test('the logger module has no network path (no fetch, no XMLHttpRequest, no client, no crash reporter)', () => {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const fs = require('fs') as { readFileSync(p: string, e: string): string };
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const path = require('path') as { join(...p: string[]): string };
    const src = fs.readFileSync(path.join(__dirname, '..', 'log.ts'), 'utf8');
    for (const banned of ['fetch(', 'XMLHttpRequest', "from '../auth/session'", "from '../api/client'", 'sentry', 'crashlytics', 'bugsnag']) {
      expect(src.toLowerCase()).not.toContain(banned.toLowerCase());
    }
  });
});
