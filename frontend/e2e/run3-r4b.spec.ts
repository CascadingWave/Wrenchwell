import { Locator, Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { fitsWidth } from './support-r2b';
import { step } from './support-r4a';
import {
  ADMIN, PHOTO_MESSAGE, PROBLEM, STEP_CHECK, STEP_NUMBER, STEP_PHOTO, STEP_SIGN, TECH, as, heic, job, jpeg, main, saveIfOffered, signInShared, startViaApi,
  stepBlock, stepState, tapTargets, userId, view,
} from './support-r4b';

// Run 3 round R4b on the live stack (scripts/dev/stack.ps1 with the Worker), seeded organization acme: Avery Admin sets up through
// the API (permit template, checklist with a safety panel and steps, an Approved order on CWP-01); Toni Tech (technician at North
// Plant) works it on the technician screens. WOM-25/51 signatures, WOM-26 safety panel, WOM-27 permits and start gate, WOM-16 and
// MOB-26 technician screens.
//   1. chained happy path (RV watch-run): Toni opens My work (/work/my), takes the job from "Unassigned for me" (it moves to "Assigned
//      to me"), opens it (/work/:id), reads the safety panel and taps "I have read this", taps Start work - refused naming the
//      legally required permit with no override field - adds the permit, starts (In progress), records the check (Pass), the
//      number (7.125 bar, kept as typed), the photo (JPEG), signs the signature step in the dialog (personal device: confirm), and
//      taps Mark complete -> Completed. Every step is checked out-of-band through the API.
//   @phone (320 x 640): My work (no sideways scroll, targets >= 44 px); execute (first screen shows asset, location, problem and
//      safety state without scrolling; no sideways scroll; targets >= 44 px); a HEIC photo refused with the D6 message.
// Negative (second category, excluded from the RV watch-run): Start work before acknowledging the panel is refused naming the
// acknowledgement and the order stays Approved; on a shared device ("This is a shared device" at sign-in) the dialog asks for the
// password and a wrong one is refused with nothing signed.
// Selectors: design/ui-spec/scr-wom-my-work.html ("My work", Search), scr-wom-execute.html ("Safety panel", "Start work",
// "You cannot start yet", step fieldsets with legends, Pass/Fail radios, "Take photo", "Mark Completed"), scr-sig-dialog.html
// (dialog, data-ww-form "sig-dialog", "Meaning", "Your password or PIN", "Sign", "Password or PIN not accepted"); contract F66 for
// what the mockups do not draw. QA assumptions: the my-work tabs are tabs or a segmented radio group named "Assigned to me" /
// "Unassigned for me" / "Recently done" (the mockup's "Mine" / "Unassigned" accepted); a row is a card or list item carrying the
// title with a "Take this job" button (queue) and a link (number or title) that opens /work/:id; the acknowledgement control is a
// button or checkbox named "I have read this"; "Add permit" opens a form with "Permit" (select) and "Permit number" (no time inputs:
// Run 12 R1g, see below); a step block is a fieldset whose legend carries the step label; a signed step shows the signer's
// name; the bottom bar's completion action is "Mark complete" or "Mark Completed".

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);

function tab(page: Page, name: RegExp): Locator {
  return main(page).getByRole('tab', { name }).or(main(page).getByRole('radio', { name })).first();
}

const ASSIGNED = /^(Assigned to me|Mine)/;
const UNASSIGNED = /^Unassigned/;

function row(page: Page, title: string): Locator {
  return main(page).locator('li, article, .ww-card, [role="listitem"], tr').filter({ hasText: title }).first();
}

async function acknowledge(page: Page): Promise<void> {
  const control = main(page).getByRole('button', { name: /I have read this/ }).or(main(page).getByRole('checkbox', { name: /I have read this/ })).first();
  await control.click();
}

// ================================================================================================ 1. chained happy path

