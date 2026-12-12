import { Locator, Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { fitsWidth } from './support-r2b';
import { cwp01 } from './support-r4a';
import { ADMIN, TECH, as, main, userId } from './support-r4b';
import { section, startViaApi } from './support-r5a';
import {
  NOT_AVAILABLE, PARTS_NOT_INCLUDED, addTimeViaApi, assetDetail, asPerson, checkOnlyTemplate, closeoutForm, closeoutView, cost, countPointers, missingList, orderOn,
  pickFirst, pointerDowns, sigDialog, supervisor, usd, woView,
} from './support-r6a';

// Run 3 round R6a on the live stack (scripts/dev/stack.ps1), seeded organization acme: Avery Admin creates the orders through the API
// (so the creator rule keeps Avery from verifying), Toni Tech (technician) completes them on the closeout screen, an invited
// Supervisor/Approver (Sid, set up once per run through the invitation wizard: acme has no supervisor in the dev seed) verifies.
// WOM-20 failure data, WOM-28/29 verification and separation, WOM-47 out of service and return to service, WOM-18 cost panel,
// MOB-24 3-tap routine closeout.
//   1. chained happy path (RV watch-run): Toni opens the corrective order, taps Mark complete, the closeout asks for failure data, Toni
//      chooses Found something, what was done and the five failure fields (Unknown failure time), confirms and signs -> Completed
//      (out-of-band: status completed, the failure picks on the round). Avery recorded time on the order and opens the verify page:
//      "You may not verify" with the reason, no Verify and close. Sid opens it: "You may verify", Verify and close, signs -> Closed.
//      Avery opens the detail's cost panel: the labour figure the API reports, parts "Not available", "Parts not included".
//   2. out of service: on a safety-critical planned order Toni takes CWP-01 out of service with a reason (asset out_of_service through
//      the API), completes; Sid's verify page says the signature also returns the asset to service; Sid verifies -> asset in_service.
//   @phone (320 x 640 set explicitly, touch): the 3-tap routine closeout on a routine order from a template: tap 1 "Nothing found - all
//      steps pass", tap 2 "Mark complete" (the bottom sheet, prefilled, no failure fields, one column, no sideways scroll), tap 3
//      "Confirm" -> Completed. The harness counts the taps it issues and prints "MOB-24 taps: N"; N must be 3 (measured, never claimed
//      practitioner-validated, R-14).
// Negative (second category, excluded from the RV watch-run): Mark complete -> Confirm on a corrective order without failure data
// lists what is missing in words and nothing completes (out-of-band: status in_progress, no round).
// Selectors: design/ui-spec/scr-wom-closeout.html (form data-ww-form "wom-closeout", "What was done", "Observed failure", "Cause",
// "Mechanism", Mark Completed), scr-wom-verify.html (form "wom-verify", "Verify and close", "You cannot verify work you completed"),
// scr-sig-dialog.html (form "sig-dialog", "Sign"); contract F99/F100 for what the mockups do not draw. QA assumptions: the finding is a
// radio group with "Nothing found" and "Found something"; the failure fields are selects labelled "Observed failure", "Cause",
// "Failed component", "How detected", "Remedy" with a checkbox "Unknown" for the failure time; the closeout's primary action is "Confirm"
// (or "Mark complete(d)"); the verify page's separation panel says "You may verify" or "You may not verify" / "You cannot verify";
// "Take asset out of service" opens a dialog with a "Reason" select and a "Take out of service" (or "Save") button; the cost panel is a
// region or tab named "Cost" (or "Time and cost") with rows Labour/Labor, Parts, Other, Total.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);

async function confirmCloseout(page: Page): Promise<void> {
  const form = closeoutForm(page);
  await form.getByRole('button', { name: /^(Confirm|Mark complete(d)?)$/i }).last().click();
}

async function signInDialog(page: Page): Promise<void> {
  const dialog = sigDialog(page);
  await expect(dialog).toBeVisible();
  await dialog.getByRole('button', { name: /^Sign$/ }).click();
  await expect(dialog).toBeHidden();
}

// ================================================================================================ 1. chained happy path

test('WOM-20/28/29/18 chain: corrective closeout with failure data -> a helper may not verify -> an independent supervisor verifies and closes -> cost panel', async ({ page, browser }) => {
  test.setTimeout(480_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const toniId = await userId(page, TECH.name);
  const sid = await supervisor(page, browser, stamp);
  const o = await orderOn(page, `E2E R6a seal repair ${stamp}`, toniId, { typeCode: 'corrective' });
  // a plain corrective order on CWP-01 needs no verifier (spec 6.2 row 5); Sid (not the requester) flags it safety-relevant so a
  // different person must verify (row 1) - the subject of this chain (disclosed set-up edit, R6a E2E)
  {
    const sp = await asPerson(browser, sid);
    try {
      const v = await apiJson<{ rowVersion: number }>(sp.page, 'GET', `/api/v1/work-orders/${o.id}`);
      const flagged = await apiJson(sp.page, 'POST', `/api/v1/work-orders/${o.id}/safety-flag`, { flag: true, reason: 'E2E: needs verification by a different person', rowVersion: v.body.rowVersion });
      expect(flagged.status, JSON.stringify(flagged.body)).toBe(200);
    } finally {
      await sp.ctx.close();
    }
  }
  const toni = await as(browser, TECH);
  try {
    const t = toni.page;
    await startViaApi(t, o.id);

    // ---- Toni: Mark complete opens the closeout; the failure section is there (breakdown level) ----
    await t.goto(`/work/${o.id}`);
    await t.getByRole('button', { name: /^Mark complete(d)?$/i }).last().click();
    const form = closeoutForm(t);
    await expect(form).toBeVisible();
    await form.getByRole('radio', { name: /^Found something/ }).check();
    await form.getByLabel(/^What was done/).fill('Replaced the drive end seal; leak test passed at 6 bar');
    const picked: string[] = [];
    for (const label of [/^Observed failure/, /^Cause/, /^Failed component/, /^How detected/, /^Remedy/]) {
      picked.push(await pickFirst(form.getByLabel(label).first()));
    }
    await form.getByRole('checkbox', { name: /Unknown/ }).first().check();
    await confirmCloseout(t);
    await signInDialog(t);
    await expect.poll(async () => (await woView(page, o.id)).status).toBe('completed');
    const round = (await closeoutView(page, o.id)).current;
    expect(round?.finding).toBe('found');
    await expect(main(t).getByText(/Completed/).first()).toBeVisible();

    // ---- Avery recorded time on the order: the verify page says Avery may not verify, with the reason; no Verify and close ----
    await addTimeViaApi(page, o.id, 0.5);
    await page.goto(`/work-orders/${o.id}/verify`);
    await expect(page.getByRole('heading', { level: 1, name: /^Verify/ })).toBeVisible();
    await expect(main(page).getByText(/You may not verify|You cannot verify/).first()).toBeVisible();
    await expect(main(page).getByRole('button', { name: /^Verify and close$/ })).toHaveCount(0);
    for (const p of picked) await expect(main(page).getByText(p).first()).toBeVisible(); // the completion data the verifier reviews

    // ---- Sid (independent) verifies and closes with a signature ----
    const s = await asPerson(browser, sid);
    try {
      await s.page.goto(`/work-orders/${o.id}/verify`);
      await expect(main(s.page).getByText(/You may verify/).first()).toBeVisible();
      await main(s.page).getByRole('button', { name: /^Verify and close$/ }).click();
      await signInDialog(s.page);
      await expect.poll(async () => (await woView(page, o.id)).status).toBe('closed');
      await expect(s.page.getByText(/Closed/).first()).toBeVisible();
    } finally {
      await s.ctx.close();
    }

    // ---- Avery's cost panel: labour as the API reports it, parts Not available, the total excludes parts ----
    const c = await cost(page, o.id);
    await page.goto(`/work-orders/${o.id}`);
    const panel = await section(page, /^(Time and cost|Cost)/);
    await expect(panel.getByText(NOT_AVAILABLE).first()).toBeVisible();
    await expect(panel.getByText(PARTS_NOT_INCLUDED).first()).toBeVisible();
    await expect(panel.getByText(/^Labou?r/).first()).toBeVisible();
    if (typeof c.laborCost === 'number') await expect(panel.getByText(usd(c.laborCost)).first()).toBeVisible();
    if ((c.entriesWithoutRate ?? 0) > 0) await expect(panel.getByText(/without a rate/).first()).toBeVisible();
    await expect(panel.getByText(/\$0\.00/).filter({ hasText: /Parts/ })).toHaveCount(0);
  } finally {
    await toni.ctx.close();
  }
});

// ================================================================================================ 2. out of service -> verify returns to service

test('WOM-47 chain: take CWP-01 out of service with a reason -> complete -> the independent verifier signs and the asset is back in service', async ({ page, browser }) => {
  test.setTimeout(420_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const toniId = await userId(page, TECH.name);
  const sid = await supervisor(page, browser, stamp);
  const asset = await cwp01(page);
  const o = await orderOn(page, `E2E R6a out of service ${stamp}`, toniId, { typeCode: 'safety_critical', plannedWork: true });
  const toni = await as(browser, TECH);
  try {
    const t = toni.page;
    await startViaApi(t, o.id);
    await t.goto(`/work/${o.id}`);

    // ---- out of service: the reason is chosen from the list ----
    await main(t).getByRole('button', { name: /^Take asset out of service/ }).first().click();
    const dialog = t.getByRole('dialog').last();
    await pickFirst(dialog.getByLabel(/^Reason/));
    await dialog.getByRole('button', { name: /^(Take out of service|Save|Confirm)$/ }).click();
    await expect.poll(async () => (await assetDetail(page, asset.id)).status).toBe('out_of_service');
    await expect(main(t).getByText(/Out of service/i).first()).toBeVisible();

    // ---- complete (safety-critical, planned: no failure data; a separate verifier) ----
    await t.getByRole('button', { name: /^Mark complete(d)?$/i }).last().click();
    const form = closeoutForm(t);
    await form.getByRole('radio', { name: /^Found something/ }).check();
    await form.getByLabel(/^What was done/).fill('Relief valve reseated and tested');
    await confirmCloseout(t);
    await signInDialog(t);
    await expect.poll(async () => (await woView(page, o.id)).status).toBe('completed');
    expect((await assetDetail(page, asset.id)).status).toBe('out_of_service');

    // ---- Sid verifies: the panel says the signature returns the asset to service ----
    const s = await asPerson(browser, sid);
    try {
      await s.page.goto(`/work-orders/${o.id}/verify`);
      await expect(main(s.page).getByText(/Returned to service|return(s)? the asset to service/i).first()).toBeVisible();
      // Developer fix (Run 13 R3, FL19, disclosed): the overdue regulated items are evaluated now; an order with none says "None overdue"
      await expect(main(s.page).getByText('None overdue').first()).toBeVisible();
      await main(s.page).getByRole('button', { name: /^Verify and close$/ }).click();
      await signInDialog(s.page);
      await expect.poll(async () => (await assetDetail(page, asset.id)).status).toBe('in_service');
      expect((await woView(page, o.id)).status).toBe('closed');
    } finally {
      await s.ctx.close();
    }
  } finally {
    // never leave CWP-01 out of service for the next spec (through the sign-off path only)
    if ((await assetDetail(page, asset.id)).status === 'out_of_service') {
      await apiJson(page, 'POST', `/api/v1/work-orders/${o.id}/return-to-service`, { assetId: asset.id, signature: { meaning: 'Returned to service' } });
    }
    await toni.ctx.close();
  }
});

// ================================================================================================ @phone: MOB-24 3 taps

test('@phone MOB-24-AC1 / WOM-03-AC5: at 320 x 640 a routine order from a template completes in 3 taps (Nothing found, Mark complete, Confirm), no failure fields, no sideways scroll', async ({ page, browser }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const toniId = await userId(page, TECH.name);
  const template = await checkOnlyTemplate(page, `E2E R6a monthly pump check ${stamp}`, ['Coupling guard in place', 'No leaks at the seal']);
  const o = await orderOn(page, `E2E R6a routine 3-tap ${stamp}`, toniId, { typeCode: 'routine_pm', template });
  expect((await woView(page, o.id)).status).toBe('approved'); // the start is implicit (F99)

  const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL, viewport: { width: 320, height: 640 }, hasTouch: true, isMobile: true });
  const t = await ctx.newPage();
  await countPointers(t);
  await signIn(t, 'acme', TECH.email, TECH.name);
  try {
    // ---- "open work order": the execute screen, loaded (navigation is not a tap) ----
    await t.goto(`/work/${o.id}`);
    await expect(main(t).getByRole('button', { name: /^Nothing found/ }).first()).toBeVisible();
    await fitsWidth(t, 'execute at 320');
    const before = await pointerDowns(t);
    let taps = 0;
    const tap = async (name: RegExp, scope: Page | Locator = main(t)) => {
      taps += 1;
      await scope.getByRole('button', { name }).last().tap();
    };

    await tap(/^Nothing found/); // tap 1: the explicit finding for every pass/fail step (and the implicit start)
    await expect.poll(async () => (await woView(page, o.id)).status).toBe('in_progress');
    await tap(/^Mark complete(d)?$/i, t); // tap 2: opens the closeout bottom sheet, prefilled
    const sheet = closeoutForm(t);
    await expect(sheet).toBeVisible();
    await expect(sheet.getByLabel(/^(Observed failure|Cause|Failed component|How detected|Remedy)/)).toHaveCount(0); // WOM-03-AC5 / WOM-20-AC2
    await fitsWidth(t, 'closeout sheet at 320');
    expect((await woView(page, o.id)).status).toBe('in_progress'); // nothing completes without the explicit Confirm (MOB-24-AC3)
    await tap(/^Confirm$/, t.locator('form[data-ww-form="wom-closeout"]')); // tap 3: the simple signature on a personal device

    await expect.poll(async () => (await woView(page, o.id)).status).toBe('completed');
    const pointers = (await pointerDowns(t)) - before;
    console.log(`MOB-24 taps: ${taps}`);
    console.log(`MOB-24 pointer-down events seen by the page: ${pointers} (measured by the harness at 320 px; not practitioner-validated)`);
    test.info().annotations.push({ type: 'MOB-24', description: `taps: ${taps}` });
    expect(taps).toBe(3);
    expect((await closeoutView(page, o.id)).current?.finding).toBe('nothing_found');
    await expect(main(t).getByText(/Completed/).first()).toBeVisible();
  } finally {
    await ctx.close();
  }
});

// ================================================================================================ negative (excluded from the RV watch-run)

test('negative WOM-20-AC1 / MOB-24-AC2: Mark complete -> Confirm on a corrective order without failure data lists what is missing and nothing completes', async ({ page, browser }) => {
  test.setTimeout(240_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const toniId = await userId(page, TECH.name);
  const o = await orderOn(page, `E2E R6a missing failure data ${stamp}`, toniId, { typeCode: 'corrective' });
  const toni = await as(browser, TECH);
  try {
    const t = toni.page;
    await startViaApi(t, o.id);
    await t.goto(`/work/${o.id}`);
    await t.getByRole('button', { name: /^Mark complete(d)?$/i }).last().click();
    const form = closeoutForm(t);
    await expect(form).toBeVisible();
    await form.getByRole('radio', { name: /^Found something/ }).check();
    await form.getByLabel(/^What was done/).fill('Seal replaced');
    await confirmCloseout(t);

    const missing = missingList(t);
    await expect(missing).toBeVisible();
    for (const word of [/Observed failure/i, /Cause/i, /Failed component/i, /How detected/i, /Remedy/i]) await expect(missing.getByText(word).first()).toBeVisible();
    await expect(sigDialog(t)).toHaveCount(0);
    expect((await woView(page, o.id)).status).toBe('in_progress');
    expect((await closeoutView(page, o.id)).current ?? null).toBeNull();
  } finally {
    await toni.ctx.close();
  }
});
