// Run 8 GATE 4 FIX ROUND W6-F (QA Engineer, tests first, RED): K8-109 M5 (CSE MR8-26, Low). The guard against a device clock set
// BACK keeps the newest server time in module memory only (auth/serverClock.ts:5 `let last = 0`). After a restart with the clock
// set back, an offline grant the server clock already ended unlocks again (MOB-21, R8-25).
// REAL: auth/serverClock, auth/appLock (unlockWithPinAsync, setPinAsync), auth/session (the grant read). FAKED: the keystore
// (expo-secure-store - it survives the restart, like the phone's), expo-device. A restart = jest.resetModules().
// CONTRACT (for the implementer): serverClock.note() also saves the newest server time in the keystore, and after a restart the
// offline-grant check uses the saved value (loaded before or inside unlockWithPinAsync) - so the bound survives a restart. The
// saved value only ever grows (a smaller answer never shrinks it).
const mockVault = new Map<string, string>();
jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async (k: string) => mockVault.get(k) ?? null),
  setItemAsync: jest.fn(async (k: string, v: string) => { mockVault.set(k, v); }),
  deleteItemAsync: jest.fn(async (k: string) => { mockVault.delete(k); }),
}));
jest.mock('expo-device', () => ({ __esModule: true, modelName: 'Pixel 9', osVersion: '16' }), { virtual: true });
(globalThis as { fetch: unknown }).fetch = (async () => { throw new TypeError('Network request failed'); }) as typeof fetch; // offline

const Pin = '482915';
const H = 3600;

function grant(iat: number, exp: number): string {
  const payload = Buffer.from(JSON.stringify({ u: '0193a1b2-0000-7000-8000-0000000006a1', d: 'dev-row-w6f', iat, exp }), 'utf8')
    .toString('base64').replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
  return payload + '.sig';
}

const flush = () => new Promise(r => setTimeout(r, 30));

describe('W6f M5: the clock-rollback guard is persisted across a restart (K8-109 M5)', () => {
  test('a grant the server clock ended stays ended after a restart with the device clock set back', async () => {
    const nowSec = Math.floor(Date.now() / 1000); // the device clock (set back by 40 h)
    const iat = nowSec - 10 * H;
    mockVault.set('ww.auth.offline_grant', grant(iat, iat + 48 * H)); // valid by the device clock alone
    mockVault.set('ww.auth.refresh', 'refresh-w6f');
    mockVault.set('ww.auth.device_id', 'dev-row-w6f');

    // process 1: the PIN is set and a server answer says it is really iat + 50 h (the grant has ended)
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    let lock = require('../auth/appLock') as typeof import('../auth/appLock');
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const clock = require('../auth/serverClock') as typeof import('../auth/serverClock');
    expect(await lock.setPinAsync(Pin)).toEqual({ ok: true });
    clock.note(iat + 50 * H);
    await flush();
    const before = await lock.unlockWithPinAsync(Pin);
    expect(before).toMatchObject({ ok: false, reason: 'grant_expired' }); // control: inside one process the guard holds today

    // process 2: the app restarts (the device clock is still set back)
    jest.resetModules();
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    lock = require('../auth/appLock') as typeof import('../auth/appLock');
    await flush();
    const after = await lock.unlockWithPinAsync(Pin);
    expect(after).toMatchObject({ ok: false, reason: 'grant_expired' }); // RED today: the bound is gone - the ended grant unlocks again
  });
});
