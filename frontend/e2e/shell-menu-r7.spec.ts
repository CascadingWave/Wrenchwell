import { expect, Page, test } from '@playwright/test';
import { signIn, answeredOk } from './support';

// Run 7 FND-R7-15 (QA qa23, written red first, before the CSS fix): below 760 CSS px the Menu button sets ww-menu-open on
// .ww-app, but the standard shell's phone rule in src/styles/ww.css shows the side menu only for is-menu-open, so the phone
// menu never opens. This spec drives the real shell at 320 x 640 (phone project, @phone): the side menu is hidden, opens on
// Menu (aria-expanded true), closes on Menu, opens again and navigates to Users (and closes after navigating), the page has
// no horizontal overflow at 320 px, and no request fails.

test.use({ viewport: { width: 320, height: 640 } });

type Failure = { url: string; status: number; method: string };

function watch(page: Page) {
  const failures: Failure[] = [];
  page.on('response', (r) => {
    if (r.status() < 400) return;
    failures.push({ url: r.url(), status: r.status(), method: r.request().method() });
  });
  const answered = answeredOk(page); // Run 17 (F1950): a request Chrome reports cancelled AFTER a successful answer (an observation artifact of no-store fetches) is not a failed request
  page.on('requestfailed', async (r) => {
    if (answered.has(r) && r.failure()?.errorText === 'net::ERR_ABORTED') return;
    if (/favicon/.test(r.url()) || r.url().startsWith('blob:')) return;
    // a GET that got its 2xx response and was then reported net::ERR_ABORTED by Chromium did not fail
    const res = await r.response().catch(() => null);
    if (r.method() === 'GET' && res && res.status() < 400 && /ERR_ABORTED/.test(r.failure()?.errorText ?? '')) return;
    failures.push({ url: r.url(), status: 0, method: r.method() });
  });
  return {
    check: (where: string) => {
      const list = failures.splice(0);
      console.log(`${where}: ${list.length} failed requests`);
      expect(list, `${where}: failed requests`).toEqual([]);
    },
  };
}

test('@phone FND-R7-15: the Menu button opens and closes the side menu at 320 px, and a menu link navigates and closes it', async ({ page }) => {
  const failed = watch(page);
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');

  const side = page.locator('#ww-side');
  const nav = side.getByRole('navigation', { name: 'Main navigation' });
  const menu = page.getByRole('button', { name: 'Menu', exact: true });

  // (1) closed before the Menu click
  await expect(menu).toBeVisible();
  await expect(menu).toHaveAttribute('aria-expanded', 'false');
  await expect(side).toBeHidden();

  // (2) Menu opens it
  await menu.click();
  await expect(side, 'FND-R7-15: the side menu is shown after Menu').toBeVisible();
  await expect(nav).toBeVisible();
  await expect(menu).toHaveAttribute('aria-expanded', 'true');

  // (3) Menu again closes it
  await menu.click();
  await expect(side).toBeHidden();
  await expect(menu).toHaveAttribute('aria-expanded', 'false');

  // (4) open again, open the Admin group if collapsed, follow Users; the menu closes after navigating
  await menu.click();
  await expect(side).toBeVisible();
  const admin = nav.getByRole('button', { name: /^\s*Admin/ });
  if ((await admin.getAttribute('aria-expanded')) !== 'true') await admin.click();
  await expect(admin).toHaveAttribute('aria-expanded', 'true');
  const users = nav.getByRole('link', { name: 'Users', exact: true }).first();
  await expect(users).toBeVisible();
  await users.click();
  await expect(page).toHaveURL(/\/admin\/users(\?|$)/);
  await expect(page.getByRole('heading', { name: 'Users', level: 1 })).toBeVisible();
  await expect(side).toBeHidden();
  await expect(menu).toHaveAttribute('aria-expanded', 'false');

  // (5) no horizontal overflow at 320 px on the Users page
  const scrollWidth = await page.evaluate(() => document.documentElement.scrollWidth);
  expect(scrollWidth, 'no horizontal page scroll at 320 px').toBeLessThanOrEqual(320 + 1);

  // (6) no failed requests
  failed.check('FND-R7-15 phone menu');
});
