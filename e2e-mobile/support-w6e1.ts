// Run 8 EVIDENCE ROUND W6-E1 (QA Engineer): helpers for the w6e1-*.spec.ts files (K8-107: an entry is Resolved only with
// live evidence through the REAL screens). Every hop after sign-in is a TAP on the real screens (W2 shell, K8-89); the
// administrator's API (web 4430 cookie session) is only set-up and server truth. page.route is used ONLY to stand in for
// the network (a lost response, a slow link, a server answer the live stack cannot be made to give) - each use is named
// in its spec.
import { expect, type Browser, type BrowserContext, type Locator, type Page } from '@playwright/test';
import { TechEmail, adminAsync, ensureEnrolledAsync, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync, type Api } from './support-w1';
import { expectMyDayAsync, tapAsync, vis } from './support-w2';

export type Admin = { ctx: BrowserContext; api: Api };

/** The administrator's API, the technician enrolled and his earlier web installs retired; the phone NOT yet signed in. */
export async function setUpAsync(browser: Browser): Promise<{ admin: Admin; techId: string }> {
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  await revokeWebInstallsAsync(admin.api, [techId]);
  return { admin, techId };
}

/** Signs the technician in on the phone's real screens and waits for My day. */
export async function techOnMyDayAsync(page: Page): Promise<void> {
  await mobileSignInAsync(page, TechEmail);
  await expectMyDayAsync(page);
}

/** The computed font size (px) of every VISIBLE text-bearing leaf element inside `root` (or the page), with its text. */
export async function fontSizesAsync(page: Page): Promise<{ text: string; px: number }[]> {
  return page.evaluate(() => {
    const out: { text: string; px: number }[] = [];
    const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
    for (let n = walker.nextNode(); n !== null; n = walker.nextNode()) {
      const t = (n.textContent ?? '').trim();
      const el = n.parentElement;
      if (t.length === 0 || el === null) continue;
      const r = el.getBoundingClientRect();
      const cs = getComputedStyle(el);
      if (r.width === 0 || r.height === 0 || cs.visibility === 'hidden' || cs.display === 'none') continue;
      // hidden ancestors (the web stack keeps earlier screens mounted, hidden)
      let hidden = false;
      for (let a: HTMLElement | null = el; a !== null; a = a.parentElement) {
        const s = getComputedStyle(a);
        if (s.display === 'none' || s.visibility === 'hidden' || a.getAttribute('aria-hidden') === 'true') { hidden = true; break; }
      }
      if (hidden) continue;
      out.push({ text: t.slice(0, 60), px: parseFloat(cs.fontSize) });
    }
    return out;
  });
}

/** The size of every VISIBLE button/link (role or element) on the page, with its accessible text. */
export async function targetsAsync(page: Page): Promise<{ name: string; w: number; h: number }[]> {
  const all = page.locator('[role="button"], [role="link"], [role="tab"], button, a[href]').filter({ visible: true });
  const n = await all.count();
  const out: { name: string; w: number; h: number }[] = [];
  for (let i = 0; i < n; i++) {
    const l = all.nth(i);
    const box = await l.boundingBox();
    if (box === null) continue;
    const name = ((await l.getAttribute('aria-label')) ?? (await l.innerText().catch(() => ''))).trim().replace(/\s+/g, ' ').slice(0, 50);
    out.push({ name, w: Math.round(box.width), h: Math.round(box.height) });
  }
  return out;
}

export async function horizontalOverflowAsync(page: Page): Promise<boolean> {
  return page.evaluate(() => document.documentElement.scrollWidth > document.documentElement.clientWidth + 1);
}

/** Notes: from the work order detail, "Notes" -> "Add note" -> text -> "Save note"; asserts the device said saved. */
export async function addNoteAsync(page: Page, text: string): Promise<void> {
  await tapAsync(page, 'Add note', 'scr-mob-notes "Add note"');
  await vis(page.getByTestId('ww-note-text')).fill(text);
  await tapAsync(page, 'Save note', 'scr-mob-notes "Save note"');
  await expect(vis(page.getByText(/Saved on this device/)), 'the note is saved on the device').toBeVisible({ timeout: 15_000 });
}

/** The strip's words (testID ww-sync-strip) without its link. */
export async function stripWordsAsync(page: Page): Promise<string> {
  const strip = vis(page.getByTestId('ww-sync-strip'));
  await expect(strip).toBeVisible({ timeout: 20_000 });
  return (await strip.innerText()).replace(/\s*(Details|Review)\s*$/, '').trim();
}

export function visibleText(page: Page, re: RegExp | string): Locator {
  return vis(page.getByText(re));
}

export async function retireAll(api: Api, ids: string[], retire: (api: Api, id: string) => Promise<void>): Promise<void> {
  for (const id of ids) await retire(api, id);
}

/** Taps the header Back until the tab bar shows (the tab bar is on root screens only), then taps the tab. */
export async function tabAsync(page: Page, label: 'My day' | 'Scan' | 'New' | 'Sync' | 'Settings'): Promise<void> {
  const { tabBar, tapBackAsync, tapTabAsync } = await import('./support-w2');
  for (let i = 0; i < 6 && !(await tabBar(page).isVisible().catch(() => false)); i++) {
    await tapBackAsync(page);
    await page.waitForTimeout(500);
  }
  await tapTabAsync(page, label);
}
