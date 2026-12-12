import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { fitsWidth } from './support-r2b';
import { cwp01 } from './support-r4a';
import { ADMIN, TECH, as, heic, jpeg, main, tapTargets, userId, view } from './support-r4b';
import { NOT_TRACKED, PARTS_NOTICE, attachments, daysAgo, dialogForm, downtime, order, partLines, section, startViaApi, time } from './support-r5a';

// Run 3 round R5a on the live stack, seeded organization acme: Avery Admin (administrator; acts as planner and supervisor) sets up an
// Approved order on CWP-01 at North Plant (estimate 4 h) assigned to Toni Tech (technician at North Plant), who works it on
// scr-wom-execute (/work/:id). WOM-17 time, WOM-19 downtime, WOM-21/22 parts placeholder, WOM-23 photos, MOB-09 corrections,
// WOM-16 AC4 asset history.
//   1. chained happy path (RV watch-run): Toni opens the order, taps Start work, starts the timer (elapsed shows), stops it after a
//      minute, adds 6 h by hand two days back with a late-entry reason (scr-wom-time-add dialog), marks the asset down (reason from
//      the list, start now) and then up, adds a part line (the panel says stock is not tracked; availability "Not tracked"), uploads
//      a JPEG labelled Before, and sees a HEIC refused with the D6 message. Avery opens the detail (/work-orders/:id): estimate 4,
//      actual about 6, variance +2; the merged downtime of CWP-01; corrects Toni's 6 h entry to 5 h with a reason; Toni reloads and
//      sees both values. Every step is checked out-of-band through the API.
//   @phone (320 x 640): the execute sections (Time, Downtime, Parts, Photos, Asset history) with no sideways scroll and 44 px targets.
// Negative (second category, excluded from the RV watch-run): Add time with 0 hours shows the error and stores nothing; Add part with
// no description shows the error and stores nothing.
// Selectors (QA assumptions where the mockups do not draw R5a, contract F75): each section is a region (section + heading) or a tab
// named Time, Downtime, Parts, Photos, Asset history; buttons "Start timer", "Stop" (or "Stop timer"), "Add time", "Asset is down"
// (or "Asset down"), "Asset is up" / "Back in service", "Add part", "Correct" (or "Correct time"); dialogs carry the contract's
// data-ww-form keys (wom-time-add, wom-downtime, wom-part-line, wom-time-correct) with labels Date, Hours, Late-entry reason,
// Reason, Description, Quantity; the photo label is a select "Label" or radios Before/After; scr-wom-time-add's labels per its mockup.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const PHOTO_MESSAGE = 'Photos must be JPEG or PNG. Set the phone camera to Most Compatible.';

async function save(form: ReturnType<typeof dialogForm>, name: RegExp): Promise<void> {
  await form.getByRole('button', { name }).last().click();
}

async function setPhotoLabel(photos: ReturnType<Page['locator']>, label: 'Before' | 'After'): Promise<void> {
  const radio = photos.getByRole('radio', { name: new RegExp(`^${label}`) });
  if (await radio.count()) { await radio.first().check(); return; }
  await photos.getByLabel(/^Label/).selectOption({ label });
}

// ================================================================================================ 1. chained happy path

