import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { ADMIN, apiWrite, main, watch } from './support-run5a';
import { requireRun9Fixtures } from './support-run9';

// Run 9 round R7 (QA, red first: the R7 sections do not exist yet; type-checked only until the live stack has them). Release evidence, server
// clock health, the packet cover sheet and the pack switch-off block (PEN-48, PEN-50, PEN-51, PEN-52; D23, D27). PEN-49 (Could) has no screen of
// its own and PEN-53 is a server contract (its client half waits for Run 8): neither is walked here. Live stack (production build served as
// static files, API proxied; never ng serve), seeded organization acme, Avery Admin (Administrator: every configuration, records and reports
// verb). Environment assumptions (stated for the Developer; dev-only seeding, the R2 to R6 pattern; never shipped as product content, D30):
// - the Worker runs on the stack (the record_packet job, ReleaseRecordJobs and ClockHealthJobs of the per-organization cycle);
// - the dev seed holds the asset "Press 4" (GET /api/v1/assets?search=Press%204 lists it) and a dev fixture pack whose packet_required_items list
//   names at least one item for record type asset, switched on for acme (so Press 4's packet carries cover.json);
// - the dev seed holds a published permit template version whose template is stamped under the pack "safety" (permit_template.pack_id), the
//   Safety pack is on for acme, and the template version id is readable through GET /api/v1/checklists/permit-templates (name starts "Hot work");
// - the drift limit of acme starts at 5 seconds (each run sets it back).
// Data set-up through the product API, never SQL; all data synthetic; names carry the run stamp (self-isolating).
//   1. chained happy path (the RV watch-run): About shows the Release section with the running version (API truth on screen); "Run install
//      check" adds a stored result (API) whose outcome renders; "Check clock now" adds a clock check (API) whose outcome renders in the Server
//      clock card; the drift limit is set to 10 s through the card's settings form (stored, API) and set back to 5; an audit packet of Press 4
//      requested through the asset's packet link is listed Ready and its ZIP holds cover.json (API).
//   2. negative: a drift limit of 0 shows a refusal in the settings form and stores nothing (API).
//   3. negative: switching the Safety pack off with an open permit under it shows the refusal message and the permit as a link; the pack stays
//      on (API); the permit is cancelled afterwards (self-isolating).
// Screen contract: the vitest specs about-r9r7 (headings "Release", "Install checks", "Server clock"; buttons "Run install check", "Check clock
// now"; form data-ww-form="clock-settings" with "Drift limit (seconds)" and "Check every (minutes)") and packs-r9r7 ([data-testid=
// "switch-blockers"]).

test.describe.configure({ mode: 'serial' });

// Run 16 R3 (FX16-3): the dev-seed fixtures this file reads must exist (one precondition and message)
test.beforeAll(async ({ browser }) => { test.setTimeout(180_000); await requireRun9Fixtures(browser); });

const stamp = Date.now().toString(36);
const items = <T>(b: unknown, key = 'items'): T[] => (Array.isArray(b) ? (b as T[]) : (((b as Record<string, unknown>)?.[key] as T[]) ?? []));
const section = (page: Page, heading: string) => main(page).locator('section, .ww-card').filter({ has: page.getByRole('heading', { name: heading, exact: true }) });

type Release = { version: string; releasedOn: string };
type Check = { id: string; outcome: string; runAt: string };
type ClockView = { latest: { id: string; outcome: string } | null; settings: { toleranceSeconds: number; checkIntervalMinutes: number; provider: string } };
type Pack = { packId: string; code: string; name: string; organizationState: string };

const releases = async (page: Page) => items<Release>((await apiJson(page, 'GET', '/api/v1/about/releases')).body, 'releases');
const checks = async (page: Page) => items<Check>((await apiJson(page, 'GET', '/api/v1/about/install-checks')).body, 'results');
const clockView = async (page: Page) => (await apiJson<ClockView>(page, 'GET', '/api/v1/platform/clock-health')).body;
const setLimit = (page: Page, seconds: number) => apiJson(page, 'PUT', '/api/v1/platform/clock-health/settings', { toleranceSeconds: seconds, checkIntervalMinutes: 60, provider: 'none' });

