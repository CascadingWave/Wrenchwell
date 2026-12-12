import { Opened, KPIS_URL, buttons, choose, controls, errorAt, field, fill, flushProblem, form, kpiList, open, opIdOf, path, request, rowOf, seen, set, step, text } from './reports-spec-kit';
import {
  ACCESS_ADMIN, ALERTS_URL, ALERT_ACTION_URL, ALERT_EDITOR_PERMS, FORM_KEYS_R3, PEOPLE, PEOPLE_URL, USERS, USERS_URL, alertList, alertRule,
} from './reports-spec-kit-r3';

/**
 * Run 6 R3b (QA, red first) scr-kpi-alerts "KPI alerts" at /reports/alerts (lazy child of the ONE 'reports' parent; kickoff route wins over
 * the digest's /reports/kpi/alerts; the menu highlights Targets, C-06; mockup scr-kpi-alerts.html; RPT-04-AC6/AC9; orchestrator R3 ruling:
 * recipients are users only). API (built, ReportingEndpointsR3Dash.cs): GET /reports/alerts -> KpiAlertView[]; POST /reports/alerts
 * KpiAlertBody { name, kpiCode, siteId, comparison: below | above | below_target | above_target, threshold, thresholdSource, cooldownHours,
 * recipients: [user ids] } with X-Client-Operation-Id (201); POST .../pause, .../resume, .../retire { reason, rowVersion }; 422
 * recipient_invalid (errors.recipients), alert_threshold_required (errors.threshold), alert_cooldown_out_of_range, 409 alert_rule_name_taken.
 * Binding UI decisions: form data-ww-form "kpi-alert-form" (one constant; Cancel clears); recipients are picked from the organization's
 * people (never an address field); the KPI is picked from the server's KPI library.
 * QA assumptions: the backend REQUIRES a name (2-80) the mockup does not draw: a "Name" (or "Rule name") field; "KPI" select of the library
 * codes; "Site" select with an all-sites option (no siteId); "Condition" select whose values are the four built comparisons; "Threshold"
 * number; "Who is told" a multi-select or checkboxes of people (GET /api/v1/users, active; needs users.view: flagged, no reports-scoped people
 * lookup exists); "Cooldown" in hours; "Save rule"; row actions "Edit", "Pause", "Resume", "Retire".
 */

afterEach(() => { seen.length = 0; });

const URL = '/reports/alerts';
const table = () => ({ [ALERTS_URL]: alertList(), [KPIS_URL]: kpiList(), [USERS_URL]: USERS, [PEOPLE_URL]: PEOPLE }); // Run 6 K321: the built people picker (K320)
const openPage = () => open(URL, table(), ALERT_EDITOR_PERMS, ACCESS_ADMIN);

async function newRule(o: Opened): Promise<HTMLFormElement> {
  controls(o.el, /^New alert rule$/)[0].click();
  await step(o);
  const f = form(FORM_KEYS_R3.alert);
  if (!f) throw new Error('no form kpi-alert-form');
  return f;
}

function pickRecipient(f: HTMLFormElement, name: string): void {
  const sel = field(f, /^Who is told/) as HTMLSelectElement | null;
  if (sel && sel.tagName === 'SELECT') {
    for (const o of [...sel.options]) o.selected = text(o).startsWith(name);
    sel.dispatchEvent(new Event('change', { bubbles: true }));
    return;
  }
  const l = [...f.querySelectorAll('label')].find((x) => text(x).startsWith(name));
  const c = (l?.querySelector('input') ?? (l?.getAttribute('for') ? document.getElementById(l.getAttribute('for')!) : null)) as HTMLInputElement | null;
  if (!c) throw new Error(`no recipient ${name}`);
  c.click();
}

async function fillValid(o: Opened, f: HTMLFormElement): Promise<void> {
  fill(f, /^(Name|Rule name)/, 'Overdue above 30 at Northgate');
  choose(f, /^KPI/, 'wo.overdue_count', /Overdue work orders/);
  choose(f, /^Site/, 's1', /Northgate Plant/);
  choose(f, /^Condition/, 'above', /above/i);
  await step(o);
  fill(form(FORM_KEYS_R3.alert)!, /^Threshold/, '30');
  pickRecipient(form(FORM_KEYS_R3.alert)!, 'Pat Planner');
  const cd = field(form(FORM_KEYS_R3.alert)!, /^Cooldown/);
  if (cd) set(cd, cd.tagName === 'SELECT' ? ((cd as HTMLSelectElement).options[0]?.value ?? '24') : '24');
  await step(o);
}

const save = (f: HTMLFormElement) => buttons(f, /^Save rule$/)[0].click();

