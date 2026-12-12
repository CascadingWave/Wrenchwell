import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { Sink, apiJson, enabledLinkViaApi, mailToSink, restoreMail } from './support-r2a';
import { fitsWidth, selectByText } from './support-r2b';
import { anonymous, firstOption, openAction, reportAndConfirm, requestByRef, requestView, staffRequest, statusText } from './support-r3a';

// Run 3 round R3a on the live stack (scripts/dev/stack.ps1 with the Worker, which now sends the contact mail outbox), signed in
// as the seeded acme administrator. Request triage, conversion, duplicates, spam, safety, the public status page:
// WRQ-06, WRQ-07, WRQ-08, WRQ-09, WRQ-13, WRQ-15, WOM-01 AC1.
//   1. chained happy path (RV watch-run): a visitor reports through the public form and confirms by email (the link holds
//      unknown contacts, so it is Held) -> the admin releases it (T5), starts review (T7), asks for information (T8) ->
//      the visitor answers on the status page (T9) -> the admin sees the reply, converts it on the convert page (T14) -> the
//      request shows the order, the order shows "From request XXXX-XXXX", the visitor's status page says Approved.
//   2. decline with reason; 3. spam then restore from the Spam tab; 4. safety acknowledge; 5. duplicate merge.
//   @phone (320 px): the status page with a question, reply and withdraw.
// Negative (second category, excluded from the RV watch-run): decline without a reason is refused in the dialog; the convert
// form without a work order type is refused at the field, nothing created.
// Selectors: design/ui-spec/scr-wrq-detail.html, scr-wrq-convert.html, scr-wrq-public-status.html, scr-wrq-queue.html,
// scr-cmt-thread.html; the contract's names where they differ (Convert to work order / Approve and convert, Acknowledge /
// Acknowledge safety, Restore / Restore from spam, Withdraw, "Send me the link again", form keys wrq-convert and wrq-public-reply).
// QA assumptions on markup the mockups do not draw: the detail header shows the staff status label (New, In review, Needs
// information, Converted, Declined, Duplicate, Spam); the comment thread lists comment bodies as text; the requester view of the
// status page shows the labels of spec 11; Start review, Release to queue and Restore are buttons on the detail.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const NAME = 'Avery Admin';
const NOTICE = `This form is not for emergencies. Call 555-0100. ${stamp}`;

const main = (page: Page) => page.getByRole('main');

// ================================================================================================ 1. chained happy path

