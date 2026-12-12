// Run 8 WIRING ROUND W2 (QA Engineer, tests first, RED): navigation helpers for the w2-*.spec.ts files.
//
// Scott's ruling (K8-87): wiring is proved ONLY by a live check or an end-to-end test through the REAL screens. W2 is the
// navigation step (K8-85 item 1 / audit NAV-1): every hop in a W2 spec is a TAP on the real UI. These helpers therefore
// never call page.goto or softNavigateAsync after sign-in; they only locate what the mockups show and tap it.
//
// The navigation contract (design/ui-spec/scr-mob-*.html is the sole UI source; labels copied exactly):
//   - Tab bar (scr-mob-myday / sync / settings / scan / request-new / wo-list / notifications: <nav class="mm-tabs"
//     aria-label="Main">): testID ww-tabbar, five items in this order "My day", "Scan", "New", "Sync", "Settings".
//   - Back (every pushed screen: <a class="mm-back" aria-label="Back">&larr; Back</a>): testID ww-back, or a button/link
//     whose accessible name is exactly "Back".
//   - Sync strip (every signed-in screen: <div class="mm-sync" role="status"> ... <a>Details</a> or <a>Review</a>):
//     testID ww-sync-strip containing a tappable "Details" (or "Review" when something needs attention).
//   - My day rows (<div class="mm-card mm-card--tap">): the existing testID ww-myday-row, exposed as a button or link.
//   - Work order detail rows (<a class="mm-card mm-card--tap" href=...>): "Change status", "Checklist", "Time",
//     "Readings", "Parts", "Notes", "Photos"; bottom bar button "Close out".
//   - Every screen's h1 (mm-head) is an accessible heading (role heading) carrying the mockup's title.
import { expect, type Locator, type Page } from '@playwright/test';
import { supervisorClosesAsync, type Api, type Order } from './support-w1';

/** The first VISIBLE match: a web stack keeps earlier screens mounted (hidden), so text alone can match a hidden screen. */
export function vis(l: Locator): Locator {
  return l.filter({ visible: true }).first();
}

/** A screen's h1 from its mockup (mm-head), as an accessible heading. */
export function heading(page: Page, name: RegExp): Locator {
  return vis(page.getByRole('heading', { name }));
}

/** The header back control (mockup: <a class="mm-back" aria-label="Back">). */
export function back(page: Page): Locator {
  return vis(page.getByTestId('ww-back')
    .or(page.getByRole('button', { name: 'Back', exact: true }))
    .or(page.getByRole('link', { name: 'Back', exact: true })));
}

/** The tab bar (mockup: <nav class="mm-tabs" aria-label="Main">). */
export function tabBar(page: Page): Locator {
  return vis(page.getByTestId('ww-tabbar'));
}

/** One tab by its exact mockup label. The tab must be a tappable control (link, tab or button), not plain text. */
export function tab(page: Page, label: 'My day' | 'Scan' | 'New' | 'Sync' | 'Settings'): Locator {
  const bar = page.getByTestId('ww-tabbar').filter({ visible: true }).first();
  return bar.getByRole('tab', { name: label, exact: true })
    .or(bar.getByRole('link', { name: label, exact: true }))
    .or(bar.getByRole('button', { name: label, exact: true })).first();
}

export async function tapTabAsync(page: Page, label: 'My day' | 'Scan' | 'New' | 'Sync' | 'Settings'): Promise<void> {
  await expect(tabBar(page), `the tab bar (scr-mob-myday <nav class="mm-tabs" aria-label="Main">) is on screen`).toBeVisible({ timeout: 10_000 });
  const t = tab(page, label);
  await expect(t, `the "${label}" tab is a tappable control`).toBeVisible({ timeout: 10_000 });
  await t.click();
}

/** A tappable row/button by its mockup label (row titles start with the label; counts follow it). */
export function tappable(page: Page, label: string): Locator {
  const re = new RegExp(`^${label.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}\\b`);
  return vis(page.getByRole('button', { name: re }).or(page.getByRole('link', { name: re })));
}

