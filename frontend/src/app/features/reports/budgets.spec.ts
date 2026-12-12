import {
  BARE_ZERO, NOT_AVAILABLE, Opened, buttons, choose, controls, errorAt, field, fill, flushProblem, form, open, opIdOf, param, path, pending, request, routerUrl,
  seen, set, step, text, visible,
} from './reports-spec-kit';
import {
  ACCESS_ADMIN_NO_COSTS, ACCESS_SUPERVISOR_COSTS, ADMIN_NO_COST_PERMS, BUDGETS, BUDGETS_URL, FORM_KEYS_R2, PARTIAL_2, SUPERVISOR_COST_PERMS, VS_ACTUAL_URL,
  ZERO_BUDGET, budget, vsActual, vsActualNotSetUp, vsActualSentinel, vsActualYear, vsActualZeroAndNoBudget,
} from './reports-spec-kit-r2';

/**
 * Run 6 R2b (QA, red first) scr-rpt-budgets at /reports/budgets (a lazy child of the ONE 'reports' parent; mockup scr-rpt-budgets.html;
 * RPT-27-AC1..AC6, K304, r2_contract.md section 2). h1 "Budgets". API (built, ReportingEndpointsR2.cs): GET /reports/budgets?siteId=&from=&to=
 * -> ReportBudgetView[]; GET /reports/budgets/vs-actual?siteId=&month=YYYY-MM-01 (or &year=) -> BudgetVsActualView (siteId REQUIRED by the
 * service); POST /reports/budgets { siteId, periodStart, category, amountUsd, note?, reason?, rowVersion? } with X-Client-Operation-Id;
 * POST /reports/budgets/{id}/retire { reason, rowVersion } with X-Client-Operation-Id; 422 budget_amount_invalid (errors.amountUsd),
 * budget_period_invalid (errors.periodStart), budget_category_invalid, reason_required (errors.reason).
 * Binding UI decisions: form data-ww-form "rpt-budget-form" (+ one retire reason form, FORM_KEYS_R2.retire); variance and percent are the
 * SERVER's (never computed in the client: the sentinel fixture proves it); "Not set up" never 0; zero budget shows the server's percent text;
 * the page is for reports.administer PLUS cost access (K304): a Supervisor with view_costs but without administer, and an administrator without
 * cost access, get no budget figures AND cause no budget request (no 403 in the failed-request counter); the decision comes from the server's
 * GET /reports/access (draftKpi = reports.administer, viewCosts), never re-derived from permission keys.
 * QA assumptions (named in the report): filters "Site" (select of the person's sites; the vs-actual call always carries a siteId) and a month;
 * table columns Category, Budget (USD), Actual (USD), Variance (USD) and a percent column; money printed with two decimals (a thousands comma
 * allowed); the main action "Add budget" (or "Set budget") opens rpt-budget-form with "Site", "Category" (options labor, parts, other),
 * "Period start" or "Month" (a date or month input; the body always carries the first of the month), "Budget amount (USD)", "Note"; submit
 * "Save budget"; a budget line offers "Retire" (or "Retire budget") opening a reason form with "Reason" and a submit "Retire" / "Retire budget".
 * Mockup vs entry (flagged): the mockup hint "Variance = budget minus actual" contradicts the entry and the server (actual minus budget,
 * -300.00 in RPT-27-AC2); the screen must not print the mockup's sentence. The mockup's Period select (Month / Quarter / Year) is not built:
 * the server stores months only.
 */

const URL = '/reports/budgets';
const base = (vs: unknown = vsActual(), list: unknown = BUDGETS()) => ({ [VS_ACTUAL_URL]: vs, [BUDGETS_URL]: list });
/** A money figure as printed: optional sign (a hyphen or the minus sign), optional $, an optional thousands comma, two decimals. */
function money(n: string): RegExp {
  const neg = n.startsWith('-');
  const [i, d] = n.replace('-', '').split('.');
  const int = i.replace(/\B(?=(\d{3})+(?!\d))/g, ',?');
  return new RegExp(`(?<![\\d.,])${neg ? '[-\\u2212]' : '\\+?'}\\$?${int}\\.${d}(?!\\d)`);
}

