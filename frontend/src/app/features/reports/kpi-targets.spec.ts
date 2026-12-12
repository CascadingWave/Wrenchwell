import { TestBed } from '@angular/core/testing';
import { DirtyTracker } from '../../shell/dirty';
import { KpiTargetsPage } from './kpi-targets';
import {
  ACCESS_SUPERVISOR, FORM_KEYS, KPIS_URL, SUPERVISOR_PERMS, TARGETS_URL, buttons, choose, controls, errorAt, field, fill, flushProblem, form, isOff, kpiList, opIdOf, open, param,
  path, reasonOf, request, rowOf, seen, step, target, text,
} from './reports-spec-kit';

/**
 * Run 6 R1b (QA, red first) scr-kpi-targets at /reports/kpi/targets (KpiTargetsPage; mockup scr-kpi-targets.html; RPT-14-AC1/AC3/AC5,
 * R1.5, R1.7). h1 "KPI targets". API (built): GET /reports/targets[?kpi=&siteId=&history=true] -> KpiTargetView[]; POST /reports/targets
 * { kpiCode, siteId?, value, effectiveFrom, note? } (201) with X-Client-Operation-Id; 422 target_effective_date_past (errors.effectiveFrom),
 * target_value_invalid (errors.value), kpi_no_direction, scope_not_supported. Direction is fixed by the KPI (never sent). The KPI choices come
 * from GET /reports/kpis. Form data-ww-form="kpi-target-form"; Cancel clears its key.
 * QA assumptions (named in the report): columns KPI, Scope ("All sites" for siteId null, else the site name), Target, Direction words, From,
 * To, Set by; "Set a target" (main action) opens the form with "KPI" (select of codes), "Scope" (select: "" or "all" = All sites, else the
 * site id), "Target" (number), "Effective from", "Note"; submit "Save target"; "Show history" asks history=true; a KPI with direction none is
 * not offered (or its option disabled).
 */

const URL = '/reports/kpi/targets';
const base = (list: unknown[] = [target(), target({ id: 't2', siteId: 's1', siteName: 'Northgate Plant', value: 10, rag: null, ragText: null })]) =>
  ({ [TARGETS_URL]: list, [KPIS_URL]: kpiList() });

afterEach(() => { seen.length = 0; });

async function openForm(o: Awaited<ReturnType<typeof open>>): Promise<HTMLFormElement> {
  controls(o.el, /^Set a target$/)[0].click();
  await step(o);
  const f = form(FORM_KEYS.target);
  if (!f) throw new Error('no form kpi-target-form');
  return f;
}