async function press4(page: Page): Promise<{ id: string; locationId: string; tag: string }> {
  const r = await apiJson<unknown>(page, 'GET', '/api/v1/assets?search=Press%204&page=1&pageSize=25');
  const a = items<{ id: string; name: string }>(r.body).find((x) => x.name === 'Press 4');
  expect(a, 'the dev-seeded asset Press 4').toBeTruthy();
  return (await apiJson<{ id: string; locationId: string; tag: string }>(page, 'GET', `/api/v1/assets/${a!.id}`)).body;
}

test('Run 9 R7: About release record, an install check, a clock check and the drift limit, then a Press 4 packet with a cover sheet @demo', async ({ page }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);

  // ---- 1. the release record on About ----
  const running = (await releases(page))[0];
  expect(running, 'a release record exists for acme (ReleaseRecordJobs)').toBeTruthy();
  await page.goto('/about');
  await expect(section(page, 'Release')).toContainText(running.version);
  await expect(section(page, 'Release')).toContainText(running.releasedOn);

  // ---- 2. a manual install check ----
  const before = (await checks(page)).length;
  await main(page).getByRole('button', { name: 'Run install check' }).click();
  await expect.poll(async () => (await checks(page)).length, { message: 'install check stored (API)' }).toBe(before + 1);
  const newest = (await checks(page)).sort((a, b) => b.runAt.localeCompare(a.runAt))[0];
  await expect(section(page, 'Install checks')).toContainText(newest.outcome);

  // ---- 3. a clock check now ----
  const lastClock = (await clockView(page)).latest?.id ?? null;
  await section(page, 'Server clock').getByRole('button', { name: 'Check clock now' }).click();
  await expect.poll(async () => (await clockView(page)).latest?.id ?? null, { message: 'clock check stored (API)' }).not.toBe(lastClock);
  await expect(section(page, 'Server clock')).toContainText((await clockView(page)).latest!.outcome === 'ok' ? /ok|within/i : /drift|not reachable/i);

  // ---- 4. the drift limit through the card's settings form ----
  const cs = page.locator('form[data-ww-form="clock-settings"]');
  if (!(await cs.isVisible())) await section(page, 'Server clock').getByRole('button', { name: /^(Edit|Change)/ }).click();
  await cs.getByLabel(/^Drift limit/).fill('10');
  await cs.getByRole('button', { name: /^Save/ }).click();
  await expect.poll(async () => (await clockView(page)).settings.toleranceSeconds, { message: 'drift limit stored (API)' }).toBe(10);
  await expect(section(page, 'Server clock')).toContainText('10');
  expect((await setLimit(page, 5)).status, 'the limit set back to 5').toBe(200);

  // ---- 5. a Press 4 packet with a cover sheet ----
  const p4 = await press4(page);
  await page.goto(`/assets/${p4.id}`);
  await main(page).getByRole('link', { name: /packet/i }).first().click();
  // Run 17 R1 (FX17-5, F1928): the record number is prefilled asynchronously (GET /assets/{id}); a click before it lands submits an empty
  // number ("Enter the record number."), so the spec waits for the prefilled number before it submits
  await expect(page.locator('form[data-ww-form="rpt-packet-form"]').getByLabel(/^Record number/)).toHaveValue(/\S/);
  const created = page.waitForResponse((r) => r.request().method() === 'POST' && new URL(r.url()).pathname === '/api/v1/exports');
  await page.locator('form[data-ww-form="rpt-packet-form"]').locator('button[type="submit"]').click();
  const packetId = ((await (await created).json()) as { id: string }).id;
  await expect.poll(async () => ((await apiJson<{ state?: string; status?: string }>(page, 'GET', `/api/v1/exports/${packetId}`)).body?.state ?? ''), { message: 'packet ready (API)', timeout: 120_000 })
    .toBe('ready');
  await page.reload();
  // the packets list names the record by its tag ("Asset PRESS-4"), not its name
  await expect(main(page).locator('tr').filter({ hasText: p4.tag ?? 'PRESS-4' }).first()).toContainText(/Ready/i);
  const zip = await page.request.get(`/api/v1/exports/${packetId}/file`);
  expect(zip.status()).toBe(200);
  expect((await zip.body()).includes(Buffer.from('cover.json')), 'the packet ZIP holds cover.json').toBe(true);

  await net.check('Run 9 R7 chained path');
});

