// Run 8 EVIDENCE ROUND W6-E1 (QA Engineer, K8-107): the app lock (MOB-19), LIVE on the REAL screens of the web target.
//   E1-04 MOB-19-AC1: first run - 111111 and 123456 are refused with the reason, 482915 is accepted; the PIN itself is in no
//         browser storage (localStorage, sessionStorage, IndexedDB). The verifier lives in the web keystore (memory only),
//         which a page cannot read - "only the verifier" is asserted as "never the PIN", disclosed.
//   E1-05 MOB-19-AC2 + AC3: a note is queued (its send held back by the harness: the comments POST gets no answer), the app
//         is left idle 125 s (auto-lock 120 s) -> the lock screen shows and nothing of the job is visible; five wrong PINs
//         (the 30 s delay from the 3rd is waited out, as a person would) -> "Sign in online"; the online sign-in follows and
//         the queued note is still on the device, then reaches the server once. App-switcher image: DEVICE-OWED.
// QA EDIT (Run 8 Gate 4, K8-114 (1) "Sync now sends now"): E1-05's last step is now ONE explicit "Sync now" tap after the
// online sign-in (the tap must succeed - it is not swallowed), then the server is read for up to 90 s for the note, once.
// Under K8-114 (1) Sync now skips the network backoff (honouring Retry-After only), so the held-back note goes on that tap and
// the SQ-5 jittered backoff of the earlier tries (K8-114 E1-05 root cause) no longer decides the outcome.
// Was: the 90 s poll re-tapped Sync now every 5 s with a swallowed click, which under the old rule waited out the backoff.
import { expect, test, type Page } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, freshCodeAsync, submitMobileSignInAsync } from './support-w1';
import { expectMyDayAsync, myDayOrderAsync, openOrderFromMyDayAsync, retireOrderAsync, tapAsync, tapBackAsync, tapTabAsync, vis } from './support-w2';
import { addNoteAsync, setUpAsync, tabAsync } from './support-w6e1';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

const GoodPin = '482915';

async function mfaAsync(page: Page): Promise<void> {
  const mfa = vis(page.getByTestId('ww-mfa-code'));
  await expect(mfa, 'the MFA step').toBeVisible({ timeout: 20_000 });
  await mfa.fill(await freshCodeAsync(page, TechEmail));
  await vis(page.getByTestId('ww-mfa-submit')).click();
}

async function setPinAsync(page: Page, pin: string): Promise<void> {
  const field = vis(page.getByTestId('ww-pin-setup-pin'));
  await field.fill(pin);
  await vis(page.getByTestId('ww-pin-setup-save')).click();
}

async function storageHoldsAsync(page: Page, needle: string): Promise<string[]> {
  return page.evaluate(async n => {
    const hits: string[] = [];
    for (const [name, st] of [['localStorage', localStorage], ['sessionStorage', sessionStorage]] as const) {
      for (let i = 0; i < st.length; i++) { const k = st.key(i)!; if (k.includes(n) || (st.getItem(k) ?? '').includes(n)) hits.push(`${name}:${k}`); }
    }
    for (const d of await indexedDB.databases()) {
      if (!d.name) continue;
      const db = await new Promise<IDBDatabase | null>(res => { const r = indexedDB.open(d.name!); r.onsuccess = () => res(r.result); r.onerror = () => res(null); });
      if (db === null) continue;
      for (const s of [...db.objectStoreNames]) {
        const all = await new Promise<unknown[]>(res => { const r = db.transaction(s, 'readonly').objectStore(s).getAll(); r.onsuccess = () => res(r.result); r.onerror = () => res([]); });
        if (JSON.stringify(all).includes(n)) hits.push(`indexedDB:${d.name}/${s}`);
      }
      db.close();
    }
    return hits;
  }, needle);
}

test('E1-04 MOB-19-AC1: 111111 and 123456 refused with the reason, 482915 accepted, the PIN in no storage', async ({ page, browser }) => {
  test.setTimeout(240_000);
  const { admin } = await setUpAsync(browser);
  try {
    await submitMobileSignInAsync(page, TechEmail);
    await mfaAsync(page);
    await expect(vis(page.getByTestId('ww-pin-setup-pin')), 'first run: the PIN set-up (a fresh install)').toBeVisible({ timeout: 20_000 });
    await setPinAsync(page, '111111');
    await expect(vis(page.getByText('That PIN is too easy to guess. Pick another.')), '111111 refused with the reason').toBeVisible({ timeout: 10_000 });
    await expect(page).toHaveURL(/\/pin-setup/);
    await setPinAsync(page, '123456');
    await expect(vis(page.getByText(/too easy to guess|A run of digits/)), '123456 refused with the reason').toBeVisible({ timeout: 10_000 });
    await expect(page).toHaveURL(/\/pin-setup/);
    await setPinAsync(page, GoodPin);
    await expectMyDayAsync(page);
    expect(await storageHoldsAsync(page, GoodPin), 'the PIN is stored nowhere a page can read').toEqual([]);
  } finally {
    await admin.ctx.close();
  }
});

