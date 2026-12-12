import { Opened, buttons, choose, controls, errorAt, field, fill, flushProblem, form, open, opIdOf, path, request, seen, set, step, text, visible } from './reports-spec-kit';
import {
  ACCESS_SUPERVISOR, BUILDER_RUN_URL, DATASETS_URL, FORM_KEYS_R3, ROLES, ROLES_URL, SAVED_URL, SUPERVISOR_PERMS, datasets, runResult,
} from './reports-spec-kit-r3';

/**
 * Run 6 R3b (QA, red first) scr-rpt-builder "Report builder" at /reports/builder (lazy child of the ONE 'reports' parent; mockup
 * scr-rpt-builder.html; RPT-02-AC1..AC6; orchestrator R3 ruling: an allow-listed composer, NO SQL text from the client). API (built,
 * ReportingEndpointsR3Catalog.cs, ReportBuilder.Parse): GET /reports/datasets (reports.create) -> ReportDatasetView[] { code, title, columns
 * [{ code, label, type, operators, values, cost, price }], hiddenColumns }; POST /reports/builder/run body { dataset, columns[], filters
 * [{ column, op, value }], sort [{ column, dir }], groupBy, aggregates [{ column, fn: count | sum | avg }] } (any other property is 422
 * spec_invalid) -> ReportRunResult; 422 column_unknown / column_cost_forbidden / operator_invalid / filter_value_invalid / query_timeout with
 * errors.<field>; POST /reports/saved { name, description?, dataset, spec } with X-Client-Operation-Id; 409 report_name_taken (errors.name).
 * Binding UI decisions: form data-ww-form "rpt-builder-form" (one constant; Cancel clears); every choice comes from the SERVER allow-list
 * (dataset select, column checkboxes, filter column and operator selects): no free-text column, operator or SQL input; cost columns absent
 * when the server omits them, with the server's hidden count ("<n> columns hidden for your role"); a refusal is shown at its field.
 * QA assumptions: "Dataset" select (options the server titles), a "Columns" fieldset of checkboxes by label, a filter row "Column",
 * "Operator", "Value" with "Add filter", "Group by" select and "Measure" select (Count / Sum of <col> / Average of <col>), "Run report",
 * "Save report" opening a dialog form with "Name" and "Who can open it" (save then share: the share is rpt-share-form on the saved list).
 */

afterEach(() => { seen.length = 0; });

const URL = '/reports/builder';
const table = (costs = true) => ({ [DATASETS_URL]: datasets({ costs }), [SAVED_URL]: [], [ROLES_URL]: ROLES });

function builderForm(): HTMLFormElement {
  const f = form(FORM_KEYS_R3.builder);
  if (!f) throw new Error('no form rpt-builder-form');
  return f;
}

const tick = (root: ParentNode, label: string) => {
  const l = [...root.querySelectorAll('label')].find((x) => text(x).startsWith(label));
  const c = (l?.querySelector('input[type="checkbox"]') ?? (l?.getAttribute('for') ? document.getElementById(l.getAttribute('for')!) : null)) as HTMLInputElement | null;
  if (!c) throw new Error(`no column checkbox ${label}`);
  c.click();
};

async function assets(o: Opened): Promise<HTMLFormElement> {
  choose(builderForm(), /^Dataset/, 'ds_assets', /^Assets$/);
  await step(o);
  return builderForm();
}

type Spec = { dataset: string; columns: string[]; filters: { column: string; op: string; value: unknown }[]; groupBy?: string | null; aggregates?: { column: string; fn: string }[] } & Record<string, unknown>;

async function run(o: Opened): Promise<{ body: Spec; r: Awaited<ReturnType<typeof request>> }> {
  (buttons(builderForm(), /^Run report$/)[0] ?? controls(o.el, /^Run report$/)[0]).click();
  const r = await request(o, BUILDER_RUN_URL, 'POST');
  return { body: r.request.body as Spec, r };
}

