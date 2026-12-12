import { links, open, rowOf, seen, text } from './reports-spec-kit';
import { IMPORT_TEMPLATES, IMPORT_TEMPLATES_URL, ONBOARDING_URL, onboarding } from './reports-spec-kit-r4';

/**
 * Run 7 R3 (QA qa12, red first) on scr-wiz-onboarding (/reports/imports-exports/onboarding). Contract frontend/e2e/run7-r3-contract.md
 * section 4. ONB-R7-1 (RB-15): the people step keeps "Invite on Users" and gains "Import people" (/imports/new?kind=users).
 * ONB-R7-3: a committed locations, assets or parts step shows "Print labels" ("Print labels for <step label>") linking the existing label
 * pages /locations/labels, /assets/labels, /parts/labels; a step not committed shows none.
 * NOTE (conflict surfaced, not edited by QA): onboarding.spec.ts PLT54_AC3 asserts no "Import people" text; ONB-R7-1 reverses that pin.
 */

afterEach(() => { seen.length = 0; });

const URL = '/reports/imports-exports/onboarding';
const PERMS = ['reports.view', 'imports.view', 'imports.create', 'locations.create', 'assets.create', 'inventory.import', 'purchasing.import', 'users.view', 'users.create',
  'labels.view', 'labels.create', 'inventory.view'];
const table = (view: unknown) => ({ [ONBOARDING_URL]: view, [IMPORT_TEMPLATES_URL]: IMPORT_TEMPLATES });

describe('scr-wiz-onboarding Run 7 links (ONB-R7-1, ONB-R7-3)', () => {
  it('ONB_R7_1_AC9_GivenThePeopleStep_WhenShown_ThenInviteOnUsersAndImportPeopleBothLink', async () => {
    const o = await open(URL, table(onboarding({ locations: 'committed', asset_classes: 'committed', assets: 'committed' }, { current: 4 })), PERMS);
    const row = rowOf(o.el, 'People')!;
    expect(row, 'the People step row').toBeTruthy();
    expect(links(row, /^\/admin\/users$/).some((a) => text(a) === 'Invite on Users'), 'the existing link stays').toBe(true);
    const imp = links(row, /^\/imports\/new\?kind=users$/);
    expect(imp.length, 'the second link').toBe(1);
    expect(text(imp[0])).toBe('Import people');
  });

  it('ONB_R7_3_AC6_GivenCommittedLocationsAndAssets_WhenShown_ThenPrintLabelsLinksTheExistingLabelPages', async () => {
    const o = await open(URL, table(onboarding({ locations: 'committed', asset_classes: 'committed', assets: 'committed', parts: 'committed' }, { current: 4 })), PERMS);
    const loc = links(o.el, /^\/locations\/labels$/);
    const ast = links(o.el, /^\/assets\/labels$/);
    const prt = links(o.el, /^\/parts\/labels$/);
    expect(loc.length, 'locations step').toBe(1);
    expect(ast.length, 'assets step').toBe(1);
    expect(prt.length, 'parts step').toBe(1);
    expect(text(loc[0])).toBe('Print labels');
    expect(loc[0].getAttribute('aria-label')).toBe('Print labels for Locations');
    expect(ast[0].getAttribute('aria-label')).toBe('Print labels for Assets');
    expect(prt[0].getAttribute('aria-label')).toBe('Print labels for Parts');
  });

  it('ONB_R7_3_GivenNothingCommitted_WhenShown_ThenNoPrintLabelsLink', async () => {
    const o = await open(URL, table(onboarding()), PERMS);
    expect(links(o.el, /^\/(locations|assets|parts)\/labels$/).length).toBe(0);
  });
});
