import { Browser, Page, expect } from '@playwright/test';
import { apiJson } from './support-r2a';
import { firstSite } from './support-r2b';
import { apiWrite, asPerson, opId, secondAdmin } from './support-run5a';

// Run 14 E2E set-up helpers (QA H8): a spec that may run before the chains (the desktop project runs first) makes the refrigerant site
// ready through the product API, never SQL: the hvac_refrigerant pack on at North Plant with every notice of the file confirmed, the leak-rate
// method chosen by two people (REF-21) and the comfort-cooling parameter set approved by the second administrator (RC15). Idempotent: each
// step is skipped when the stack already has it.

const PACK = 'hvac_refrigerant';
const METHOD_KEY = 'refrigerant.leak_rate_method';
const NOTICES = [{ code: 'refrigerant_applicability', version: 1 }, { code: 'refrigerant_disposition_notice', version: 1 }];
const items = <T>(b: unknown): T[] => (Array.isArray(b) ? (b as T[]) : ((b as { items?: T[] })?.items ?? []));
const siteToday = () => new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());

type Lookups = { classes: { id: string; label: string; active: boolean }[] };

/** The pack on at North Plant (the appliance class provisioned), the method chosen and its comfort-cooling set approved. */
export async function ensureRefrigerantSite(page: Page, browser: Browser, stamp: string): Promise<void> {
  const site = await firstSite(page);
  const lookups = (await apiJson<Lookups>(page, 'GET', '/api/v1/assets/lookups')).body;
  if (!lookups.classes.some((c) => /refrigerant/i.test(c.label))) {
    const packs = (await apiJson<{ packId: string; code: string }[]>(page, 'GET', '/api/v1/packs/switches')).body;
    const pack = packs.find((p) => p.code === PACK);
    expect(pack, 'the hvac_refrigerant pack is loaded (load-packs)').toBeTruthy();
    const on = await apiWrite(page, 'POST', `/api/v1/packs/${pack!.packId}/switch`, {
      scope: 'site', siteId: site.id, state: 'on', reason: `E2E Run 14 set-up ${stamp}`, noticeConfirmations: NOTICES,
    }, opId());
    expect(on.status, `switch the pack on at North Plant (API set-up): ${JSON.stringify(on.body)}`).toBeLessThan(300);
  }

  const second = await asPerson(browser, await secondAdmin(page, browser, stamp));
  try {
    const list = await apiJson<{ items: { key: string; value: unknown }[] }>(page, 'GET', `/api/v1/refrigerant/settings?siteId=${site.id}`);
    expect(list.status, 'the refrigerant settings list').toBe(200);
    let method = String(items<{ key: string; value: unknown }>(list.body).find((s) => s.key === METHOD_KEY)?.value ?? 'not_chosen');
    if (method !== 'annualizing' && method !== 'rolling_average') {
      const draft = await apiWrite<{ id: string }>(page, 'PUT', `/api/v1/refrigerant/settings/${METHOD_KEY}`,
        { siteId: site.id, value: 'annualizing', reason: `E2E Run 14 method ${stamp}`, effectiveFrom: siteToday() }, opId());
      expect(draft.status, `draft the method (API set-up): ${JSON.stringify(draft.body)}`).toBeLessThan(300);
      const ok = await apiWrite(second.page, 'POST', `/api/v1/refrigerant/settings/${draft.body.id}/approve`, {}, opId());
      expect(ok.status, `the second administrator approves the method: ${JSON.stringify(ok.body)}`).toBeLessThan(300);
      method = 'annualizing';
    }
    const code = `refrigerant.84_106.comfort_cooling.${method === 'rolling_average' ? 'rolling' : 'annualizing'}`;
    const drafts = items<{ id: string; code: string }>((await apiJson(page, 'GET', `/api/v1/calculations/parameter-sets?packCode=${PACK}&status=draft`)).body).filter((s) => s.code === code);
    for (const set of drafts) {
      const ok = await apiWrite(second.page, 'POST', `/api/v1/calculations/parameter-sets/${set.id}/approve`, {}, opId());
      expect(ok.status, `the second administrator approves ${code}: ${JSON.stringify(ok.body)}`).toBeLessThan(300);
    }
  } finally {
    await second.ctx.close();
  }
}
