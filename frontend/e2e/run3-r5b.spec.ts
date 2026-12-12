import { expect, test } from '@playwright/test';
import { signIn } from './support';
import { fitsWidth } from './support-r2b';
import { staffRequest } from './support-r3a';
import { ADMIN, TECH, as, main, tapTargets, userId, view } from './support-r4b';
import { order, startViaApi } from './support-r5a';
import { PLANNER, composer, inbox, item, mention, openThread, postViaApi, rqComments, woComments } from './support-r5b';

// Run 3 round R5b on the live stack, seeded organization acme: comments and mentions on work orders and requests (WOM-57, WOM-58,
// WOM-59, WOM-60, WOM-64 sentence, E4-COMMENTS; PEN-31 AC3 is integration-only: no seeded Operator).
//   1. chained happy path (RV watch-run): Avery Admin sets up an Approved order on CWP-01 assigned to Toni Tech. Pat Planner opens the
//      order detail, writes an internal comment with an @mention of Avery picked from the typeahead and posts it. Avery's inbox has a
//      notice about the order that does not carry the comment text. Toni opens the order on the execute screen (/work/:id) and replies
//      in the thread. Avery hides Pat's comment with a reason; the thread shows "Comment hidden" with the reason and the text is gone
//      for Pat. Toni files his own request; Avery adds an internal note (API) and posts a requester-visible comment through the thread
//      with the confirm; Toni opens his request and sees the visible comment and never the internal one. Every step is checked
//      out-of-band through the API.
//   @phone (320 x 640): Toni's execute screen thread posts a comment with no sideways scroll and 44 px targets.
// Negative (second category, excluded from the RV watch-run): an empty comment shows "Write a comment." and stores nothing; the
// mention picker never offers a person of another organization (birch's Sam Supervisor).
// Selectors and markup assumptions: support-r5b.ts header.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);

// ================================================================================================ 1. chained happy path

