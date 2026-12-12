import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';

// Round 5 meters on the live stack (AST-22, PLT-34): on the seeded asset CWP-01 a meter is added through the Meters
// section of the asset record, a reading is entered there, the history screen is opened from the meter name and a
// second reading is entered with its form; the values are asserted as visible text and confirmed out of band through
// the API. The blocked path enters a reading observed a day ahead: the error is shown at its field and nothing is stored.
// The dev seed provides CWP-01 with a "Running hours" meter, so the section has a meter chooser for its actions.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const meterName = `E2E hours ${stamp}`;
const sidebar = (page: Page) => page.getByRole('navigation', { name: 'Main navigation' });

interface MeterJson { meter: { id: string; current: { value: number } | null } }
interface ReadingsJson { total: number; items: { value: number }[] }

async function openCwp01(page: Page): Promise<void> {
  await sidebar(page).getByRole('link', { name: 'Assets', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Assets', level: 1 })).toBeVisible();
  await page.getByLabel(/^Search/).fill('CWP-01');
  await page.getByLabel(/^Search/).press('Enter');
  await page.getByRole('link', { name: 'CWP-01', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Meters', level: 2 })).toBeVisible();
}

function localNow(offsetMinutes = 0): string {
  // the site is in America/Chicago; the datetime-local value is the site's wall clock
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hour12: false })
    .formatToParts(new Date(Date.now() + offsetMinutes * 60_000));
  const get = (t: string) => parts.find((p) => p.type === t)?.value ?? '';
  return `${get('year')}-${get('month')}-${get('day')}T${get('hour') === '24' ? '00' : get('hour')}:${get('minute')}`;
}

test('R5 happy path: add a meter on CWP-01, enter a reading, open its history and enter a second reading', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  await openCwp01(page);
  const section = page.locator('#t-meters');

  // ---- add a meter through the section ----
  await section.getByRole('button', { name: 'Add meter' }).click();
  const add = page.getByRole('dialog');
  await add.getByLabel(/^Name/).fill(meterName);
  await add.getByLabel('Cumulative (only counts up)').check();
  await add.getByLabel(/^Unit/).selectOption({ label: 'Hours' });
  await add.getByLabel(/^Source/).selectOption({ label: 'Manual' });
  await add.getByRole('button', { name: 'Add meter', exact: true }).click();
  await expect(add).toBeHidden();
  await expect(section.getByText('Meter added.')).toBeVisible();
  const row = section.getByRole('row').filter({ has: page.getByRole('link', { name: `History of ${meterName}` }) });
  await expect(row).toContainText('Hours');
  await expect(row).toContainText('No readings yet');

  // ---- enter a reading for the new meter from the section ----
  await section.getByLabel('Meter for the actions below').selectOption({ label: meterName });
  await section.getByRole('button', { name: 'Enter reading' }).click();
  const enter = page.getByRole('dialog');
  await expect(enter.getByRole('heading', { name: `Enter reading for ${meterName}` })).toBeVisible();
  await enter.getByLabel(/^Reading \(Hours\)/).fill('100');
  await enter.getByLabel(/^Observed at/).fill(localNow(-60));
  await enter.getByRole('button', { name: 'Save reading' }).click();
  await expect(enter).toBeHidden();
  await expect(section.getByText('Reading saved.')).toBeVisible();
  await expect(row).toContainText('100');

  // ---- the history screen from the meter name; a second reading through its form ----
  await row.getByRole('link', { name: `History of ${meterName}` }).click();
  await expect(page.getByRole('heading', { name: `${meterName} history`, level: 1 })).toBeVisible();
  await expect(page.getByTestId('current-value')).toHaveText('100 Hours');
  const meterId = new URL(page.url()).pathname.split('/').pop()!;
  await page.getByLabel(/^Reading \(Hours\)/).fill('112.5');
  await page.getByLabel(/^Observed at/).fill(localNow(-5));
  await page.getByRole('button', { name: 'Save reading' }).click();
  await expect(page.getByText('Reading saved.')).toBeVisible();
  await expect(page.getByTestId('current-value')).toHaveText('112.5 Hours');
  const readings = page.getByRole('table', { name: 'Readings, newest first' });
  await expect(readings.getByRole('row').nth(1)).toContainText('112.5');
  await expect(readings.getByRole('row').nth(1)).toContainText('+12.5');
  await expect(page.getByRole('table', { name: 'Daily totals of counted readings' })).toBeVisible();

  // ---- out of band: the API holds what the screen shows ----
  const detail = (await (await page.request.get(`/api/v1/meters/${meterId}`)).json()) as MeterJson;
  expect(detail.meter.current?.value).toBe(112.5);
  const list = (await (await page.request.get(`/api/v1/meters/${meterId}/readings`)).json()) as ReadingsJson;
  expect(list.total).toBe(2);
});

test('R5 blocked path: a reading observed a day ahead is refused at its field and not stored', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  await openCwp01(page);
  const link = page.locator('#t-meters').getByRole('link', { name: `History of ${meterName}` });
  await link.click();
  await expect(page.getByRole('heading', { name: `${meterName} history`, level: 1 })).toBeVisible();
  const meterId = new URL(page.url()).pathname.split('/').pop()!;
  const before = ((await (await page.request.get(`/api/v1/meters/${meterId}/readings`)).json()) as ReadingsJson).total;

  await page.getByLabel(/^Reading \(Hours\)/).fill('120');
  await page.getByLabel(/^Observed at/).fill(localNow(24 * 60));
  await page.getByRole('button', { name: 'Save reading' }).click();
  await expect(page.getByRole('alert').filter({ hasText: 'The observed time cannot be in the future.' })).toBeVisible();
  await expect(page.getByTestId('current-value')).toHaveText('112.5 Hours');

  const after = ((await (await page.request.get(`/api/v1/meters/${meterId}/readings`)).json()) as ReadingsJson).total;
  expect(after).toBe(before);
});
