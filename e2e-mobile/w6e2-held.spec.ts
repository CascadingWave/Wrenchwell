// Run 8 EVIDENCE ROUND W6-E2 (QA Engineer, K8-107): held entries and the server quarantine, LIVE on the REAL screens
// (320 px web export, full backend). Every hop after sign-in is a TAP. No page.route: every refusal is the REAL server's.
// The administrator's API (web 4430) is set-up (orders, invitations, role changes, deactivation, the quarantine decision)
// and server truth (GET /api/v1/devices/quarantine). Synthetic people are invited per test and deactivated after.
//   E2-10 MR8-19-AC2  a request with the safety concern flag saved OFFLINE reads "Not sent yet. Phone your supervisor if
//         this is urgent" and, with 2 older notes waiting, is the FIRST thing sent when the network returns.
//   E2-11 MR8-19-AC3  a technician who loses work_orders.create while offline (the role she holds is NARROWED by the
//         administrator) makes a work order -> the REAL 403 -> the server quarantine holds it with reason "forbidden"; the
//         phone shows "Held for administrator review" and never discards it.
//         DISCLOSED HARNESS EDIT (W6-J, K8-86): revoking a role assignment deliberately ends the person's sessions
//         (UserService.RevokeAssignmentAsync -> SessionService.EndAllAsync "role_changed"), so the phone was signed out and
//         no create was ever sent (live: "re-sign-in ended off My day"). Narrowing a ROLE's permissions ends no session
//         (RoleService.SaveAsync), so the person is invited with a per-test copy of the Technician role and that copy loses
//         work_orders.create while she is offline. Was: Storeroom granted + the Technician assignment revoked, then a
//         re-sign-in on the phone. The copy is retired at clean-up (after the assignment is revoked).
//   E2-12 MOB-21-AC4  a technician deactivated while offline after 3 notes -> online, the 3 ops reach the quarantine as
//         user_deactivated, not applied, and the phone reports "3 entries are held for administrator review".
//   E2-13 MR8-18-AC3  a closeout held (the order reassigned away while offline: REAL 403/404 -> quarantine) reads "Held for
//         administrator review"; the administrator REJECTS it "Duplicate of entry from 14:02"; after a sync the phone reads
//         "Rejected: Duplicate of entry from 14:02" with the entry readable, on the held-entry screen reached by a tap.
import { expect, test, type Browser, type Page } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import {
  AdminEmail, TechEmail, invitePersonAsync, items, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync, type Api,
} from './support-w1';
import {
  expectDetailAsync, expectMyDayAsync, heading, myDayOrderAsync, openOrderFromMyDayAsync, retireOrderAsync, tapAsync, tapBackAsync, vis,
} from './support-w2';
import { AssetCode, lookupsAsync } from './support-w4b';
import { addNoteAsync, setUpAsync, tabAsync, techOnMyDayAsync } from './support-w6e1';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

type QItem = { id: string; path: string; status: string; reasonCode: string; userId?: string | null; decisionReason?: string | null };

async function quarantineAsync(api: Api): Promise<QItem[]> {
  const q = await api<unknown>('GET', '/api/v1/devices/quarantine');
  expect(q.status, JSON.stringify(q.body)).toBe(200);
  return items<QItem>(q.body);
}

async function syncNowAsync(page: Page): Promise<void> {
  await tabAsync(page, 'Sync');
  await vis(page.getByText('Sync now', { exact: true })).click();
  await page.waitForTimeout(6_000);
}

async function toOrderAsync(page: Page, number: string): Promise<void> {
  await tabAsync(page, 'My day');
  await expectMyDayAsync(page);
  await openOrderFromMyDayAsync(page, number);
}

function opRows(page: Page) {
  return page.locator('[data-testid^="ww-op-"]:not([data-testid^="ww-op-reason-"])').filter({ visible: true });
}

async function roleIdAsync(api: Api, name: string): Promise<string> {
  const r = items<{ id: string; name: string }>((await api<unknown>('GET', '/api/v1/roles')).body).find(x => x.name === name);
  expect(r, `role ${name}`).toBeTruthy();
  return r!.id;
}

async function deactivateAsync(api: Api, userId: string, reason: string): Promise<number> {
  const u = await api<{ rowVersion: number; status: string }>('GET', `/api/v1/users/${userId}`);
  if (u.body.status !== 'active') return 204;
  return (await api('POST', `/api/v1/users/${userId}/deactivate`, { reason, rowVersion: u.body.rowVersion })).status;
}

