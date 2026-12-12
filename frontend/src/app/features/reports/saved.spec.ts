import { Opened, buttons, controls, form, open, opIdOf, path, request, rowOf, seen, step, text, visible } from './reports-spec-kit';
import {
  AUDIENCES, AUDIENCES_URL, COST_HIDDEN, FORM_KEYS_R3, REPORT_RETIRED, ROLES, ROLES_URL, SAVED_ACTION_URL, SAVED_URL, runResult, saved, savedList,
} from './reports-spec-kit-r3';

/**
 * Run 6 R3b (QA, red first) scr-rpt-saved "Saved reports" at /reports/saved (lazy child of the ONE 'reports' parent; mockup
 * scr-rpt-saved.html; RPT-02-AC1/AC5/AC7, RPT-22). API (built): GET /reports/saved -> SavedReportView[] { id, name, dataset, ownerName,
 * mine, sharedWithMe, shares, state, rowVersion, actions (run | export | edit | share | retire: the SERVER's decision) };
 * GET /reports/saved/{id}/run -> ReportRunResult (the VIEWER's access: sharing never widens); POST /reports/saved/{id}/share { roles, siteIds }
 * and POST /reports/saved/{id}/retire { reason, rowVersion } with X-Client-Operation-Id; no DELETE (retire only).
 * Binding UI decisions: form data-ww-form "rpt-share-form" (one constant); the share dialog says viewers see only what their own access
 * allows; row actions follow the server's actions; a retired report reads "This report was retired"; the binding route table has no
 * saved/:id route, so a saved report runs on this page (the built tile link "/reports/saved/{id}" has no route: flagged).
 * QA assumptions: tabs or sections "Mine" and "Shared with me"; row actions "Run" (or "Open"), "Share", "Retire"; the share form has a
 * "Roles" fieldset of checkboxes by role name and "Save sharing"; the retire confirmation "Retire report" / "Keep report" (a "Reason" field
 * when shown).
 */

afterEach(() => { seen.length = 0; });

const URL = '/reports/saved';
const table = (list: unknown = savedList()) => ({ [SAVED_URL]: list, [ROLES_URL]: ROLES, [AUDIENCES_URL]: AUDIENCES }); // Run 6 K321: the built audience picker (K320)

async function tab(o: Opened, name: string): Promise<void> {
  const c = controls(o.el, new RegExp(`^${name}( \\(\\d+\\))?$`));
  if (c.length) {
    c[0].click();
    await step(o);
  }
}

const roleBox = (root: ParentNode, name: string) => {
  const l = [...root.querySelectorAll('label')].find((x) => text(x) === name);
  return (l?.querySelector('input') ?? (l?.getAttribute('for') ? document.getElementById(l.getAttribute('for')!) : null)) as HTMLInputElement | null;
};