describe('scr-rpt-builder (RPT-02)', () => {
  it('R6R3_BLD_GivenTheBuilder_WhenOpened_ThenH1TheFormAndTheDatasetOptionsAreTheServerAllowList', async () => {
    const o = await open(URL, table());
    expect(text(o.el.querySelector('h1'))).toBe('Report builder');
    expect(seen.some((r) => path(r.request) === DATASETS_URL)).toBe(true);
    const ds = field(builderForm(), /^Dataset/) as HTMLSelectElement;
    expect(ds.tagName).toBe('SELECT');
    expect([...ds.options].map((x) => text(x)).filter((t) => !/^(Choose|Select|-)/.test(t))).toEqual(['Work orders', 'Assets']);
    expect(builderForm().querySelectorAll('textarea').length, 'no free-text query box').toBe(0);
  });

  it('RPT02_AC2_GivenTheColumnsAndFilterControls_WhenADatasetIsChosen_ThenEveryChoiceIsAServerCodeNoFreeTextColumn', async () => {
    const o = await open(URL, table());
    const f = await assets(o);
    for (const l of ['Asset', 'Name', 'Site', 'Status', 'Purchase cost (USD)']) expect(text(f), l).toContain(l);
    const col = field(f, /^Column/) as HTMLSelectElement | null;
    expect(col?.tagName, 'the filter column is a select').toBe('SELECT');
    expect([...col!.options].map((x) => x.value).filter(Boolean), 'option values are the server column codes')
      .toEqual(expect.arrayContaining(['asset_number', 'name', 'site', 'status']));
    choose(f, /^Column/, 'status', /^Status$/);
    await step(o);
    const op = field(builderForm(), /^Operator/) as HTMLSelectElement;
    expect([...op.options].map((x) => x.value).filter(Boolean), 'the server operators of the column').toEqual(['eq', 'in']);
    expect([...f.querySelectorAll('input[type="text"], input:not([type])')].map((i) => (i as HTMLInputElement).name).filter((n) => /sql|column|expression/i.test(n))).toEqual([]);
  });

  it('RPT02_AC4_GivenTheServerOmitsCostColumns_WhenAssetsIsChosen_ThenNoCostColumnAndTheHiddenCount', async () => {
    const o = await open(URL, table(false), SUPERVISOR_PERMS, ACCESS_SUPERVISOR);
    const f = await assets(o);
    expect(text(f)).not.toContain('Purchase cost (USD)');
    expect(visible(o.el)).toMatch(/2 columns hidden for your role/);
  });

  it('RPT02_AC1_GivenColumnsAFilterAndAGroup_WhenRun_ThenThePostedSpecIsCodesOnlyAndTheServerResultShows', async () => {
    const o = await open(URL, table());
    const f = await assets(o);
    tick(f, 'Asset');
    tick(f, 'Status');
    choose(f, /^Column/, 'status', /^Status$/);
    await step(o);
    choose(builderForm(), /^Operator/, 'eq', /equals|is/i);
    const v = field(builderForm(), /^Value/)!;
    if (v.tagName === 'SELECT') choose(builderForm(), /^Value/, 'active', /active/i);
    else set(v, 'active');
    const add = controls(builderForm(), /^Add filter$/);
    if (add.length) add[0].click();
    await step(o);
    const { body, r } = await run(o);
    expect(Object.keys(body).filter((k) => !['dataset', 'columns', 'filters', 'sort', 'groupBy', 'aggregates', 'chart', 'limit'].includes(k)), 'only the grammar').toEqual([]);
    expect(body.dataset).toBe('ds_assets');
    expect(body.columns).toEqual(expect.arrayContaining(['asset_number', 'status']));
    expect(body.filters).toEqual([{ column: 'status', op: 'eq', value: 'active' }]);
    r.flush(runResult({ code: 'builder', title: 'Report builder', columns: [{ key: 'asset_number', label: 'Asset', type: 'text', cost: false, price: false },
      { key: 'status', label: 'Status', type: 'enum', cost: false, price: false }], rows: [{ asset_number: 'CWP-01', status: 'active' }], total: 1 }));
    await step(o);
    expect([...o.el.querySelectorAll('thead th')].map((t) => text(t))).toEqual(['Asset', 'Status']);
    expect(text(o.el.querySelector('tbody'))).toContain('CWP-01');
    expect(text(o.el)).toMatch(/\bLive\b/);
  });

  it('RPT02_AC1_GivenGroupByAndACountMeasure_WhenRun_ThenGroupByAndAggregatesAreCodes', async () => {
    const o = await open(URL, table());
    choose(builderForm(), /^Dataset/, 'ds_work_orders', /^Work orders$/);
    await step(o);
    choose(builderForm(), /^Group by/, 'status', /^Status$/);
    await step(o);
    const m = field(builderForm(), /^Measure/) as HTMLSelectElement;
    const count = [...m.options].find((x) => /^Count/.test(text(x)))!;
    set(m, count.value);
    await step(o);
    const { body, r } = await run(o);
    expect(body.groupBy).toBe('status');
    expect((body.aggregates ?? []).map((a) => a.fn)).toContain('count');
    r.flush(runResult({ columns: [{ key: 'status', label: 'Status', type: 'enum' }, { key: 'count', label: 'Count', type: 'int' }], rows: [{ status: 'approved', count: 12 }], total: 1 }));
  });

  it('RPT02_AC2_GivenTheServerRefusesAnUnknownColumn_WhenRun_ThenTheMessageIsAtColumnsAndNoResult', async () => {
    const o = await open(URL, table());
    const f = await assets(o);
    tick(f, 'Asset');
    const { r } = await run(o);
    flushProblem(r, 422, 'column_unknown', { columns: ['"status; drop table x" is not a column of ds_assets.'] }, '"status; drop table x" is not a column of ds_assets.');
    await step(o);
    const box = [...builderForm().querySelectorAll('fieldset')].find((x) => /Columns/.test(text(x.querySelector('legend')))) ?? builderForm();
    expect(`${errorAt(box.querySelector('input') ?? box)} ${text(box)} ${visible(o.el)}`).toContain('is not a column of ds_assets');
    expect(o.el.querySelector('tbody tr'), 'no partial result').toBeNull();
  });

  it('RPT02_AC1_GivenSaveReport_WhenNamedAndSaved_ThenPostSavedWithTheSpecAndAnOperationIdAndNameTakenIsAtName', async () => {
    const o = await open(URL, table());
    const f = await assets(o);
    tick(f, 'Asset');
    tick(f, 'Site');
    await step(o);
    controls(o.el, /^Save report$/)[0].click();
    await step(o);
    const dlg = (document.querySelector('[role="dialog"], dialog') ?? builderForm()) as HTMLElement;
    fill(dlg, /^Name/, 'Assets by site');
    buttons(dlg, /^Save report$/).pop()!.click();
    const r = await request(o, SAVED_URL, 'POST');
    expect(opIdOf(r)).toBeTruthy();
    const b = r.request.body as { name: string; dataset: string; spec: Spec };
    expect(b.name).toBe('Assets by site');
    expect(b.dataset).toBe('ds_assets');
    expect(b.spec.columns).toEqual(expect.arrayContaining(['asset_number', 'site']));
    expect(JSON.stringify(b), 'a definition, never rows or SQL').not.toMatch(/select |CWP-01/i);
    flushProblem(r, 409, 'report_name_taken', { name: ['Choose another name.'] }, 'A saved report with this name exists.');
    await step(o);
    expect(errorAt(field(dlg, /^Name/))).toContain('Choose another name.');
  });

  it('RPT02_AC9_GivenNoReportsCreate_WhenTheBuilderOpens_ThenReadOnlyNoRunAndNoSave', async () => {
    const o = await open(URL, table(), ['reports.view', 'reports.export', 'work_orders.view'], ACCESS_SUPERVISOR);
    expect(controls(o.el, /^(Run report|Save report)$/).filter((c) => !(c as HTMLButtonElement).disabled)).toEqual([]);
    expect(visible(o.el)).toMatch(/read only for your role|do not have (access|permission)/i);
  });
});
