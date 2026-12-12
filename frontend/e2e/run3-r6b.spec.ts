import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { fitsWidth } from './support-r2b';
import { ADMIN, TECH, as, main, userId } from './support-r4b';
import { asPerson, closeoutForm, woView } from './support-r6a';
import {
  ADDENDUM_LABEL, COMMENTS_AFTER_CLOSING, COMMENT_LABEL, REGULATED_ADDENDA_ONLY, addenda, addendumForm, card, closedOrder, commentViaApi, correctionRequests, followUps,
  inProgressOrder, invited, jpeg, reopenForm, setTypeRegulated,
} from './support-r6b';

// Run 3 round R6b on the live stack (scripts/dev/stack.ps1), seeded organization acme: Avery Admin creates and closes orders through the API,
// Toni Tech works them; an invited Planner/Scheduler (Pia) files addenda and correction requests (work_orders.correct) and an invited
// Supervisor/Approver (Sid) reopens (work_orders.reopen) - acme has neither in the dev seed, so both are set up through the invitation
// wizard once per run. WOM-30 addenda and correction requests, WOM-23 AC3 photo as an addendum, WOM-31 reopen, WOM-32 follow-up,
// WOM-49 retention banner, WOM-64 AC4 labels on screen and print.
//   1. chained happy path (RV watch-run): Toni asks for a fix on his time row of a Closed order (a correction request, F107) -> Pia opens the
//      Closed detail ("Closed and locked", no field editing), files the request as an addendum, then adds an addendum with a photo through
//      Add addendum (addendum mode) -> the Addenda list shows "Addendum 1"/"Addendum 2" with the reasons (out-of-band: two addenda, the
//      request filed, one addendum attachment) -> a comment after close -> the print view shows the addenda labelled "Addendum" and the
//      comment labelled "Comment (not an addendum)" under "Comments after closing - not a correction", neither inside the sealed block.
//   2. reopen: Sid opens the reopen mode of a Closed order inside the window: days left shown, reason, Reopen -> In progress (out-of-band).
//   3. regulated: on an order of a type marked regulated (restored afterwards) the reopen mode says "Regulated records take addenda only",
//      Reopen is disabled and Add addendum is offered; the detail has no Reopen action.
//   4. follow-up: Toni completes with "Needs more work" / "Create a follow-up work order linked to this one" -> a follow-up exists linked to
//      the parent (out-of-band: source follow_up) and the detail's Follow-ups list shows it.
//   @phone (320 x 640): the Addenda list and the retention banner on a Closed order fit the width (no sideways scroll), no delete control.
// Negative (second category, excluded from the RV watch-run): Save addendum without a reason shows the error and stores nothing.
// Selectors: design/ui-spec/scr-wom-detail.html (Closed state: "Closed and locked", "Add addendum", "Reopen", card "Addenda"),
// scr-wom-verify.html (reopen: form "wom-reopen", "Reason", "Reopen"), scr-wom-closeout.html ("Create a follow-up work order linked to this
// one"), scr-wom-print.html ("Closed work order - sealed copy"); contract F105-F112 for what the mockups do not draw. QA assumptions: the
// addendum form's key contains "addend" with fields "Reason", "What is corrected" (select), "New value" or "Correction" text, a file input
// and "Save addendum"; correction requests show "File addendum" and "Decline"; the time row's action is "Ask for a fix" opening a dialog
// with "Reason" and "Requested value" and "Send"; the print view's sealed block is the element with data-ww-sealed (or the region named
// "Sealed record"); the retention banner text starts "Retention:".

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);

async function saveAddendum(page: Page): Promise<void> {
  await addendumForm(page).getByRole('button', { name: /^Save addendum$/ }).click();
}

// ================================================================================================ 1. chained happy path

