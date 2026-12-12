import { TestBed } from '@angular/core/testing';
import { DirtyTracker } from '../../shell/dirty';
import { Opened, buttons, controls, flushProblem, links, open, opIdOf, path, request, rowOf, seen, step, text, visible } from './reports-spec-kit';
import {
  IMPORT_TEMPLATES, IMPORT_TEMPLATES_URL, NO_ONBOARDING, ONBOARDING_COMPLETE_URL, ONBOARDING_SKIP_URL, ONBOARDING_URL, ONB_FORM, STEP_LABELS, dialogOr, onboarding,
} from './reports-spec-kit-r4';

/**
 * Run 6 R4b (QA, red first) scr-wiz-onboarding "Set up your starting data" at /reports/imports-exports/onboarding (binding route; lazy child of
 * the ONE 'reports' parent; mockup scr-wiz-onboarding.html, data-active "Imports and exports"; PLT-54-AC1..AC6, A10, C-11). API (built,
 * PlatformR4Endpoints.cs + OnboardingService): GET /onboarding -> OnboardingView { sequence | null, steps [{ id (= kind), kind, position,
 * state blocked | ready | committed | skipped | done, batchId, rowsTotal, rowsOk, rowsError, skippedReason, needs, blockedBy, link }],
 * rowVersion, asOf } (seven steps: locations, asset_classes, assets, people, parts, vendors, review; ONE progress row per organization);
 * POST /onboarding { kinds? } -> 201 (409 onboarding_sequence_exists); POST /onboarding/steps/{id}/skip { reason, rowVersion } (422
 * onboarding_step_not_skippable for review; 409 onboarding_step_state); POST /onboarding/complete (409 onboarding_steps_open); every write
 * needs X-Client-Operation-Id. A step is committed by a committed import batch of its kind (the existing /imports wizard); people are invited on
 * the Users screen, never imported; the header mapping is browser-side only (A10, PARTIAL).
 * Binding UI decisions: a seven-step progress checklist over the existing import wizard; onboarding forms share one constant (prefix "onb-");
 * Cancel clears.
 * QA assumptions (flagged): "Start setup" (or "Start onboarding"); the checklist is a table or list captioned "Setup checklist" with a row
 * per step label; a ready import step links into /imports/new?kind=<kind>; "Skip this step" opens a reason ("Reason") confirmed by "Skip
 * step"; the review step offers "Finish setup". No unit test of the browser-side header mapper (no pinned function name; the Developer adds
 * one beside it).
 */

afterEach(() => { seen.length = 0; });

const URL = '/reports/imports-exports/onboarding';
const table = (view: unknown) => ({ [ONBOARDING_URL]: view, [IMPORT_TEMPLATES_URL]: IMPORT_TEMPLATES });
const PERMS = ['reports.view', 'imports.view', 'imports.create', 'locations.create', 'assets.create', 'inventory.import', 'purchasing.import', 'users.view'];

const stepRow = (o: Opened, label: string) => rowOf(o.el, label);

