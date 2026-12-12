// Run 8 R2 review fix round 3 (QA Engineer, tests-first, RED): verify_48f3a92.md finding 5 - the client feeds the
// shared server clock. Contract (FIXED by the Developer): src/auth/serverClock.ts (no imports) exports note(unixSec)
// and lastSec(); src/api/client.ts calls serverClock.note whenever it parses a Date response header, so the grant
// rollback bound is live without any screen wiring.
// NOTE: no jest.resetModules here - the statically imported client and the loaded serverClock must share ONE module
// instance, exactly as they do in the app. The no-Date case runs FIRST, while lastSec() is still 0.
import { ApiClient } from '../client';
import { load } from '../../testing/r2Contract';

type ServerClockModule = { note(unixSec: number): void; lastSec(): number };

const clock = () => load<ServerClockModule>('../auth/serverClock', 'review fix 3, verify_48f3a92 #5');

const Context = { appVersion: '0.1.0', platform: 'android' as const };
const NoTokens = { access: () => null, refresh: async () => null };

test('an answer without a Date header leaves the clock untouched', async () => {
  const fetchImpl = (async () => new Response(JSON.stringify({}), {
    status: 200, headers: { 'Content-Type': 'application/json' },
  })) as typeof fetch;
  const client = new ApiClient('', Context, NoTokens, fetchImpl);
  await client.get('/api/v1/mobile/config');
  expect(clock().lastSec()).toBe(0);
});

test('parsing a Date header notes the server time on serverClock', async () => {
  const serverDate = 'Wed, 12 Nov 2026 08:30:00 GMT';
  const fetchImpl = (async () => new Response(JSON.stringify({ ok: true }), {
    status: 200, headers: { 'Content-Type': 'application/json', Date: serverDate },
  })) as typeof fetch;
  const client = new ApiClient('', Context, NoTokens, fetchImpl);

  const res = await client.get('/api/v1/mobile/config');
  expect(res.kind).toBe('ok');
  // RED today: client.ts keeps only its offsetMs - serverClock is never told
  expect(clock().lastSec()).toBe(Math.floor(Date.parse(serverDate) / 1000));
});
