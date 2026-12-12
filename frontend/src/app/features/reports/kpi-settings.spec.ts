import { TestBed } from '@angular/core/testing';
import { DirtyTracker } from '../../shell/dirty';
import { KpiSettingsPage } from './kpi-settings';
import {
  ACCESS_SUPERVISOR, FORM_KEYS, NOT_AVAILABLE, OVERDUE_TEXT, SETTINGS_URL, SUPERVISOR_PERMS, VERSIONS_URL, buttons, controls, errorAt, field, fill, flushProblem, form, isOff,
  links, opIdOf, open, reasonOf, request, rowOf, seen, settings, step, text,
} from './reports-spec-kit';

/**
 * Run 6 R1b (QA, red first) scr-kpi-settings at /reports/kpi/settings (KpiSettingsPage; mockup scr-kpi-settings.html; RPT-13-AC1/AC2/AC3,
 * R1.4, R1.7). h1 "Report settings". API (built): GET /reports/settings -> KpiSettingView[] { key, kpiCode, inForce { versionNo, parameters,
 * effectiveFrom, text }, pending | null }; a change is a DRAFT through POST /reports/kpis/{kpiCode}/versions (A4: same approval path for all
 * four settings, including slow-mover days; the mockup's direct "Save" with reports.edit is NOT built - contract wins). Form
 * data-ww-form="kpi-settings-form"; Cancel clears its key.
 * QA assumptions (named in the report): one card per key titled "Overdue rule", "Schedule compliance basis", "Downtime cost rate",
 * "Slow-mover days"; in force shows the server text and "Version v<n>, effective <date>"; a pending change shows "Change awaiting approval",
 * the drafter's name, the effective date and "Open the draft" (link to /reports/kpi/<kpiCode>/versions); "Draft change" opens the form with
 * "Effective from", "Reason for change" and the parameter field ("Grace days", "Days with no issue"); submit "Save draft" (or "Save").
 */

const URL = '/reports/kpi/settings';
const card = (el: HTMLElement, title: string) => rowOf(el, title)!;

afterEach(() => { seen.length = 0; });

