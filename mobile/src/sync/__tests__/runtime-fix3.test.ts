// Run 8 R2 review fix round 3 (QA Engineer, tests-first, RED): verify_48f3a92.md findings 4 and 9, and
// verify_74739ad.md finding 6 (runtime half). Contracts (names FIXED by the Developer):
//   #4: runtime.buildAsync calls queue.recover() then engine.start() - with the world built and the client send
//       mocked, an enqueued op is sent within ONE 5 s fake-timer tick WITHOUT calling syncNow; the session's
//       onSignedOut stops the engine.
//   #9: the runtime pull persists the changes cursor per collection in store collection 'sync_cursor'
//       (id = the collection name), sends &cursor= on the next pass, loops while a page is FULL (500 items), and
//       does NOT advance the stored cursor when applyChanges throws.
//   #6: buildAsync handles a busy open - one retry, then throws StoreBusyError (exported from src/sync/runtime.ts).
import { MemoryStore } from '../../store/memory';
import { entry, newOp } from '../../testing/r2Contract';
import type { IntegrityResult, LocalMigration, LocalStore } from '../../store/types';

const mockGet = jest.fn();
const mockSend = jest.fn();
const mockPost = jest.fn();
const mockSignedOutCbs: Array<() => unknown> = [];
jest.mock('../../auth/session', () => ({
  __esModule: true,
  client: () => ({
    get: (...a: unknown[]) => mockGet(...a),
    send: (...a: unknown[]) => mockSend(...a),
    post: (...a: unknown[]) => mockPost(...a),
  }),
  refreshAsync: jest.fn(async () => 'renewed-token'),
  onSignedIn: jest.fn(),
  onSignedOut: (cb: () => unknown) => { mockSignedOutCbs.push(cb); },
}));

const mockCreateStore = jest.fn<Promise<LocalStore>, []>();
jest.mock('../../store/factory', () => ({
  __esModule: true,
  createStoreAsync: () => mockCreateStore(),
}));

type RuntimeModule = typeof import('../runtime') & { StoreBusyError?: new () => Error };

function runtime(): RuntimeModule {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  return require('../runtime') as RuntimeModule;
}

/** A cursor-aware fake changes feed: &cursor= decides the page, URLs are recorded. */
function wireServer(pageFor: (cursor: string | null, url: string) => { items: { id: string; rowVersion: number }[]; cursor: string }): string[] {
  const changesUrls: string[] = [];
  mockGet.mockImplementation(async (url: string) => {
    if (url.includes('/sync/manifest')) return { kind: 'ok', status: 200, body: { workOrders: [] }, replayed: false };
    if (url.includes('/sync/changes')) {
      changesUrls.push(url);
      const m = /[?&]cursor=([^&]+)/.exec(url);
      return { kind: 'ok', status: 200, body: pageFor(m ? decodeURIComponent(m[1]) : null, url), replayed: false };
    }

    return { kind: 'ok', status: 200, body: {}, replayed: false };
  });
  mockPost.mockResolvedValue({ kind: 'ok', status: 200, body: { items: [] }, replayed: false });
  mockSend.mockResolvedValue({ kind: 'ok', status: 201, body: {}, replayed: false });
  return changesUrls;
}

let store: MemoryStore;

beforeEach(() => {
  jest.resetModules();
  jest.useFakeTimers({ now: Date.parse('2026-11-12T08:00:00Z') });
  mockGet.mockReset();
  mockSend.mockReset();
  mockPost.mockReset();
  mockSignedOutCbs.length = 0;
  store = new MemoryStore();
  mockCreateStore.mockReset().mockResolvedValue(store);
});

afterEach(async () => {
  for (const cb of mockSignedOutCbs) await cb(); // stop any started engine so no interval leaks
  jest.useRealTimers();
});

async function settleAsync(): Promise<void> {
  await jest.advanceTimersByTimeAsync(1);
  await jest.advanceTimersByTimeAsync(1);
}

const fullPage = Array.from({ length: 500 }, (_, i) => ({ id: `wo-full-${i}`, rowVersion: 1 }));

