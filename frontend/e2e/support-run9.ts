import { Browser, Page, expect } from '@playwright/test';
import { apiWrite } from './support-run5a';
import { uuidV7 } from './support-run5b';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { ADMIN } from './support-run5a';

/**
 * Run 16 R3 (FX16-3, F1731 a): the ONE precondition of the Run 9 E2E specs. Their fixtures come from the committed dev seed
 * (Wrenchwell.Tools DevSeedRun9Fixtures, part of seed-dev): asset "Press 4", document "Press 4 manual" (revisions 1 to 3), permit template
 * "Hot work (dev seed R7)" (published, location_detail required) under the Safety pack, test_pack switched on. Called in a test.beforeAll of
 * every Run 9 spec file: it signs in once as the acme administrator and fails the file at once with one message when a fixture is missing.
 */
export const RUN9_FIXTURES_HINT = 'run seed-dev on a fresh database (scripts/dev/db-reset.ps1 seeds it; the Run 9 fixtures are part of seed-dev)';

type Items<T> = T[] | { items?: T[] };
const list = <T>(b: Items<T>): T[] => (Array.isArray(b) ? b : b.items ?? []);

export async function requireRun9Fixtures(browser: Browser): Promise<void> {
  const ctx = await browser.newContext();
  try {
    const page = await ctx.newPage();
    await signIn(page, 'acme', ADMIN.email, ADMIN.name);
    const assets = list((await apiJson<Items<{ name: string; tag: string }>>(page, 'GET', '/api/v1/assets?search=Press%204&pageSize=100')).body);
    expect(assets.some((a) => a.name === 'Press 4'), `asset "Press 4" is missing - ${RUN9_FIXTURES_HINT}`).toBe(true);
    const docs = list((await apiJson<Items<{ title: string }>>(page, 'GET', '/api/v1/documents?q=Press%204%20manual')).body);
    expect(docs.some((d) => d.title === 'Press 4 manual'), `document "Press 4 manual" is missing - ${RUN9_FIXTURES_HINT}`).toBe(true);
    const templates = list((await apiJson<Items<{ name: string }>>(page, 'GET', '/api/v1/checklists/permit-templates')).body);
    expect(templates.some((t) => t.name === 'Hot work (dev seed R7)'), `permit template "Hot work (dev seed R7)" is missing - ${RUN9_FIXTURES_HINT}`).toBe(true);
  } finally {
    await ctx.close();
  }
}

/**
 * Run 17 R1 (FX17-5, F1928): a spec that needs a pack switched on for the organization switches it on itself through the API (the notice in
 * force confirmed, as the settings dialog does) and gets back a restore function that puts the previous organization state back, so it neither
 * depends on nor leaks into another spec's pack state (config-r3 turns regulated_records on and off again).
 */
export async function ensureOrgPackOn(page: Page, code: string, notices: { code: string; version: number }[], reason: string): Promise<() => Promise<void>> {
  const packs = list((await apiJson<Items<{ packId: string; code: string; organizationState: string }>>(page, 'GET', '/api/v1/packs/switches')).body);
  const pack = packs.find((p) => p.code === code);
  expect(pack, `the ${code} pack is installed`).toBeTruthy();
  if (pack!.organizationState === 'on') return async () => { /* it was on already: nothing to restore */ };
  const on = await apiWrite(page, 'POST', `/api/v1/packs/${pack!.packId}/switch`, { scope: 'organization', siteId: null, state: 'on', reason, noticeConfirmations: notices }, uuidV7());
  expect(on.status, `${code} switched on (API): ${JSON.stringify(on.body)}`).toBeLessThan(300);
  return async () => {
    const off = await apiWrite(page, 'POST', `/api/v1/packs/${pack!.packId}/switch`, { scope: 'organization', siteId: null, state: 'off', reason: `${reason} (restored)` }, uuidV7());
    expect(off.status, `${code} switched back off (API): ${JSON.stringify(off.body)}`).toBeLessThan(300);
  };
}

/**
 * Run 17 R1 (FX17-5, F1928, F1903): a configuration list value a spec needs (for example "Plan" in "Controlled document type", which the
 * fresh dev seed leaves empty) is added through the config list API when missing (find or create, idempotent); returns the value id.
 */
export async function ensureListValue(page: Page, listName: string, code: string, label: string): Promise<string> {
  type L = { id: string; name: string; values: { id: string; code: string }[] };
  const lists = await apiJson<L[]>(page, 'GET', '/api/v1/config/lists');
  expect(lists.status).toBe(200);
  const listRow = lists.body.find((l) => l.name === listName);
  expect(listRow, `the configuration list "${listName}"`).toBeTruthy();
  const hit = listRow!.values.find((v) => v.code === code);
  if (hit) return hit.id;
  const added = await apiJson(page, 'POST', `/api/v1/config/lists/${listRow!.id}/values`, { code, label, sortOrder: null, note: 'E2E value (Run 9 specs)' });
  expect(added.status, JSON.stringify(added.body)).toBeLessThan(300);
  const again = await apiJson<L[]>(page, 'GET', '/api/v1/config/lists');
  return again.body.find((l) => l.name === listName)!.values.find((v) => v.code === code)!.id;
}

/**
 * Run 17 R1 (FX17-7, F1929): a spec that needs a pack effective at one site (for example Fleet at North Plant, which run13-r1 switches on)
 * sets the site override on itself through the API (the notice in force confirmed). Idempotent; the override is left on (run13-r1 accepts an
 * override that is already on), so no spec depends on another having run first.
 */
export async function ensureSitePackOn(page: Page, code: string, siteId: string, notices: { code: string; version: number }[], reason: string): Promise<void> {
  type S = { packId: string; code: string; sites: { siteId: string; effective: boolean }[] };
  const packs = list((await apiJson<Items<S>>(page, 'GET', '/api/v1/packs/switches')).body);
  const pack = packs.find((p) => p.code === code);
  expect(pack, `the ${code} pack is installed`).toBeTruthy();
  if (pack!.sites.find((s) => s.siteId === siteId)?.effective) return;
  const on = await apiWrite(page, 'POST', `/api/v1/packs/${pack!.packId}/switch`, { scope: 'site', siteId, state: 'on', reason, noticeConfirmations: notices }, uuidV7());
  expect(on.status, `${code} switched on at the site (API): ${JSON.stringify(on.body)}`).toBeLessThan(300);
}
