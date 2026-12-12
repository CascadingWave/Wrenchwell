/**
 * UX1 Gate 5 in-flight fix OF1 (Orchestrator 2026-11-01), structural: every form the app renders has a stable key for
 * the unsaved-changes tracker (shell/dirty.ts): data-ww-form (or a static id). A form without one is keyed by its
 * element, so a redraw (an if/else around it, a mode switch) would split its unsaved state from the draft the component
 * keeps. Filter forms (role="search") and forms marked data-ww-nodirty are not tracked and need no key.
 *
 * Run 2 Round A, UX1-FORMSCAN: the scan covers all of src/app (features, shell, core), not only features, and a negative
 * control proves the checker reports an unkeyed form in a shell component. Count guard re-based to the measured number
 * of forms in src/app on 2026-11-01 (109; all of them under features at that time).
 */
type Fs = {
  readdirSync(p: string, o: { recursive: true }): string[];
  readFileSync(p: string, enc: 'utf8'): string;
  existsSync(p: string): boolean;
};
const proc = (globalThis as unknown as { process: { cwd(): string; getBuiltinModule(m: string): unknown } }).process;
const fs = proc.getBuiltinModule('node:fs') as Fs;

/** Forms measured in src/app when the scan was widened (UX1-FORMSCAN); re-based upward on 2026-11-02 for Run 3 R1a
 *  (113 measured before the work order screens, plus their 9 forms: 122) and for Run 3 R1b (plus the wom-priority
 *  dialog of scr-wom-priority-list: 123) and for Run 3 R2a (plus the six request forms: wrq-public-form, wrq-staff-add,
 *  wrq-intake-admin, wrq-intake-create, wrq-intake-rotate, wrq-intake-extend: 129) and for Run 3 R2b (plus wrq-queue-filter,
 *  wrq-category-form, wrq-site-queue, wrq-routing-rule and wom-field-requirement: 134) and for Run 3 R3a (plus wrq-convert,
 *  wrq-public-reply, the comment composer cmt-thread, wrq-owner-reply and the detail's decision dialogs wrq-ask-info,
 *  wrq-decline, wrq-duplicate and the shared reason dialog keyed per action: 142) and for Run 3 R3b (plus wom-assign,
 *  wom-approval-decision, the detail's pick dialog wom-pick and the public status page's wrq-public-resend: 146) and for Run 3 R4a
 *  (plus the checklist screens: chk-template-filter, chk-template, chk-template-step, chk-template-safety, chk-template-rule,
 *  chk-template-reason on the editor and on the work order templates tab, chk-wo-template and chk-permit-template: 155) and for
 *  Run 3 R4b (plus the technician screens and the shared safety and signature components: wom-my-work-filter, wom-start-gate,
 *  wom-execute-step (one form per step, keyed per step), wom-execute-hold, wom-safety-items, wom-permit, wom-permit-cancel and
 *  sig-dialog: 163, measured 2026-11-03) and for Run 3 R5a (plus the execute and detail dialogs wom-time-add, wom-time-correct,
 *  wom-time-ask-fix, wom-part-line, wom-other-cost, wom-downtime, wom-asset-outcome and wom-asset-remove: 171, measured 2026-11-03)
 *  and for Run 3 R5b (the R3a comment panel's two forms, cmt-thread and wrq-owner-reply, move into the shared scr-cmt-thread,
 *  which adds the per-comment cmt-edit and the reason dialog keyed cmt-hide / cmt-unhide: 173, measured 2026-11-03) and for Run 3 R6a
 *  (plus wom-closeout, wom-verify, wom-verify-remote, wom-verify-return, wom-out-of-service, wom-failure-code, wom-failure-retire and
 *  wom-closeout-settings: 181, measured 2026-11-03) and for Run 3 R6b (plus wom-addendum, wom-reopen and wom-correction-decline on
 *  scr-wom-closeout's addendum and reopen modes, the detail's wom-correction-decline and wom-follow-up dialogs and the Labour rates
 *  tab's wom-labor-rate; the time row's Ask for a fix keeps its one form, keyed wom-correction-request on a Closed order: 187,
 *  measured 2026-11-04) and for Run 3 R7a (plus scr-wom-bulk's wom-bulk and the detail's broke-into-schedule override dialog
 *  wom-broke-in; the list's filter form stays one role="search" form: 189, measured 2026-11-04) and for Run 4 R8 (Developer re-base, disclosed:
 *  246 measured 2026-11-06 = the 240 forms on disk before projects plus the six project forms: the scr-prj-list filter (role="search"),
 *  prj-form, and the scr-prj-detail dialogs prj-link, prj-close, prj-unlink and the hold or cancel reason form keyed prj-hold / prj-cancel)
 *  and for Run 5 R4 (Developer re-base, disclosed K246: 305 measured 2026-11-08 = the 246 above plus 59 Run 5 forms: 32 in
 *  features/parts (the INVENTORY_FORMS keys in parts-models.ts, R1-R4: parts, stock, storerooms, transfers, review, counts cnt-*,
 *  calibration cal-record and the asset instrument flag ast-instrument), 23 in features/purchasing (PURCHASING_FORMS in pur-models.ts:
 *  vendors, requisitions, purchase orders, receiving), 3 on the work order parts panel (wo-part-issue, wo-part-return,
 *  wo-part-substitute) and 1 more filter or dialog form; every one keyed: the unkeyed scan below is empty). */
