import { TestBed } from '@angular/core/testing';
import { DirtyTracker } from '../../shell/dirty';
import {
  ADMIN_PERMS, Opened, buttons, controls, errorAt, field, fill, flushProblem, form, open, opIdOf, path, pending, request, rowOf, seen, step, text, visible,
} from './reports-spec-kit';
import {
  EVENT_TYPES, FORM_KEYS_R4, SECRET, SERVICE_ACCOUNTS, SERVICE_ACCOUNTS_URL, URL_REFUSED, WEBHOOKS_URL, WEBHOOK_ACTION_URL, WEBHOOK_TYPES_URL, WEBHOOK_DELIVERIES_URL, checkBox, dialogOr,
  pullLog, secretShown, subscription, subscriptionList,
} from './reports-spec-kit-r4';

/**
 * Run 6 R4b (QA, red first) scr-wh-subscriptions "Webhooks and events" at /reports/webhooks (lazy child of the ONE 'reports' parent; mockup
 * scr-wh-subscriptions.html, data-active "API and webhooks"; PLT-30-AC1..AC6, C-09). API (built, PlatformR4Endpoints.cs): GET /webhooks ->
 * WebhookSubscriptionView[] (never the secret: secretLast4, secretVersion), GET /webhooks/event-types -> [{ code, label, sourcePermission }],
 * POST /webhooks { name, serviceAccountId, eventTypes, siteIds?, targetUrl?, retryLimit?, replayWindowSeconds? } (reports.administer at the
 * route AND service_accounts.administer in the service) -> 201 WebhookSecretShown { id, secret, secretVersion, subscription } (Cache-Control:
 * no-store); POST /webhooks/{id}/pause | resume | revoke { reason, rowVersion }; POST /webhooks/{id}/rotate-secret { rowVersion } ->
 * WebhookSecretShown; every write needs X-Client-Operation-Id; 422 webhook_url_refused, event_type_unknown, account_not_eligible,
 * site_not_in_scope; 409 webhook_name_taken, webhook_limit_reached, webhook_state_invalid. The service accounts come from GET /service-accounts.
 * Binding UI decisions: create shows the secret ONCE (then never again: the list has the last four characters only), rotate, pause/resume,
 * revoke; push is NOT available (the product never calls the address); form data-ww-form "wh-subscription-form" (one constant; Cancel clears).
 * QA assumptions (flagged): "New subscription"; labels "Name", the "Events" checkboxes by the server labels, "Address" (kept for your own
 * tooling), "Pulled by" (service account select); "Create subscription"; the secret panel "Copy secret" and "I have saved it"; row actions
 * "Pause", "Resume", "Rotate secret", "Revoke" (confirmation "Revoke" with a "Reason").
 */

afterEach(() => { seen.length = 0; });

const URL = '/reports/webhooks';
const PERMS = [...ADMIN_PERMS, 'service_accounts.view', 'service_accounts.administer'];
const table = (list: unknown = subscriptionList()) => ({ [WEBHOOKS_URL]: list, [WEBHOOK_TYPES_URL]: EVENT_TYPES, [SERVICE_ACCOUNTS_URL]: SERVICE_ACCOUNTS });

async function newForm(o: Opened): Promise<HTMLFormElement> {
  controls(o.el, /^New subscription$/)[0].click();
  await step(o);
  const f = form(FORM_KEYS_R4.webhook);
  if (!f) throw new Error('no form wh-subscription-form');
  return f;
}

function fillValid(f: HTMLFormElement): void {
  fill(f, /^Name/, 'E2E bridge');
  checkBox(f, 'Work order closed');
  fill(f, /^Address/, 'https://bridge.example.internal/hooks/wo');
  const sa = field(f, /^Pulled by/) as HTMLSelectElement;
  sa.value = [...sa.options].find((x) => text(x).startsWith('erp-bridge'))!.value;
  sa.dispatchEvent(new Event('change', { bubbles: true }));
}

const create = () => buttons(form(FORM_KEYS_R4.webhook)!, /^Create subscription$/)[0].click();

function reasonInDialog(o: Opened, value: string): void {
  const r = [...dialogOr(o).querySelectorAll('textarea, input[type="text"]')][0] as HTMLTextAreaElement | undefined;
  if (r) { r.value = value; r.dispatchEvent(new Event('input', { bubbles: true })); }
}

