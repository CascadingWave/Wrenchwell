// Run 8 GATE 4 FIX ROUND W6-F (QA Engineer, tests first, RED): K8-108 #5 (Plausible on the K8-88 gate, verify_882af6a #5).
// signInAsync records the TYPED identity (pendingIdentity, auth/session.ts:266) before the POST and clears it only inside
// rememberUserAsync - so a refused attempt leaves it set, and the next session start that runs WITHOUT a password step (badge
// sign-in, a token refresh) stores "the last user" as {id: the real person, email/org: the earlier typist's}. Fail-closed against
// the right person on a personal phone: B's own later sign-in then counts B's unsent entries as "the previous user's" (K8-88).
// REAL: auth/session (signInAsync, badgeSignInAsync, refreshAsync, lastUserAsync). FAKED (device seams): keystore, network.
// CONTRACT (for the implementer): the pending identity is cleared on EVERY non-signed-in outcome of signInAsync (failed, locked,
// password_expired, mfa enrolment, ...; an abandoned MFA never leaks into another path), or passed explicitly to rememberUserAsync
// from the password / MFA paths only: badge sign-in and refresh never record an identity typed by someone else.
const mockVault = new Map<string, string>();
jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async (k: string) => mockVault.get(k) ?? null),
  setItemAsync: jest.fn(async (k: string, v: string) => { mockVault.set(k, v); }),
  deleteItemAsync: jest.fn(async (k: string) => { mockVault.delete(k); }),
}));
jest.mock('expo-device', () => ({ __esModule: true, modelName: 'Pixel 9', osVersion: '16' }), { virtual: true });

const DeviceRow = '01935a6e-1b2c-7d3e-8f90-abcdefabcd05';
const TypedByA = { email: 'tess.w6f5@northgate.example', organization: 'northgate' };
const B = { id: '0193a1b2-0000-7000-8000-0000000005b2', email: 'rex.w6f5@northgate.example', token: 'tok-w6f5-B' };

function json(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
}

function tokensForB() {
  const iat = Math.floor(Date.now() / 1000);
  const payload = Buffer.from(JSON.stringify({ u: B.id, d: DeviceRow, iat, exp: iat + 48 * 3600 }), 'utf8')
    .toString('base64').replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
  return {
    status: 'signed_in',
    tokens: {
      accessToken: B.token, accessExpiresAt: new Date(Date.now() + 900_000).toISOString(),
      refreshToken: `refresh-${B.token}-${Math.random()}`, refreshExpiresAt: new Date(Date.now() + 14 * 86_400_000).toISOString(),
      offlineGrant: payload + '.sig', offlineGrantExpiresAt: new Date(Date.now() + 48 * 3_600_000).toISOString(),
      deviceId: DeviceRow,
    },
  };
}

(globalThis as { fetch: unknown }).fetch = (async (url: RequestInfo | URL) => {
  const u = String(url);
  if (u.includes('/mobile/auth/sign-in')) return json(200, { status: 'failed' }); // A's attempt is refused (wrong password)
  if (u.includes('/mobile/auth/badge')) return json(200, tokensForB());
  if (u.includes('/mobile/auth/refresh')) return json(200, tokensForB());
  if (u.endsWith('/api/v1/mobile/devices')) return json(200, { deviceId: DeviceRow, deviceSecret: 'secret-w6f5' });
  if (u.includes('/api/v1/mobile/config')) return json(200, { mode: 'personal', pushProvider: null });
  return json(200, {});
}) as typeof fetch;

function session(): typeof import('../auth/session') {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  return require('../auth/session') as typeof import('../auth/session');
}

beforeEach(() => { jest.resetModules(); mockVault.clear(); });

describe('W6f K8-108 #5: the typed identity is cleared on every non-signed-in outcome', () => {
  test('a refused password attempt by A, then B\'s badge sign-in: the last user is B without A\'s email', async () => {
    const s = session();
    expect((await s.signInAsync(TypedByA.organization, TypedByA.email, 'wrong-synthetic')).status).toBe('failed');
    expect((await s.badgeSignInAsync('northgate', 'B-0042', '730518')).status).toBe('signed_in');
    const last = await s.lastUserAsync();
    expect(last?.id).toBe(B.id);
    expect(last?.email).not.toBe(TypedByA.email); // RED today: B is recorded with A's typed email
  });

  test('a refused password attempt by A, then a token refresh of B\'s session: the last user keeps B\'s own email', async () => {
    mockVault.set('ww.auth.refresh', 'refresh-B-stored');
    mockVault.set('ww.auth.device_id', DeviceRow);
    mockVault.set('ww.auth.last_user', JSON.stringify({ id: B.id, email: B.email, organization: 'northgate' }));
    const s = session();
    expect((await s.signInAsync(TypedByA.organization, TypedByA.email, 'wrong-synthetic')).status).toBe('failed');
    expect(await s.refreshAsync()).toBe(B.token);
    const last = await s.lastUserAsync();
    expect(last).toMatchObject({ id: B.id, email: B.email }); // RED today: {id: B, email: A's typed email}
  });
});
