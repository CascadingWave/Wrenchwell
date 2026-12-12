// Run 8 EVIDENCE ROUND W6-E1 (QA Engineer, K8-107): downloads (MOB-06), LIVE on the REAL screens.
//   E1-20 MOB-06-AC1: My day opened OFFLINE (the W4b-2 re-open path: Sign out -> sign in with the my-day call unanswered ->
//         offline) reads the full "Downloaded through D Mon, last updated HH:MM" line.
//   E1-21 MOB-06-AC2: a work order document (a PDF attached by the office, not marked for offline) opened OFFLINE -> the row
//         reads "Not downloaded. Connect to load it." and the document screen "Not downloaded: connect to load this document"
//         with the file name - never an empty page.
//   E1-22 MOB-06-AC3 (within the limit): Settings -> Downloads -> "Download more work" -> "<n> more days will download at the
//         next sync" and the usage line "<used> of <limit> MB used". The "Limit reached: 4 of 7 days added" branch needs the
//         device store within a day's download of the limit (server floor 50 MB, K8-94 (2)) - not producible on the web
//         target; it stays Jest (r5fix-mob06), disclosed.
import { expect, test } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, items, mobileSignInAsync, warmRoutesAsync } from './support-w1';
import { expectMyDayAsync, heading, openOrderFromMyDayAsync, retireOrderAsync, tapAsync, tapTabAsync, vis } from './support-w2';
import { seededAssetAsync, w4bOrderAsync } from './support-w4b';
import { setUpAsync, techOnMyDayAsync, tabAsync } from './support-w6e1';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

const Pdf = Buffer.from('%PDF-1.4\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj 2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj 3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]>>endobj\ntrailer<</Root 1 0 R>>\n%%EOF\n');

test('E1-20..22 MOB-06-AC1/AC2/AC3: downloaded-through offline, a document not downloaded, Download more', async ({ page, context, browser }) => {
  test.setTimeout(480_000);
  const { admin, techId } = await setUpAsync(browser);
  const stamp = Date.now();
  const asset = await seededAssetAsync(admin.api);
  const order = await w4bOrderAsync(admin.api, [techId], `W6E1 docs ${stamp}`, { assetId: asset.id, locationId: asset.locationId });
  const fileName = `W6E1-manual-${stamp}.pdf`;
  const page2 = await admin.ctx.newPage();
  const xsrf = (await admin.ctx.cookies()).find(c => c.name === 'XSRF-TOKEN')?.value ?? '';
  const up = await page2.request.post(`http://127.0.0.1:4430/api/v1/work-orders/${order.id}/attachments`, {
    headers: { 'X-XSRF-TOKEN': xsrf }, multipart: { file: { name: fileName, mimeType: 'application/pdf', buffer: Pdf } },
  });
  expect(up.status(), `precondition: the office attaches a PDF: ${await up.text()}`).toBeLessThan(300);
  try {
    await techOnMyDayAsync(page);
    // AC3 online: Downloads -> Download more work
    await tabAsync(page, 'Settings');
    await tapAsync(page, 'Downloads', 'scr-mob-settings "Downloads"');
    await expect(vis(page.getByText(/^\d+ of \d+ MB used$/)), 'the usage line').toBeVisible({ timeout: 20_000 });
    await vis(page.getByRole('button', { name: 'Download more work', exact: true })).click();
    await expect(vis(page.getByText(/^(\d+ more days will download at the next sync|Limit reached: \d+ of 7 days added)$/)), 'MOB-06-AC3: the answer to Download more').toBeVisible({ timeout: 10_000 });
    console.log(`[evidence] download answer: ${await vis(page.getByText(/more days will download|Limit reached/)).innerText()}`);

    // download, then re-open offline (W4b-2 path)
    await tabAsync(page, 'Sync');
    await vis(page.getByText('Sync now', { exact: true })).click();
    await page.waitForTimeout(10_000);
    // the web export loads a screen's code on its first visit: the detail and document routes are warmed ONLINE by the
    // harness (support-w1 warmRoutesAsync, not taps - a native bundle holds every screen), ending back on My day
    const atts = items<{ id: string; fileName: string }>((await admin.api<unknown>('GET', `/api/v1/work-orders/${order.id}/attachments`)).body);
    const doc = atts.find(x => x.fileName === fileName);
    expect(doc, 'the attachment id').toBeTruthy();
    await tabAsync(page, 'My day');
    await warmRoutesAsync(page, [`/wo/${order.id}`, `/wo/${order.id}/doc/${doc!.id}`], '/my-day');
    await expectMyDayAsync(page);
    await tabAsync(page, 'Settings');
    await vis(page.getByRole('button', { name: 'Sign out', exact: true })).click();
    await expect(vis(page.getByTestId('ww-sign-in'))).toBeVisible({ timeout: 20_000 });
    await page.route('**/api/v1/scheduling/my-day', r => r.abort('internetdisconnected'));
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await context.setOffline(true);

    // AC1
    const line = vis(page.getByText(/^Downloaded through \d{1,2} [A-Z][a-z]{2}, last updated \d{2}:\d{2}$/));
    await expect(line, 'MOB-06-AC1: "Downloaded through 18 Nov, last updated 07:12"').toBeVisible({ timeout: 30_000 });
    console.log(`[evidence] My day offline: ${await line.innerText()}`);

    // AC2
    await openOrderFromMyDayAsync(page, order.number);
    const row = vis(page.getByRole('button', { name: new RegExp(fileName.replace(/[.]/g, '\\.')) }));
    await expect(row).toBeVisible({ timeout: 20_000 });
    await expect(row, 'MOB-06-AC2: the row says it is not on the device').toContainText('Not downloaded. Connect to load it.');
    await row.click();
    await expect(vis(page.getByText('Not downloaded: connect to load this document', { exact: true })), 'MOB-06-AC2: the document screen').toBeVisible({ timeout: 20_000 });
    await expect(vis(page.getByText(fileName, { exact: true })), 'with the file name').toBeVisible();
  } finally {
    await page.unroute('**/api/v1/scheduling/my-day').catch(() => undefined);
    await context.setOffline(false).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