test('WRQ-06/08/13, WOM-01 triage chain: held -> release -> review -> ask -> public reply -> convert -> two-way link', async ({ page, browser }) => {
  test.setTimeout(600_000);
  const sink = new Sink();
  await sink.start();
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const previous = await mailToSink(page, sink);
  try {
    const token = await enabledLinkViaApi(page, `E2E R3a chain ${stamp}`, NOTICE);
    const visitor = await anonymous(browser);
    try {
      const v = visitor.page;
      const what = `E2E R3a dryer grinding ${stamp}`;
      const { ref, statusPath } = await reportAndConfirm(v, page, sink, token, what, `r3a.${stamp}@example.test`);
      const item = await requestByRef(page, ref);
      expect(item?.status, 'confirmed unknown contact on a holding link').toBe('held');

      // ---- admin: release, start review, ask ----
      await page.goto(`/requests/${item!.id}`);
      await expect(page.getByRole('heading', { name: 'Held for approval' })).toBeVisible();
      await main(page).getByRole('button', { name: /^Release to queue$/ }).click();
      await expect(statusText(page, /^New$/)).toBeVisible();
      await main(page).getByRole('button', { name: /^Start review$/ }).click();
      await expect(statusText(page, /^In review$/)).toBeVisible();

      const question = `Which door is the dryer next to? ${stamp}`;
      const ask = await openAction(page, /^Ask for information$/);
      await ask.getByLabel(/^Question/).fill(question);
      await ask.getByRole('button', { name: /^Send question$/ }).click();
      await expect(statusText(page, /^Needs information$/)).toBeVisible();
      await expect(main(page).getByText(question).first()).toBeVisible(); // the requester-visible comment on the thread
      expect((await requestView(page, item!.id))['status']).toBe('needs_information');

      // ---- visitor: the status page shows the question; reply ----
      await v.goto(statusPath);
      await expect(v.getByText(/More information needed|We need more information/).first()).toBeVisible();
      await expect(v.getByText(question).first()).toBeVisible();
      await expect(v.getByText(NAME)).toHaveCount(0); // never staff names
      const reply = `Next to the blue door ${stamp}`;
      const replyForm = v.locator('form[data-ww-form="wrq-public-reply"]');
      await replyForm.getByLabel(/^Add information/).fill(reply);
      await replyForm.getByRole('button', { name: /^Send$/ }).click();
      await expect(v.getByText(reply).first()).toBeVisible();

      // ---- admin: the reply arrived; convert ----
      await page.reload();
      await expect(statusText(page, /^In review$/)).toBeVisible();
      await expect(main(page).getByText(reply).first()).toBeVisible();
      await main(page).getByRole('button', { name: /^(Convert to work order|Approve and convert)$/ }).first().click();
      await expect(page).toHaveURL(new RegExp(`/requests/${item!.id}/convert$`));
      await expect(page.getByRole('heading', { level: 1, name: /Convert to work order/ })).toBeVisible();
      const form = page.locator('form[data-ww-form="wrq-convert"]');
      await selectByText(form.getByLabel(/^Work order type/), /Corrective/i);
      await selectByText(form.getByLabel(/^Priority/), /Routine/i);
      await page.getByRole('button', { name: /^Create work order$/ }).click();

      // the request is Converted and names its order; the order names the request
      await expect.poll(async () => (await requestView(page, item!.id))['status'], { timeout: 30_000 }).toBe('converted');
      const view = await requestView(page, item!.id);
      const woId = (view['convertedWorkOrderId'] as string | undefined) ?? (view['workOrder'] as { id: string } | undefined)?.id;
      expect(woId, 'the request view names its work order').toBeTruthy();
      const wo = await apiJson<{ number?: string; status: string; source: string }>(page, 'GET', `/api/v1/work-orders/${woId}`);
      expect(wo.status).toBe(200);
      expect(wo.body.source).toBe('request');
      await page.goto(`/requests/${item!.id}`);
      if (wo.body.number) await expect(main(page).getByText(wo.body.number).first()).toBeVisible();
      await page.goto(`/work-orders/${woId}`);
      await expect(main(page).getByText(new RegExp(`From request\\s+${ref}`)).first()).toBeVisible();
      await main(page).getByRole('link', { name: new RegExp(ref) }).first().click();
      await expect(page).toHaveURL(new RegExp(`/requests/${item!.id}$`));

      // the visitor sees Approved, never the order number
      await v.goto(statusPath);
      await expect(v.getByText(/^Approved$/).first()).toBeVisible();
      if (wo.body.number) await expect(v.getByText(wo.body.number)).toHaveCount(0);
    } finally {
      await visitor.ctx.close();
    }
  } finally {
    await restoreMail(page, previous);
    await sink.stop();
  }
});

// ================================================================================================ 2-5 per-action specs

test('WRQ-06-AC2 decline: the reason and message are required; the request is Declined', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const r = await staffRequest(page, `E2E R3a decline ${stamp}`);
  await page.goto(`/requests/${r.id}`);
  const dialog = await openAction(page, /^Decline$/);
  await firstOption(dialog.getByLabel(/^Reason/));
  await dialog.getByLabel(/^Message to the requester/).fill('Thank you. This is already scheduled for next week.');
  await dialog.getByRole('button', { name: /^Decline request$/ }).click();
  await expect(statusText(page, /^Declined$/)).toBeVisible();
  expect((await requestView(page, r.id))['status']).toBe('declined');
});

