import { Locator, Page, expect } from '@playwright/test';
import { apiJson } from './support-r2a';
import { main } from './support-r4b';

// Run 3 R5b E2E support (QA): the shared comment thread (scr-cmt-thread) inside scr-wom-detail (/work-orders/:id), scr-wom-execute
// (/work/:id) and scr-wrq-detail (/requests/:id), plus out-of-band API reads. Seeded organization acme: Avery Admin (admin@acme.test),
// Pat Planner (planner@acme.test), Toni Tech (ops@x.test, technician at North Plant). API shapes: backend Run3/R5bQa.cs H1-H12
// (QA assumptions; the Developer rules at Gate 3 if they differ).
// Selectors (design/ui-spec/scr-cmt-thread.html and the R3a panel's accessible names, kept per contract "Frontend"): the thread is a
// region named "Comments (n)"; the composer is form[data-ww-form="cmt-thread"] labelled "Add a comment" with the textarea "Comment",
// the radios "Internal" / "Visible to requester" and the button "Post comment"; the confirm dialog "Show this to the requester?" with
// "Post as visible" / "Keep internal"; the mention picker is a listbox "People you can mention" of options. QA assumptions on markup the
// mockup does not draw: each comment is a list item; its per-item actions are buttons "Edit", "Hide", "Make visible to requester",
// "View earlier versions"; Hide opens a dialog with a "Reason" field and a confirm button whose name starts with "Hide"; a hidden
// comment reads "Comment hidden" with the reason.

export const PLANNER = { email: 'planner@acme.test', name: 'Pat Planner' };
export const SEALED_NOTE = 'Comments do not change the record. To correct it, add an addendum.';

export type CommentView = { id: string; body?: string | null; visibility: string; status?: string; authorName?: string; afterSeal?: boolean };

/** The thread region (heading "Comments (n)") on the current page. */
export function thread(page: Page): Locator {
  return main(page).getByRole('region', { name: /^Comments/ }).first();
}

/** The thread's composer form. */
export function composer(page: Page): Locator {
  return main(page).locator('form[data-ww-form="cmt-thread"]').first();
}

/** One comment item of the thread holding the text. */
export function item(page: Page, text: string | RegExp): Locator {
  return thread(page).getByRole('listitem').filter({ hasText: text }).first();
}

/** Opens the thread: a "Comments" tab or section when the screen uses tabs (execute), else scrolls the region into view. */
export async function openThread(page: Page): Promise<Locator> {
  const tab = main(page).getByRole('tab', { name: /^Comments/ });
  if (await tab.count()) await tab.first().click();
  const region = thread(page);
  await region.scrollIntoViewIfNeeded();
  await expect(region).toBeVisible();
  return region;
}

function items<T>(body: unknown): T[] {
  if (Array.isArray(body)) return body as T[];
  const o = body as { items?: T[]; comments?: T[] };
  return o?.items ?? o?.comments ?? [];
}

export async function woComments(page: Page, id: string): Promise<CommentView[]> {
  const res = await apiJson<unknown>(page, 'GET', `/api/v1/work-orders/${id}/comments`);
  expect(res.status, JSON.stringify(res.body)).toBe(200);
  return items<CommentView>(res.body);
}

export async function rqComments(page: Page, id: string): Promise<CommentView[]> {
  const res = await apiJson<unknown>(page, 'GET', `/api/v1/requests/${id}/comments`);
  expect(res.status, JSON.stringify(res.body)).toBe(200);
  return items<CommentView>(res.body);
}

/** Posts a comment through the API (set-up for the requester path); returns its id. */
export async function postViaApi(page: Page, subject: 'requests' | 'work-orders', id: string, body: string, visibility: 'internal' | 'requester'): Promise<string> {
  const res = await apiJson<{ id: string }>(page, 'POST', `/api/v1/${subject}/${id}/comments`, { body, visibility, mentions: [], attachmentIds: [] });
  expect(res.status, JSON.stringify(res.body)).toBe(201);
  return res.body.id;
}

/** The caller's in-app notifications (inbox API) as raw JSON text and the items. */
export async function inbox(page: Page): Promise<{ text: string; items: { subjectRecordId?: string; subject?: string; body?: string }[] }> {
  const res = await apiJson<{ items: { subjectRecordId?: string; subject?: string; body?: string }[] }>(page, 'GET', '/api/v1/notifications?pageSize=50');
  expect(res.status).toBe(200);
  return { text: JSON.stringify(res.body), items: res.body.items ?? [] };
}

/** Types a mention through the picker: "@" plus the query, then picks the option whose text starts with the name. */
export async function mention(form: Locator, page: Page, query: string, name: string): Promise<void> {
  const box = form.getByLabel(/^Comment/);
  await box.pressSequentially(`@${query}`);
  const list = page.getByRole('listbox', { name: /People you can mention/ });
  await expect(list).toBeVisible();
  await list.getByRole('option', { name: new RegExp(`^${name}`) }).first().click();
}