test('Run 9 R7 negative: a drift limit of 0 is refused in the Server clock form and nothing is stored', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  net.allow('PUT', /\/api\/v1\/platform\/clock-health\/settings$/, [422]);
  const start = (await clockView(page)).settings.toleranceSeconds;
  await page.goto('/about');
  const cs = page.locator('form[data-ww-form="clock-settings"]');
  if (!(await cs.isVisible())) await section(page, 'Server clock').getByRole('button', { name: /^(Edit|Change)/ }).click();
  await cs.getByLabel(/^Drift limit/).fill('0');
  await cs.getByRole('button', { name: /^Save/ }).click();
  await expect(cs.locator('.ww-error, [role="alert"]').first()).toBeVisible();
  expect((await clockView(page)).settings.toleranceSeconds, 'nothing stored (API)').toBe(start);
  await net.check('Run 9 R7 negative drift limit');
});

test('Run 9 R7 negative: switching Safety off with an open permit shows the refusal and the permit, and the pack stays on', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  net.allow('POST', /\/api\/v1\/packs\/[^/]+\/switch$/, [409]);
  const packs = items<Pack>((await apiJson(page, 'GET', '/api/v1/packs/switches')).body);
  const safety = packs.find((p) => p.code === 'safety');
  expect(safety?.organizationState, 'the Safety pack is on for acme (dev seed)').toBe('on');
  const templates = items<{ id: string; name: string }>((await apiJson(page, 'GET', '/api/v1/checklists/permit-templates')).body);
  const hot = templates.find((t) => t.name.startsWith('Hot work'));
  expect(hot, 'the dev-seeded permit template under the Safety pack').toBeTruthy();
  // the template view carries no version id and no route lists versions: publish a fresh version of the stamped template (product API)
  const drafted = await apiWrite<{ id: string }>(page, 'POST', `/api/v1/checklists/permit-templates/${hot!.id}/versions`, {
    fieldsSchema: [{ key: 'location_detail', label: 'Work location', type: 'text', required: true }], signerSlots: [], maxDurationMinutes: 480, minWaitMinutes: null,
    earlyClose: null, cancelRequiresSignature: false, reminderLeadMinutes: [], retentionMonths: null,
  });
  expect(drafted.status, JSON.stringify(drafted.body)).toBeLessThan(300);
  const published = await apiWrite(page, 'POST', `/api/v1/checklists/permit-template-versions/${drafted.body.id}/publish`, {});
  expect(published.status, JSON.stringify(published.body)).toBeLessThan(300);
  const version = drafted.body.id;
  const p4 = await press4(page);
  const number = `E2E-LOTO-${stamp}`.toUpperCase();
  const permit = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/permits', {
    permitTemplateVersionId: version, subjectKind: 'asset', subjectId: p4.id, permitNumber: number, fieldValues: { location_detail: `E2E ${stamp}` },
  });
  expect(permit.status, JSON.stringify(permit.body)).toBeLessThan(300);
  try {
    await page.goto('/admin/packs');
    const card = main(page).locator(`[data-pack="safety"]`);
    await card.getByRole('button', { name: 'Turn pack off' }).click();
    const dialog = page.locator('ww-confirm');
    if (await dialog.isVisible()) {
      await dialog.locator('textarea').fill(`E2E pilot ended ${stamp}`);
      await dialog.getByRole('button', { name: 'Turn pack off' }).click();
    }
    const blockers = card.locator('[data-testid="switch-blockers"]');
    await expect(blockers).toContainText(/Cannot switch off Safety: \d+ open permits?/);
    await expect(blockers.getByRole('link', { name: new RegExp(number) })).toBeVisible();
    const after = items<Pack>((await apiJson(page, 'GET', '/api/v1/packs/switches')).body).find((p) => p.code === 'safety');
    expect(after?.organizationState, 'the pack stays on (API)').toBe('on');
  } finally {
    await apiWrite(page, 'POST', `/api/v1/permits/${permit.body.id}/cancel`, { reason: `E2E clean-up ${stamp}` });
  }

  await net.check('Run 9 R7 negative pack switch-off');
});
