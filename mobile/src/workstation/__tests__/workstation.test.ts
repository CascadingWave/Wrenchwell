// Run 8 R4b MOB-22 / PLT-53-R8 / R8-42 / R8-43 / K8-47 (QA Engineer, tests first, RED): workstation mode (r4Contract
// Q8). Each user gets their OWN store partition (B never sees A's queue or cache, AC1), at most 20 profiles per
// device, a profile holding unsynced entries cannot be removed (AC4, exact text), the idle sign-out uses the
// administrator's minutes passed in (no number of the device's own, R8-43), and one user's PIN never verifies another
// user (every signature is that user's own, MOB-18). The badge parser reads the REAL badge format (BadgeService.cs:
// "WWB:" + 20 Crockford characters) - not the mockup's "B-20417" sample (SA-4).
import { MemoryStore } from '../../store/memory';
import { createQueue } from '../../queue';
import { entry, newOp, type SendResult } from '../../testing/r2Contract';
import { load, memoryKeyValue, type BadgeModule, type WorkstationModule } from '../../testing/r4Contract';
import type { LocalStore } from '../../store/types';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

const ws = () => load<WorkstationModule>('../index', 'MOB-22');
const badge = () => load<BadgeModule>('../badge', 'PLT-53-R8');

const A = { userId: '0193a1b2-0000-7000-8000-00000000000a', displayName: 'Tess Technician' };
const B = { userId: '0193a1b2-0000-7000-8000-00000000000b', displayName: 'Rex Operator' };

let clock: number;
let partitions: Map<string, MemoryStore>;
// K8-63(4): openStore receives the USER ID (the running app passes it to createStoreAsync({userId}) - store suite
// partition-r4.test.ts pins that factory); the workstation never hands one user's store to another
const openStore = jest.fn(async (userId: string): Promise<LocalStore> => {
  const partition = userId;
  let s = partitions.get(partition);
  if (s === undefined) {
    s = new MemoryStore();
    await s.open([]);
    partitions.set(partition, s);
  }
  return s;
});

beforeEach(() => {
  clock = Date.parse('2026-11-12T08:00:00.000Z');
  partitions = new Map();
  openStore.mockClear();
});

const offline = async (): Promise<SendResult> => ({ kind: 'network', error: 'offline' });

function workstation(o: { idleMinutes?: number; onIdle?: () => void } = {}) {
  return ws().createWorkstation({ openStore, storage: memoryKeyValue(), idleMinutes: o.idleMinutes ?? 5, now: () => clock, onIdle: o.onIdle });
}

async function queueThreeAsync(store: LocalStore) {
  const q = createQueue({ store, send: offline });
  for (const id of ['a1', 'a2', 'a3']) await q.enqueue(entry(`e-${id}`, { note: `A private ${id}` }), newOp(`op-${id}`, `wo-${id}`));
  await store.put({ collection: 'work_order', id: 'wo-a', value: { title: 'A cached job' }, updatedAt: '2026-11-12T07:00:00.000Z' });
}

describe('MOB-22-AC1: per-user partitions', () => {
  test("B signs in after A queued 3: B's store holds none of A's ops or cache; A's 3 stay queued under A", async () => {
    const w = workstation();
    const a = await w.signIn(A);
    expect(a.ok).toBe(true);
    if (!a.ok) return;
    await queueThreeAsync(a.store);

    const b = await w.signIn(B);
    expect(b.ok).toBe(true);
    if (!b.ok) return;

    expect(b.store).not.toBe(a.store);
    expect(await b.store.opsByState('queued', 'in_flight', 'blocked_auth', 'needs_attention')).toHaveLength(0);
    expect(await b.store.list('work_order')).toHaveLength(0);
    expect(await b.store.list('time_entry')).toHaveLength(0);
    expect(w.current()?.userId).toBe(B.userId);

    const opened = openStore.mock.calls.map(c => c[0]);
    expect(opened).toContain(A.userId);
    expect(opened).toContain(B.userId);

    const again = await w.signIn(A);
    expect(again.ok && (await again.store.opsByState('queued')).length).toBe(3);
  });

  test("each sign-in opens THAT user's store by their own id - never another user's", async () => {
    const w = workstation();
    await w.signIn(A);
    expect(openStore).toHaveBeenLastCalledWith(A.userId);
    await w.signIn(B);
    expect(openStore).toHaveBeenLastCalledWith(B.userId);
    expect(openStore.mock.calls.filter(c => c[0] === A.userId).length).toBeGreaterThanOrEqual(1);
  });
});

describe('R8-42: at most 20 profiles per device', () => {
  test('MaxProfiles is 20; the 21st distinct user is refused, an existing profile still signs in', async () => {
    expect(ws().MaxProfiles).toBe(20);
    const w = workstation();
    for (let i = 0; i < 20; i++) {
      const r = await w.signIn({ userId: `user-${i}`, displayName: `User ${i}` });
      expect(r.ok).toBe(true);
    }

    const extra = await w.signIn({ userId: 'user-20', displayName: 'User 20' });
    expect(extra.ok).toBe(false);
    if (!extra.ok) expect(extra.message.length).toBeGreaterThan(0);
    expect((await w.profiles()).length).toBe(20);

    expect((await w.signIn({ userId: 'user-3', displayName: 'User 3' })).ok).toBe(true);
  });
});