/** A synthetic Technician, invited and set up (password + authenticator), signed in on the phone to My day. */
async function freshTechOnPhoneAsync(page: Page, browser: Browser, api: Api, tag: string, roleName = 'Technician'): Promise<{ id: string; email: string; password: string }> {
  const p = await invitePersonAsync(browser, api, roleName, tag, true);
  const id = await userIdAsync(api, p.email);
  await mobileSignInAsync(page, p.email, p.password);
  await expectMyDayAsync(page);
  return { id, email: p.email, password: p.password };
}

test('E2-10 MR8-19-AC2: a safety-concern request saved offline reads the safety wording and is sent first in line', async ({ page, context, browser }) => {
  test.setTimeout(420_000);
  const { admin, techId } = await setUpAsync(browser);
  const order = await myDayOrderAsync(admin.api, [techId], `W6E2 safety ${Date.now()}`);
  const stamp = Date.now();
  const description = `W6E2 safety concern ${stamp} (synthetic)`;
  const posts: string[] = [];
  page.on('request', r => {
    if (r.method() !== 'POST') return;
    const path = new URL(r.url()).pathname;
    if (path.endsWith(`/work-orders/${order.id}/comments`)) posts.push('note');
    else if (/\/api\/v1\/requests$/.test(path) && (r.postData() ?? '').includes(description)) posts.push('safety request');
  });
  let requestId: string | null = null;
  page.on('request', r => {
    if (r.method() === 'POST' && /\/api\/v1\/requests$/.test(new URL(r.url()).pathname) && (r.postData() ?? '').includes(description)) requestId ??= (r.postDataJSON() as { id?: string }).id ?? null;
  });
  try {
    await techOnMyDayAsync(page);
    await syncNowAsync(page);
    await tabAsync(page, 'New'); // warm New online
    await expect(heading(page, /^New\b/)).toBeVisible({ timeout: 20_000 });
    await toOrderAsync(page, order.number);
    await tapAsync(page, 'Notes', 'detail "Notes"');
    await expect(vis(page.getByRole('button', { name: /^Add note/ })).first(), 'scr-mob-notes loaded online').toBeVisible({ timeout: 20_000 });
    await context.setOffline(true);
    await addNoteAsync(page, `W6E2 older 1 ${stamp}`);
    await addNoteAsync(page, `W6E2 older 2 ${stamp}`);
    await tabAsync(page, 'New');
    await expect(heading(page, /^New\b/)).toBeVisible({ timeout: 20_000 });
    const requestMode = vis(page.getByRole('button', { name: 'Request', exact: true }));
    if (await requestMode.isVisible().catch(() => false)) await requestMode.click();
    await vis(page.getByTestId('ww-request-asset')).fill(AssetCode);
    await expect(vis(page.getByText(new RegExp(`${AssetCode}\\b.*Air handling unit 1`))), 'the asset resolves locally').toBeVisible({ timeout: 30_000 });
    await vis(page.getByTestId('ww-request-description')).fill(description);
    await vis(page.getByTestId('ww-request-safety')).click();
    await expect(vis(page.getByTestId('ww-request-safety')), 'the safety flag is on').toContainText('Yes');
    await vis(page.getByRole('button', { name: 'Save', exact: true })).click();
    await expect(vis(page.getByText('Not sent yet. Phone your supervisor if this is urgent', { exact: true })), 'MR8-19-AC2 safety wording').toBeVisible({ timeout: 20_000 });
    await context.setOffline(false);
    await syncNowAsync(page);
    await expect.poll(() => posts.length, { timeout: 120_000, message: 'the three entries are sent' }).toBeGreaterThanOrEqual(3);
    console.log(`[evidence] send order after the network returned: ${JSON.stringify(posts)}`);
    expect(posts[0], 'MR8-19-AC2: the safety request is FIRST in line (the two notes were saved before it)').toBe('safety request');
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    if (requestId !== null) console.log(`[evidence] safety request id ${requestId}`);
    await admin.ctx.close();
  }
});