afterEach(() => { seen.length = 0; });

const budgetRequests = (o: Opened) => o.http.match((r) => path(r).startsWith(BUDGETS_URL));
/** The vs-actual line whose category cell reads the label (the server's label: Labor, Parts, Other, Total). */
const rowFor = (el: HTMLElement, label: string) => {
  const hits = [...el.querySelectorAll('tbody tr, [role="row"]')]
    .filter((r) => [...r.querySelectorAll('th, td, [role="cell"], [role="rowheader"]')].some((c) => text(c) === label)) as HTMLElement[];
  // the budget-against-actual line (it carries a percent or the server's state words), not a line of the budget list
  return hits.find((r) => /%|Not set up|No budget|Not available/.test(text(r))) ?? hits[0];
};
const RETIRE_ANY = /^\/api\/v1\/reports\/budgets\/(b[123])\/retire$/;

async function openForm(o: Opened): Promise<HTMLFormElement> {
  controls(o.el, /^(Add budget|Set budget|Set a budget)$/)[0].click();
  await step(o);
  const f = form(FORM_KEYS_R2.budget);
  if (!f) throw new Error('no form rpt-budget-form');
  return f;
}

function period(f: HTMLFormElement, ymd: string): void {
  const p = field(f, /^(Period start|Month|Period)/);
  if (!p) throw new Error('no period field');
  set(p, (p as HTMLInputElement).type === 'month' ? ymd.slice(0, 7) : ymd);
}