test('WOM-17/19/21/23 + MOB-09 chain: start work -> timer -> add time late -> asset down and up -> part line -> photo -> HEIC refused -> planner sees totals and downtime -> supervisor corrects -> technician sees both values', async ({ page, browser }) => {
  test.setTimeout(480_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const o = await order(page, `E2E R5a seal job ${stamp}`, await userId(page, TECH.name));
  const asset = await cwp01(page);
  const toni = await as(browser, TECH);
  try {
    const t = toni.page;
    await t.goto(`/work/${o.id}`);
    await main(t).getByRole('button', { name: /^Start work$/ }).first().click();
    await expect.poll(async () => (await view(page, o.id)).status).toBe('in_progress');

    // ---- timer: start, elapsed from the server, stop after a minute (duration > 0) ----
    const timeSec = await section(t, /^Time/);
    await timeSec.getByRole('button', { name: /^Start timer/ }).click();
    await expect.poll(async () => (await time(t, o.id)).entries.filter((e) => e.state === 'running').length).toBe(1);
    await expect(timeSec.getByText(/\d+:\d{2}:\d{2}/).first()).toBeVisible();
    await t.waitForTimeout(61_000);
    await timeSec.getByRole('button', { name: /^Stop( timer)?$/ }).click();
    await expect.poll(async () => (await time(t, o.id)).entries.filter((e) => e.state === 'stopped').length).toBe(1);

    // ---- Add time by hand: 6 h two days back needs the late-entry reason ----
    await timeSec.getByRole('button', { name: /^Add time/ }).first().click();
    const add = dialogForm(t, 'wom-time-add');
    await expect(add).toBeVisible();
    await add.getByLabel(/^Date/).fill(daysAgo(2));
    await add.getByLabel(/^Hours/).fill('6');
    await add.getByLabel(/^Late(-entry)? reason/).fill('Entered after the night shift');
    await save(add, /^(Add time|Save)$/);
    await expect(add).toBeHidden();
    await expect.poll(async () => (await time(t, o.id)).entries.some((e) => e.hours === 6 && e.lateEntry)).toBe(true);
    await expect(timeSec.getByText(/6(\.0+)?\s*h/).first()).toBeVisible();

    // ---- downtime: asset down (reason, default start now), then up ----
    const down = await section(t, /^Downtime/);
    await down.getByRole('button', { name: /^Asset (is )?down/ }).click();
    const dform = dialogForm(t, 'wom-downtime');
    await dform.getByLabel(/^Reason/).selectOption({ label: 'Breakdown' });
    await save(dform, /^(Save|Record)/);
    await expect(dform).toBeHidden();
    await expect.poll(async () => (await downtime(t, o.id, asset.id)).filter((i) => i.endedAt === null).length).toBe(1);
    await down.getByRole('button', { name: /^(Asset (is )?(back )?up|Back in service)/ }).click();
    const uform = dialogForm(t, 'wom-downtime');
    if (await uform.count()) await save(uform, /^(Save|Record)/);
    await expect.poll(async () => (await downtime(t, o.id, asset.id)).map((i) => i.endedAt !== null)).toEqual([true]);

    // ---- parts placeholder ----
    const parts = await section(t, /^Parts/);
    await expect(parts.getByText(PARTS_NOTICE)).toBeVisible();
    await parts.getByRole('button', { name: /^Add part/ }).click();
    const pform = dialogForm(t, 'wom-part-line');
    await pform.getByLabel(/^Description/).fill('Mechanical seal 35 mm');
    await pform.getByLabel(/^Quantity/).fill('1');
    await save(pform, /^(Add part|Save)$/);
    await expect(pform).toBeHidden();
    await expect(parts.getByText('Mechanical seal 35 mm')).toBeVisible();
    await expect(parts.getByText(NOT_TRACKED).first()).toBeVisible();
    await expect.poll(async () => (await partLines(t, o.id)).map((l) => l.description)).toEqual(['Mechanical seal 35 mm']);

    // ---- photos: a JPEG labelled Before attaches; a HEIC is refused with the D6 message ----
    const photos = await section(t, /^Photos/);
    await setPhotoLabel(photos, 'Before');
    await photos.locator('input[type="file"]').first().setInputFiles({ name: 'seal-before.jpg', mimeType: 'image/jpeg', buffer: jpeg() });
    await expect(photos.getByText(/seal-before\.jpg/).first()).toBeVisible();
    await expect(photos.getByText(/^Before$/).first()).toBeVisible();
    await expect.poll(async () => (await attachments(t, o.id)).map((a) => a.label)).toEqual(['before']);
    await photos.locator('input[type="file"]').first().setInputFiles({ name: 'IMG_0412.heic', mimeType: 'image/heic', buffer: heic() });
    await expect(t.getByText(PHOTO_MESSAGE).first()).toBeVisible();
    expect((await attachments(t, o.id)).length).toBe(1);

    // ---- the planner's detail: estimate vs actual, merged downtime ----
    await page.goto(`/work-orders/${o.id}`);
    const ptime = await section(page, /^Time/);
    await expect(ptime.getByText(/Estimate\s*4/).first()).toBeVisible();
    await expect(ptime.getByText(/\+2(\.0+)?\s*h/).first()).toBeVisible();
    const pdown = await section(page, /^Downtime|^Asset lines|^Assets/);
    await expect(pdown.getByText(asset.tag).first()).toBeVisible();

    // ---- the supervisor corrects Toni's 6 h entry to 5 h with a reason ----
    // the row's button names the person, the hours and the date ("Correct time: Toni Tech 6.00 h 2026-11-01"): an exact handle on the 6 h entry
    await ptime.getByRole('button', { name: new RegExp(`^Correct( time)?: ${TECH.name} 6(\\.0+)? h`) }).first().click();
    const cform = dialogForm(page, 'wom-time-correct');
    await cform.getByLabel(/^Hours/).fill('5');
    await cform.getByLabel(/^Reason/).fill('Travel time was included by mistake');
    await save(cform, /^(Save|Correct|File correction)/);
    await expect(cform).toBeHidden();
    await expect.poll(async () => (await time(page, o.id)).entries.find((e) => e.hours === 6)?.corrections?.length ?? 0).toBe(1);

    // ---- Toni sees both values ----
    await t.reload();
    const after = await section(t, /^Time/);
    await expect(after.getByText(/6(\.0+)?\s*h/).first()).toBeVisible();
    await expect(after.getByText(/5(\.0+)?\s*h/).first()).toBeVisible();
    await expect(after.getByText('Travel time was included by mistake').first()).toBeVisible();
  } finally {
    await toni.ctx.close();
  }
});

// ================================================================================================ @phone

test('@phone F75/WOM-16-AC5: at 320 px the execute screen shows Time, Downtime, Parts, Photos and Asset history with no sideways scroll and 44 px targets', async ({ page, browser }) => {
  test.setTimeout(240_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const o = await order(page, `E2E R5a phone ${stamp}`, await userId(page, TECH.name));
  const toni = await as(browser, TECH, 320);
  try {
    const t = toni.page;
    await startViaApi(t, o.id);
    await t.goto(`/work/${o.id}`);
    for (const name of [/^Time/, /^Downtime/, /^Parts/, /^Photos/, /^Asset history/]) await section(t, name);
    await expect(main(t).getByText(NOT_TRACKED).or(main(t).getByText(PARTS_NOTICE)).first()).toBeVisible();
    await fitsWidth(t, 'execute R5a sections at 320 px');
    await tapTargets(t, 'execute R5a sections at 320 px');
  } finally {
    await toni.ctx.close();
  }
});

// ================================================================================================ negative (second category)

test('negative WOM-17: Add time with 0 hours shows the error and stores nothing', async ({ page, browser }) => {
  test.setTimeout(240_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const o = await order(page, `E2E R5a time negative ${stamp}`, await userId(page, TECH.name));
  const toni = await as(browser, TECH);
  try {
    const t = toni.page;
    await startViaApi(t, o.id);
    await t.goto(`/work/${o.id}`);
    const timeSec = await section(t, /^Time/);
    await timeSec.getByRole('button', { name: /^Add time/ }).first().click();
    const add = dialogForm(t, 'wom-time-add');
    await add.getByLabel(/^Hours/).fill('0');
    await save(add, /^(Add time|Save)$/);
    await expect(add.getByText(/more than 0|between 0\.1/i).first()).toBeVisible();
    expect((await time(t, o.id)).entries.length).toBe(0);
  } finally {
    await toni.ctx.close();
  }
});

test('negative WOM-21/22: Add part with no description shows the error and stores nothing', async ({ page, browser }) => {
  test.setTimeout(240_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const o = await order(page, `E2E R5a part negative ${stamp}`, await userId(page, TECH.name));
  const toni = await as(browser, TECH);
  try {
    const t = toni.page;
    await startViaApi(t, o.id);
    await t.goto(`/work/${o.id}`);
    const parts = await section(t, /^Parts/);
    await parts.getByRole('button', { name: /^Add part/ }).click();
    const pform = dialogForm(t, 'wom-part-line');
    await pform.getByLabel(/^Quantity/).fill('2');
    await save(pform, /^(Add part|Save)$/);
    await expect(pform.getByText(/^Enter a description\.?$/).first()).toBeVisible(); // the error, not the field label
    await expect(pform).toBeVisible();
    expect((await partLines(t, o.id)).length).toBe(0);
  } finally {
    await toni.ctx.close();
  }
});