test('E2-11 MR8-19-AC3: work_orders.create removed while offline - the REAL 403 holds the work order in quarantine as forbidden, the phone says held', async ({ page, context, browser }) => {
  test.setTimeout(600_000);
  const { admin } = await setUpAsync(browser);
  const lk = await lookupsAsync(admin.api);
  const title = `W6E2 no create ${Date.now()} (synthetic)`;
  const answers: number[] = [];
  page.on('response', r => {
    if (r.request().method() === 'POST' && /\/api\/v1\/work-orders$/.test(new URL(r.url()).pathname) && (r.request().postData() ?? '').includes(title)) answers.push(r.status());
  });
  let tech: { id: string; email: string; password: string } | null = null;
  page.setDefaultTimeout(30_000);
  // W6-J (K8-86): a per-test copy of the Technician role - narrowing it later ends no session (a revoke would)
  const techRole = await admin.api<{ permissions: string[] }>('GET', `/api/v1/roles/${await roleIdAsync(admin.api, 'Technician')}`);
  expect(techRole.status, JSON.stringify(techRole.body)).toBe(200);
  expect(techRole.body.permissions, 'the Technician role holds work_orders.create').toContain('work_orders.create');
  const copyName = `W6E2 no create ${Date.now()}`;
  const made = await admin.api<{ id: string }>('POST', '/api/v1/roles',
    { name: copyName, description: 'E2E W6E2 synthetic copy of Technician', sessionTimeoutOverrideMinutes: null, permissions: techRole.body.permissions, rowVersion: null });
  expect(made.status, JSON.stringify(made.body)).toBe(200);
  const copyId = made.body.id;
  try {
    tech = await freshTechOnPhoneAsync(page, browser, admin.api, 'nocreate', copyName);
    await syncNowAsync(page);
    await tabAsync(page, 'New');
    await expect(heading(page, /^New\b/)).toBeVisible({ timeout: 20_000 });
    const woMode = vis(page.getByRole('button', { name: 'Work order', exact: true }));
    await expect(woMode, 'precondition: the Technician holds work_orders.create').toBeVisible({ timeout: 30_000 });
    await woMode.click();
    await context.setOffline(true);
    await vis(page.getByTestId('ww-request-description')).fill(title);
    const type = lk.types.find(x => x.code === 'routine_pm') ?? lk.types[0];
    const priority = lk.priorities.find(p => p.code === 'routine') ?? lk.priorities[0];
    await vis(page.getByRole('button', { name: type.label, exact: true })).click();
    await vis(page.getByRole('button', { name: priority.label, exact: true })).click();
    await vis(page.getByRole('button', { name: lk.locations[0].name, exact: true }).first()).click();
    await vis(page.getByRole('button', { name: 'Save', exact: true })).click();
    await expect(vis(page.getByText(/\bDraft [2-9A-HJ-NP-Z]{4}\b/)), 'saved offline as a draft').toBeVisible({ timeout: 20_000 });
    // meanwhile: the administrator narrows the role she holds -> no work_orders.create (her session is kept)
    const copy = await admin.api<{ rowVersion: number; permissions: string[] }>('GET', `/api/v1/roles/${copyId}`);
    const narrowed = await admin.api('PUT', `/api/v1/roles/${copyId}`, {
      name: copyName, description: 'E2E W6E2 synthetic copy of Technician', sessionTimeoutOverrideMinutes: null,
      permissions: copy.body.permissions.filter(k => k !== 'work_orders.create'), rowVersion: copy.body.rowVersion,
    });
    expect(narrowed.status, JSON.stringify(narrowed.body)).toBe(200);
    await context.setOffline(false);
    await page.waitForTimeout(15_000);
    const signedOut = await vis(page.getByRole('heading', { name: 'Sign in', level: 1 })).isVisible().catch(() => false);
    console.log(`[evidence] after the role was narrowed, back online: ${signedOut ? 'the phone shows Sign in' : 'still signed in'}; screen ${(await page.locator('body').ariaSnapshot()).replace(/\s+/g, ' ').slice(0, 300)}`);
    expect(signedOut, 'precondition: narrowing a role ends no session (only a revoke does, K8-86)').toBe(false);
    await syncNowAsync(page);
    await expect.poll(() => answers, { timeout: 120_000, message: 'precondition: the REAL 403 on the work order create' }).toContain(403);
    await vis(page.getByText('Sync now', { exact: true })).click();
    await page.waitForTimeout(8_000);
    const rows = await opRows(page).allInnerTexts();
    const held = (await quarantineAsync(admin.api)).filter(i => i.userId === tech!.id);
    console.log(`[evidence] answers ${JSON.stringify(answers)}; sync rows ${JSON.stringify(rows)}; quarantine ${JSON.stringify(held)}`);
    expect.soft(rows.some(t => /Held for administrator review/.test(t)), 'MR8-19-AC3: the phone shows "Held for administrator review"').toBe(true);
    expect.soft(held.length, 'MR8-19-AC3: the work order reaches the server quarantine').toBe(1);
    expect(held[0]?.reasonCode, 'MR8-19-AC3: quarantine reason "forbidden"').toBe('forbidden');
  } finally {
    await context.setOffline(false).catch(() => undefined);
    if (tech !== null) {
      await deactivateAsync(admin.api, tech.id, 'E2E W6E2 clean-up').catch(() => undefined);
      const d = await admin.api<{ assignments?: { id: string; roleId?: string }[] }>('GET', `/api/v1/users/${tech.id}`).catch(() => null);
      for (const a of (d?.body.assignments ?? []).filter(x => x.roleId === copyId)) {
        await admin.api('POST', `/api/v1/users/role-assignments/${a.id}/revoke`, { reason: 'E2E W6E2 clean-up' }).catch(() => undefined);
      }
    }
    await admin.api('POST', `/api/v1/roles/${copyId}/retire`, { reason: 'E2E W6E2 clean-up' }).catch(() => undefined);
    await admin.ctx.close();
  }
});

