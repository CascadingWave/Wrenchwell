import { Page, expect, test } from '@playwright/test';
import { answeredOk, signIn } from './support';
import { Sink, enabledLinkViaApi, mailToSink, restoreMail } from './support-r2a';
import { TEMPLATES, completeViaCloseout, completedInspection } from './support-r4a';

// Run 3 failed-request check (Developer, every round): opens each page Run 3 added or changed, signed in as the seeded acme
// administrator, and counts responses with status >= 400 and requests that failed in the browser. Expected 0 per page.
// The per-page counts are printed (one line per page) so the round status can quote them. New pages are added per round.

test.describe.configure({ mode: 'serial' });

const PAGES: { name: string; path: string | ((page: Page) => Promise<string>) }[] = [
  { name: 'Work orders list', path: '/work-orders' },
  { name: 'Add work order', path: '/work-orders/new' },
  {
    name: 'Work order detail',
    path: async (page) => {
      const res = await page.request.get('/api/v1/work-orders?pageSize=1');
      const body = await res.json();
      if (body.items?.length) return `/work-orders/${body.items[0].id}`;
      // none yet on a fresh database: create one through the API (lookups give a type, priority and location in scope)
      const lk = await (await page.request.get('/api/v1/work-orders/lookups')).json();
      const made = await page.request.post('/api/v1/work-orders', {
        data: { title: 'Failed-request check', typeId: lk.types[0].valueId, priorityId: lk.priorities[0].valueId, locationId: lk.locations[0].id },
        headers: { 'X-XSRF-TOKEN': (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? '' },
      });
      expect(made.status()).toBe(201);
      return `/work-orders/${(await made.json()).id}`;
    },
  },
  { name: 'Work order types', path: '/admin/work-order-types' },
  { name: 'Work order reasons', path: '/admin/work-order-reasons' },
  { name: 'Work order priorities', path: '/admin/work-order-priorities' },
  { name: 'Retention policies', path: '/records/retention' },
  { name: 'Retention status', path: '/records/status' },
  // Run 3 R2a (QA, contract section 5; disclosed edit): the request pages
  { name: 'New request', path: '/requests/new' },
  { name: 'My requests', path: '/requests/mine' },
  { name: 'Public request link', path: '/settings/requests/intake' },
  // Run 3 R2b (QA, contract "Tests"; disclosed edit): the queue, a request detail, categories and routing
  { name: 'Requests (queue)', path: '/requests' },
  {
    name: 'Request detail',
    path: async (page) => {
      const res = await page.request.get('/api/v1/requests?pageSize=1');
      const body = await res.json();
      if (body.items?.length) return `/requests/${body.items[0].id}`;
      // none yet on a fresh database: create one through the API (lookups give a location in scope)
      const lk = await (await page.request.get('/api/v1/requests/lookups')).json();
      const made = await page.request.post('/api/v1/requests', {
        data: { siteId: lk.locations[0].siteId, locationId: lk.locations[0].id, description: 'Failed-request check', suggestedUrgency: 'normal', safetyConcern: false },
        headers: { 'X-XSRF-TOKEN': (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? '' },
      });
      expect(made.status()).toBe(201);
      return `/requests/${(await made.json()).id}`;
    },
  },
  // Run 3 R3a (QA, contract "Tests"; disclosed edit): the convert page of an open request (one is created when none is open)
  {
    name: 'Convert request to work order',
    path: async (page) => {
      const res = await page.request.get('/api/v1/requests?tab=needs_triage&pageSize=1');
      const body = await res.json();
      if (body.items?.length) return `/requests/${body.items[0].id}/convert`;
      const lk = await (await page.request.get('/api/v1/requests/lookups')).json();
      const made = await page.request.post('/api/v1/requests', {
        data: { siteId: lk.locations[0].siteId, locationId: lk.locations[0].id, description: 'Failed-request check (convert)', suggestedUrgency: 'normal', safetyConcern: false },
        headers: { 'X-XSRF-TOKEN': (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? '' },
      });
      expect(made.status()).toBe(201);
      return `/requests/${(await made.json()).id}/convert`;
    },
  },
  { name: 'Request categories', path: '/admin/requests/categories' },
  { name: 'Request routing', path: '/admin/requests/routing' },
  // Run 3 R3b (QA, contract "Tests"; disclosed edit): the Assign page of an approved order (one is created and approved when none
  // is open) and the Approvals page
  {
    name: 'Assign work order',
    path: async (page) => {
      const res = await page.request.get('/api/v1/work-orders?status=approved&pageSize=1');
      const body = await res.json();
      if (body.items?.length) return `/work-orders/${body.items[0].id}/assign`;
      const headers = { 'X-XSRF-TOKEN': (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? '' };
      const lk = await (await page.request.get('/api/v1/work-orders/lookups')).json();
      const made = await page.request.post('/api/v1/work-orders', {
        data: { title: 'Failed-request check (assign)', typeId: lk.types[0].valueId, priorityId: lk.priorities[0].valueId, locationId: lk.locations[0].id },
        headers,
      });
      expect(made.status()).toBe(201);
      const wo = await made.json();
      const approved = await page.request.post(`/api/v1/work-orders/${wo.id}/transitions`, { data: { transition: 'approve', rowVersion: wo.rowVersion }, headers });
      expect(approved.status()).toBe(200);
      return `/work-orders/${wo.id}/assign`;
    },
  },
  { name: 'Approvals', path: '/work-orders/approvals' },
  // Run 3 R4a (QA, contract "Tests"; disclosed edit): the checklist template list, a template editor (one is created when none
  // exists) and an inspection record (an inspection on CWP-01 is completed through the API when none exists)
  { name: 'Checklist templates', path: '/checklists/templates' },
  {
    name: 'Checklist template editor',
    path: async (page) => {
      const res = await page.request.get(`${TEMPLATES}?pageSize=1`);
      const body = await res.json();
      const first = Array.isArray(body) ? body[0] : body.items?.[0];
      if (first) return `/checklists/templates/${first.id}`;
      const made = await page.request.post(TEMPLATES, {
        data: { name: `Failed-request check ${Date.now().toString(36)}`, kind: 'checklist', description: 'Failed-request check', attachments: [] },
        headers: { 'X-XSRF-TOKEN': (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? '' },
      });
      expect(made.status()).toBe(201);
      return `/checklists/templates/${(await made.json()).id}`;
    },
  },
  {
    name: 'Inspection record',
    path: async (page) => {
      const done = await completedInspection(page, `frq${Date.now().toString(36)}`);
      return `/work-orders/${done.workOrderId}/inspection/${done.recordId}`;
    },
  },
  // Run 3 R4b (QA, contract "Tests"; disclosed edit): the technician screens - My work and the execute screen of an order (the
  // administrator opens them as a supervisor would; the first order of the list, one is created when none exists)
  { name: 'My work', path: '/work/my' },
  {
    name: 'Do the work (execute)',
    path: async (page) => {
      const res = await page.request.get('/api/v1/work-orders?pageSize=1');
      const body = await res.json();
      if (body.items?.length) return `/work/${body.items[0].id}`;
      const lk = await (await page.request.get('/api/v1/work-orders/lookups')).json();
      const made = await page.request.post('/api/v1/work-orders', {
        data: { title: 'Failed-request check (execute)', typeId: lk.types[0].valueId, priorityId: lk.priorities[0].valueId, locationId: lk.locations[0].id },
        headers: { 'X-XSRF-TOKEN': (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? '' },
      });
      expect(made.status()).toBe(201);
      return `/work/${(await made.json()).id}`;
    },
  },
  // Run 3 R5a (QA, contract "Tests"; disclosed edit): the execute screen of an In progress order, where the R5a sections (time,
  // downtime, parts, photos, asset history) load their data; one is created, approved and started through the API when none is
  // in progress (the administrator's start makes them the assignee, R3b B11). The time, correction, part, downtime, outcome and
  // remove dialogs have no route of their own (contract: dialogs).
  {
    name: 'Do the work (in progress, R5a sections)',
    path: async (page) => {
      const res = await page.request.get('/api/v1/work-orders?status=in_progress&pageSize=1');
      const body = await res.json();
      if (body.items?.length) return `/work/${body.items[0].id}`;
      const headers = { 'X-XSRF-TOKEN': (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? '' };
      const lk = await (await page.request.get('/api/v1/work-orders/lookups')).json();
      const made = await page.request.post('/api/v1/work-orders', {
        data: { title: 'Failed-request check (R5a sections)', typeId: lk.types[0].valueId, priorityId: lk.priorities[0].valueId, locationId: lk.locations[0].id },
        headers,
      });
      expect(made.status()).toBe(201);
      let wo = await made.json();
      for (const transition of ['approve', 'start']) {
        const moved = await page.request.post(`/api/v1/work-orders/${wo.id}/transitions`, { data: { transition, rowVersion: wo.rowVersion }, headers });
        expect(moved.status()).toBe(200);
        wo = await moved.json();
      }
      return `/work/${wo.id}`;
    },
  },
  // Run 3 R6a (QA, contract "Tests"; disclosed edit): the closeout screen in both trees (an In progress order; one is created,
  // approved and started when none is), the verify screen and the detail's cost panel of a Completed order (a routine order with
  // no steps is created, approved and completed through the closeout API when none is completed), and the list's Awaiting
  // verification view (QA assumption: the filter is the query view=awaiting_verification; an unknown query still loads the list).
  // The Failure lists and Closeout settings tabs sit inside the reasons and types pages above (opened by a click, not a route).
  {
    name: 'Closeout (technician, R6a)',
    path: async (page) => `/work/${await r6aInProgress(page)}/closeout`,
  },
  {
    name: 'Closeout (staff, R6a)',
    path: async (page) => `/work-orders/${await r6aInProgress(page)}/closeout`,
  },
  {
    name: 'Verify (R6a)',
    path: async (page) => `/work-orders/${await r6aCompleted(page)}/verify`,
  },
  {
    name: 'Work order detail with cost panel (completed, R6a)',
    path: async (page) => `/work-orders/${await r6aCompleted(page)}`,
  },
  { name: 'Work orders awaiting verification (R6a)', path: '/work-orders?view=awaiting_verification' },
  // Run 3 R6b (QA, contract "Tests"; disclosed edit): a Closed order's detail (Addenda, correction requests, Follow-ups, retention banner),
  // the addendum and reopen modes of scr-wom-closeout and the print view (a routine order with no steps is created, approved, started,
  // completed and closed through the API when none is Closed). The Labour rates tab sits inside the types page above (opened by a click).
  {
    name: 'Work order detail (Closed, R6b addenda and retention)',
    path: async (page) => `/work-orders/${await r6bClosed(page)}`,
  },
  {
    name: 'Add addendum (R6b)',
    path: async (page) => `/work-orders/${await r6bClosed(page)}/addendum`,
  },
  {
    name: 'Reopen (R6b)',
    path: async (page) => `/work-orders/${await r6bClosed(page)}/reopen`,
  },
  {
    name: 'Print work order (Closed, R6b)',
    path: async (page) => `/work-orders/${await r6bClosed(page)}/print`,
  },
  // Run 3 R7a (QA, contract "Tests"; disclosed edit): the list with search, filters, sort and custom columns (scr-wom-list), the bulk page
  // with nothing selected (scr-wom-bulk), the import wizard for work order history (scr-wom-import-wizard), the print view of an In progress
  // order (time, parts, QR; the printed event is posted by the page), and the QR landing /w/:code of that order (it redirects to the order).
  // The request queue's Export CSV and the broke-in override are actions on pages above (no route of their own).
  { name: 'Work orders list with filters and sort (R7a)', path: '/work-orders?q=pump&status=draft,in_progress&sort=due&dir=desc&planned=true' },
  { name: 'Bulk actions, nothing selected (R7a)', path: '/work-orders/bulk' },
  { name: 'Import work order history (R7a)', path: '/work-orders/import' },
  {
    name: 'Print work order (In progress, R7a time, parts, QR)',
    path: async (page) => `/work-orders/${await r6aInProgress(page)}/print`,
  },
  {
    name: 'QR landing /w/:code (R7a)',
    path: async (page) => {
      const id = await r6aInProgress(page);
      const view = await (await page.request.get(`/api/v1/work-orders/${id}`)).json();
      return `/w/${view.qrCode}`;
    },
  },
];

// Run 3 R6b (QA; disclosed edit): a Closed order for the R6b pages (the newest Closed one, else one made through the API).
async function r6bClosed(page: Page): Promise<string> {
  const res = await page.request.get('/api/v1/work-orders?status=closed&pageSize=1');
  const body = await res.json();
  if (body.items?.length) return body.items[0].id;
  const wo = await r6aApproved(page, 'Failed-request check (R6b closed)');
  const headers = await r6aHeaders(page);
  const started = await page.request.post(`/api/v1/work-orders/${wo.id}/transitions`, { data: { transition: 'start', rowVersion: wo.rowVersion }, headers });
  expect(started.status()).toBe(200);
  await completeViaCloseout(page, wo.id);
  const now = await (await page.request.get(`/api/v1/work-orders/${wo.id}`)).json();
  if (now.status !== 'closed') {
    const closed = await page.request.post(`/api/v1/work-orders/${wo.id}/close`, { data: { rowVersion: now.rowVersion }, headers });
    expect(closed.status()).toBe(200);
  }
  return wo.id;
}

// Run 3 R6a (QA; disclosed edit): set-up for the R6a pages through the API (lookups give a type, priority and location in scope).
async function r6aHeaders(page: Page): Promise<Record<string, string>> {
  return { 'X-XSRF-TOKEN': (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? '' };
}

async function r6aApproved(page: Page, title: string): Promise<{ id: string; rowVersion: number }> {
  const headers = await r6aHeaders(page);
  const lk = await (await page.request.get('/api/v1/work-orders/lookups')).json();
  const type = lk.types.find((t: { code: string }) => t.code === 'routine_pm') ?? lk.types[0];
  const made = await page.request.post('/api/v1/work-orders', { data: { title, typeId: type.valueId, priorityId: lk.priorities[0].valueId, locationId: lk.locations[0].id }, headers });
  expect(made.status()).toBe(201);
  const wo = await made.json();
  const approved = await page.request.post(`/api/v1/work-orders/${wo.id}/transitions`, { data: { transition: 'approve', rowVersion: wo.rowVersion }, headers });
  expect(approved.status()).toBe(200);
  return approved.json();
}

async function r6aInProgress(page: Page): Promise<string> {
  const res = await page.request.get('/api/v1/work-orders?status=in_progress&pageSize=1');
  const body = await res.json();
  if (body.items?.length) return body.items[0].id;
  const wo = await r6aApproved(page, 'Failed-request check (R6a closeout)');
  const started = await page.request.post(`/api/v1/work-orders/${wo.id}/transitions`, { data: { transition: 'start', rowVersion: wo.rowVersion }, headers: await r6aHeaders(page) });
  expect(started.status()).toBe(200);
  return wo.id;
}

async function r6aCompleted(page: Page): Promise<string> {
  const res = await page.request.get('/api/v1/work-orders?status=completed&pageSize=1');
  const body = await res.json();
  if (body.items?.length) return body.items[0].id;
  const wo = await r6aApproved(page, 'Failed-request check (R6a verify)');
  await completeViaCloseout(page, wo.id);
  return wo.id;
}

test('Run 3 changed pages load with no failed request', async ({ page }) => {
  test.setTimeout(240_000); // R4a (disclosed edit): the inspection record page sets up a completed inspection through the API first
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  const results: string[] = [];
  let total = 0;
  for (const p of PAGES) {
    const path = typeof p.path === 'string' ? p.path : await p.path(page);
    const failed: string[] = [];
    const onResponse = (r: { status(): number; url(): string }) => { if (r.status() >= 400) failed.push(`${r.status()} ${new URL(r.url()).pathname}`); };
    const answered = answeredOk(page); // Run 17 (F1950): a request Chrome reports cancelled AFTER a successful answer (an observation artifact of no-store fetches) is not a failed request
    const onFailed = (r: { url(): string; failure(): { errorText: string } | null }) => { if (!(answered.has(r) && r.failure()?.errorText === 'net::ERR_ABORTED')) failed.push(`failed ${new URL(r.url()).pathname}`); };
    page.on('response', onResponse);
    page.on('requestfailed', onFailed);
    await page.goto(path);
    await page.waitForLoadState('networkidle');
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
    page.off('response', onResponse);
    page.off('requestfailed', onFailed);
    results.push(`${p.name} (${path}): ${failed.length}${failed.length ? ' - ' + failed.join(', ') : ''}`);
    total += failed.length;
  }
  console.log('FAILED-REQUESTS\n' + results.join('\n'));
  expect(total, results.join('\n')).toBe(0);
});

// Run 3 R2a (QA, contract section 5; disclosed edit): the public request pages, opened in a fresh unauthenticated context (no
// session). The form needs an enabled link: one is enabled through the API with acme's mail pointed at a local SMTP sink (the
// enable precondition "mail test"); the previous mail settings are put back afterwards when acme had some.
test('Run 3 R2a public request pages load with no failed request (no session)', async ({ page, browser }) => {
  test.setTimeout(180_000);
  const sink = new Sink();
  await sink.start();
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  const previous = await mailToSink(page, sink);
  try {
    const token = await enabledLinkViaApi(page, `Failed-request check ${Date.now().toString(36)}`, 'This form is not for emergencies.');
    const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL });
    const anon = await ctx.newPage();
    const results: string[] = [];
    let total = 0;
    for (const p of [
      { name: 'Report a problem', path: `/r/${token}` },
      { name: 'Check a report (no code)', path: '/r/status' },
      { name: 'Confirm (no token)', path: '/r/confirm' },
    ]) {
      const failed: string[] = [];
      const onResponse = (r: { status(): number; url(): string }) => { if (r.status() >= 400) failed.push(`${r.status()} ${new URL(r.url()).pathname}`); };
      const answered = answeredOk(anon); // Run 17 (F1950): a request Chrome reports cancelled AFTER a successful answer (an observation artifact of no-store fetches) is not a failed request
      const onFailed = (r: { url(): string; failure(): { errorText: string } | null }) => { if (!(answered.has(r) && r.failure()?.errorText === 'net::ERR_ABORTED')) failed.push(`failed ${new URL(r.url()).pathname}`); };
      anon.on('response', onResponse);
      anon.on('requestfailed', onFailed);
      await anon.goto(p.path);
      await anon.waitForLoadState('networkidle');
      await expect(anon.getByRole('heading', { level: 1 })).toBeVisible();
      anon.off('response', onResponse);
      anon.off('requestfailed', onFailed);
      results.push(`${p.name} (${p.path.replace(token, '<token>')}): ${failed.length}${failed.length ? ' - ' + failed.join(', ').replace(token, '<token>') : ''}`);
      total += failed.length;
    }
    await ctx.close();
    console.log('FAILED-REQUESTS (public)\n' + results.join('\n'));
    expect(total, results.join('\n')).toBe(0);
  } finally {
    await restoreMail(page, previous);
    await sink.stop();
  }
});