describe('scr-rpt-budgets (RPT-27)', () => {
  it('R6R2_BUD_GivenAnAdministratorWithCosts_WhenOpened_ThenH1BudgetsAndTheVsActualOfASiteAndMonthIsAsked', async () => {
    const o = await open(URL, base());
    expect(text(o.el.querySelector('h1'))).toBe('Budgets');
    const vs = seen.filter((r) => path(r.request) === VS_ACTUAL_URL);
    expect(vs.length, 'GET /reports/budgets/vs-actual').toBeGreaterThan(0);
    const last = vs[vs.length - 1];
    expect(param(last, 'siteId'), 'a site is always sent (the service needs one)').toMatch(/^s[12]$/);
    expect(param(last, 'month') ?? param(last, 'year'), 'a month (first day) or a year').toMatch(/^(\d{4}-\d{2}-01|\d{4})$/);
  });

  it('RPT27_AC2_GivenTheEntryFixture_WhenShown_ThenBudgetActualVarianceAndPercentPerCategoryAndThePartialLabel', async () => {
    const { el } = await open(URL, base());
    const labor = rowFor(el, 'Labor')!;
    expect(labor, 'the Labor line').toBeTruthy();
    expect(text(labor)).toMatch(money('10000.00'));
    expect(text(labor)).toMatch(money('9400.00'));
    expect(text(labor)).toMatch(money('-600.00'));
    expect(text(labor)).toMatch(/[-−]6\.0\s?%/);
    const parts = rowFor(el, 'Parts')!;
    expect(text(parts)).toMatch(money('600.00'));
    expect(text(parts)).toMatch(/\+?15\.0\s?%/);
    expect(text(parts), 'partial label from the server').toContain(PARTIAL_2);
    expect(text(rowFor(el, 'Other'))).toMatch(money('-300.00'));
    expect(text(rowFor(el, 'Other'))).toMatch(/[-−]30\.0\s?%/);
    const total = rowFor(el, 'Total')!;
    expect(text(total)).toMatch(money('15000.00'));
    expect(text(total)).toMatch(money('14700.00'));
    expect(text(total)).toMatch(money('-300.00'));
    expect(text(total)).toMatch(/[-−]2\.0\s?%/);
    expect(text(el), 'the definition version shows').toMatch(/\b(v1|Version 1|version 1)\b/);
    expect(text(el), 'never the mockup sentence that contradicts the entry').not.toMatch(/budget minus actual/i);
    expect(text(el), 'live').toMatch(/\bLive\b|As of/);
  });

  it('R6R2_BUD_GivenASentinelVariance_WhenShown_ThenTheServerFigureIsPrintedNeverAClientComputedOne', async () => {
    const { el } = await open(URL, base(vsActualSentinel()));
    const labor = rowFor(el, 'Labor')!;
    expect(text(labor)).toMatch(money('-611.11'));
    expect(text(labor)).toMatch(/[-−]6\.11\s?%/);
    expect(text(el), 'no client-side actual minus budget').not.toMatch(money('-600.00'));
  });

  it('RPT27_AC3_GivenASiteWithNoBudget_WhenShown_ThenNotSetUpAndNeverAZeroOrAVariance', async () => {
    const { el } = await open(URL, base(vsActualNotSetUp(), []));
    expect(text(el)).toContain('Not set up');
    for (const label of ['Labor', 'Parts', 'Other', 'Total']) {
      const r = rowFor(el, label);
      if (!r) continue;
      expect(text(r), `${label}: no invented 0.00`).not.toMatch(/(?<![\d,.])0\.00\b/);
      expect(text(r), `${label}: no percent`).not.toMatch(/\d\s?%/);
    }
    expect(text(el), 'no bare zero anywhere').not.toMatch(/(?<![\d,.])0\.00\b/);
  });

  it('RPT27_AC3_GivenAZeroBudgetAndACategoryWithNoBudget_WhenShown_ThenTheServerPercentTextAndNoBudgetWithItsCount', async () => {
    const { el } = await open(URL, base(vsActualZeroAndNoBudget()));
    const parts = rowFor(el, 'Parts')!;
    expect(text(parts)).toMatch(money('120.00'));
    expect(text(parts)).toContain(ZERO_BUDGET);
    expect(text(rowFor(el, 'Other'))).toMatch(/No budget/i);
    expect(text(rowFor(el, 'Total'))).toContain('1 category with no budget left out of the total');
  });

  it('RPT27_AC6_GivenAnAnnualViewCoveringTenMonths_WhenShown_ThenTheCoverageLineIsShown', async () => {
    const { el } = await open(URL, base(vsActualYear()));
    expect(text(el)).toContain('budget covers 10 of 12 months');
  });

  it('R6R2_BUD_GivenTwoSites_WhenTheSiteFilterChanges_ThenVsActualIsAskedForThatSite', async () => {
    const o = await open(URL, base());
    choose(o.el, /^Site/, 's2', /Riverside Depot/);
    await step(o, { [VS_ACTUAL_URL]: vsActualNotSetUp() });
    const asked = seen.filter((r) => path(r.request) === VS_ACTUAL_URL).map((r) => param(r, 'siteId'));
    expect(asked, 'vs-actual for Riverside Depot').toContain('s2');
    expect(text(o.el)).toContain('Not set up');
  });

  it('RPT27_AC1_GivenTheForm_WhenABudgetIsSaved_ThenItPostsSitePeriodCategoryAndAmountWithAnOperationIdAndReReads', async () => {
    const o = await open(URL, base());
    const f = await openForm(o);
    choose(f, /^Site/, 's1', /Northgate Plant/);
    choose(f, /^Category/, 'labor', /labor/i);
    period(f, '2026-12-01');
    fill(f, /^Budget amount/, '24000.00');
    fill(f, /^Note/, 'Winter shutdown work included.');
    await step(o);
    buttons(form(FORM_KEYS_R2.budget)!, /^Save budget$/)[0].click();
    const post = await request(o, BUDGETS_URL, 'POST');
    expect(opIdOf(post), 'X-Client-Operation-Id').toBeTruthy();
    const b = post.request.body as Record<string, unknown>;
    expect([b['siteId'], b['periodStart'], b['category'], Number(b['amountUsd']), b['note']]).toEqual(['s1', '2026-12-01', 'labor', 24000, 'Winter shutdown work included.']);
    expect(b, 'the client never sends a variance or a total').not.toHaveProperty('varianceUsd');
    post.flush(budget({ id: 'b9', periodStart: '2026-12-01', amountUsd: 24000, note: 'Winter shutdown work included.' }));
    const before = seen.length;
    await step(o);
    expect(seen.slice(before).some((r) => path(r.request).startsWith(BUDGETS_URL)), 'the page re-reads from the server').toBe(true);
    expect(form(FORM_KEYS_R2.budget), 'the form closes').toBeNull();
  });

  it('negative RPT27_AC5_GivenANegativeAmount_WhenSaved_ThenTheErrorIsAtTheAmountFieldAndNothingIsStored', async () => {
    const o = await open(URL, base());
    const f = await openForm(o);
    choose(f, /^Site/, 's1', /Northgate Plant/);
    choose(f, /^Category/, 'parts', /parts/i);
    period(f, '2026-12-01');
    fill(f, /^Budget amount/, '-500');
    await step(o);
    buttons(form(FORM_KEYS_R2.budget)!, /^Save budget$/)[0].click();
    await step(o);
    const posts = pending(o, BUDGETS_URL);
    // either the client refuses it, or the server's 422 is shown at the field
    for (const p of posts) flushProblem(p, 422, 'budget_amount_invalid', { amountUsd: ['Enter an amount in US dollars of zero or more, with at most two decimals.'] });
    await step(o);
    const amount = field(form(FORM_KEYS_R2.budget)!, /^Budget amount/);
    expect(form(FORM_KEYS_R2.budget), 'the form stays open').not.toBeNull();
    expect(errorAt(amount)).toMatch(/zero or more|0 or more/i);
    expect(amount?.getAttribute('aria-invalid')).toBe('true');
  });

  it('negative RPT27_AC4_GivenAnExistingLine_WhenTheServerAsksForAReason_ThenTheMessageShowsAndTheFormKeepsTheValues', async () => {
    const o = await open(URL, base());
    const f = await openForm(o);
    choose(f, /^Site/, 's1', /Northgate Plant/);
    choose(f, /^Category/, 'labor', /labor/i);
    period(f, '2026-03-01');
    fill(f, /^Budget amount/, '10500.00');
    await step(o);
    buttons(form(FORM_KEYS_R2.budget)!, /^Save budget$/)[0].click();
    const post = await request(o, BUDGETS_URL, 'POST');
    flushProblem(post, 422, 'reason_required', { reason: ['Enter 5 to 300 characters.'] }, 'Give the reason for the change (5 to 300 characters).');
    await step(o);
    expect(visible(o.el)).toMatch(/reason/i);
    expect((field(form(FORM_KEYS_R2.budget)!, /^Budget amount/) as HTMLInputElement).value, 'the typed amount is kept').toMatch(/^10500(\.00)?$/);
  });

  it('RPT27_AC4_GivenABudgetLine_WhenRetiredWithAReason_ThenItPostsTheReasonAndRowVersionWithAnOperationIdAndNeverDeletes', async () => {
    const o = await open(URL, base());
    const retire = controls(o.el, /^Retire( budget)?\b/)[0];
    expect(retire, 'a Retire action on a budget line (GET /reports/budgets)').toBeTruthy();
    retire.click();
    await step(o);
    const rf = form(FORM_KEYS_R2.retire);
    expect(rf, `the retire reason form data-ww-form="${FORM_KEYS_R2.retire}"`).toBeTruthy();
    buttons(rf!, /^Retire( budget)?$/)[0].click();
    await step(o);
    expect(o.http.match((r) => r.method === 'POST' && RETIRE_ANY.test(path(r))).length, 'no POST without a reason').toBe(0);
    expect(errorAt(field(rf!, /^Reason/))).toMatch(/reason/i);
    fill(rf!, /^Reason/, 'Plant plan replaced by the revised forecast');
    await step(o);
    buttons(form(FORM_KEYS_R2.retire)!, /^Retire( budget)?$/)[0].click();
    let post = o.http.match((r) => r.method === 'POST' && RETIRE_ANY.test(path(r)))[0];
    for (let i = 0; !post && i < 50; i++) {
      await step(o);
      post = o.http.match((r) => r.method === 'POST' && RETIRE_ANY.test(path(r)))[0];
    }
    expect(post, 'POST /reports/budgets/{id}/retire').toBeTruthy();
    expect(opIdOf(post)).toBeTruthy();
    expect(post.request.body).toEqual(expect.objectContaining({ reason: 'Plant plan replaced by the revised forecast', rowVersion: 1 }));
    const id = RETIRE_ANY.exec(path(post.request))![1];
    post.flush(budget({ id, retiredAt: '2026-11-09T16:00:00Z', retiredBy: 'u-me', retiredReason: 'Plant plan replaced by the revised forecast', rowVersion: 2 }));
    await step(o, { [BUDGETS_URL]: BUDGETS().filter((b) => b.id !== id) });
    expect(o.http.match((r) => r.method === 'DELETE').length, 'never a DELETE').toBe(0);
  });

  it('K304_GivenASupervisorWithViewCostsButNoAdminister_WhenBudgetsIsOpened_ThenNoBudgetRequestAndNoFigures', async () => {
    const o = await open(URL, base(), SUPERVISOR_COST_PERMS, ACCESS_SUPERVISOR_COSTS);
    expect(seen.filter((r) => path(r.request).startsWith(BUDGETS_URL)).length + budgetRequests(o).length, 'no budget request at all (no 403)').toBe(0);
    const url = routerUrl();
    if (url !== '/denied') expect(text(o.el)).toMatch(/do not have access to budgets|reports\.administer/i);
    expect(text(o.el)).not.toMatch(/10,?000\.00|Add budget|Save budget/);
  });

  it('K304_GivenAnAdministratorWithoutCostAccess_WhenBudgetsIsOpened_ThenNoBudgetRequestAndNotAvailableForYourRole', async () => {
    const o = await open(URL, base(), ADMIN_NO_COST_PERMS, ACCESS_ADMIN_NO_COSTS);
    expect(seen.filter((r) => path(r.request).startsWith(BUDGETS_URL)).length + budgetRequests(o).length, 'no budget request at all').toBe(0);
    const url = routerUrl();
    if (url !== '/denied') expect(text(o.el)).toMatch(new RegExp(`${NOT_AVAILABLE}|work_orders\\.view_costs`));
    expect(text(o.el)).not.toMatch(BARE_ZERO);
  });

  it('R6R2_BUD_GivenTheServerRefusesTheRead_WhenShown_ThenAnErrorStateAndNoFigures', async () => {
    const o = await open(URL, { [BUDGETS_URL]: [] });
    for (const r of o.http.match((x) => path(x) === VS_ACTUAL_URL)) flushProblem(r, 503, 'unavailable', {}, 'Unavailable');
    await step(o);
    expect(text(o.el)).toMatch(/unavailable|could not be loaded|Try again/i);
    expect(text(o.el), 'values are not shown because they cannot be confirmed').not.toMatch(/(?<![\d,.])0\.00\b/);
  });

  it('R6R2_BUD_GivenTheBudgetsPage_WhenRead_ThenNoWriteHappensOnOpenAndTheBreadcrumbNamesReports', async () => {
    const o = await open(URL, base());
    expect(o.http.match((r) => r.method !== 'GET').length, 'opening the page writes nothing').toBe(0);
    expect(text(o.el.querySelector('nav[aria-label="Breadcrumb"], .ww-crumbs'))).toMatch(/^Reports\b.*Budgets$/);
  });
});
