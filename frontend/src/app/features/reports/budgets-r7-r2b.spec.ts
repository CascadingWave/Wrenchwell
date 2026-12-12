import { TestRequest } from '@angular/common/http/testing';
import { Opened, buttons, open, param, path, seen, step, text } from './reports-spec-kit';
import { BUDGETS, BUDGETS_URL, VS_ACTUAL_URL, budget, vsActual } from './reports-spec-kit-r2';

/**
 * Run 7 R2b (QA, red first), CO-R7-17 AC2: the Budgets page gains an "All sites" first option in the FILTER site select (value empty); choosing
 * it calls GET /reports/budgets and /reports/budgets/vs-actual WITHOUT siteId (the server rolls up K309/K310 and labels it "All sites" or
 * "Your sites (n of m)" in the vs-actual siteName); the page shows the server's label as the caption and hides the per-site edit actions
 * (Retire on budget lines) in that view; the SET form keeps a mandatory single site (no All sites option there); the default stays the first site.
 * QA assumptions: the caption is any visible text outside the select controls equal to the server's label; per-site edit actions are the
 * "Retire" / "Retire budget" buttons of the budget lines.
 */

const URL = '/reports/budgets';

afterEach(() => { seen.length = 0; });

const rollUp = (label: string) => (r: TestRequest) => (param(r, 'siteId') ? vsActual() : vsActual({ siteId: null, siteName: label }));
const lists = (r: TestRequest) => (param(r, 'siteId') ? BUDGETS() : [...BUDGETS(), budget({ id: 'b9', siteId: 's2', siteName: 'Eastside Depot', amountUsd: 2500 })]);

/** Visible text of the page without the select controls (whose options also read "All sites"). */
function captionText(el: HTMLElement): string {
  const copy = el.cloneNode(true) as HTMLElement;
  for (const s of [...copy.querySelectorAll('select')]) s.remove();
  return text(copy);
}

async function allSites(label: string): Promise<Opened> {
  const o = await open(URL, { [VS_ACTUAL_URL]: rollUp(label), [BUDGETS_URL]: lists });
  const select = o.el.querySelector('#bud-f-site') as HTMLSelectElement;
  expect(select, 'the filter site select').toBeTruthy();
  const first = select.options[0];
  expect(first?.value ?? 'missing', 'an "All sites" first option with an empty value (RED today: no such option)').toBe('');
  expect(text(first)).toMatch(/^All sites$/);
  seen.length = 0;
  select.value = '';
  select.dispatchEvent(new Event('change', { bubbles: true }));
  await step(o);
  return o;
}

describe('scr-rpt-budgets All sites (CO-R7-17 AC2)', () => {
  it('CO_R7_17_AC2_GivenAnAllSitesAdministrator_WhenAllSitesChosen_ThenBothReadsCarryNoSiteIdAndTheCaptionIsTheServerLabel', async () => {
    const o = await allSites('All sites');
    const reads = seen.filter((r) => path(r.request) === VS_ACTUAL_URL || path(r.request) === BUDGETS_URL);
    expect(reads.length, 'both reads are made again').toBeGreaterThanOrEqual(2);
    for (const r of reads) expect(param(r, 'siteId'), `${path(r.request)} carries no siteId`).toBeNull();
    expect(captionText(o.el)).toContain('All sites');
  });

  it('CO_R7_17_AC2_GivenASiteLimitedAdministrator_WhenAllSitesChosen_ThenTheYourSitesCaption', async () => {
    const o = await allSites('Your sites (2 of 3)');
    expect(captionText(o.el)).toContain('Your sites (2 of 3)');
  });

  it('CO_R7_17_AC2_GivenTheAllSitesView_WhenShown_ThenNoPerSiteEditActionAndTheSetFormStillNeedsOneSite', async () => {
    const o = await allSites('All sites');
    expect(buttons(o.el, /^Retire( budget)?$/).length, 'no per-site edit action in the roll-up view').toBe(0);
    const add = [...o.el.querySelectorAll('button, a')].find((b) => /^(Add budget|Set budget|Set a budget)$/.test(text(b))) as HTMLElement | undefined;
    if (add) {
      add.click();
      await step(o);
      const formSite = o.el.querySelector('#bud-site') as HTMLSelectElement | null;
      expect(formSite, 'the set form site select').toBeTruthy();
      expect([...formSite!.options].map((x) => text(x)), 'the set form offers no All sites choice').not.toContain('All sites');
    }
  });

  it('CO_R7_17_AC2_GivenThePage_WhenOpened_ThenTheDefaultStaysTheFirstSite', async () => {
    await open(URL, { [VS_ACTUAL_URL]: rollUp('All sites'), [BUDGETS_URL]: lists });
    const vs = seen.filter((r) => path(r.request) === VS_ACTUAL_URL);
    expect(vs.length).toBeGreaterThan(0);
    expect(param(vs[vs.length - 1], 'siteId'), 'the first read is per site (unchanged default)').toMatch(/^s[12]$/);
  });
});
