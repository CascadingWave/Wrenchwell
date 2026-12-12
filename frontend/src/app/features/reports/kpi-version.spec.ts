import { TestBed } from '@angular/core/testing';
import { DirtyTracker } from '../../shell/dirty';
import { KpiVersionPage } from './kpi-version';
import {
  ACCESS_ADMIN, ACCESS_SUPERVISOR, ADMIN_PERMS, DRAFT_V2, FORM_KEYS, KPI_URL, OVERDUE_TEXT, PREVIEW_URL, SUPERVISOR_PERMS, VERSIONS_URL, VERSION_ACTION_URL, YOU_DRAFTED,
  buttons, controls, definition, errorAt, field, fill, flushProblem, form, isOff, opIdOf, open, pending, reasonOf, request, rowOf, seen, step, text, version, visible,
} from './reports-spec-kit';

/**
 * Run 6 R1b (QA, red first) scr-kpi-version at /reports/kpi/:code/versions (KpiVersionPage; mockup scr-kpi-version.html; RPT-08-AC2/AC3,
 * RPT-13-AC3, R1.7, P-RPT-1). h1 "<KPI name>: versions". API (built): GET /reports/kpis/{code} -> KpiDefinitionView with versions[] carrying
 * the SERVER-computed actions (approve, reject, withdraw) and disabledReason; POST .../preview { parameters } -> { formulaText, inclusionRules,
 * timeBasis } (the client never builds formula text); POST .../versions { parameters, effectiveFrom, changeReason, citation? } (201);
 * POST .../versions/{n}/approve { rowVersion }; .../reject { reason }; .../withdraw { reason }; every write carries X-Client-Operation-Id.
 * No draft edit route (K283). Form data-ww-form="kpi-version-form"; Cancel clears its unsaved key.
 * QA assumptions (named in the report):
 * - buttons: "Draft a new version", "Save draft", "Cancel", "Approve version v<n>" (or "Approve"), "Reject with reason" (or "Reject"),
 *   "Withdraw draft" (or "Withdraw"); a reason dialog/field labelled "Reason" for reject and withdraw, confirmed by the same button name.
 * - draft form fields: "Effective from", "Reason for change", "Citation" (optional) and one field per parameter of the in-force version;
 *   grace_days is labelled "Grace days" (labels live in reports-strings.ts: the built API has no parameter descriptors).
 * - the Approve button is shown only when the server lists approve, or disabled with the server's disabledReason beside it.
 */

const CODE = 'wo.overdue_count';
const URL = `/reports/kpi/${CODE}/versions`;
const withDraft = (o: Record<string, unknown> = {}) => ({ [KPI_URL(CODE)]: definition([DRAFT_V2(o), version(1)]) });
const noDraft = () => ({ [KPI_URL(CODE)]: definition([version(1)]) });
const APPROVE = /^Approve( version v2)?$/;
const REJECT = /^Reject( with reason)?$/;
const WITHDRAW = /^Withdraw( draft)?$/;

afterEach(() => { seen.length = 0; vi.restoreAllMocks(); });

async function answerReason(o: Awaited<ReturnType<typeof open>>, name: RegExp, reason = 'Wrong grace for this plant'): Promise<void> {
  await step(o);
  const scope = (document.querySelector('[role="dialog"], dialog[open]') as HTMLElement | null) ?? o.el;
  fill(scope, /^Reason/, reason);
  await step(o);
  buttons(scope, name).pop()!.click();
  await step(o);
}