test('WOM-57/58/59/60 chain: planner mentions on an order -> mentioned sees a notice without the text -> technician replies on /work/:id -> admin hides with a reason -> visible comment reaches the requester', async ({ page, browser }) => {
  test.setTimeout(480_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const o = await order(page, `E2E R5b comments ${stamp}`, await userId(page, TECH.name));
  const pat = await as(browser, PLANNER);
  const toni = await as(browser, TECH);
  try {
    // ---- Pat: internal comment with an @mention of Avery ----
    const p = pat.page;
    await p.goto(`/work-orders/${o.id}`);
    await openThread(p);
    const form = composer(p);
    await expect(form.getByRole('radio', { name: 'Internal' })).toBeChecked(); // R-11: internal by default
    await mention(form, p, 'Av', ADMIN.name);
    const secret = `please check the coupling before Friday ${stamp}`;
    await form.getByLabel(/^Comment/).pressSequentially(` ${secret}`);
    await form.getByRole('button', { name: /^Post comment$/ }).click();
    await expect(item(p, secret)).toBeVisible();
    await expect(item(p, secret)).toContainText('Internal');
    const afterPat = await woComments(page, o.id);
    const patComment = afterPat.find((c) => (c.body ?? '').includes(secret));
    expect(patComment, 'the comment persisted').toBeTruthy();
    expect(patComment!.visibility).toBe('internal');
    expect(patComment!.authorName).toBe(PLANNER.name);

    // ---- Avery: an in-app notice about the order, without the comment text ----
    await expect.poll(async () => (await inbox(page)).items.some((n) => n.subjectRecordId === o.id || (n.subject ?? '').includes(o.number) || (n.body ?? '').includes(o.number)),
      { timeout: 30_000 }).toBe(true);
    expect((await inbox(page)).text).not.toContain(secret);
    await page.getByRole('banner').getByRole('button', { name: /^Notifications/ }).click();
    const panel = page.getByRole('dialog', { name: 'Notifications' });
    await expect(panel.getByText(new RegExp(o.number)).first()).toBeVisible();
    await expect(panel.getByText(secret)).toHaveCount(0);
    await page.keyboard.press('Escape');

    // ---- Toni: reply from the execute screen ----
    const t = toni.page;
    await startViaApi(t, o.id);
    await t.goto(`/work/${o.id}`);
    await openThread(t);
    await expect(item(t, secret)).toBeVisible(); // the same thread on the execute screen (WOM-57-AC5)
    const reply = `Coupling worn, new one ordered ${stamp}`;
    await composer(t).getByLabel(/^Comment/).fill(reply);
    await composer(t).getByRole('button', { name: /^Post comment$/ }).click();
    await expect(item(t, reply)).toBeVisible();
    expect((await woComments(page, o.id)).find((c) => c.body === reply)?.authorName).toBe(TECH.name);

    // ---- Avery: hide Pat's comment with a reason ----
    await page.goto(`/work-orders/${o.id}`);
    await openThread(page);
    await item(page, secret).getByRole('button', { name: /^Hide/ }).click();
    const dialog = page.getByRole('dialog').filter({ has: page.getByLabel(/^Reason/) }).first();
    await dialog.getByLabel(/^Reason/).fill('Moved to the planning note');
    await dialog.getByRole('button', { name: /^Hide/ }).click();
    await expect(page.getByText(/Comment hidden/).first()).toBeVisible();
    await expect.poll(async () => (await woComments(page, o.id)).find((c) => c.id === patComment!.id)?.status).toBe('hidden');
    await p.reload();
    await openThread(p);
    await expect(main(p).getByText(/Comment hidden/).first()).toBeVisible();
    await expect(main(p).getByText('Moved to the planning note').first()).toBeVisible();
    await expect(main(p).getByText(secret)).toHaveCount(0); // staff without administer never see hidden text

    // ---- requester path: Toni's own request; Avery posts internal (API) and visible (UI, confirmed) ----
    const request = await staffRequest(t, `E2E R5b squeaky door at the canteen ${stamp}`);
    const internalNote = `Internal: door closer under warranty ${stamp}`;
    await postViaApi(page, 'requests', request.id, internalNote, 'internal');
    await page.goto(`/requests/${request.id}`);
    await openThread(page);
    const rqForm = composer(page);
    const visible = `We will fix the door closer on Monday ${stamp}`;
    await rqForm.getByLabel(/^Comment/).fill(visible);
    await rqForm.getByRole('radio', { name: 'Visible to requester' }).check();
    await rqForm.getByRole('button', { name: /^Post comment$/ }).click();
    const confirm = page.getByRole('dialog', { name: /Show this to the requester/ });
    await expect(confirm).toBeVisible();
    await confirm.getByRole('button', { name: /^Post as visible$/ }).click();
    await expect(item(page, visible)).toContainText('Visible to requester');

    await t.goto(`/requests/${request.id}`);
    await openThread(t);
    await expect(main(t).getByText(visible).first()).toBeVisible();
    await expect(main(t).getByText(internalNote)).toHaveCount(0);
    const own = await rqComments(t, request.id);
    expect(own.some((c) => c.body === visible)).toBe(true);
    expect(JSON.stringify(own)).not.toContain(internalNote); // filtered on the server, not hidden in the page
    expect((await view(page, o.id)).status).toBe('in_progress'); // comments never move the order
  } finally {
    await pat.ctx.close();
    await toni.ctx.close();
  }
});

// ================================================================================================ @phone

test('@phone WOM-57-AC1: at 320 px the execute screen thread posts a comment with no sideways scroll and 44 px targets', async ({ page, browser }) => {
  test.setTimeout(240_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const o = await order(page, `E2E R5b phone ${stamp}`, await userId(page, TECH.name));
  const toni = await as(browser, TECH, 320);
  try {
    const t = toni.page;
    await startViaApi(t, o.id);
    await t.goto(`/work/${o.id}`);
    await openThread(t);
    await fitsWidth(t, 'execute thread at 320 px');
    const text = `Phone note ${stamp}`;
    await composer(t).getByLabel(/^Comment/).fill(text);
    await composer(t).getByRole('button', { name: /^Post comment$/ }).click();
    await expect(item(t, text)).toBeVisible();
    await fitsWidth(t, 'execute thread with a comment at 320 px');
    await tapTargets(t, 'execute thread at 320 px');
    expect((await woComments(page, o.id)).some((c) => c.body === text)).toBe(true);
  } finally {
    await toni.ctx.close();
  }
});

// ================================================================================================ negative (not in the RV watch-run)

test('negative WOM-57: an empty comment shows the error and nothing is stored', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const o = await order(page, `E2E R5b empty ${stamp}`, await userId(page, TECH.name));
  await page.goto(`/work-orders/${o.id}`);
  await openThread(page);
  const before = (await woComments(page, o.id)).length;
  await composer(page).getByRole('button', { name: /^Post comment$/ }).click();
  await expect(composer(page).getByText('Write a comment.')).toBeVisible();
  expect((await woComments(page, o.id)).length).toBe(before);
});

test('negative WOM-58-AC1: the mention picker never offers a person of another organization', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const o = await order(page, `E2E R5b picker ${stamp}`, await userId(page, TECH.name));
  await page.goto(`/work-orders/${o.id}`);
  await openThread(page);
  await composer(page).getByLabel(/^Comment/).pressSequentially('@Sam');
  const list = page.getByRole('listbox', { name: /People you can mention/ });
  await expect(list.or(main(page).getByText(/No one|No people|No match/i)).first()).toBeVisible();
  await expect(page.getByRole('option', { name: /Sam Supervisor/ })).toHaveCount(0); // birch's supervisor
  const res = await page.request.get(`/api/v1/comments/mention-candidates?subjectType=work_order&subjectId=${o.id}&q=Sam`);
  expect(res.status()).toBe(200);
  expect(await res.text()).not.toContain('Sam Supervisor');
});