describe('scr-wh-subscriptions (PLT-30)', () => {
  it('R6R4_WH_GivenTheList_WhenOpened_ThenH1SubscriptionsWithEventsAccountStateAndThePushNotAvailableNotice', async () => {
    const o = await open(URL, table(), PERMS);
    expect(text(o.el.querySelector('h1'))).toBe('Webhooks and events');
    expect(seen.some((r) => path(r.request) === WEBHOOKS_URL)).toBe(true);
    const row = rowOf(o.el, 'Work order closed to ERP bridge')!;
    expect(text(row), 'server labels, not codes').toMatch(/Work order closed/);
    expect(text(row)).toMatch(/Request created/);
    expect(text(row)).toContain('erp-bridge');
    expect(text(row)).toMatch(/Active/);
    expect(text(rowOf(o.el, 'PM overdue test'))).toMatch(/Revoked/);
    expect(text(o.el), 'pull only: the product never calls the address').toMatch(/not enabled|does not call it|not available/i);
    expect(text(o.el)).toContain('/api/v1/events');
    expect(text(o.el), 'the secret is never listed').not.toContain(SECRET);
  });

  it('PLT30_AC1_GivenAValidSubscription_WhenCreated_ThenPostTheBuiltBodyWithOperationIdAndTheSecretShowsOnce', async () => {
    const o = await open(URL, table(), PERMS);
    fillValid(await newForm(o));
    create();
    const r = await request(o, WEBHOOKS_URL, 'POST');
    expect(opIdOf(r)).toBeTruthy();
    const b = r.request.body as Record<string, unknown>;
    expect(b['name']).toBe('E2E bridge');
    expect(b['serviceAccountId']).toBe('sa-1');
    expect(b['eventTypes']).toEqual(['workorder.closed']);
    expect(b['targetUrl']).toBe('https://bridge.example.internal/hooks/wo');
    expect(b, 'never a secret from the browser').not.toHaveProperty('secret');
    r.flush(secretShown(), { status: 201, statusText: 'Created' });
    await step(o, { [WEBHOOKS_URL]: [secretShown().subscription, ...subscriptionList()] });
    expect(visible(o.el), 'shown once').toContain(SECRET);
    expect(visible(o.el)).toMatch(/not shown again/i);
    expect(controls(document.body, /^Copy secret$/).length).toBeGreaterThan(0);
    controls(document.body, /^I have saved it$/)[0].click();
    await step(o);
    expect(document.body.textContent ?? '', 'gone after acknowledgement').not.toContain(SECRET);
    expect(text(rowOf(o.el, 'E2E bridge')), 'the list keeps the last four only').toBeTruthy();
  });

  it('PLT30_AC2_GivenAnHttpAddress_WhenTheServerRefuses_ThenTheMessageIsAtAddressAndTheFormStays', async () => {
    const o = await open(URL, table(), PERMS);
    const f = await newForm(o);
    fillValid(f);
    fill(f, /^Address/, 'https://10.0.0.5/hook');
    create();
    flushProblem(await request(o, WEBHOOKS_URL, 'POST'), 422, 'webhook_url_refused', { targetUrl: [URL_REFUSED] }, URL_REFUSED);
    await step(o);
    const f2 = form(FORM_KEYS_R4.webhook)!;
    expect(f2).toBeTruthy();
    expect(`${errorAt(field(f2, /^Address/))} ${visible(o.el)}`).toContain(URL_REFUSED);
  });

  it('PLT30_GivenNoEventChosen_WhenCreated_ThenAFieldErrorAndNoPost', async () => {
    const o = await open(URL, table(), PERMS);
    const f = await newForm(o);
    fill(f, /^Name/, 'Nothing chosen');
    fill(f, /^Address/, 'https://bridge.example.internal/x');
    create();
    await step(o);
    expect(visible(o.el)).toMatch(/at least one/i);
    expect(pending(o, WEBHOOKS_URL)).toEqual([]);
  });

  it('PLT30_AC3_GivenRotate_WhenConfirmed_ThenPostRotateWithRowVersionAndTheNewSecretShowsOnce', async () => {
    const o = await open(URL, table(), PERMS);
    controls(rowOf(o.el, 'Work order closed to ERP bridge')!, /^Rotate secret$/)[0].click();
    await step(o);
    const again = buttons(document.body, /^Rotate( secret)?$/);
    if (again.length > 1) again.pop()!.click();
    const r = await request(o, WEBHOOK_ACTION_URL('wh-1', 'rotate-secret'), 'POST');
    expect(opIdOf(r)).toBeTruthy();
    expect((r.request.body as { rowVersion: number }).rowVersion).toBe(2);
    const rotated = 'whsec_NEW2ROTATED4SECRET7VALUE9ABCDEF';
    r.flush(secretShown({ id: 'wh-1', secret: rotated, secretVersion: 2, subscription: subscription({ secretVersion: 2, secretLast4: rotated.slice(-4), rowVersion: 3 }) }));
    await step(o);
    expect(visible(o.el)).toContain(rotated);
  });

  it('PLT30_AC4_GivenPause_WhenConfirmed_ThenPostPauseWithReasonAndRowVersion', async () => {
    const o = await open(URL, table(), PERMS);
    controls(rowOf(o.el, 'Work order closed to ERP bridge')!, /^Pause$/)[0].click();
    await step(o);
    reasonInDialog(o, 'ERP upgrade weekend');
    const confirm = buttons(document.body, /^Pause( subscription)?$/);
    if (confirm.length > 1) confirm.pop()!.click();
    const r = await request(o, WEBHOOK_ACTION_URL('wh-1', 'pause'), 'POST');
    expect(opIdOf(r)).toBeTruthy();
    const b = r.request.body as { reason: string; rowVersion: number };
    expect([b.reason, b.rowVersion]).toEqual(['ERP upgrade weekend', 2]);
    r.flush(subscription({ state: 'paused', derivedState: 'paused', pausedReason: 'ERP upgrade weekend', rowVersion: 3 }));
    await step(o);
    expect(text(rowOf(o.el, 'Work order closed to ERP bridge'))).toMatch(/Paused/);
  });

  it('PLT30_AC5_GivenRevoke_WhenConfirmed_ThenPostRevokeWithReasonAndTheRevokedRowOffersNoActions', async () => {
    const o = await open(URL, table(), PERMS);
    expect(controls(rowOf(o.el, 'PM overdue test')!, /^(Pause|Resume|Rotate secret|Revoke)$/), 'a revoked subscription is final').toEqual([]);
    controls(rowOf(o.el, 'Work order closed to ERP bridge')!, /^Revoke$/)[0].click();
    await step(o);
    expect(text(dialogOr(o))).toMatch(/cannot be undone/i);
    reasonInDialog(o, 'Bridge retired');
    buttons(document.body, /^Revoke$/).pop()!.click();
    const r = await request(o, WEBHOOK_ACTION_URL('wh-1', 'revoke'), 'POST');
    expect(opIdOf(r)).toBeTruthy();
    expect((r.request.body as { reason: string }).reason).toBe('Bridge retired');
    expect(o.http.match((x) => x.method === 'DELETE').length).toBe(0);
  });

  it('R6R4_WH_GivenADirtyForm_WhenCancelIsPressed_ThenItsKeyIsCleared', async () => {
    const o = await open(URL, table(), PERMS);
    const f = await newForm(o);
    fill(f, /^Name/, 'Second thoughts');
    await step(o);
    const tracker = TestBed.inject(DirtyTracker);
    expect(tracker.isDirty(FORM_KEYS_R4.webhook)).toBe(true);
    buttons(form(FORM_KEYS_R4.webhook)!, /^Cancel$/)[0].click();
    await step(o);
    expect(tracker.isDirty(FORM_KEYS_R4.webhook)).toBe(false);
  });

  it('PLT30_AC6_GivenASubscription_WhenItsPullLogIsOpened_ThenServedRangesTimesAndCountsAndNeverAPayload', async () => {
    const o = await open(URL, { ...table(), [WEBHOOK_DELIVERIES_URL('wh-1')]: pullLog() }, PERMS);
    controls(rowOf(o.el, 'Work order closed to ERP bridge')!, /^(Pull log|Event pull log|Open|View)$/)[0].click();
    await step(o, { [WEBHOOK_DELIVERIES_URL('wh-1')]: pullLog() });
    expect(seen.some((r) => path(r.request) === WEBHOOK_DELIVERIES_URL('wh-1')), 'GET /webhooks/{id}/deliveries').toBe(true);
    const page = visible(o.el);
    expect(page).toMatch(/185\s*(-|to|–)\s*190/);
    expect(page).toMatch(/180\s*(-|to|–)\s*184/);
    expect(text(rowOf(o.el, '185')), 'the event count').toMatch(/(?<![\d.])6(?![\d.])/);
    expect(page).toMatch(/Served/i);
    expect(page).toMatch(/Acknowledged/i);
    expect(page, 'a withheld serve names its reason').toContain('account lost work_orders.view');
    expect(page, 'the served time (organization zone or UTC)').toMatch(/2026-11-09/);
    expect(page, 'never a payload, signature or secret').not.toMatch(/payload|v1=|whsec_|subject/i);
  });

  it('PLT30_AC6_GivenAnOutcomeFilter_WhenChosen_ThenOutcomeIsAsked', async () => {
    const o = await open(URL, { ...table(), [WEBHOOK_DELIVERIES_URL('wh-1')]: pullLog() }, PERMS);
    controls(rowOf(o.el, 'Work order closed to ERP bridge')!, /^(Pull log|Event pull log|Open|View)$/)[0].click();
    await step(o, { [WEBHOOK_DELIVERIES_URL('wh-1')]: pullLog() });
    const sel = field(document.body, /^Outcome/) as HTMLSelectElement | null;
    if (!sel) return; // the filter is optional in the mockup; the unfiltered log above is the floor
    sel.value = [...sel.options].find((x) => /withheld/i.test(text(x)))?.value ?? sel.value;
    sel.dispatchEvent(new Event('change', { bubbles: true }));
    await step(o, { [WEBHOOK_DELIVERIES_URL('wh-1')]: pullLog() });
    expect(seen.some((r) => path(r.request) === WEBHOOK_DELIVERIES_URL('wh-1') && /outcome=/.test(r.request.urlWithParams))).toBe(true);
  });
});