describe('scr-rpt-saved (RPT-02)', () => {
  it('R6R3_SAV_GivenTheList_WhenOpened_ThenH1MineAndSharedWithMeFromTheServer', async () => {
    const o = await open(URL, table());
    expect(text(o.el.querySelector('h1'))).toBe('Saved reports');
    expect(seen.some((r) => path(r.request) === SAVED_URL)).toBe(true);
    await tab(o, 'Mine');
    expect(text(rowOf(o.el, 'Assets by site'))).toContain('Assets by site');
    await tab(o, 'Shared with me');
    const shared = rowOf(o.el, 'Weekly PM compliance')!;
    expect(text(shared)).toContain('Dana Whitfield');
    expect(controls(shared, /^(Share|Retire)( report)?$/), 'the server actions: run and export only').toEqual([]);
  });

  it('RPT02_AC5_GivenMySavedReport_WhenRun_ThenTheSavedRunIsAskedAndTheServerColumnsAndNoticeShow', async () => {
    const o = await open(URL, { ...table(), [SAVED_ACTION_URL('sr-1', 'run')]: runResult({ code: 'sr-1', title: 'Assets by site', notice: COST_HIDDEN }) });
    await tab(o, 'Mine');
    controls(rowOf(o.el, 'Assets by site')!, /^(Run|Open)$/)[0].click();
    await step(o);
    expect(seen.some((r) => path(r.request) === SAVED_ACTION_URL('sr-1', 'run')), 'GET /reports/saved/{id}/run').toBe(true);
    expect(text(o.el)).toContain(COST_HIDDEN);
    expect(text(o.el)).toContain('WO-1042');
  });

  it('RPT02_AC5_GivenShareToTheSupervisorRole_WhenSaved_ThenPostShareRolesAndOperationIdAndTheNeverWidensWords', async () => {
    const o = await open(URL, table());
    await tab(o, 'Mine');
    controls(rowOf(o.el, 'Assets by site')!, /^Share$/)[0].click();
    await step(o);
    const f = form(FORM_KEYS_R3.share);
    expect(f, 'form rpt-share-form').toBeTruthy();
    expect(text(f!)).toMatch(/own access|only what (they|you) may see/i);
    roleBox(f!, 'Supervisor/Approver')!.click();
    await step(o);
    buttons(f!, /^(Save sharing|Share)$/)[0].click();
    const r = await request(o, SAVED_ACTION_URL('sr-1', 'share'), 'POST');
    expect(opIdOf(r)).toBeTruthy();
    const b = r.request.body as { roles: string[]; siteIds?: string[] };
    expect(b.roles).toEqual(['r-sup']);
    expect(b.siteIds ?? []).toEqual([]);
    r.flush(saved({ visibility: 'shared', shares: [{ kind: 'role', roleId: 'r-sup', roleName: 'Supervisor/Approver', siteId: null, siteName: null, sharedAt: '2026-11-09T16:00:00Z' }] }));
    await step(o);
    expect(text(rowOf(o.el, 'Assets by site'))).toContain('Supervisor/Approver');
  });

  it('RPT02_AC7_GivenRetire_WhenConfirmed_ThenPostRetireWithRowVersionAndNoDelete', async () => {
    const o = await open(URL, table());
    await tab(o, 'Mine');
    controls(rowOf(o.el, 'Assets by site')!, /^Retire( report)?$/)[0].click();
    await step(o);
    const dlg = (document.querySelector('[role="dialog"], dialog') ?? o.el) as HTMLElement;
    const reason = [...dlg.querySelectorAll('textarea, input[type="text"]')][0] as HTMLTextAreaElement | undefined;
    if (reason) { reason.value = 'Replaced by the catalog report'; reason.dispatchEvent(new Event('input', { bubbles: true })); }
    expect(buttons(document.body, /^Keep report$/).length, 'the confirmation').toBeGreaterThan(0);
    buttons(document.body, /^Retire report$/).pop()!.click();
    const r = await request(o, SAVED_ACTION_URL('sr-1', 'retire'), 'POST');
    expect(opIdOf(r)).toBeTruthy();
    expect((r.request.body as { rowVersion: number }).rowVersion).toBe(1);
    r.flush(saved({ state: 'retired', retiredAt: '2026-11-09T17:00:00Z', actions: [] }));
    expect(o.http.match((x) => x.method === 'DELETE').length).toBe(0);
  });

  it('RPT02_AC7_GivenASharedReportRetiredByItsOwner_WhenListed_ThenThisReportWasRetiredAndNoRun', async () => {
    const list = [saved(), saved({ id: 'sr-3', name: 'Old backlog view', mine: false, sharedWithMe: true, ownerName: 'Dana Whitfield', state: 'retired',
      retiredAt: '2026-11-08T10:00:00Z', actions: [] })];
    const o = await open(URL, table(list));
    await tab(o, 'Shared with me');
    const row = rowOf(o.el, 'Old backlog view')!;
    expect(visible(row)).toContain(REPORT_RETIRED);
    expect(controls(row, /^(Run|Open)$/)).toEqual([]);
  });
});