export async function tapAsync(page: Page, label: string, why: string): Promise<void> {
  const t = tappable(page, label);
  await expect(t, why).toBeVisible({ timeout: 10_000 });
  await t.click();
}

export async function tapBackAsync(page: Page): Promise<void> {
  const b = back(page);
  await expect(b, 'the header "Back" control (mockup <a class="mm-back" aria-label="Back">) is on screen').toBeVisible({ timeout: 10_000 });
  await b.click();
}

/** My day is on screen: its h1 "My day" (scr-mob-myday mm-head). */
export async function expectMyDayAsync(page: Page): Promise<void> {
  await expect(heading(page, /^My day\b/), 'scr-mob-myday heading "My day"').toBeVisible({ timeout: 20_000 });
  await expect(page).toHaveURL(/\/my-day/);
}

/** The My day row for `orderNumber`, exposed as a tappable control (mockup mm-card--tap). */
export function myDayRow(page: Page, orderNumber: string): Locator {
  return vis(page.getByTestId('ww-myday-row').filter({ hasText: orderNumber }));
}

/** From My day, taps the order's row; ends on scr-mob-wo-detail (h1 = the order number). */
export async function openOrderFromMyDayAsync(page: Page, orderNumber: string): Promise<void> {
  const row = myDayRow(page, orderNumber);
  await expect(row, `My day lists the seeded order ${orderNumber} (precondition)`).toBeVisible({ timeout: 30_000 });
  await expect(row, 'a My day row is a tappable control (mockup mm-card--tap): role button or link')
    .toHaveAttribute('role', /^(button|link)$/);
  await row.click();
  await expectDetailAsync(page, orderNumber);
}

export async function expectDetailAsync(page: Page, orderNumber: string): Promise<void> {
  // the built path is the Expo router's (patterns-applied 14 note 5); the heading is the contract
  await expect(heading(page, new RegExp(`\\b${orderNumber}\\b`)), `scr-mob-wo-detail heading "${orderNumber}"`).toBeVisible({ timeout: 20_000 });
}

/**
 * An Approved order assigned to `userIds` that My day LISTS: GET /scheduling/my-day lists orders scheduled today or
 * OVERDUE (due before today, within overdue_lookback_days = 30), so the order is made due two days ago (PlanningMyDay.cs).
 * Made by the administrator API (synthetic). Pair it with `retireOrderAsync` so the list stays short across runs.
 */
export async function myDayOrderAsync(api: Api, userIds: string[], title: string): Promise<Order> {
  const lk = await api<{ types: { valueId: string; code: string }[]; priorities: { valueId: string; code: string }[]; locations: { id: string }[] }>('GET', '/api/v1/work-orders/lookups');
  expect(lk.status, JSON.stringify(lk.body)).toBe(200);
  const type = lk.body.types.find(x => x.code === 'routine_pm') ?? lk.body.types[0];
  const priority = lk.body.priorities.find(p => p.code === 'routine') ?? lk.body.priorities[0];
  const due = new Date(Date.now() - 2 * 86_400_000).toISOString().slice(0, 10);
  const made = await api<{ id: string; number: string; rowVersion: number }>('POST', '/api/v1/work-orders',
    { title, description: 'W2 navigation e2e (synthetic)', typeId: type.valueId, priorityId: priority.valueId, locationId: lk.body.locations[0].id, dueDate: due });
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  const approved = await api('POST', `/api/v1/work-orders/${made.body.id}/transitions`, { transition: 'approve', rowVersion: made.body.rowVersion });
  expect(approved.status, JSON.stringify(approved.body)).toBe(200);
  const assigned = await api('POST', `/api/v1/work-orders/${made.body.id}/assignments`, { userIds, teamId: null, acknowledgeWarnings: true, reason: 'E2E W2 set-up' });
  expect(assigned.status, JSON.stringify(assigned.body)).toBe(200);
  return { id: made.body.id, number: made.body.number, title };
}

/** Takes the order off every My day (the supervisor completes and closes it); never fails the test it cleans up after. */
export async function retireOrderAsync(api: Api, id: string): Promise<void> {
  await supervisorClosesAsync(api, id).catch(() => undefined);
}