test('WOM-30/23/64 chain: ask for a fix on a Closed order -> planner files it as an addendum -> addendum with a photo -> comment -> print labels', async ({ page, browser }) => {
  test.setTimeout(480_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const toniId = await userId(page, TECH.name);
  const pia = await invited(page, browser, 'Planner/Scheduler', stamp, 'Pia Planner');
  const toni = await as(browser, TECH);
  try {
    const o = await closedOrder(page, toni.page, toniId, `E2E R6b belt addendum ${stamp}`, { hours: 2 });

    // ---- Toni: Ask for a fix on his time row of the Closed order (F107: a correction request) ----
    const t = toni.page;
    await t.goto(`/work-orders/${o.id}`);
    await expect(main(t).getByText(/Closed and locked/).first()).toBeVisible();
    await main(t).getByRole('button', { name: /^Ask for a fix/ }).first().click();
    const ask = t.getByRole('dialog').first();
    await ask.getByLabel(/^Reason/).fill('I entered 2 h, it was 1.5 h');
    await ask.getByLabel(/^Requested value/).fill('1.5');
    await ask.getByRole('button', { name: /^(Send|Ask for a fix)$/ }).click();
    await expect.poll(async () => (await correctionRequests(page, o.id)).length).toBe(1);
    await expect(main(t).getByText(/1\.5/).first()).toBeVisible(); // original and requested side by side (WOM-30-AC5)

    // ---- Pia: Closed detail, no editing; file the request as an addendum ----
    const p = await asPerson(browser, pia);
    try {
      const pg = p.page;
      await pg.goto(`/work-orders/${o.id}`);
      await expect(main(pg).getByText(/Closed and locked/).first()).toBeVisible();
      await expect(main(pg).getByRole('button', { name: /^Edit$/ })).toHaveCount(0);
      await main(pg).getByRole('button', { name: /^File addendum$/ }).first().click();
      const fileForm = addendumForm(pg);
      await expect(fileForm).toBeVisible();
      await fileForm.getByLabel(/^Reason/).fill('Technician asked: 1.5 h, not 2 h');
      await saveAddendum(pg);
      await expect.poll(async () => (await correctionRequests(page, o.id))[0]?.status).toBe('filed');

      // ---- Pia: Add addendum with a photo (WOM-23 AC3) ----
      await pg.goto(`/work-orders/${o.id}`);
      await main(pg).getByRole('button', { name: /^Add addendum$/ }).first().click();
      await expect(pg).toHaveURL(new RegExp(`/work-orders/${o.id}/addendum`));
      const form = addendumForm(pg);
      await form.getByLabel(/^Reason/).fill('Photo of the fitted belt was missing at closeout');
      await form.getByLabel(/^What is corrected/).selectOption({ label: 'Attachment' }).catch(async () => form.getByLabel(/^What is corrected/).selectOption('attachment'));
      await form.getByLabel(/^(Correction|New value|What changed|Text)/).first().fill('After photo of belt B-88');
      await form.locator('input[type="file"]').first().setInputFiles({ name: 'after.jpg', mimeType: 'image/jpeg', buffer: jpeg() });
      await saveAddendum(pg);
      await expect.poll(async () => (await addenda(page, o.id)).length).toBe(2);
      const list = await addenda(page, o.id);
      expect(list.map((a) => a.seq)).toEqual([1, 2]);
      expect(list[0].correctionRequestId).toBe((await correctionRequests(page, o.id))[0].id);
      expect((list[1].attachments ?? []).length).toBe(1);

      await pg.goto(`/work-orders/${o.id}`);
      const add = card(pg, 'Addenda');
      await expect(add.getByText(new RegExp(`^${ADDENDUM_LABEL}`)).first()).toBeVisible();
      await expect(add.getByText(/Photo of the fitted belt was missing at closeout/)).toBeVisible();
      await expect(add.getByText(/Technician asked: 1\.5 h, not 2 h/)).toBeVisible();
    } finally {
      await p.ctx.close();
    }

    // ---- a comment after close, then the print view (F112, WOM-64 AC4, spec 9.2 rule 10) ----
    await commentViaApi(page, o.id, 'Belt tension rechecked the next morning; fine');
    await page.goto(`/work-orders/${o.id}/print`);
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
    const addendaBlock = card(page, 'Addenda');
    await expect(addendaBlock.getByText(new RegExp(`^${ADDENDUM_LABEL}`)).first()).toBeVisible();
    const comments = card(page, COMMENTS_AFTER_CLOSING);
    await expect(comments.getByText(COMMENT_LABEL).first()).toBeVisible();
    await expect(comments.getByText(/Belt tension rechecked/)).toBeVisible();
    const sealed = main(page).locator('[data-ww-sealed]').or(main(page).getByRole('region', { name: /^Sealed record/ })).first();
    await expect(sealed).toBeVisible();
    await expect(sealed.getByText(COMMENT_LABEL)).toHaveCount(0);
    await expect(sealed.getByText(/Photo of the fitted belt was missing/)).toHaveCount(0);
  } finally {
    await toni.ctx.close();
  }
});

// ================================================================================================ 2. reopen inside the window

test('WOM-31: a supervisor reopens a Closed order inside the window with a reason -> In progress', async ({ page, browser }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const toniId = await userId(page, TECH.name);
  const sid = await invited(page, browser, 'Supervisor/Approver', stamp, 'Sid Supervisor');
  const toni = await as(browser, TECH);
  try {
    const o = await closedOrder(page, toni.page, toniId, `E2E R6b reopen ${stamp}`);
    const s = await asPerson(browser, sid);
    try {
      await s.page.goto(`/work-orders/${o.id}`);
      await main(s.page).getByRole('button', { name: /^Reopen$/ }).first().click();
      await expect(s.page).toHaveURL(new RegExp(`/work-orders/${o.id}/reopen`));
      await expect(main(s.page).getByText(/day(s)? left|Reopen is allowed until/).first()).toBeVisible();
      await expect(main(s.page).getByText(/superseded/).first()).toBeVisible(); // the notice: signatures become superseded, cost already posted stays
      const form = reopenForm(s.page);
      await form.getByLabel(/^Reason/).fill('Belt slipping again after restart');
      await form.getByRole('button', { name: /^Reopen$/ }).click();
      await expect.poll(async () => (await woView(page, o.id)).status).toBe('in_progress');
      await expect(main(s.page).getByText(/In progress/).first()).toBeVisible();
    } finally {
      await s.ctx.close();
    }
  } finally {
    await toni.ctx.close();
  }
});

// ================================================================================================ 3. regulated: addenda only

test('WOM-30-AC4 / WOM-31-AC3: a regulated Closed order offers addenda only (reopen disabled with the reason)', async ({ page, browser }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const toniId = await userId(page, TECH.name);
  const sid = await invited(page, browser, 'Supervisor/Approver', stamp, 'Sid Supervisor');
  const previous = await setTypeRegulated(page, 'project', true);
  const toni = await as(browser, TECH);
  try {
    const o = await closedOrder(page, toni.page, toniId, `E2E R6b regulated ${stamp}`, { typeCode: 'project' });
    const s = await asPerson(browser, sid);
    try {
      await s.page.goto(`/work-orders/${o.id}`);
      await expect(main(s.page).getByRole('button', { name: /^Add addendum$/ }).first()).toBeVisible();
      await expect(main(s.page).getByRole('button', { name: /^Reopen$/ })).toHaveCount(0);
      await s.page.goto(`/work-orders/${o.id}/reopen`);
      await expect(main(s.page).getByText(REGULATED_ADDENDA_ONLY).first()).toBeVisible();
      await expect(reopenForm(s.page).getByRole('button', { name: /^Reopen$/ })).toBeDisabled();
      await expect(main(s.page).getByRole('link', { name: /^Add addendum$/ }).or(main(s.page).getByRole('button', { name: /^Add addendum$/ })).first()).toBeVisible();
      expect((await woView(page, o.id)).status).toBe('closed');
    } finally {
      await s.ctx.close();
    }
  } finally {
    await toni.ctx.close();
    await setTypeRegulated(page, 'project', previous);
  }
});

// ================================================================================================ 4. follow-up from closeout

test('WOM-32: Needs more work at closeout creates one linked follow-up; the parent lists it', async ({ page, browser }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const toniId = await userId(page, TECH.name);
  const toni = await as(browser, TECH);
  try {
    const t = toni.page;
    const o = await inProgressOrder(page, t, toniId, `E2E R6b follow-up ${stamp}`);
    await t.goto(`/work/${o.id}/closeout`);
    const form = closeoutForm(t);
    await expect(form).toBeVisible();
    await form.getByRole('radio', { name: /^Found something/ }).check();
    await form.getByRole('checkbox', { name: /follow-up|Needs more work/i }).check();
    await form.getByRole('button', { name: /^(Confirm|Mark complete(d)?)$/i }).last().click();
    const sig = t.getByRole('dialog').filter({ has: t.locator('form[data-ww-form="sig-dialog"]') }).first();
    if (await sig.isVisible().catch(() => false)) await sig.getByRole('button', { name: /^Sign$/ }).click();
    await expect.poll(async () => (await followUps(page, o.id)).length).toBe(1);
    const child = (await followUps(page, o.id))[0];
    const view = await apiJson<{ source?: string; title?: string; parentWorkOrderId?: string }>(page, 'GET', `/api/v1/work-orders/${child.id}`);
    expect(view.body.source).toBe('follow_up');
    expect(view.body.parentWorkOrderId).toBe(o.id);

    await page.goto(`/work-orders/${o.id}`);
    await expect(card(page, /^Follow-ups/).getByText(view.body.title ?? 'Follow-up').first()).toBeVisible();
  } finally {
    await toni.ctx.close();
  }
});

// ================================================================================================ @phone

test('@phone WOM-30/49 at 320 px: the Addenda list and the retention banner fit, no delete control', async ({ page, browser }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const toniId = await userId(page, TECH.name);
  const toni = await as(browser, TECH);
  try {
    const o = await closedOrder(page, toni.page, toniId, `E2E R6b phone ${stamp}`);
    const added = await apiJson(page, 'POST', `/api/v1/work-orders/${o.id}/addenda`, { reason: 'Wrong part number recorded', targetKind: 'other', targetId: null, fieldName: null,
      newValue: null, body: 'Correct belt is B-88', costImpactNote: null, correctionRequestId: null, signature: null });
    expect(added.status, JSON.stringify(added.body)).toBe(201);
    const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL, viewport: { width: 320, height: 640 }, hasTouch: true });
    const ph = await ctx.newPage();
    try {
      await signIn(ph, 'acme', ADMIN.email, ADMIN.name);
      await ph.goto(`/work-orders/${o.id}`);
      await expect(card(ph, 'Addenda').getByText(/Wrong part number recorded/)).toBeVisible();
      await expect(main(ph).getByText(/^Retention: (kept|held)/).first()).toBeVisible();
      await expect(main(ph).getByRole('button', { name: /^Delete/ })).toHaveCount(0);
      await fitsWidth(ph, 'closed detail with addenda at 320 px');
    } finally {
      await ctx.close();
    }
  } finally {
    await toni.ctx.close();
  }
});

// ================================================================================================ negative (excluded from the RV watch-run)

test('negative: Save addendum without a reason shows the error and stores nothing', async ({ page, browser }) => {
  test.setTimeout(240_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const toniId = await userId(page, TECH.name);
  const toni = await as(browser, TECH);
  try {
    const o = await closedOrder(page, toni.page, toniId, `E2E R6b negative ${stamp}`);
    await page.goto(`/work-orders/${o.id}/addendum`);
    const form = addendumForm(page);
    await expect(form).toBeVisible();
    await form.getByLabel(/^(Correction|New value|What changed|Text)/).first().fill('A correction with no reason');
    await saveAddendum(page);
    await expect(form.getByText(/reason/i).filter({ hasText: /(required|Give|Enter)/i }).first()).toBeVisible();
    expect((await addenda(page, o.id)).length).toBe(0); // out-of-band: nothing stored
  } finally {
    await toni.ctx.close();
  }
});