describe('F48-9: the pull is cursor-driven and resumable', () => {
  test('the cursor is persisted in sync_cursor and the NEXT pass sends &cursor=', async () => {
    const urls = wireServer(cursor => cursor === null
      ? { items: [{ id: 'wo-1', rowVersion: 1 }], cursor: 'cur-1' }
      : { items: [], cursor: 'cur-2' });
    const world = await runtime().syncWorldAsync();
    await settleAsync();
    await world.engine.syncNow();
    await world.engine.syncNow();

    // RED today: pullAsync fetches the constant URL and ignores the answered cursor entirely
    expect(await store.get('sync_cursor', 'work_order')).toBeDefined();
    expect(urls.some(u => u.includes('cursor=cur-1'))).toBe(true);
  });

  test('ONE pass keeps pulling while a page is full (500 items): both pages land in the store', async () => {
    wireServer(cursor => cursor === null
      ? { items: fullPage, cursor: 'c1' }
      : cursor === 'c1'
        ? { items: [{ id: 'wo-short', rowVersion: 1 }], cursor: 'c2' }
        : { items: [], cursor: 'c3' });
    await runtime().syncWorldAsync();
    await settleAsync(); // the start pass alone (F48-4) must drain the full page AND the short page behind it
    await settleAsync();

    // RED today: only page 1 ever arrives; with >500 scoped orders the rest never reach the device
    expect(await store.get('work_order', 'wo-full-499')).toBeDefined();
    expect(await store.get('work_order', 'wo-short')).toBeDefined();
  });

  test('a failed applyChanges does NOT advance the stored cursor', async () => {
    let failing = false;
    // Developer amendment (R5a, disclosed): since A3 the runtime pulls FOUR collections, so the failing page is served to the
    // work_order collection only and only a work_order request counts as re-asking it - the other collections may legitimately
    // apply a page and advance their OWN cursors. The guarantee under test is unchanged.
    const urls = wireServer((cursor, url) => failing && url.includes('collection=work_order')
      ? { items: [{ id: 'wo-bad', rowVersion: 1 }], cursor: 'c-bad' }
      : cursor === null ? { items: [], cursor: 'c-ok' } : { items: [], cursor: 'c-ok' });
    const world = await runtime().syncWorldAsync();
    await settleAsync();
    await world.engine.syncNow();
    expect(await store.get('sync_cursor', 'work_order')).toBeDefined(); // RED today with the rest of #9

    failing = true;
    store.failNextWrite = 1; // the put inside applyChanges throws; the pull must not advance past the lost page
    await world.engine.syncNow().catch(() => undefined);
    await settleAsync();
    const record = await store.get('sync_cursor', 'work_order');
    expect(JSON.stringify(record?.value ?? '')).not.toContain('c-bad');

    failing = false;
    await world.engine.syncNow();
    expect(urls.some(u => u.includes('collection=work_order') && u.includes('cursor=c-bad'))).toBe(false); // the lost page is re-asked, never skipped
  });
});

describe('F48-4: the wired runtime starts the engine and stops it at sign-out', () => {
  test('an enqueued op is sent within one 5 s tick WITHOUT syncNow', async () => {
    wireServer(() => ({ items: [], cursor: 'c0' }));
    const world = await runtime().syncWorldAsync();
    await settleAsync();

    await world.queue.enqueue(entry('e1'), newOp('op-live', 'wo-live'));
    await jest.advanceTimersByTimeAsync(5_100);
    // RED today: engine.start() is never called, so a queued entry waits for a manual Send tap (R8-21 fails)
    const sentPaths = mockSend.mock.calls.map(c => String(c[1]));
    expect(sentPaths.some(p => p.includes('/work-orders/wo-live/time'))).toBe(true);
  });

  test("the session's onSignedOut stops the engine: nothing is sent after sign-out", async () => {
    wireServer(() => ({ items: [], cursor: 'c0' }));
    const world = await runtime().syncWorldAsync();
    await settleAsync();
    expect(mockSignedOutCbs.length).toBeGreaterThan(0); // RED today: the runtime never subscribes

    for (const cb of mockSignedOutCbs) await cb();
    mockSend.mockClear();
    await world.queue.enqueue(entry('e2'), newOp('op-after', 'wo-after'));
    await jest.advanceTimersByTimeAsync(20_000);
    expect(mockSend).not.toHaveBeenCalled(); // the queue is KEPT (D32); only the loop stops
  });
});

describe('F74-6: a busy open is retried once, then surfaces as StoreBusyError', () => {
  class BusyStore extends MemoryStore {
    constructor(private busyOpens: number) { super(); }
    opens = 0;
    override async open(migrations: LocalMigration[]): Promise<IntegrityResult> {
      this.opens++;
      if (this.opens <= this.busyOpens) return { damaged: false, busy: true };
      return super.open(migrations);
    }
  }

  test('busy once: buildAsync retries and the world comes up', async () => {
    wireServer(() => ({ items: [], cursor: 'c0' }));
    const busy = new BusyStore(1);
    mockCreateStore.mockResolvedValue(busy);
    const p = runtime().syncWorldAsync();
    p.catch(() => undefined);
    await jest.advanceTimersByTimeAsync(10_000);
    const world = await p;
    expect(world.store).toBe(busy);
    expect(busy.opens).toBe(2);
  });

  test('busy twice: buildAsync throws the exported StoreBusyError', async () => {
    wireServer(() => ({ items: [], cursor: 'c0' }));
    const busy = new BusyStore(99);
    mockCreateStore.mockResolvedValue(busy);
    const rt = runtime();
    // RED today: open() answers busy, buildAsync ignores the flag and runs over an unopened store
    expect(rt.StoreBusyError).toBeDefined();
    const p = rt.syncWorldAsync();
    p.catch(() => undefined);
    await jest.advanceTimersByTimeAsync(10_000);
    await expect(p).rejects.toBeInstanceOf(rt.StoreBusyError ?? Error);
    expect(busy.opens).toBe(2); // ONE retry, then the error - never an unbounded loop
  });
});
