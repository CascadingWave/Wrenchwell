import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';

// Round R5c on the live stack: on the seeded asset CWP-01 a document is added and revised, a warranty and a parts-list
// line are added through the forms, and the Cost section shows the work-order lines as "provided with work orders"
// (never 0). Values are asserted as visible text. The blocked path: an executable is refused at the file field and no
// document is stored (confirmed out of band through the API).

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const sidebar = (page: Page) => page.getByRole('navigation', { name: 'Main navigation' });
const pdf = (text: string) => Buffer.from(`%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\n% ${text}\ntrailer << /Root 1 0 R >>\n%%EOF\n`, 'ascii');

async function openAsset(page: Page, tag: string): Promise<string> {
  await sidebar(page).getByRole('link', { name: 'Assets', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Assets', level: 1 })).toBeVisible();
  await page.getByLabel(/^Search/).fill(tag);
  await page.getByLabel(/^Search/).press('Enter');
  await page.getByRole('link', { name: tag, exact: true }).click();
  await expect(page.getByRole('heading', { name: new RegExp(`^${tag} `), level: 1 })).toBeVisible();
  return new URL(page.url()).pathname.split('/').pop()!;
}

test('R5c happy path: add and revise a document, add a warranty and a part line, see the cost of ownership', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  await openAsset(page, 'CWP-01');
  const docs = page.locator('#t-documents');

  // ---- add a document through the form ----
  const title = `E2E datasheet ${stamp}`;
  await docs.getByRole('button', { name: 'Add document', exact: true }).click();
  await docs.getByLabel(/^Title/).fill(title);
  await docs.getByLabel(/^Category/).selectOption({ label: 'Manual' });
  await docs.getByLabel(/^File/).setInputFiles({ name: 'datasheet.pdf', mimeType: 'application/pdf', buffer: pdf(`rev 1 ${stamp}`) });
  await docs.getByRole('button', { name: 'Add document', exact: true }).click();
  await expect(docs.getByText('Document added.')).toBeVisible();
  const row = docs.getByRole('row').filter({ hasText: title }).first(); // the open document also shows its revisions row
  await expect(row).toContainText('Rev 1');
  await expect(row).toContainText('PDF');

  // ---- a new revision: both stay readable, the new one is current ----
  await row.getByRole('button', { name: `Add revision to ${title}` }).click();
  await docs.getByLabel(/^File/).setInputFiles({ name: 'datasheet-rev2.pdf', mimeType: 'application/pdf', buffer: pdf(`rev 2 ${stamp}`) });
  await docs.getByLabel(/^Revision note/).fill('Torque values corrected');
  await docs.getByRole('button', { name: 'Add revision', exact: true }).click();
  await expect(docs.getByText('Revision 2 added; earlier revisions stay readable.')).toBeVisible();
  await expect(docs.getByRole('row').filter({ hasText: title }).first()).toContainText('Rev 2 (Rev 1 readable)');
  await expect(docs.getByRole('link', { name: `Download revision 1 of ${title}` })).toBeVisible();
  await expect(docs.getByRole('link', { name: `Download revision 2 of ${title}` })).toBeVisible();

  // ---- a warranty ----
  const warranties = page.locator('#t-warranties');
  const provider = `E2E Warranty Co ${stamp}`;
  await warranties.getByRole('button', { name: 'Add warranty', exact: true }).click();
  await warranties.getByLabel(/^Provider/).fill(provider);
  await warranties.getByLabel(/^Start date/).fill('2026-01-01'); // r17-date-ok: a fixed date in the past (history), never compared with today
  await warranties.getByLabel(/^End date/).fill('2030-12-31');
  await warranties.getByLabel(/^Terms/).fill('Parts and labour');
  await warranties.getByLabel(title).check();
  await warranties.getByRole('button', { name: 'Add warranty', exact: true }).click();
  await expect(warranties.getByText('Warranty added.')).toBeVisible();
  const wrow = warranties.getByRole('row').filter({ hasText: provider });
  await expect(wrow).toContainText('2030-12-31');
  await expect(wrow).toContainText('Active');
  await expect(wrow).toContainText(title);

  // ---- a parts-list line: the part link says "none yet" ----
  const parts = page.locator('#t-partslist');
  const part = `E2E gasket ${stamp}`;
  await parts.getByRole('button', { name: 'Add part line', exact: true }).click();
  await parts.getByLabel(/^Part description/).fill(part);
  await parts.getByLabel(/^Quantity/).fill('2');
  await parts.getByRole('button', { name: 'Add part line', exact: true }).click();
  await expect(parts.getByText('Part line added.')).toBeVisible();
  await expect(parts.getByRole('row').filter({ hasText: part })).toContainText('none yet');

  // ---- cost of ownership: work-order lines are not zero ----
  const cost = page.locator('#t-cost');
  await expect(cost.getByTestId('cost-work_order_labor')).toContainText('Provided with work orders');
  await expect(cost.getByTestId('cost-purchase_cost')).toContainText('18,500.00');
  await expect(cost.getByTestId('cost-total')).toContainText('USD');
});

test('R5c blocked path: an executable is refused at the file field and nothing is stored', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  const assetId = await openAsset(page, 'CWP-01');
  const docs = page.locator('#t-documents');
  const title = `E2E installer ${stamp}`;
  await docs.getByRole('button', { name: 'Add document', exact: true }).click();
  await docs.getByLabel(/^Title/).fill(title);
  await docs.getByLabel(/^Category/).selectOption({ label: 'Manual' });
  await docs.getByLabel(/^File/).setInputFiles({ name: 'setup.exe', mimeType: 'application/x-msdownload', buffer: Buffer.from('MZ\x90\x00', 'latin1') });
  await docs.getByRole('button', { name: 'Add document', exact: true }).click();
  await expect(docs.getByText(/This file type is not accepted\. Allowed: PDF/)).toBeVisible();

  // the same file disguised as a PDF passes the client check and is refused by the server with its reason
  await docs.getByLabel(/^File/).setInputFiles({ name: 'setup.pdf', mimeType: 'application/pdf', buffer: Buffer.from('MZ\x90\x00', 'latin1') });
  await docs.getByRole('button', { name: 'Add document', exact: true }).click();
  await expect(docs.getByText('Executable files are not accepted.')).toBeVisible();

  const listed = await page.request.get(`/api/v1/assets/${assetId}/documents`);
  expect(listed.ok()).toBe(true);
  const body = (await listed.json()) as { items: { title: string }[] };
  expect(body.items.map((d) => d.title)).not.toContain(title);
});
