import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';

// Round R5a on the live stack: CSV import through the wizard (AST-08). The happy path uploads a small assets file made
// in the test, runs the dry run, commits, and asserts the batch and the created asset as visible text. The blocked path
// uploads a file without a required column: the reason is shown at the field and an out-of-band read confirms no batch
// was staged for it. The dev seed provides the class 'Pumps' and the location path NP/BLDA/F1/PR (North Plant /
// Building A / Floor 1 / Pump room).

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36).toUpperCase();
const sidebar = (page: Page) => page.getByRole('navigation', { name: 'Main navigation' });
const header =
  'external_key,name,class,location,tag,serial_number,manufacturer,model,description,criticality,safety_critical,install_date,purchase_date,purchase_cost,replacement_value,supplier_name,parent_external_key,catch_all';

function csvFile(name: string, lines: string[]): { name: string; mimeType: string; buffer: Buffer } {
  return { name, mimeType: 'text/csv', buffer: Buffer.from(lines.join('\n') + '\n', 'utf8') };
}

async function openWizard(page: Page): Promise<void> {
  await sidebar(page).getByRole('link', { name: 'Imports', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Imports', level: 1 })).toBeVisible();
  await page.getByRole('link', { name: 'Start import' }).first().click();
  await expect(page.getByRole('heading', { name: 'Import wizard', level: 1 })).toBeVisible();
}

const footNext = (page: Page) => page.locator('.ww-formfoot').getByRole('button', { name: 'Next', exact: true });

test('R5a happy path: import two assets through the wizard, dry run, commit, open the created asset', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  await openWizard(page);

  // step 1: choose the Assets template
  await page.getByLabel(/^Choose template/).selectOption({ label: 'Assets' });
  await footNext(page).click();

  // step 2: upload the file
  const keyA = `E2E-IMP-${stamp}-A`;
  const nameA = `E2E imported pump ${stamp} A`;
  await expect(page.getByRole('heading', { name: 'Step 2: Upload CSV' })).toBeVisible();
  await page.getByLabel(/^Upload CSV/).setInputFiles(csvFile(`e2e-${stamp}.csv`, [
    header,
    `${keyA},${nameA},Pumps,NP/BLDA/F1/PR,E2E-${stamp}-A,SN-${stamp}-A,Northfield Pumps,NF-150,,,no,2025-01-10,2025-01-02,1000.00,,,,no`,
    `E2E-IMP-${stamp}-B,E2E imported pump ${stamp} B,Pumps,NP/BLDA/F1/PR,E2E-${stamp}-B,SN-${stamp}-B,Northfield Pumps,NF-150,,,no,,,,,,${keyA},no`,
  ]));
  await footNext(page).click();
  await expect(page.getByText(/rows staged in batch IMP-/)).toBeVisible();

  // step 3: default mode (create only, all-or-nothing)
  await expect(page.getByRole('heading', { name: 'Step 3: Choose mode' })).toBeVisible();
  await expect(page.getByLabel('Choose mode: create only')).toBeChecked();
  await footNext(page).click();

  // step 4: the dry run lists both rows as created
  await page.getByRole('button', { name: 'Run dry run' }).click();
  await expect(page.getByText('Dry run: 2 to create, 0 to update, 0 unchanged, 0 with errors.')).toBeVisible();
  const resultRows = page.getByRole('table', { name: 'Dry run result' }).locator('tbody tr');
  await expect(resultRows).toHaveCount(2);
  await expect(resultRows.nth(0)).toContainText('Created');
  await footNext(page).click();

  // step 5: commit opens the batch, which states the outcome
  await expect(page.getByText('Skip bad rows is off: all rows import.')).toBeVisible();
  await page.getByRole('button', { name: 'Commit batch' }).click();
  await expect(page.getByRole('heading', { name: /^Import batch IMP-/, level: 1 })).toBeVisible();
  // Run 13 R5 FX13-5: two .ww-kv lists since Run 7 R3b (the batch card and the column map); scoped to the "Batch" card by its heading
  const batchCard = page.locator('.ww-card').filter({ has: page.getByRole('heading', { name: 'Batch', exact: true }) }).locator('.ww-kv');
  await expect(batchCard).toContainText('Committed');
  await expect(batchCard).toContainText('2 / 0 / 0 / 0');
  const batchUrl = new URL(page.url()).pathname;

  // the created asset opens from its row and shows the imported values; its parent link came from the file
  await page.getByRole('table', { name: 'Import rows' }).getByRole('link', { name: 'Open record of row 3' }).click();
  await expect(page.getByRole('heading', { name: new RegExp(`E2E imported pump ${stamp} B`), level: 1 })).toBeVisible();
  await expect(page.getByLabel('Tag', { exact: true })).toHaveValue(`E2E-${stamp}-B`);
  const assetId = new URL(page.url()).pathname.split('/').pop();
  const asset = await (await page.request.get(`/api/v1/assets/${assetId}`)).json();
  expect(asset.parent.tag).toBe(`E2E-${stamp}-A`);

  // out-of-band: the API agrees (two created rows, batch committed)
  const detail = await page.request.get(`/api/v1${batchUrl}`);
  expect(detail.ok()).toBe(true);
  const body = await detail.json();
  expect(body.status).toBe('committed');
  expect(body.counts.created).toBe(2);
});

test('R5a blocked path: a file without a required column is refused at the field and nothing is staged', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  await openWizard(page);
  await page.getByLabel(/^Choose template/).selectOption({ label: 'Assets' });
  await footNext(page).click();
  const fileName = `e2e-bad-${stamp}.csv`;
  await page.getByLabel(/^Upload CSV/).setInputFiles(csvFile(fileName, ['external_key,name,class,location', `E2E-BAD-${stamp},Pump,Pumps,NP/BLDA/F1/PR`]));
  // Run 7 R3 ONB-R7-5 (disclosed amendment): the wizard now reads the header and offers column mapping; with no file column for the
  // required "tag" it blocks Next with the reason before anything is uploaded (the server's 422 stays the backstop)
  await expect(page.getByRole('table', { name: 'Column mapping' })).toBeVisible();
  await expect(page.getByText('Map a file column to each required column: tag.')).toBeVisible();
  await expect(footNext(page)).toBeDisabled();
  await expect(page.getByRole('heading', { name: 'Step 2: Upload CSV' })).toBeVisible();

  const list = await page.request.get('/api/v1/imports?pageSize=200');
  expect(list.ok()).toBe(true);
  const items = (await list.json()).items as { fileName: string }[];
  expect(items.some((i) => i.fileName === fileName)).toBe(false);
});