test('E1-05 MOB-19-AC2/AC3: idle 125 s locks; five wrong PINs ask for an online sign-in; the queued note survives and sends once', async ({ page, browser }) => {
  test.setTimeout(600_000);
  const { admin, techId } = await setUpAsync(browser);
  const order = await myDayOrderAsync(admin.api, [techId], `W6E1 lock ${Date.now()}`);
  const text = `W6E1 note kept across the lock ${Date.now()}`;
  const notes = `**/api/v1/work-orders/${order.id}/comments`;
  let posts = 0;
  try {
    await submitMobileSignInAsync(page, TechEmail);
    await mfaAsync(page);
    await setPinAsync(page, GoodPin);
    await expectMyDayAsync(page);
    await openOrderFromMyDayAsync(page, order.number);
    // the harness holds the note's send back (no answer from the server), so it stays queued across the lock
    await page.route(notes, async r => { if (r.request().method() === 'POST') { posts += 1; await r.abort('internetdisconnected'); } else await r.continue(); });
    await tapAsync(page, 'Notes', 'scr-mob-wo-detail "Notes"');
    await addNoteAsync(page, text);
    await tapBackAsync(page);
    await expect(vis(page.getByText(new RegExp(`^${order.number} - `))), 'the order on screen before the lock').toBeVisible({ timeout: 10_000 });

    // AC2: idle (no touch) for 125 s -> locked
    await page.waitForTimeout(125_000);
    await expect(page, 'idle 125 s: the lock screen').toHaveURL(/\/unlock/, { timeout: 15_000 });
    await expect(vis(page.getByText('Wrenchwell is locked', { exact: true }))).toBeVisible();
    await expect(page.getByText(order.title).filter({ visible: true }), 'nothing of the job is visible while locked').toHaveCount(0);
    await expect(page.getByText(order.number).filter({ visible: true }), 'the order number is not visible while locked').toHaveCount(0);

    // AC3: five wrong PINs (the 30 s delay from the 3rd is waited out)
    const pinField = vis(page.getByTestId('ww-unlock-pin'));
    for (let i = 1; i <= 5; i++) {
      if (i >= 4) await page.waitForTimeout(31_000);
      await pinField.fill('739104');
      await vis(page.getByRole('button', { name: 'Unlock', exact: true })).click();
      await page.waitForTimeout(1_500);
    }
    await expect(vis(page.getByText('Too many tries. Sign in online to continue. Nothing on this device was removed.')),
      'the fifth failure asks for an online sign-in').toBeVisible({ timeout: 10_000 });
    await tapAsync(page, 'Sign in online', 'the unlock screen offers "Sign in online"');
    await submitMobileSignInAsync(page, TechEmail);
    await mfaAsync(page);
    const unlock = vis(page.getByTestId('ww-unlock-pin'));
    const setup = vis(page.getByTestId('ww-pin-setup-pin'));
    await expect(unlock.or(setup).or(vis(page.getByRole('heading', { name: /^My day\b/ })))).toBeVisible({ timeout: 20_000 });
    if (await unlock.isVisible()) {
      await unlock.fill(GoodPin);
      await vis(page.getByRole('button', { name: 'Unlock', exact: true })).click();
    } else if (await setup.isVisible()) {
      await setPinAsync(page, GoodPin);
    }
    await expectMyDayAsync(page);

    // the queue and the store are intact: the note is still waiting on the device
    await tabAsync(page, 'Sync');
    await expect(vis(page.getByText(/^note - /)), 'the queued note is still listed after the online sign-in').toBeVisible({ timeout: 20_000 });
    expect(posts, 'the note was tried and held back by the harness').toBeGreaterThan(0);
    await page.unroute(notes);
    // K8-114 (1): Sync now sends now - one tap, then the note is on the server within 90 s, exactly once
    // Was: expect.poll(... click Sync now each 5 s (.catch swallowed) ...) - the tap honoured the backoff then
    await vis(page.getByText('Sync now', { exact: true })).click({ timeout: 10_000 });
    await expect.poll(async () =>
      JSON.stringify((await admin.api('GET', `/api/v1/work-orders/${order.id}/comments`)).body).split(text).length - 1,
    { timeout: 90_000, intervals: [5_000], message: 'K8-114 (1): after one Sync now tap the note reaches the server within 90 s, exactly once' }).toBe(1);
  } finally {
    await page.unroute(notes).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