describe('scr-kpi-alerts (RPT-04)', () => {
  it('R6R3_ALR_GivenTheRules_WhenOpened_ThenH1KpiAlertsAndEachRuleWithKpiSiteConditionPeopleAndState', async () => {
    const o = await openPage();
    expect(text(o.el.querySelector('h1'))).toBe('KPI alerts');
    expect(seen.some((r) => path(r.request) === ALERTS_URL)).toBe(true);
    const a = rowOf(o.el, 'PM compliance')!;
    expect(text(a)).toContain('Northgate Plant');
    expect(text(a)).toContain('Pat Planner');
    expect(text(a)).toMatch(/below (the )?target/i);
    const b = rowOf(o.el, 'Overdue work orders')!;
    expect(text(b)).toMatch(/above\s+25/i);
    expect(text(b)).toMatch(/All sites/i);
    expect(controls(b, /^Resume$/).length, 'a paused rule resumes').toBeGreaterThan(0);
  });

  it('RPT04_AC6_GivenANewRule_WhenSaved_ThenPostAlertsWithUserIdsOnlyAndAnOperationId', async () => {
    const o = await openPage();
    const f = await newRule(o);
    expect(f.querySelectorAll('input[type="email"]').length, 'no address field').toBe(0);
    await fillValid(o, f);
    save(form(FORM_KEYS_R3.alert)!);
    const r = await request(o, ALERTS_URL, 'POST');
    expect(opIdOf(r)).toBeTruthy();
    const b = r.request.body as Record<string, unknown>;
    expect(b['name']).toBe('Overdue above 30 at Northgate');
    expect(b['kpiCode']).toBe('wo.overdue_count');
    expect(b['siteId']).toBe('s1');
    expect(b['comparison']).toBe('above');
    expect(Number(b['threshold'])).toBe(30);
    expect(b['recipients'], 'user ids of the organization only').toEqual(['u-pat']);
    r.flush(alertRule({ id: 'al-3', name: 'Overdue above 30 at Northgate', kpiCode: 'wo.overdue_count', comparison: 'above', threshold: 30 }), { status: 201, statusText: 'Created' });
  });

  it('RPT04_AC6_GivenTheServerRefusesARecipient_WhenSaved_ThenTheMessageIsAtWhoIsToldAndTheFormStays', async () => {
    const o = await openPage();
    const f = await newRule(o);
    await fillValid(o, f);
    save(form(FORM_KEYS_R3.alert)!);
    const r = await request(o, ALERTS_URL, 'POST');
    flushProblem(r, 422, 'recipient_invalid', { recipients: ['Recipients must be active people of the organization.'] });
    await step(o);
    const f2 = form(FORM_KEYS_R3.alert)!;
    expect(f2, 'the form stays').toBeTruthy();
    const who = field(f2, /^Who is told/) ?? f2.querySelector('fieldset');
    expect(`${errorAt(who)} ${text(who?.closest('fieldset') ?? null)}`).toContain('Recipients must be active people of the organization.');
  });

  it('RPT04_AC6_GivenAFixedComparisonWithoutThreshold_WhenTheServerRefuses_ThenTheMessageIsAtThreshold', async () => {
    const o = await openPage();
    const f = await newRule(o);
    await fillValid(o, f);
    fill(form(FORM_KEYS_R3.alert)!, /^Threshold/, '');
    save(form(FORM_KEYS_R3.alert)!);
    const posted = o.http.match((x) => path(x) === ALERTS_URL && x.method === 'POST');
    if (posted.length) {
      flushProblem(posted[0], 422, 'alert_threshold_required', { threshold: ['Enter a threshold for a fixed comparison.'] });
      await step(o);
    } else await step(o);
    expect(errorAt(field(form(FORM_KEYS_R3.alert)!, /^Threshold/))).toMatch(/threshold|required/i);
  });

  it('RPT04_AC9_GivenAnActiveRule_WhenPaused_ThenPostPauseWithRowVersionAndOperationIdAndNoDelete', async () => {
    const o = await openPage();
    controls(rowOf(o.el, 'PM compliance')!, /^Pause$/)[0].click();
    await step(o);
    const dlg = (document.querySelector('[role="dialog"], dialog') ?? o.el) as HTMLElement;
    const reason = dlg.querySelector('textarea, input[type="text"]') as HTMLTextAreaElement | null;
    if (reason) set(reason, 'Shutdown week');
    const confirm = buttons(dlg, /^(Pause|Pause rule)$/);
    if (confirm.length && dlg !== o.el) confirm[confirm.length - 1].click();
    const p = await request(o, ALERT_ACTION_URL('al-1', 'pause'), 'POST');
    expect(opIdOf(p)).toBeTruthy();
    expect((p.request.body as { rowVersion: number }).rowVersion).toBe(1);
    p.flush(alertRule({ state: 'paused', rowVersion: 2 }));
    await step(o);
    expect(o.http.match((x) => x.method === 'DELETE').length, 'retire only, never DELETE').toBe(0);
  });
});
