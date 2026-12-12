import { Page, Request, expect, test } from '@playwright/test';
// Side-effect import first: support.ts installs its client instrumentation at module load, before any fixture context exists.
import { answeredOk, signIn } from './support';

// Run 18 R2 (E1b C6, FX18-18, F1967): the About page names the active file and backup storage provider. The dev stack runs the
// default Local provider (no cloud account is used anywhere in Run 18), so the line reads "Local volume"; the AzureBlob and S3 texts
// are proven by the component spec (about-storage-r18.spec.ts) and the API tests (Run18RoundR2AboutTests). Zero failed requests.

function watch(page: Page): string[] {
  const failures: string[] = [];
  const ok = answeredOk(page);
  page.on('response', r => { if (r.status() >= 400) failures.push(`${r.status()} ${r.request().method()} ${r.url()}`); });
  page.on('requestfailed', (r: Request) => { if (!ok.has(r)) failures.push(`failed ${r.method()} ${r.url()} ${r.failure()?.errorText ?? ''}`); });
  return failures;
}

async function openAbout(page: Page): Promise<string[]> {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  const failures = watch(page);
  await page.goto('/about');
  await expect(page.getByRole('heading', { name: 'About', level: 1 })).toBeVisible();
  return failures;
}

test.describe('Run 18 R2 storage provider on About', () => {
  test('FX18_18: About shows "File storage: Local volume" on the dev stack, and no storage account, container or endpoint', async ({ page }) => {
    const failures = await openAbout(page);
    const row = page.locator('dl.ww-kv').filter({ hasText: 'File storage' });
    await expect(row).toContainText('Local volume');
    const text = (await page.locator('main').innerText()).toLowerCase();
    for (const word of ['blob.core.windows.net', 'amazonaws.com', 'accountkey', 'bucket']) expect(text, `About shows no ${word}`).not.toContain(word);
    expect(failures, 'zero failed requests on About').toEqual([]);
  });

  test('@demo Run 18 storage provider: About names the active file and backup storage', async ({ page }) => {
    const failures = await openAbout(page);
    await expect(page.locator('dl.ww-kv').filter({ hasText: 'File storage' })).toContainText(/Local volume|Azure Blob storage|S3 object storage/);
    await page.waitForTimeout(1500); // demo pacing: the narrator reads the storage line
    expect(failures, 'zero failed requests on About').toEqual([]);
  });
});