describe('MOB-22-AC4: a profile with unsynced entries cannot be removed', () => {
  test('2 waiting -> refused with exactly "2 entries are waiting"; the profile and its queue stay', async () => {
    const w = workstation();
    const a = await w.signIn(A);
    if (!a.ok) throw new Error('sign-in failed');
    const q = createQueue({ store: a.store, send: offline });
    await q.enqueue(entry('e1'), newOp('op-1', 'wo-1'));
    await q.enqueue(entry('e2'), newOp('op-2', 'wo-2'));
    await w.signIn(B);

    const out = await w.removeProfile(A.userId);

    expect(out).toEqual({ ok: false, message: '2 entries are waiting' });
    expect((await w.profiles()).map(p => p.userId)).toContain(A.userId);
    expect((await q.all()).filter(op => op.state === 'queued')).toHaveLength(2);
  });

  test('1 waiting reads "1 entry is waiting"; an empty profile is removed', async () => {
    const w = workstation();
    const a = await w.signIn(A);
    if (!a.ok) throw new Error('sign-in failed');
    await createQueue({ store: a.store, send: offline }).enqueue(entry('e1'), newOp('op-1', 'wo-1'));
    await w.signIn(B);
    expect(await w.removeProfile(A.userId)).toEqual({ ok: false, message: '1 entry is waiting' });

    await w.signIn(A); // B (no entries) is not the signed-in user while removed
    expect(await w.removeProfile(B.userId).then(r => r.ok)).toBe(true);
    expect((await w.profiles()).map(p => p.userId)).not.toContain(B.userId);
  });

  test("profiles() shows each user's own unsynced count", async () => {
    const w = workstation();
    const a = await w.signIn(A);
    if (!a.ok) throw new Error('sign-in failed');
    await queueThreeAsync(a.store);
    await w.signIn(B);
    const rows = await w.profiles();
    expect(rows.find(p => p.userId === A.userId)?.unsynced).toBe(3);
    expect(rows.find(p => p.userId === B.userId)?.unsynced).toBe(0);
  });
});

describe('MOB-22-AC2 / K8-47: idle sign-out after the administrator-set minutes', () => {
  test('idleMinutes 5: still signed in at 4:59, signed out with onIdle at 5:00; a touch resets the timer', async () => {
    const onIdle = jest.fn();
    const w = workstation({ idleMinutes: 5, onIdle });
    await w.signIn(A);

    clock += 4 * 60_000;
    w.touch();
    clock += 4 * 60_000 + 59_000;
    w.tick();
    expect(w.current()?.userId).toBe(A.userId);
    expect(onIdle).not.toHaveBeenCalled();

    clock += 1_000;
    w.tick();
    expect(w.current()).toBeNull();
    expect(onIdle).toHaveBeenCalledTimes(1);
  });

  test('the minutes are the caller\'s (R8-43): idleMinutes 3 signs out at 3:00', async () => {
    const w = workstation({ idleMinutes: 3 });
    await w.signIn(A);
    clock += 3 * 60_000;
    w.tick();
    expect(w.current()).toBeNull();
  });

  test('idle sign-out keeps the signed-out user\'s queue in their partition (nothing lost)', async () => {
    const w = workstation({ idleMinutes: 5 });
    const a = await w.signIn(A);
    if (!a.ok) throw new Error('sign-in failed');
    await queueThreeAsync(a.store);
    clock += 5 * 60_000;
    w.tick();
    expect((await a.store.opsByState('queued')).length).toBe(3);
  });
});

describe('MOB-18 on a shared device: every signature is the signed-in user\'s OWN PIN', () => {
  test("A's PIN never verifies for B and B's never for A", async () => {
    const w = workstation();
    await w.setPinAsync(A.userId, '482915');
    await w.setPinAsync(B.userId, '730264');

    expect(await w.verifyPinAsync(A.userId, '482915')).toBe(true);
    expect(await w.verifyPinAsync(B.userId, '730264')).toBe(true);
    expect(await w.verifyPinAsync(B.userId, '482915')).toBe(false);
    expect(await w.verifyPinAsync(A.userId, '730264')).toBe(false);
  });

  test('a user with no PIN set never verifies', async () => {
    expect(await workstation().verifyPinAsync('nobody', '482915')).toBe(false);
  });
});

describe('PLT-53-R8: the badge code (BadgeService.cs BadgeCodes)', () => {
  const Code = '7K3QH9M2XR4TV8N6PB5W';

  test('the QR payload "WWB:<20 characters>" reads as the canonical code', () => {
    expect(badge().parseBadge(`WWB:${Code}`)).toBe(Code);
  });

  test('the printed grouped form, lower case and spaces read the same; O, I and L are 0, 1 and 1', () => {
    expect(badge().parseBadge('7k3qh-9m2xr-4tv8n-6pb5w')).toBe(Code);
    expect(badge().parseBadge(' 7K3QH 9M2XR 4TV8N 6PB5W ')).toBe(Code);
    expect(badge().parseBadge('OOOOO-IIIII-LLLLL-00000')).toBe('00000111111111100000');
  });

  test('not a badge: the mockup sample, an asset label, a URL, a short or long code, an empty string', () => {
    const b = badge();
    for (const raw of ['B-20417', 'AST-000142', 'https://wrenchwell.example.test/a/AST-000142', 'WWB:7K3QH', `${Code}X`, '', 'WWB:UUUUUUUUUUUUUUUUUUUU']) {
      expect(b.parseBadge(raw)).toBeNull();
    }
  });
});