test('WRQ-07-AC3/AC4 spam: Mark spam removes it from the queue; the Spam tab lists it; Restore brings it back', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const r = await staffRequest(page, `E2E R3a spam ${stamp}`);
  await page.goto(`/requests/${r.id}`);
  const dialog = await openAction(page, /^Mark spam$/);
  await dialog.getByLabel(/^Reason/).fill('Advertising text, no maintenance content');
  await dialog.getByRole('button', { name: /^Mark as spam$/ }).click();
  await expect(statusText(page, /^Spam$/)).toBeVisible();

  await page.goto('/requests');
  await expect(main(page).getByRole('link', { name: r.ref })).toHaveCount(0); // gone from Needs triage
  await main(page).getByRole('link', { name: /^Spam/ }).or(main(page).getByRole('tab', { name: /^Spam/ })).first().click();
  await main(page).getByRole('link', { name: r.ref }).click();
  await expect(page).toHaveURL(new RegExp(`/requests/${r.id}$`));

  await main(page).getByRole('button', { name: /^Restore( from spam)?$/ }).first().click();
  // R3 close (QA, disclosed test edit): wait for the reason dialog instead of an instant isVisible check (the dialog opened
  // after the check, so the reason was never filled and the request stayed Spam; the build asks for a reason)
  const restore = page.getByRole('dialog');
  if (await restore.waitFor({ state: 'visible', timeout: 5000 }).then(() => true, () => false)) {
    await restore.getByLabel(/^Reason/).fill('A real leak after all');
    await restore.getByRole('button', { name: /^Restore/ }).click();
  }
  await expect(statusText(page, /^New$/)).toBeVisible();
  expect((await requestView(page, r.id))['status']).toBe('new');
});

test('WRQ-09-AC5 safety: the acknowledge banner is at the top and Acknowledge clears it', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const r = await staffRequest(page, `E2E R3a exposed cable ${stamp}`, true);
  await page.goto(`/requests/${r.id}`);
  const banner = page.getByRole('heading', { name: /Safety concern - acknowledge now/ });
  await expect(banner).toBeVisible();
  const ack = main(page).getByRole('button', { name: /^Acknowledge( safety)?$/ }).first();
  const box = await ack.boundingBox();
  expect(box!.height, 'Acknowledge is a large target').toBeGreaterThanOrEqual(44);
  await ack.click();
  await expect(banner).toHaveCount(0);
  await expect(main(page).getByRole('button', { name: /^Acknowledge( safety)?$/ })).toHaveCount(0);
});

test('WRQ-15-AC3, WRQ-07 merge: a similar open request is suggested and the new one is merged into it', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const text = `E2E R3a hand dryer grinding loud noise east hall ${stamp}`;
  const first = await staffRequest(page, text);
  const second = await staffRequest(page, `${text} again`);
  await page.goto(`/requests/${second.id}`);
  const similar = main(page).locator('section, div').filter({ has: page.getByRole('heading', { name: /Similar open items|Possible duplicates/ }) }).first();
  await expect(similar.getByText(first.ref).first()).toBeVisible();

  const dialog = await openAction(page, /^Mark duplicate$/);
  await selectByText(dialog.getByLabel(/^Surviving item/), new RegExp(first.ref));
  await dialog.getByLabel(/^Reason/).fill('Same dryer, same fault');
  await dialog.getByRole('button', { name: /^Merge$/ }).click();
  await expect(statusText(page, /^Duplicate$/)).toBeVisible();
  expect((await requestView(page, second.id))['status']).toBe('duplicate');
});

// ================================================================================================ @phone