describe('scr-wiz-onboarding (PLT-54)', () => {
  it('PLT54_AC1_GivenNoSequence_WhenStarted_ThenPostOnboardingWithOperationIdAndTheSevenStepChecklist', async () => {
    const o = await open(URL, table(NO_ONBOARDING), PERMS);
    expect(text(o.el.querySelector('h1'))).toBe('Set up your starting data');
    expect(seen.some((r) => path(r.request) === ONBOARDING_URL)).toBe(true);
    controls(o.el, /^Start (setup|onboarding)$/)[0].click();
    const r = await request(o, ONBOARDING_URL, 'POST');
    expect(opIdOf(r)).toBeTruthy();
    r.flush(onboarding(), { status: 201, statusText: 'Created' });
    await step(o, { [ONBOARDING_URL]: onboarding() });
    const page = text(o.el);
    let at = -1;
    for (const l of STEP_LABELS) {
      const i = page.indexOf(l, at + 1);
      expect(i, `${l} in step order`).toBeGreaterThan(at);
      at = i;
    }
    expect(page).toMatch(/7 steps|of 7/);
  });

  it('PLT54_AC2_GivenProgress_WhenOpened_ThenEachStepStateFromTheServerWithRowsAndWhatIsNeededFirst', async () => {
    const o = await open(URL, table(onboarding({ locations: 'committed', asset_classes: 'ready' }, { current: 2 })), PERMS);
    expect(text(stepRow(o, 'Locations'))).toMatch(/Done|Imported|Committed/i);
    expect(text(stepRow(o, 'Locations'))).toMatch(/(?<![\d.])12(?![\d.])/);
    expect(text(stepRow(o, 'Assets')), 'blocked by the server (Asset classes first)').toMatch(/Asset classes/);
    expect(visible(o.el)).toMatch(/Step 2 of 7/);
  });

  it('PLT54_AC3_GivenThePeopleStep_WhenShown_ThenNotImportedAndALinkToUsers', async () => {
    const o = await open(URL, table(onboarding({ locations: 'committed', asset_classes: 'committed', assets: 'committed' }, { current: 4 })), PERMS);
    const row = stepRow(o, 'People')!;
    expect(`${text(row)} ${visible(o.el)}`).toMatch(/invite/i);
    expect(links(o.el, /^\/admin\/users$/).length, 'the people step links the Users screen').toBeGreaterThan(0);
    expect(visible(o.el)).not.toMatch(/Import (people|users)/i);
  });

  it('PLT54_AC4_GivenAReadyImportStep_WhenShown_ThenItOpensTheExistingImportWizardForItsKind', async () => {
    const o = await open(URL, table(onboarding()), PERMS);
    const a = links(o.el, /^\/imports\/new(\/step\/1)?\?.*kind=locations/);
    expect(a.length, 'no new import engine: the step opens /imports/new?kind=locations').toBeGreaterThan(0);
  });

  it('PLT54_AC5_GivenTheCurrentStep_WhenSkippedWithAReason_ThenPostSkipWithRowVersionAndTheChecklistAdvances', async () => {
    const o = await open(URL, table(onboarding()), PERMS);
    controls(o.el, /^Skip( this)? step$/)[0].click();
    await step(o);
    const d = dialogOr(o);
    const f = d.querySelector('form[data-ww-form]') as HTMLFormElement | null;
    expect(f?.getAttribute('data-ww-form') ?? '', 'the onboarding form constant').toMatch(ONB_FORM);
    const r0 = [...d.querySelectorAll('textarea, input[type="text"]')][0] as HTMLTextAreaElement;
    r0.value = 'No locations to load yet';
    r0.dispatchEvent(new Event('input', { bubbles: true }));
    buttons(document.body, /^Skip( this)? step$/).pop()!.click();
    const r = await request(o, ONBOARDING_SKIP_URL('locations'), 'POST');
    expect(opIdOf(r)).toBeTruthy();
    const b = r.request.body as { reason: string; rowVersion: number };
    expect([b.reason, b.rowVersion]).toEqual(['No locations to load yet', 1]);
    const after = onboarding({ locations: 'skipped' }, { current: 2, rowVersion: 2 });
    r.flush(after);
    await step(o, { [ONBOARDING_URL]: after });
    expect(text(stepRow(o, 'Locations'))).toMatch(/Skipped/);
    expect(visible(o.el)).toMatch(/Step 2 of 7/);
  });

  it('PLT54_AC6_GivenOpenSteps_WhenFinishIsRefused_ThenTheServerMessageShows', async () => {
    const view = onboarding({ locations: 'committed', asset_classes: 'committed', assets: 'committed', parts: 'skipped', vendors: 'ready', review: 'blocked' }, { current: 6 });
    const o = await open(URL, table(view), PERMS);
    const fin = controls(o.el, /^Finish setup$/);
    if (!fin.length || (fin[0] as HTMLButtonElement).disabled) {
      expect(visible(o.el), 'the review step waits for the open steps').toMatch(/Vendors|not finished|open/i);
      return;
    }
    fin[0].click();
    const r = await request(o, ONBOARDING_COMPLETE_URL, 'POST');
    flushProblem(r, 409, 'onboarding_steps_open', {}, 'Finish or skip these steps first: vendors.');
    await step(o);
    expect(visible(o.el)).toContain('Finish or skip these steps first: vendors.');
  });

  it('PLT54_GivenADirtySkipReason_WhenCancelIsPressed_ThenTheOnboardingFormKeyIsCleared', async () => {
    const o = await open(URL, table(onboarding()), PERMS);
    controls(o.el, /^Skip( this)? step$/)[0].click();
    await step(o);
    const d = dialogOr(o);
    const f = d.querySelector('form[data-ww-form]') as HTMLFormElement;
    const key = f.getAttribute('data-ww-form')!;
    const r0 = [...d.querySelectorAll('textarea, input[type="text"]')][0] as HTMLTextAreaElement;
    r0.value = 'Second thoughts';
    r0.dispatchEvent(new Event('input', { bubbles: true }));
    await step(o);
    const tracker = TestBed.inject(DirtyTracker);
    expect(tracker.isDirty(key)).toBe(true);
    buttons(f, /^Cancel$/)[0].click();
    await step(o);
    expect(tracker.isDirty(key)).toBe(false);
  });
});