describe('scr-kpi-targets (RPT-14)', () => {
  it('R6R1_TGT_GivenTargets_WhenOpened_ThenEachRowShowsScopeValueDirectionDatesAndSetBy', async () => {
    const { el, h } = await open(URL, base());
    expect(h.routeDebugElement?.componentInstance).toBeInstanceOf(KpiTargetsPage);
    expect(text(el.querySelector('h1'))).toBe('KPI targets');
    const org = [...el.querySelectorAll('tbody tr, [role="row"]')].find((r) => text(r).includes('Overdue work orders') && text(r).includes('All sites'));
    expect(org, 'org-wide row "All sites"').toBeTruthy();
    expect(text(org)).toMatch(/\b15\b/);
    expect(text(org)).toContain('Lower is better');
    expect(text(org)).toContain('2026-11-09');
    expect(text(org)).toContain('Avery Admin');
    expect(rowOf(el, 'Northgate Plant'), 'site row').toBeTruthy();
  });

  it('RPT14_AC1_GivenAnEditor_WhenSettingASiteTarget_ThenItPostsKpiSiteValueDateAndNoteWithAnOperationId', async () => {
    const o = await open(URL, base());
    const f = await openForm(o);
    choose(f, /^KPI/, 'wo.overdue_count', /Overdue work orders/);
    await step(o);
    choose(form(FORM_KEYS.target)!, /^Scope/, 's1', /Northgate Plant/);
    fill(form(FORM_KEYS.target)!, /^Target/, '12');
    fill(form(FORM_KEYS.target)!, /^Effective from/, '2026-12-01');
    fill(form(FORM_KEYS.target)!, /^Note/, 'Plant agreement 2027');
    await step(o);
    expect(text(form(FORM_KEYS.target)), 'direction fixed by the KPI').toContain('Lower is better');
    buttons(form(FORM_KEYS.target)!, /^Save target$/)[0].click();
    await step(o);
    const r = await request(o, TARGETS_URL, 'POST');
    expect(r.request.body).toEqual(expect.objectContaining({ kpiCode: 'wo.overdue_count', siteId: 's1', value: 12, effectiveFrom: '2026-12-01', note: 'Plant agreement 2027' }));
    expect((r.request.body as Record<string, unknown>)['direction'], 'direction is never sent').toBeUndefined();
    expect(opIdOf(r)).toBeTruthy();
    r.flush(target({ id: 't3', siteId: 's1', siteName: 'Northgate Plant', value: 12, effectiveFrom: '2026-12-01' }), { status: 201, statusText: 'Created' });
    await step(o);
    expect(form(FORM_KEYS.target), 'the form closes').toBeFalsy();
  });

  it('RPT14_AC3_GivenABackDatedTarget_WhenSaved_ThenTheRefusalShowsAtEffectiveFromAndNothingIsAdded', async () => {
    const o = await open(URL, base());
    await openForm(o);
    choose(form(FORM_KEYS.target)!, /^KPI/, 'wo.overdue_count', /Overdue work orders/);
    await step(o);
    fill(form(FORM_KEYS.target)!, /^Target/, '12');
    fill(form(FORM_KEYS.target)!, /^Effective from/, '2026-11-01');
    buttons(form(FORM_KEYS.target)!, /^Save target$/)[0].click();
    await step(o);
    flushProblem(await request(o, TARGETS_URL, 'POST'), 422, 'target_effective_date_past', { effectiveFrom: ['Choose today or a later date.'] });
    const el = await step(o);
    expect(form(FORM_KEYS.target), 'the form stays').toBeTruthy();
    expect(errorAt(field(form(FORM_KEYS.target)!, /^Effective from/))).toContain('Choose today or a later date.');
    expect([...el.querySelectorAll('tbody tr')].some((r) => text(r).includes('2026-11-01')), 'no row for the refused target').toBe(false);
  });

  it('R6R1_TGT_GivenANegativeValue_WhenSaved_ThenTheRefusalShowsAtTarget', async () => {
    const o = await open(URL, base());
    await openForm(o);
    choose(form(FORM_KEYS.target)!, /^KPI/, 'wo.overdue_count', /Overdue work orders/);
    await step(o);
    fill(form(FORM_KEYS.target)!, /^Target/, '-1');
    fill(form(FORM_KEYS.target)!, /^Effective from/, '2026-12-01');
    const save = buttons(form(FORM_KEYS.target)!, /^Save target$/)[0];
    save.click();
    await step(o);
    for (const p of o.http.match((x) => path(x) === TARGETS_URL && x.method === 'POST')) flushProblem(p, 422, 'target_value_invalid', { value: ['Enter a number of zero or more.'] });
    await step(o);
    expect(errorAt(field(form(FORM_KEYS.target)!, /^Target/))).toMatch(/zero or more|0 or more/);
  });

  it('R6R1_TGT_GivenAKpiWithoutDirection_WhenTheFormIsOpened_ThenItIsNotOffered', async () => {
    const o = await open(URL, base());
    const f = await openForm(o);
    const kpi = field(f, /^KPI/) as HTMLSelectElement;
    const opt = [...kpi.options].find((x) => x.value === 'inv.stock_value');
    expect(!opt || opt.disabled, 'direction none takes no target (kpi_no_direction)').toBe(true);
  });

  it('R6R1_TGT_GivenShowHistory_WhenPressed_ThenHistoryIsAsked', async () => {
    const o = await open(URL, base());
    const show = controls(o.el, /^Show history$/)[0] ?? (field(o.el, /^Show history$/) as HTMLInputElement | null);
    expect(show, 'a Show history control').toBeTruthy();
    show!.click();
    await step(o);
    expect(seen.some((r) => path(r.request) === TARGETS_URL && param(r, 'history') === 'true')).toBe(true);
  });

  it('R6R1_TGT_GivenADirtyTargetForm_WhenCancelIsPressed_ThenItsKeyIsCleared', async () => {
    const o = await open(URL, base());
    await openForm(o);
    fill(form(FORM_KEYS.target)!, /^Note/, 'Second thoughts');
    await step(o);
    const tracker = TestBed.inject(DirtyTracker);
    expect(tracker.dirty()).toBe(true);
    buttons(form(FORM_KEYS.target)!.closest('[role="dialog"], dialog, section, main') ?? o.el, /^Cancel$/)[0].click();
    await step(o);
    expect(tracker.dirty()).toBe(false);
    expect(form(FORM_KEYS.target)).toBeFalsy();
  });

  it('RPT14_AC5_GivenNoEditRight_WhenOpened_ThenSetATargetIsDisabledWithTheReason', async () => {
    const { el } = await open(URL, base(), SUPERVISOR_PERMS, ACCESS_SUPERVISOR);
    const set = controls(el, /^Set a target$/);
    for (const c of set) {
      expect(isOff(c)).toBe(true);
      expect(reasonOf(c)).toMatch(/reports\.edit|Read only/i);
    }
    expect(controls(el, /^Edit$/).filter((c) => !isOff(c)), 'no row edit').toEqual([]);
  });

  it('R6R1_TGT_GivenNoTargets_WhenOpened_ThenTheEmptyStateWithNextStep', async () => {
    const { el } = await open(URL, base([]));
    expect(text(el)).toContain('No targets set yet');
  });
});