// Run 6 K293: reports group (R1b re-base, measured 2026-11-09: 312 = the 305 above plus 7 reporting forms: the scr-kpi-library and scr-kpi-trend
// filters (role="search"), kpi-version-form, kpi-version-reason, kpi-settings-form, kpi-target-form and rpt-recompute-form)
// Run 6 K310: R2b re-base, measured 2026-11-09: 316 = the 312 above plus 4 reporting forms: rpt-budget-form, rpt-budget-retire, the
// scr-rpt-budgets filter and the compliance report viewer filter (role="search")
// Run 6 K321: R3b re-base, measured 2026-11-09: 324 = the 316 above plus 8 reporting forms: rpt-dash-edit-form, the share form (one component
// keyed rpt-dash-share-form / rpt-share-form), rpt-builder-form, kpi-alert-form and four filters (role="search": operations overview, report
// catalog, report viewer, imports and exports)
// Run 6 K331: R4b re-base, measured 2026-11-10: 334 = the 324 above plus 10 forms: rpt-schedule-form, rpt-exec-send-form, rpt-packet-form,
// wh-subscription-form, onb-skip-form, onb-headers-form, sbx-create-form, sbx-reset-form and two filters (role="search": the delivery log and the
// webhook pull log)
// Run 7 R3 re-base: 336 = the 335 above plus ast-class-library (the starter class library panel, ONB-R7-2); the location label mode reuses
// the label print page's one data-ww-nodirty format form (an ng-template), the import column mapping lives inside import-step2
// Run 8 K8-50: R4b re-base (QA, red first), measured 2026-11-12: 342 = the 334 forms on disk at R4b start (re-counted with this file's own
// <form> regex over src/app non-spec .ts: 334) plus the 8 forms of the devices group: the scr-dev-list filter (role="search"), dev-revoke,
// dev-wipe, dev-mode, dev-quarantine-decision, dev-conflict-resolve, dev-settings and dev-push-settings (a floor: the count may rise, never fall)
// Run 8 x Run 7 merge (2026-11-12, measured on the merged tree with this file's own <form> regex): 345 = Run 7's 336
// plus Run 8's 9 (the 8 devices-group forms above and dev-cancel-wipe) - both sides reconcile exactly
const MEASURED_FORMS = 345;

function appDir(): string {
  for (const p of [`${proc.cwd()}/src/app`, `${proc.cwd()}/frontend/src/app`]) if (fs.existsSync(`${p}/features`)) return p;
  throw new Error(`src/app folder not found from ${proc.cwd()}`);
}

/** The tracked forms of one source file that have no stable key, as "file:line"; and how many forms the file has. */
function unkeyedForms(text: string, file: string): { forms: number; missing: string[] } {
  const missing: string[] = [];
  let forms = 0;
  for (const m of text.matchAll(/<form\b[^>]*>/g)) {
    forms++;
    const tag = m[0];
    if (/role="search"|data-ww-nodirty/.test(tag)) continue;
    if (/\sdata-ww-form="[^"]+"|\[attr\.data-ww-form\]=|\sid="[^"{]+"/.test(tag)) continue;
    missing.push(`${file.replace(/\\/g, '/')}:${text.slice(0, m.index).split('\n').length}`);
  }
  return { forms, missing };
}

describe('every app form has a stable key (OF1, UX1-FORMSCAN)', () => {
  it('no tracked <form> without data-ww-form or id anywhere in src/app', () => {
    const dir = appDir();
    const files = fs.readdirSync(dir, { recursive: true }).filter((f) => f.endsWith('.ts') && !f.endsWith('.spec.ts'));
    expect(files.length).toBeGreaterThan(20);
    // the scan reaches outside features (shell and core are read too)
    expect(files.some((f) => f.replace(/\\/g, '/').startsWith('shell/'))).toBe(true);
    expect(files.some((f) => f.replace(/\\/g, '/').startsWith('core/'))).toBe(true);
    expect(files.some((f) => f.endsWith('.spec.ts'))).toBe(false);
    const missing: string[] = [];
    let forms = 0;
    for (const f of files) {
      const r = unkeyedForms(fs.readFileSync(`${dir}/${f}`, 'utf8'), f);
      forms += r.forms;
      missing.push(...r.missing);
    }
    expect(forms).toBeGreaterThanOrEqual(MEASURED_FORMS);
    expect(missing).toEqual([]);
  });

  it('UXFORMSCAN_AC1_GivenShellComponentWithUnkeyedTrackedForm_WhenChecked_ThenReportedByFileName', () => {
    const source = [
      "@Component({ selector: 'ww-probe', template: `",
      '  <form role="search"><input /></form>',
      '  <form data-ww-form="probe-keyed"><input /></form>',
      '  <form class="ww-form" (ngSubmit)="save()"><input /></form>',
      '` })',
      'export class Probe {}',
    ].join('\n');
    const r = unkeyedForms(source, 'shell\\probe-panel.ts');
    expect(r.forms).toBe(3);
    expect(r.missing).toEqual(['shell/probe-panel.ts:4']);
  });
});
