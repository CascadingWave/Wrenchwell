import { Page, Request, expect, test } from '@playwright/test';
// Side-effect import first: support.ts installs its client instrumentation at module load, before any fixture context exists.
import './support';

// Run 17 E2E harness fix (red-first, QA Engineer). Since the API sends Cache-Control: no-store (H1), Chrome can report a
// fetch that was answered 200 and fully read as requestfailed net::ERR_ABORTED. The failed-request watchers must ignore a
// request that was answered below 400 (support.ts answeredOk), while still counting a request that was never answered and
// every answer of 400 or more. Needs no stack data: every URL below is routed by page.route and never reaches a server.
const ORIGIN = 'http://127.0.0.1:4471';
const PAGE = `${ORIGIN}/__qa/page`;

type AnsweredOk = (page: Page) => WeakSet<Request>;

async function loadAnsweredOk(): Promise<AnsweredOk> {
  const support = (await import('./support')) as Record<string, unknown>;
  const answeredOk = support['answeredOk'];
  expect(typeof answeredOk, 'support.ts exports answeredOk(page): WeakSet<Request>').toBe('function');
  return answeredOk as AnsweredOk;
}

// A same-origin page (routed, never served) so the fetches below need no CORS headers.
async function openRoutedPage(page: Page): Promise<void> {
  await page.route(PAGE, r => r.fulfill({ status: 200, contentType: 'text/html', body: '<!doctype html><title>qa</title><p>qa</p>' }));
  await page.goto(PAGE);
}

async function fetchFromPage(page: Page, path: string): Promise<string> {
  return page.evaluate(async (url: string) => {
    try { const r = await fetch(url); await r.text(); return `status ${r.status}`; }
    catch (e) { return `error ${(e as Error).name}`; }
  }, `${ORIGIN}${path}`);
}

test.describe('Run 17 watcher artifact: answeredOk separates an answered request from a genuine failure', () => {
  test('(1) a request aborted before any answer fires requestfailed and is NOT in answeredOk', async ({ page }) => {
    const answeredOk = await loadAnsweredOk();
    await openRoutedPage(page);
    const ok = answeredOk(page);
    await page.route(`${ORIGIN}/__qa/aborted`, r => r.abort('aborted'));
    const failed = page.waitForEvent('requestfailed', req => req.url().endsWith('/__qa/aborted'));
    const outcome = await fetchFromPage(page, '/__qa/aborted');
    const req = await failed;
    expect(outcome).toMatch(/^error /);
    expect(await req.response()).toBeNull();
    expect(ok.has(req), 'a request never answered is a genuine failure').toBe(false);
  });

  test('(2) a request answered 500 is seen by the response handler and is NOT in answeredOk', async ({ page }) => {
    const answeredOk = await loadAnsweredOk();
    await openRoutedPage(page);
    const ok = answeredOk(page);
    await page.route(`${ORIGIN}/__qa/x500`, r => r.fulfill({ status: 500, contentType: 'application/json', body: '{"error":"qa"}' }));
    const answered = page.waitForResponse(res => res.url().endsWith('/__qa/x500'));
    const outcome = await fetchFromPage(page, '/__qa/x500');
    const res = await answered;
    expect(outcome).toBe('status 500');
    expect(res.status()).toBe(500);
    expect(ok.has(res.request()), 'a 4xx/5xx answer is never treated as an artifact').toBe(false);
  });

  test('(3) a request answered 200 IS in answeredOk', async ({ page }) => {
    const answeredOk = await loadAnsweredOk();
    await openRoutedPage(page);
    const ok = answeredOk(page);
    await page.route(`${ORIGIN}/__qa/x`, r => r.fulfill({ status: 200, contentType: 'application/json', body: '{"ok":true}' }));
    const answered = page.waitForResponse(res => res.url().endsWith('/__qa/x'));
    const outcome = await fetchFromPage(page, '/__qa/x');
    const res = await answered;
    expect(outcome).toBe('status 200');
    expect(res.status()).toBe(200);
    expect(ok.has(res.request()), 'an answer below 400 is recorded so a later requestfailed is ignored').toBe(true);
  });
});

// F1951: the fix drains every fetch answer's clone in the page (init script on EVERY context, marker window.__wwFetchDrain),
// and answeredOk records only GET requests answered below 400.
test.describe('Run 17 watcher artifact (F1951): fetch drain on every context, answeredOk GET only', () => {
  test('(4) the runner default page carries the fetch-drain init script (window.__wwFetchDrain)', async ({ page }) => {
    await openRoutedPage(page);
    const marker = await page.evaluate(() => (window as any).__wwFetchDrain);
    expect(marker, 'support.ts instrumentation adds the fetch-drain init script to the fixture context').toBe(true);
  });

  test('(5) a page of browser.newContext() carries the fetch-drain init script (window.__wwFetchDrain)', async ({ browser }) => {
    const context = await browser.newContext();
    try {
      const page = await context.newPage();
      await openRoutedPage(page);
      const marker = await page.evaluate(() => (window as any).__wwFetchDrain);
      expect(marker, 'support.ts instrumentation adds the fetch-drain init script to every browser.newContext()').toBe(true);
    } finally {
      await context.close();
    }
  });

  test('(6) a fetch POST answered 200 is NOT in answeredOk (only GETs are recorded)', async ({ page }) => {
    const answeredOk = await loadAnsweredOk();
    await openRoutedPage(page);
    const ok = answeredOk(page);
    await page.route(`${ORIGIN}/__qa/post`, r => r.fulfill({ status: 200, contentType: 'application/json', body: '{"ok":true}' }));
    const answered = page.waitForResponse(res => res.url().endsWith('/__qa/post'));
    const outcome = await page.evaluate(async (url: string) => {
      try {
        const r = await fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: '{"qa":1}' });
        await r.text();
        return `status ${r.status}`;
      } catch (e) { return `error ${(e as Error).name}`; }
    }, `${ORIGIN}/__qa/post`);
    const res = await answered;
    expect(outcome).toBe('status 200');
    expect(res.status()).toBe(200);
    expect(res.request().method()).toBe('POST');
    expect(ok.has(res.request()), 'a POST answered below 400 is not recorded; only GETs are').toBe(false);
  });
});
