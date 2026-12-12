// Run 8 MOB-19 / MOB-21 / MS2 / R8-24 / R8-25 app lock, PIN and offline grant (QA Engineer, tests first, RED until
// src/auth/unlock exists). Contract assumption M6 in src/testing/r2Contract.ts. Red reason today:
// "not implemented: ../auth/unlock arrives in R2 (MOB-19)". No PIN failure ever wipes anything (D5).
import { MemoryStore } from '../../store/memory';
import { entry, load, newOp, type UnlockModule } from '../../testing/r2Contract';

const U = () => load<UnlockModule>('../auth/unlock', 'MOB-19');

describe('PIN rules (MOB-19-AC1, MS2)', () => {
  test.each(['111111', '123456', '654321', '000000'])('a trivial PIN %s is refused with a reason', pin => {
    const r = U().validatePin(pin);
    expect(r.ok).toBe(false);
    if (!r.ok) expect(r.reason.length).toBeGreaterThan(0);
  });

  test.each(['', '48291', '4829a1', '      '])('a PIN that is not 6+ digits (%p) is refused', pin => {
    expect(U().validatePin(pin).ok).toBe(false);
  });

  test('482915 is accepted and only a verifier is stored, never the PIN itself', async () => {
    const { validatePin, makeVerifier, verifyPin } = U();
    expect(validatePin('482915').ok).toBe(true);
    const verifier = await makeVerifier('482915');
    expect(verifier).not.toContain('482915');
    expect(await verifyPin('482915', verifier)).toBe(true);
    expect(await verifyPin('482916', verifier)).toBe(false);
    expect(await makeVerifier('482915')).not.toBe(verifier); // per-install salt: two verifiers differ
  });
});

describe('lock (MOB-19-AC2, AC3; R8-24)', () => {
  test('121 s in the background locks and clears decrypted state; 119 s does not', () => {
    let now = 0;
    let cleared = 0;
    const lock = U().createLock({ now: () => now, autoLockSeconds: 120, pinFailures: 5, onLock: () => { cleared++; } });
    lock.background();
    now = 119_000; lock.tick();
    expect(lock.locked()).toBe(false);
    now = 121_000; lock.tick();
    expect(lock.locked()).toBe(true);
    expect(cleared).toBe(1);
  });

  test('activity resets the idle timer (taps count, Rosalie lens)', () => {
    let now = 0;
    const lock = U().createLock({ now: () => now, autoLockSeconds: 120, pinFailures: 5, onLock: () => undefined });
    now = 100_000; lock.touch();
    now = 200_000; lock.tick();
    expect(lock.locked()).toBe(false);
  });

  test('a 30 s delay after the 3rd failure; the 5th failure requires an online sign-in; the queue and store are intact', async () => {
    const store = new MemoryStore();
    await store.open([]);
    await store.saveEntry(entry('keep'), { ...newOp('op-keep'), seq: 1, state: 'queued', attempts: 0 },
      { opId: 'op-keep', at: '2026-11-12T08:00:00Z', fromState: 'new', toState: 'queued' });
    let now = 0;
    const lock = U().createLock({ now: () => now, autoLockSeconds: 120, pinFailures: 5, onLock: () => undefined });
    expect(lock.pinFailed().delayUntilMs).toBeUndefined();
    expect(lock.pinFailed().delayUntilMs).toBeUndefined();
    const third = lock.pinFailed();
    expect(third.delayUntilMs).toBeGreaterThanOrEqual(now + 30_000);
    now += 31_000;
    expect(lock.pinFailed().requireOnline).toBe(false);
    now += 31_000;
    expect(lock.pinFailed().requireOnline).toBe(true);
    expect((await store.getOp('op-keep'))?.state).toBe('queued'); // never a wipe (D5)
    expect(await store.get('time_entry', 'keep')).toBeDefined();
  });
});

describe('offline grant (MOB-21, R8-25)', () => {
  const hour = 3600;
  const iat = 1_000_000;

  test('MOB-21-AC1/AC2: 47 h after issue the grant is valid; 49 h after it is expired (48 h period)', () => {
    const { grantState } = U();
    const grant = { iat, exp: iat + 48 * hour };
    expect(grantState(grant, iat + 47 * hour, iat + 47 * hour, 48)).toBe('valid');
    expect(grantState(grant, iat + 49 * hour, iat + 49 * hour, 48)).toBe('expired');
  });

  test('a device clock set backwards cannot extend the grant past issuedAt + period measured on the last server time', () => {
    const grant = { iat, exp: iat + 48 * hour };
    expect(U().grantState(grant, iat + 1 * hour /* device clock rolled back */, iat + 50 * hour /* last server time seen */, 48)).toBe('expired');
  });

  test('MOB-21-AC3: an expiry edited beyond the period, or no grant, counts as expired', () => {
    const { grantState } = U();
    expect(grantState({ iat, exp: iat + 10 * 24 * hour + 48 * hour }, iat + 60 * hour, iat + 60 * hour, 48)).toBe('expired');
    expect(grantState(null, iat, iat, 48)).toBe('expired');
  });
});