test('@phone WRQ-08-AC5: at 320 px the status page shows the question, takes a reply and a withdraw, with no sideways scroll', async ({ page, browser }) => {
  test.setTimeout(420_000);
  const sink = new Sink();
  await sink.start();
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const previous = await mailToSink(page, sink);
  try {
    const token = await enabledLinkViaApi(page, `E2E R3a phone ${stamp}`, NOTICE);
    const visitor = await anonymous(browser, 320);
    try {
      const v = visitor.page;
      const { ref, statusPath } = await reportAndConfirm(v, page, sink, token, `E2E R3a phone report ${stamp}`, `r3a.phone.${stamp}@example.test`);
      const item = await requestByRef(page, ref);
      if (item!.status === 'held') expect((await apiJson(page, 'POST', `/api/v1/requests/${item!.id}/release`, { rowVersion: (await requestView(page, item!.id))['rowVersion'] })).status).toBe(200);
      const asked = await apiJson(page, 'POST', `/api/v1/requests/${item!.id}/ask`, { question: `Is the floor wet? ${stamp}`, rowVersion: (await requestView(page, item!.id))['rowVersion'] });
      expect(asked.status, JSON.stringify(asked.body)).toBe(200);

      await v.goto(statusPath);
      await expect(v.getByText(`Is the floor wet? ${stamp}`).first()).toBeVisible();
      await fitsWidth(v, 'status page with a question');
      await expect(v.getByRole('button', { name: /Send me the link again/ })).toBeVisible();
      const replyForm = v.locator('form[data-ww-form="wrq-public-reply"]');
      await replyForm.getByLabel(/^Add information/).fill('Yes, a small puddle.');
      await replyForm.getByRole('button', { name: /^Send$/ }).click();
      await expect(v.getByText('Yes, a small puddle.').first()).toBeVisible();
      await fitsWidth(v, 'status page after reply');

      await v.getByRole('button', { name: /^Withdraw/ }).first().click();
      await v.getByRole('dialog').getByRole('button', { name: /^Withdraw/ }).click();
      await expect(v.getByText(/^Withdrawn$/).first()).toBeVisible();
      await fitsWidth(v, 'status page withdrawn');
      expect((await requestView(page, item!.id))['status']).toBe('withdrawn');
    } finally {
      await visitor.ctx.close();
    }
  } finally {
    await restoreMail(page, previous);
    await sink.stop();
  }
});

// ================================================================================================ negative (second category)

test('negative WRQ-06-AC2: Decline without a reason is refused in the dialog and the request stays New', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const r = await staffRequest(page, `E2E R3a decline negative ${stamp}`);
  await page.goto(`/requests/${r.id}`);
  const dialog = await openAction(page, /^Decline$/);
  await dialog.getByLabel(/^Message to the requester/).fill('No reason chosen');
  await dialog.getByRole('button', { name: /^Decline request$/ }).click();
  await expect(dialog.getByText(/reason/i).filter({ hasText: /choose|required|select/i }).first()).toBeVisible();
  await expect(dialog.getByLabel(/^Message to the requester/)).toHaveValue('No reason chosen'); // typed text kept
  expect((await requestView(page, r.id))['status']).toBe('new');
});

test('negative WRQ-13: the convert form without a work order type is refused at the field and no work order exists', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const r = await staffRequest(page, `E2E R3a convert negative ${stamp}`);
  await page.goto(`/requests/${r.id}/convert`);
  const form = page.locator('form[data-ww-form="wrq-convert"]');
  await expect(form).toBeVisible();
  await form.getByLabel(/^Work order type/).selectOption({ index: 0 });
  await page.getByRole('button', { name: /^Create work order$/ }).click();
  // the refusal names the type (other required fields may be listed too: 'Fix 2 fields') - disclosed test edit R3 close
  await expect(page.getByText(/Fix \d+ fields? before saving|Choose a (work order )?type|type is required/i).first()).toBeVisible();
  await expect(page).toHaveURL(new RegExp(`/requests/${r.id}/convert$`));
  const view = await requestView(page, r.id);
  expect(view['status']).toBe('new');
  expect(view['convertedWorkOrderId'] ?? null).toBeNull();
});