test('WOM-16/26/27/25 + MOB-26 chain: take a job on My work -> acknowledge the panel -> start blocked by the permit -> add it -> start -> record steps -> sign -> mark complete', async ({ page, browser }) => {
  test.setTimeout(420_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const j = await job(page, stamp, `E2E R4b replace seal ${stamp}`);
  const toni = await as(browser, TECH);
  try {
    const t = toni.page;

    // ---- My work: take the job from the queue; it moves to Assigned to me ----
    await t.goto('/work/my');
    await expect(t.getByRole('heading', { level: 1, name: 'My work' })).toBeVisible();
    await tab(t, UNASSIGNED).click();
    const queued = row(t, j.title);
    await expect(queued).toBeVisible();
    await queued.getByRole('button', { name: /^Take this job/ }).click();
    await expect.poll(async () => ((await view(page, j.id))['assignees'] as { name: string }[] | undefined ?? []).map((a) => a.name)).toContain(TECH.name);
    await tab(t, ASSIGNED).click();
    const mine = row(t, j.title);
    await expect(mine).toBeVisible();
    await mine.getByRole('link').first().click();
    await expect(t).toHaveURL(new RegExp(`/work/${j.id}$`));

    // ---- safety panel first, then the acknowledgement ----
    await expect(main(t).getByRole('heading', { name: /Safety panel/ })).toBeVisible();
    await expect(main(t).getByText('Stored pressure, hot surface')).toBeVisible();
    await expect(main(t).getByText(j.permitName).first()).toBeVisible();
    await acknowledge(t);
    await expect.poll(async () => (await view(t, j.id)).safety?.acknowledged ?? false).toBe(true);

    // ---- Start work refused: the message names the legally required permit; no override reason is offered ----
    await main(t).getByRole('button', { name: /^Start work$/ }).first().click();
    const blocked = t.getByRole('alert').filter({ hasText: j.permitName });
    await expect(blocked.first()).toBeVisible();
    await expect(main(t).getByLabel(/reason/i)).toHaveCount(0);
    expect((await view(t, j.id)).status).toBe('approved');

    // ---- add the permit, then start ----
    await main(t).getByRole('button', { name: /^Add permit/ }).click();
    const permitForm = t.getByRole('dialog').or(main(t).locator('form').filter({ has: t.getByLabel(/^Permit number/) })).first();
    // Run 12 R1g (disclosed amendment, F655): K773 removed the expiry input (Run 9 Gate 4: the Add permit dialog sends no times; the server
    // sets issued and expires from its clock). Exactly what changed here: (1) the step that read the expiry input
    // (/^(Expires|Valid to|Expiry)/) and filled now + 8 h when empty is removed - it waited on inputValue() of an absent input until the test
    // timeout; (2) in its place the dialog is asserted to carry no time input (/^(Issued|Expires|Valid to|Expiry)/ count 0, as run9-g4 K773);
    // (3) the Permit select label also accepts the "(required)" marker the dialog now draws ("Permit (required)"), so the permit is chosen
    // instead of the selection being skipped. The header comment's "an expiry input" is updated to match. Every other step and assertion is
    // unchanged (the permit number, the saved number on screen, the permit Current through the API, the start, and the rest of the chain).
    const kind = permitForm.getByLabel(/^Permit( type| \(required\))?$/);
    // Run 12 RF (disclosed amendment, r1b-b): the silent skip of a missing permit select (if (await kind.count()) ...) is replaced by an
    // assertion that exactly one permit select is present before it is chosen, so a renamed or missing select fails here instead of the
    // permit being saved without a type. Every other step and assertion is unchanged.
    await expect(kind, 'r1b-b: the Add permit dialog has exactly one permit select').toHaveCount(1);
    await kind.selectOption({ label: j.permitName });
    await permitForm.getByLabel(/^Permit number/).fill('HW-0098');
    await expect(permitForm.getByLabel(/^(Issued|Expires|Valid to|Expiry)/), 'K773: no client time inputs; the server sets the times').toHaveCount(0);
    await permitForm.getByRole('button', { name: /^(Save|Add)( permit)?$/ }).click();
    await expect(main(t).getByText('HW-0098').first()).toBeVisible();
    await expect.poll(async () => ((await view(t, j.id)).safety?.permits ?? []).map((p) => p.status)).toContain('current');
    await main(t).getByRole('button', { name: /^Start work$/ }).first().click();
    await expect.poll(async () => (await view(t, j.id)).status).toBe('in_progress');
    await expect(main(t).getByText(/In progress/).first()).toBeVisible();

    // ---- steps: check, number (as typed), photo ----
    const check = stepBlock(t, STEP_CHECK);
    await check.getByRole('radio', { name: /^Pass/ }).check();
    await saveIfOffered(check);
    await expect.poll(async () => (await stepState(t, j.id, STEP_CHECK)).result).toBe('passed');

    const number = stepBlock(t, STEP_NUMBER);
    await number.getByRole('textbox').first().fill('7.125');
    await number.getByRole('textbox').first().blur();
    await saveIfOffered(number);
    await expect.poll(async () => (await stepState(t, j.id, STEP_NUMBER)).value).toBe('7.125');
    await expect(number.getByText(/bar/).first()).toBeVisible();

    const photo = stepBlock(t, STEP_PHOTO);
    await photo.locator('input[type="file"]').first().setInputFiles({ name: 'seal.jpg', mimeType: 'image/jpeg', buffer: jpeg() });
    await expect(photo.getByText(/seal\.jpg|1 photo/).first()).toBeVisible();
    await saveIfOffered(photo);
    await expect.poll(async () => (await stepState(t, j.id, STEP_PHOTO)).result).not.toBe('pending');

    // ---- the signature step through the dialog (personal device, simple level: confirm) ----
    const sign = stepBlock(t, STEP_SIGN);
    await sign.getByRole('button', { name: /^Sign/ }).click();
    const dialog = t.getByRole('dialog');
    await expect(dialog.locator('form[data-ww-form="sig-dialog"]')).toBeVisible();
    await expect(dialog.getByText(/Meaning/).first()).toBeVisible();
    await expect(dialog.getByText(TECH.name).first()).toBeVisible();
    await dialog.getByRole('button', { name: /^Sign$/ }).click();
    await expect(dialog).toBeHidden();
    await expect(sign.getByText(TECH.name).first()).toBeVisible();
    await expect.poll(async () => (await stepState(t, j.id, STEP_SIGN)).signed).toBe(true);

    // ---- the sticky bar's next action: Mark complete (R6a F99/F103, disclosed edit: it opens the closeout sheet; the finding is chosen
    // explicitly when not prefilled; Confirm completes - on a personal device at the simple level Confirm is the signature, and the
    // signature dialog is answered only when the policy asks for it) ----
    await t.getByRole('button', { name: /^Mark complete(d)?$/i }).last().click();
    const sheet = t.locator('form[data-ww-form="wom-closeout"]').first();
    await expect(sheet).toBeVisible();
    const nothingFound = sheet.getByRole('radio', { name: /^Nothing found/ });
    if ((await nothingFound.count()) && !(await nothingFound.first().isChecked())) await nothingFound.first().check();
    await sheet.getByRole('button', { name: /^Confirm$/ }).click();
    const sigAsked = t.getByRole('dialog').filter({ has: t.locator('form[data-ww-form="sig-dialog"]') });
    await expect(sigAsked.or(main(t).getByText(/Completed/).first())).toBeVisible();
    if (await sigAsked.isVisible()) await sigAsked.getByRole('button', { name: /^Sign$/ }).click();
    await expect.poll(async () => (await view(t, j.id)).status).toBe('completed');
    await expect(main(t).getByText(/Completed/).first()).toBeVisible();
  } finally {
    await toni.ctx.close();
  }
});

// ================================================================================================ @phone

test('@phone MOB-26-AC1/AC3: at 320 px My work lists the assigned job in a large row with no sideways scroll and 44 px targets', async ({ page, browser }) => {
  test.setTimeout(240_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const j = await job(page, `${stamp}p1`, `E2E R4b phone list ${stamp}`, { assignTo: await userId(page, TECH.name), permit: false });
  const toni = await as(browser, TECH, 320);
  try {
    await toni.page.goto('/work/my');
    await expect(toni.page.getByRole('heading', { level: 1, name: 'My work' })).toBeVisible();
    await tab(toni.page, ASSIGNED).click();
    await expect(row(toni.page, j.title)).toBeVisible();
    await expect(row(toni.page, j.title)).toContainText(j.number);
    await fitsWidth(toni.page, 'My work at 320 px');
    await tapTargets(toni.page, 'My work at 320 px');
  } finally {
    await toni.ctx.close();
  }
});

test('@phone WOM-16-AC5/MOB-26-AC3: at 320 px the execute screen shows asset, location, problem and safety state on the first screen, no sideways scroll, 44 px targets', async ({ page, browser }) => {
  test.setTimeout(240_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const j = await job(page, `${stamp}p2`, `E2E R4b phone execute ${stamp}`, { assignTo: await userId(page, TECH.name) });
  const toni = await as(browser, TECH, 320);
  try {
    const t = toni.page;
    await t.goto(`/work/${j.id}`);
    await expect(main(t).getByText(PROBLEM).first()).toBeVisible();
    for (const [what, l] of [
      ['asset', main(t).getByText('CWP-01').first()],
      ['location', main(t).getByText(/Pump room/).first()],
      ['problem', main(t).getByText(PROBLEM).first()],
      ['safety state', main(t).getByText(/Safety/).first()],
    ] as const) {
      await expect(l, `${what} on the first screen at 320 x 640`).toBeInViewport();
    }
    await fitsWidth(t, 'execute at 320 px');
    await tapTargets(t, 'execute at 320 px');
  } finally {
    await toni.ctx.close();
  }
});

test('@phone F66/D6: at 320 px a HEIC photo is refused with the JPEG/PNG message and the photo step stays pending', async ({ page, browser }) => {
  test.setTimeout(240_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const j = await job(page, `${stamp}p3`, `E2E R4b phone heic ${stamp}`, { assignTo: await userId(page, TECH.name), stepsOnly: [step('photo', STEP_PHOTO, { minCount: 1 })] });
  const toni = await as(browser, TECH, 320);
  try {
    const t = toni.page;
    await startViaApi(t, j);
    await t.goto(`/work/${j.id}`);
    const photo = stepBlock(t, STEP_PHOTO);
    await photo.locator('input[type="file"]').first().setInputFiles({ name: 'IMG_0412.heic', mimeType: 'image/heic', buffer: heic() });
    await expect(t.getByText(PHOTO_MESSAGE).first()).toBeVisible();
    expect((await stepState(t, j.id, STEP_PHOTO)).result).toBe('pending');
    await fitsWidth(t, 'execute with the photo refusal at 320 px');
  } finally {
    await toni.ctx.close();
  }
});

// ================================================================================================ negative (second category)

test('negative WOM-27: Start work before acknowledging the safety panel is refused naming the acknowledgement and the order stays Approved', async ({ page, browser }) => {
  test.setTimeout(240_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const j = await job(page, `${stamp}n1`, `E2E R4b start negative ${stamp}`, { assignTo: await userId(page, TECH.name), permit: false });
  const toni = await as(browser, TECH);
  try {
    const t = toni.page;
    await t.goto(`/work/${j.id}`);
    await expect(main(t).getByRole('heading', { name: /Safety panel/ })).toBeVisible();
    await main(t).getByRole('button', { name: /^Start work$/ }).first().click();
    await expect(t.getByRole('alert').filter({ hasText: /read|acknowledg/i }).first()).toBeVisible();
    expect((await view(t, j.id)).status).toBe('approved');
    expect((await view(t, j.id)).safety?.acknowledged ?? false).toBe(false);
  } finally {
    await toni.ctx.close();
  }
});

test('negative WOM-25-AC2: on a shared device the signature dialog asks for the password and a wrong one is refused with nothing signed', async ({ page, browser }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const j = await job(page, `${stamp}n2`, `E2E R4b shared sign negative ${stamp}`, {
    assignTo: await userId(page, TECH.name), permit: false, stepsOnly: [step('signature', STEP_SIGN, { meaning: 'Completed' })],
  });
  const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL });
  const t = await ctx.newPage();
  try {
    await signInShared(t, TECH);
    await startViaApi(t, j);
    await t.goto(`/work/${j.id}`);
    const sign = stepBlock(t, STEP_SIGN);
    await sign.getByRole('button', { name: /^Sign/ }).click();
    const dialog = t.getByRole('dialog');
    const secret = dialog.getByLabel(/^(Your password or PIN|Password)/);
    await expect(secret).toBeVisible();
    await secret.fill('Definitely-not-the-password-1!');
    await dialog.getByRole('button', { name: /^Sign$/ }).click();
    await expect(t.getByText(/not accepted|not recognized|did not match/i).first()).toBeVisible();
    expect((await stepState(t, j.id, STEP_SIGN)).signed).toBe(false);
    const res = await apiJson<{ items?: unknown[] }>(t, 'GET', `/api/v1/work-orders/${j.id}/steps`);
    expect(JSON.stringify(res.body)).not.toContain('Definitely-not-the-password-1!');
  } finally {
    await ctx.close();
  }
});