describe('scr-kpi-settings (RPT-13)', () => {
  it('RPT13_AC1_GivenTheSettings_WhenOpened_ThenEachCardShowsTheVersionInForceAndItsText', async () => {
    const { el, h } = await open(URL, { [SETTINGS_URL]: settings({ pending: false }) });
    expect(h.routeDebugElement?.componentInstance).toBeInstanceOf(KpiSettingsPage);
    expect(text(el.querySelector('h1'))).toBe('Report settings');
    for (const t of ['Overdue rule', 'Schedule compliance basis', 'Downtime cost rate', 'Slow-mover days']) expect(card(el, t), t).toBeTruthy();
    const overdue = card(el, 'Overdue rule');
    expect(text(overdue)).toContain(OVERDUE_TEXT(0));
    expect(text(overdue)).toMatch(/v1\b[\s\S]*2026-11-09/);
    expect(text(el)).not.toContain('Change awaiting approval');
  });

  it('RPT13_AC2_GivenAPendingDraft_WhenOpened_ThenTheCardShowsInForceAndPendingWithALinkToTheDraft', async () => {
    const { el } = await open(URL, { [SETTINGS_URL]: settings() });
    const overdue = card(el, 'Overdue rule');
    expect(text(overdue), 'in force').toContain(OVERDUE_TEXT(0));
    expect(text(overdue)).toContain('Change awaiting approval');
    expect(text(overdue)).toContain('Dana Whitfield');
    expect(text(overdue)).toContain('2026-12-01');
    expect(text(overdue), 'the pending text from the server').toContain(OVERDUE_TEXT(2));
    expect(links(overdue, /\/reports\/kpi\/wo\.overdue_count\/versions$/).length, 'Open the draft').toBeGreaterThan(0);
    expect(controls(overdue, /^Draft change$/).filter((c) => !isOff(c)), 'no second draft while one is pending').toEqual([]);
  });

  it('RPT13_AC2_GivenAnAdministrator_WhenDraftingSlowMoverDays_ThenItPostsAVersionDraftOfTheSettingKpi', async () => {
    const o = await open(URL, { [SETTINGS_URL]: settings({ pending: false }) });
    controls(card(o.el, 'Slow-mover days'), /^Draft change$/)[0].click();
    await step(o);
    const f = form(FORM_KEYS.settings);
    expect(f, 'form kpi-settings-form').toBeTruthy();
    fill(f!, /^Days with no issue/, '120');
    fill(f!, /^Effective from/, '2026-12-01');
    fill(f!, /^Reason for change/, 'Shorter slow-mover window for the plant');
    await step(o);
    buttons(form(FORM_KEYS.settings)!, /^(Save draft|Save)$/)[0].click();
    await step(o);
    const r = await request(o, VERSIONS_URL('inv.slow_movers'), 'POST');
    expect(r.request.body).toEqual(expect.objectContaining({ parameters: { no_issue_days: 120 }, effectiveFrom: '2026-12-01', changeReason: 'Shorter slow-mover window for the plant' }));
    expect(opIdOf(r)).toBeTruthy();
  });

  it('RPT13_AC3_GivenAPastDate_WhenDrafted_ThenTheRefusalShowsAtEffectiveFrom', async () => {
    const o = await open(URL, { [SETTINGS_URL]: settings({ pending: false }) });
    controls(card(o.el, 'Overdue rule'), /^Draft change$/)[0].click();
    await step(o);
    const f = form(FORM_KEYS.settings)!;
    fill(f, /^Grace days/, '2');
    fill(f, /^Effective from/, '2026-11-08');
    fill(f, /^Reason for change/, 'Back-dated attempt');
    await step(o);
    buttons(form(FORM_KEYS.settings)!, /^(Save draft|Save)$/)[0].click();
    await step(o);
    flushProblem(await request(o, VERSIONS_URL('wo.overdue_count'), 'POST'), 422, 'kpi_effective_date_past', { effectiveFrom: ['Choose today or a later date.'] });
    await step(o);
    expect(errorAt(field(form(FORM_KEYS.settings)!, /^Effective from/))).toContain('Choose today or a later date.');
  });

  it('R6R1_SET_GivenADirtySettingsForm_WhenCancelIsPressed_ThenItsKeyIsCleared', async () => {
    const o = await open(URL, { [SETTINGS_URL]: settings({ pending: false }) });
    controls(card(o.el, 'Overdue rule'), /^Draft change$/)[0].click();
    await step(o);
    fill(form(FORM_KEYS.settings)!, /^Reason for change/, 'Second thoughts');
    await step(o);
    const tracker = TestBed.inject(DirtyTracker);
    expect(tracker.dirty()).toBe(true);
    buttons(form(FORM_KEYS.settings)!.closest('[role="dialog"], section, .ww-card, main') ?? o.el, /^Cancel$/)[0].click();
    await step(o);
    expect(tracker.dirty()).toBe(false);
    expect(form(FORM_KEYS.settings)).toBeFalsy();
  });

  it('R6R1_SET_GivenAViewOnlyUserWithoutCostAccess_WhenOpened_ThenReadOnlyAndTheCostRateIsNotAvailable', async () => {
    const { el } = await open(URL, { [SETTINGS_URL]: settings({ pending: false, costHidden: true }) }, SUPERVISOR_PERMS, ACCESS_SUPERVISOR);
    for (const c of controls(el, /^Draft change$/)) {
      expect(isOff(c), 'draft needs reports.administer').toBe(true);
      expect(reasonOf(c)).toMatch(/reports\.administer|Read only/i);
    }
    const rate = card(el, 'Downtime cost rate');
    expect(text(rate)).toContain(NOT_AVAILABLE);
    expect(text(rate)).not.toMatch(/\b850\b|(?<![\w.,])0\.00\b/);
  });
});