describe('scr-kpi-version (RPT-08, RPT-13)', () => {
  it('R6R1_VER_GivenADraft_WhenOpened_ThenHeadingStatusFormulaAndParameterChanges', async () => {
    const { el, h } = await open(URL, withDraft());
    expect(h.routeDebugElement?.componentInstance).toBeInstanceOf(KpiVersionPage);
    expect(text(el.querySelector('h1'))).toBe('Overdue work orders: versions');
    expect(text(el)).toContain('Awaiting approval');
    expect(text(el)).toContain('Dana Whitfield');
    expect(text(el)).toContain('2026-12-01');
    expect(text(el), 'the stored formula text, verbatim').toContain(OVERDUE_TEXT(2));
    const grace = rowOf(el, 'Grace days');
    expect(grace, 'a parameter changes row for grace days').toBeTruthy();
    expect(text(grace)).toMatch(/\b0\b[\s\S]*\b2\b/);
  });

  it('RPT08_AC3_GivenADifferentApprover_WhenApproveIsPressed_ThenItPostsTheRowVersionWithAnOperationId', async () => {
    const o = await open(URL, withDraft());
    const approve = buttons(o.el, APPROVE)[0];
    expect(approve, 'Approve is offered (server actions)').toBeTruthy();
    expect(isOff(approve)).toBe(false);
    approve.click();
    await step(o);
    const r = await request(o, VERSION_ACTION_URL(CODE, 2, 'approve'), 'POST');
    expect(r.request.body).toEqual(expect.objectContaining({ rowVersion: 3 }));
    expect(opIdOf(r), 'X-Client-Operation-Id').toBeTruthy();
    r.flush(DRAFT_V2({ status: 'approved', approvedBy: 'u-me', approvedByName: 'Avery Admin', approvedAt: '2026-11-09T16:00:00Z', actions: [] }));
    const el = await step(o, { [KPI_URL(CODE)]: definition([DRAFT_V2({ status: 'approved', approvedByName: 'Avery Admin', actions: [] }), version(1)]) });
    expect(visible(el)).toMatch(/approved/i);
  });

  it('RPT08_AC3_GivenTheDrafter_WhenOpened_ThenApproveIsDisabledWithYouDraftedThisVersion', async () => {
    const o = await open(URL, withDraft({ createdBy: 'u-me', createdByName: 'Avery Admin', actions: ['withdraw'], disabledReason: YOU_DRAFTED }));
    const approve = buttons(o.el, APPROVE)[0];
    expect(approve, 'Approve shown disabled').toBeTruthy();
    expect(isOff(approve)).toBe(true);
    expect(reasonOf(approve), 'the server disabledReason beside it').toContain(YOU_DRAFTED);
    expect(approve.getAttribute('aria-describedby'), 'linked with aria-describedby (9.4)').toBeTruthy();
    expect(buttons(o.el, REJECT).filter((b) => !isOff(b)), 'no usable Reject for the drafter').toEqual([]);
    expect(buttons(o.el, WITHDRAW).length, 'Withdraw offered').toBeGreaterThan(0);
  });

  it('R6R1_VER_GivenNoActionsFromTheServer_WhenOpened_ThenNoUsableApproveRejectOrWithdraw', async () => {
    const o = await open(URL, withDraft({ actions: [], disabledReason: null }), SUPERVISOR_PERMS, ACCESS_SUPERVISOR);
    for (const re of [APPROVE, REJECT, WITHDRAW]) expect(buttons(o.el, re).filter((b) => !isOff(b)), String(re)).toEqual([]);
    expect(text(o.el), 'still readable').toContain(OVERDUE_TEXT(2));
  });

  it('R6R1_VER_GivenTheApprover_WhenRejectWithReason_ThenItPostsTheReason', async () => {
    const o = await open(URL, withDraft());
    buttons(o.el, REJECT)[0].click();
    await answerReason(o, REJECT);
    const r = await request(o, VERSION_ACTION_URL(CODE, 2, 'reject'), 'POST');
    expect(r.request.body).toEqual({ reason: 'Wrong grace for this plant' });
    expect(opIdOf(r)).toBeTruthy();
  });

  it('R6R1_VER_GivenTheDrafter_WhenWithdrawWithReason_ThenItPostsTheReason', async () => {
    const o = await open(URL, withDraft({ createdBy: 'u-me', actions: ['withdraw'], disabledReason: YOU_DRAFTED }));
    buttons(o.el, WITHDRAW)[0].click();
    await answerReason(o, WITHDRAW, 'Drafted with the wrong date');
    const r = await request(o, VERSION_ACTION_URL(CODE, 2, 'withdraw'), 'POST');
    expect(r.request.body).toEqual({ reason: 'Drafted with the wrong date' });
    expect(opIdOf(r)).toBeTruthy();
  });

  it('RPT08_AC2_GivenAnAdministrator_WhenDraftingGraceTwo_ThenTheServerPreviewIsShownAndTheDraftIsPosted', async () => {
    const o = await open(URL, noDraft());
    expect(text(o.el)).toContain('No draft for this KPI');
    controls(o.el, /^Draft a new version$/)[0].click();
    await step(o);
    const f = form(FORM_KEYS.version);
    expect(f, 'form kpi-version-form').toBeTruthy();
    fill(f!, /^Grace days/, '2');
    fill(f!, /^Effective from/, '2026-12-01');
    fill(f!, /^Reason for change/, 'Align with the plant maintenance agreement');
    await step(o);
    // the preview comes from the server: a marker text only the server answer carries
    const pv = await request(o, PREVIEW_URL(CODE), 'POST');
    expect((pv.request.body as { parameters: Record<string, unknown> }).parameters).toEqual(expect.objectContaining({ grace_days: 2 }));
    expect(text(o.el), 'no client-built text before the answer').not.toContain('SERVER PREVIEW');
    pv.flush({ formulaText: `SERVER PREVIEW ${OVERDUE_TEXT(2)}`, inclusionRules: 'Imported orders are left out and counted.', timeBasis: 'Point in time.' });
    let el = await step(o);
    expect(text(el)).toContain(`SERVER PREVIEW ${OVERDUE_TEXT(2)}`);
    buttons(form(FORM_KEYS.version)!, /^Save draft$/)[0].click();
    el = await step(o);
    const r = await request(o, VERSIONS_URL(CODE), 'POST');
    const body = r.request.body as { parameters: Record<string, unknown>; effectiveFrom: string; changeReason: string };
    expect(body.parameters).toEqual({ grace_days: 2, overdue_basis: 'due_date', include_imported: false });
    expect(body.effectiveFrom).toBe('2026-12-01');
    expect(body.changeReason).toBe('Align with the plant maintenance agreement');
    expect(opIdOf(r)).toBeTruthy();
    r.flush(DRAFT_V2({ createdBy: 'u-me', createdByName: 'Avery Admin', actions: ['withdraw'], disabledReason: YOU_DRAFTED }), { status: 201, statusText: 'Created' });
    el = await step(o, { [KPI_URL(CODE)]: definition([DRAFT_V2({ createdBy: 'u-me', createdByName: 'Avery Admin', actions: ['withdraw'], disabledReason: YOU_DRAFTED }), version(1)]) });
    expect(visible(el)).toMatch(/Draft|saved/i);
    expect(form(FORM_KEYS.version), 'the form closes after the save').toBeFalsy();
  });

  it('RPT08_AC2_GivenAPastEffectiveDate_WhenSaved_ThenTheServerRefusalShowsAtTheFieldAndTheFormStays', async () => {
    const o = await open(URL, noDraft());
    controls(o.el, /^Draft a new version$/)[0].click();
    await step(o);
    const f = form(FORM_KEYS.version)!;
    fill(f, /^Grace days/, '2');
    fill(f, /^Effective from/, '2026-11-08');
    fill(f, /^Reason for change/, 'Back-dated attempt');
    await step(o);
    for (const p of pending(o, PREVIEW_URL(CODE))) p.flush({ formulaText: OVERDUE_TEXT(2), inclusionRules: 'x', timeBasis: 'y' });
    buttons(form(FORM_KEYS.version)!, /^Save draft$/)[0].click();
    await step(o);
    flushProblem(await request(o, VERSIONS_URL(CODE), 'POST'), 422, 'kpi_effective_date_past', { effectiveFrom: ['Choose today or a later date.'] });
    await step(o);
    expect(form(FORM_KEYS.version), 'the form stays open').toBeTruthy();
    expect(errorAt(field(form(FORM_KEYS.version)!, /^Effective from/))).toContain('Choose today or a later date.');
  });

  it('RPT13_AC3_GivenGraceAboveTheBound_WhenSaved_ThenTheParameterErrorShowsAtGraceDays', async () => {
    const o = await open(URL, noDraft());
    controls(o.el, /^Draft a new version$/)[0].click();
    await step(o);
    const f = form(FORM_KEYS.version)!;
    fill(f, /^Grace days/, '61');
    fill(f, /^Effective from/, '2026-12-01');
    fill(f, /^Reason for change/, 'Too generous grace');
    await step(o);
    for (const p of pending(o, PREVIEW_URL(CODE))) flushProblem(p, 422, 'kpi_parameter_invalid', { 'parameters.grace_days': ['Enter a whole number from 0 to 60.'] });
    await step(o);
    const save = buttons(form(FORM_KEYS.version)!, /^Save draft$/)[0];
    if (!isOff(save)) {
      save.click();
      await step(o);
      for (const p of pending(o, VERSIONS_URL(CODE))) flushProblem(p, 422, 'kpi_parameter_invalid', { 'parameters.grace_days': ['Enter a whole number from 0 to 60.'] });
      await step(o);
    }
    expect(errorAt(field(form(FORM_KEYS.version)!, /^Grace days/)), 'the bound named at the field').toContain('60');
  });

  it('R6R1_VER_GivenADirtyDraftForm_WhenCancelIsPressed_ThenItsKeyIsClearedAndTheFormCloses', async () => {
    const o = await open(URL, noDraft());
    controls(o.el, /^Draft a new version$/)[0].click();
    await step(o);
    const tracker = TestBed.inject(DirtyTracker);
    fill(form(FORM_KEYS.version)!, /^Reason for change/, 'Second thoughts');
    await step(o);
    expect(tracker.dirty()).toBe(true);
    buttons(form(FORM_KEYS.version)!.closest('[role="dialog"], section, main') ?? o.el, /^Cancel$/)[0].click();
    await step(o);
    expect(tracker.dirty(), 'Cancel clears kpi-version-form').toBe(false);
    expect(form(FORM_KEYS.version)).toBeFalsy();
  });

  it('R6R1_VER_GivenNoAdminister_WhenOpened_ThenDraftANewVersionIsAbsentOrDisabledWithAReason', async () => {
    const o = await open(URL, noDraft(), SUPERVISOR_PERMS, ACCESS_SUPERVISOR);
    for (const c of controls(o.el, /^Draft a new version$/)) {
      expect(isOff(c)).toBe(true);
      expect(reasonOf(c)).toMatch(/reports\.administer|Read only|not allowed|permission/i);
    }
  });

  it('R6R1_VER_GivenAnAdministratorWhenADraftExists_WhenOpened_ThenNoSecondDraftIsOffered', async () => {
    const o = await open(URL, withDraft(), ADMIN_PERMS, ACCESS_ADMIN);
    expect(controls(o.el, /^Draft a new version$/).filter((c) => !isOff(c)), 'one draft per KPI (409 kpi_draft_exists)').toEqual([]);
  });
});