test('E2-12 MOB-21-AC4: a technician deactivated while offline - 3 entries reach the quarantine as user_deactivated, the phone says 3 are held', async ({ page, context, browser }) => {
  test.setTimeout(600_000);
  const { admin } = await setUpAsync(browser);
  let tech: { id: string; email: string } | null = null;
  let orderId: string | null = null;
  page.setDefaultTimeout(30_000);
  const stamp = Date.now();
  try {
    const p = await invitePersonAsync(browser, admin.api, 'Technician', 'deact', true);
    tech = { id: await userIdAsync(admin.api, p.email), email: p.email };
    const order = await myDayOrderAsync(admin.api, [tech.id], `W6E2 deactivated ${stamp}`);
    orderId = order.id;
    await mobileSignInAsync(page, p.email, p.password);
    await expectMyDayAsync(page);
    await syncNowAsync(page);
    await toOrderAsync(page, order.number);
    await tapAsync(page, 'Notes', 'detail "Notes"');
    await expect(vis(page.getByRole('button', { name: /^Add note/ })).first(), 'scr-mob-notes loaded online').toBeVisible({ timeout: 20_000 });
    await context.setOffline(true);
    for (let i = 1; i <= 3; i++) await addNoteAsync(page, `W6E2 deactivated ${i} ${stamp}`);
    expect(await deactivateAsync(admin.api, tech.id, 'E2E W6E2 deactivated while offline'), 'the administrator deactivates her').toBeLessThan(300);
    const answers: string[] = [];
    page.on('response', r => { if (r.request().method() === 'POST') answers.push(`${r.status()} ${new URL(r.url()).pathname}`); });
    await context.setOffline(false);
    await page.waitForTimeout(25_000); // no tap: the engine runs on the network's return (MR8-16-AC1)
    const s1 = (await page.locator('body').ariaSnapshot()).replace(/\s+/g, ' ');
    const onServer = JSON.stringify((await admin.api('GET', `/api/v1/work-orders/${order.id}/comments`)).body).split(`W6E2 deactivated `).length - 1;
    console.log(`[evidence] after deactivation, online 25 s: POSTs ${JSON.stringify(answers)}; notes on the server ${onServer}; quarantine ${JSON.stringify((await quarantineAsync(admin.api)).filter(i => i.userId === tech!.id))}; screen ${s1.slice(0, 500)}`);
    const sync = vis(page.getByText('Sync now', { exact: true }));
    if (!(await sync.isVisible().catch(() => false))) await tabAsync(page, 'Sync').catch(() => undefined);
    await sync.click({ timeout: 10_000 }).catch(() => undefined);
    await page.waitForTimeout(8_000);
    await expect.poll(async () => (await quarantineAsync(admin.api)).filter(i => i.userId === tech!.id).length,
      { timeout: 120_000, intervals: [5_000], message: 'MOB-21-AC4: the 3 ops reach the quarantine intake' }).toBe(3);
    const held = (await quarantineAsync(admin.api)).filter(i => i.userId === tech!.id);
    const screen = (await page.locator('body').ariaSnapshot()).replace(/\s+/g, ' ');
    console.log(`[evidence] quarantine ${JSON.stringify(held)}; phone: ${screen.slice(0, 800)}`);
    expect(held.every(i => i.reasonCode === 'user_deactivated'), 'reason user_deactivated').toBe(true);
    expect(JSON.stringify((await admin.api('GET', `/api/v1/work-orders/${order.id}/comments`)).body)).not.toContain(`W6E2 deactivated 1 ${stamp}`);
    expect(screen, 'MOB-21-AC4: "3 entries are held for administrator review"').toContain('3 entries are held for administrator review');
  } finally {
    await context.setOffline(false).catch(() => undefined);
    if (orderId !== null) await retireOrderAsync(admin.api, orderId);
    if (tech !== null) await deactivateAsync(admin.api, tech.id, 'E2E W6E2 clean-up').catch(() => undefined);
    await admin.ctx.close();
  }
});

test('E2-13 MR8-18-AC3: a held closeout reads "Held for administrator review", then the administrator\'s rejection reaches the phone with the entry readable', async ({ page, context, browser }) => {
  test.setTimeout(480_000);
  const { admin, techId } = await setUpAsync(browser);
  const adminId = await userIdAsync(admin.api, AdminEmail);
  const order = await myDayOrderAsync(admin.api, [techId], `W6E2 held ${Date.now()}`);
  const reason = 'Duplicate of entry from 14:02';
  try {
    await techOnMyDayAsync(page);
    await syncNowAsync(page);
    await toOrderAsync(page, order.number);
    await tapAsync(page, 'Close out', 'scr-mob-wo-detail "Close out"');
    await expect(vis(page.getByText('Use usual result')), 'scr-mob-closeout loaded online').toBeVisible({ timeout: 20_000 });
    await context.setOffline(true);
    await vis(page.getByText('Use usual result')).click();
    await vis(page.getByText('Send', { exact: true })).click();
    await expect(vis(page.getByText(/Saved on this device/)).first()).toBeVisible({ timeout: 20_000 });
    const view = await admin.api<{ assignees?: { assignmentId: string; userId: string | null }[] }>('GET', `/api/v1/work-orders/${order.id}`);
    const mine = (view.body.assignees ?? []).find(a => a.userId === techId)!;
    const moved = await admin.api('POST', `/api/v1/work-orders/${order.id}/assignments/${mine.assignmentId}/reassign`,
      { userId: adminId, teamId: null, acknowledgeWarnings: true, reason: 'E2E W6E2 authority lost while offline' });
    expect(moved.status, JSON.stringify(moved.body)).toBe(200);
    await context.setOffline(false);
    await syncNowAsync(page);
    await expect.poll(async () => (await quarantineAsync(admin.api)).filter(i => i.path.includes(order.id)).length,
      { timeout: 90_000, message: 'precondition: the closeout reaches the server quarantine' }).toBe(1);
    const [item] = (await quarantineAsync(admin.api)).filter(i => i.path.includes(order.id));
    await vis(page.getByText('Sync now', { exact: true })).click();
    await page.waitForTimeout(6_000);
    const heldRows = await opRows(page).allInnerTexts();
    console.log(`[evidence] quarantine item ${JSON.stringify(item)}; held rows ${JSON.stringify(heldRows)}`);
    expect.soft(heldRows.some(t => /Held for administrator review/.test(t)), 'MR8-18-AC3: first "Held for administrator review"').toBe(true);
    const rejected = await admin.api('POST', `/api/v1/devices/quarantine/${item.id}/reject`, { reason });
    expect(rejected.status, JSON.stringify(rejected.body)).toBe(200);
    await expect.poll(async () => {
      await vis(page.getByText('Sync now', { exact: true })).click({ timeout: 5_000 }).catch(() => undefined);
      await page.waitForTimeout(4_000);
      return (await page.locator('body').ariaSnapshot()).includes(`Rejected: ${reason}`);
    }, { timeout: 90_000, intervals: [5_000], message: `MR8-18-AC3: the phone reads "Rejected: ${reason}" after a sync` }).toBe(true);
    // the held-entry screen is mounted and reached by a tap; the entry stays readable
    await opRows(page).filter({ hasText: /Rejected|Held/ }).first().click();
    await expect(vis(page.getByText(`Rejected: ${reason}`)), 'the held-entry screen shows the decision').toBeVisible({ timeout: 20_000 });
    await expect(vis(page.getByText(new RegExp(order.number))).first(), 'the original entry stays readable').toBeVisible();
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await admin.ctx.close();
  }
});
