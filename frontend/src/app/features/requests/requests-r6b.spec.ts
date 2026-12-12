import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { WoDialog } from '../work-orders/dialog';
import { requestStaffRoutes } from './requests.routes';

/**
 * Run 12 R6b fix slice (QA28, red first): R6-D5 - the "Convert to an incident" dialog widens the page at 412 px (Pixel 7: layout viewport
 * 438 px, dialog 8 to 430 px, its form 24 to 414 px; it fits at 320 px). dev_scratch\r6\runtime_validation_r6.md.
 * Guard used (the R5b R5-D2 cascade approach, stated): jsdom has no layout engine, so the assertion reads the CSS cascade - the components'
 * emulated styles plus the global src/styles/ww.css loaded into the document; rules inside a media query that applies at 412 px count.
 * The page cannot be widened by the dialog's content when every box between the overlay and the fields can shrink below its content's
 * min-content width:
 *   (a) the dialog box (.ww-dialog) is a flex item of .ww-overlay (display flex): its winning min-width is 0 (a flex item's min-width auto
 *       is its min-content width, which is how a wide control pushes the dialog past the viewport);
 *   (b) the dialog's form (.ww-form, display grid) lets its items shrink: either the winning min-width of every direct child is 0 or the
 *       form's winning grid-template-columns starts with minmax(0, ...) (a grid item's min-width auto is its min-content too);
 *   (c) no control of the form has a fixed min-width above 0 px.
 * A probe control (test-local rules, not the fix) proves the checks are satisfiable. Sibling path: the shared dialog shell (ww-wo-dialog)
 * hosting another form with a datetime field passes (a) and (b) too (the phone-width rule covers every dialog; assumption: the fix lands
 * in the shared shell or ww.css, not in the incident form alone). The live proof (window.innerWidth stays 412 with the dialog open) is the
 * E2E run12-r6 @phone measurement with the known-defect annotation removed - owed after the fix. Cross-org does not apply to a style guard.
 * Synthetic fixtures. Existing specs are not changed.
 */

const SITE = { id: 's1', name: 'Plant 1', shortCode: 'P1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const PHONE = 412;

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-dana', name: 'Dana Ortiz', email: 'dana@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions,
    sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const button = (root: ParentNode, label: RegExp) => [...root.querySelectorAll('button')].find((b) => label.test(text(b))) as HTMLButtonElement | undefined;

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) r.flush(table[path(r.request)] as object);
    await tick();
  }
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await tick();
    h.detectChanges();
  }
}

@Component({ template: '' })
class Blank {}

const REQ = {
  id: 'rq1', referenceCode: 'VZD7A5R6', status: 'in_review', statusLabel: 'In review', source: 'staff', siteId: 's1', siteName: 'Plant 1', locationId: 'l3',
  locationLabel: 'Line 3', assetId: 'a-cv3', assetName: 'Conveyor 3', description: 'Guard missing on conveyor 3', submittedDescription: 'Guard missing on conveyor 3',
  suggestedUrgency: 'normal', safetyFlag: true, requesterKind: 'user', requesterUserId: 'u-tom', requesterName: 'Tom Ware', submittedAt: '2027-06-02T13:30:00Z',
  updatedAt: '2027-06-02T13:30:00Z', attachments: [], rowVersion: 3, history: [], comments: [], allowedActions: ['convert', 'ask', 'propose-decline', 'merge', 'comments'],
  triage: { safetyAcknowledgedAt: '2027-06-02T13:40:00Z' },
};
const INCIDENT_TYPE = {
  code: 'safety_incident', name: 'Safety incident or near miss', regulated: true, levelNow: 'simple', statuses: [], fields: [],
  layout: { layoutVersion: 1, fields: [
    { code: 'incident_type', label: 'Incident type', kind: 'list', required: true, values: [{ code: 'near_miss', label: 'Near miss', active: true }, { code: 'unsafe_condition', label: 'Unsafe condition', active: true }] },
    { code: 'severity', label: 'Severity', kind: 'list', values: [{ code: 'minor', label: 'Minor', active: true }, { code: 'moderate', label: 'Moderate', active: true }] },
  ] },
};
const TABLE = { '/api/v1/requests/rq1': REQ, '/api/v1/pack-records/types': [INCIDENT_TYPE], '/api/v1/requests/rq1/duplicates': [] };
const REVIEWER = ['requests.view', 'requests.triage', 'work_orders.view', 'work_orders.create', 'pack_records.view', 'pack_records.create'];

async function openDialog(): Promise<HTMLFormElement> {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([...requestStaffRoutes, { path: '**', component: Blank }])] });
  const http = TestBed.inject(HttpTestingController);
  signInAs(REVIEWER);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/requests/rq1');
  await pump(http, TABLE);
  await nav;
  await settle(h);
  await pump(http, TABLE, 4);
  await settle(h);
  button(h.routeNativeElement as HTMLElement, /^Convert to incident$/)!.click();
  await settle(h);
  await pump(http, TABLE, 3);
  await settle(h);
  const form = document.querySelector('form[data-ww-form="request-convert-incident"]') as HTMLFormElement;
  expect(form, 'the conversion dialog is open').not.toBeNull();
  return form;
}

// ================================================================================================ cascade reading (as R5b, at 412 px)

type Fs = { readFileSync(p: string, enc: 'utf8'): string; existsSync(p: string): boolean };
const proc = (globalThis as unknown as { process: { cwd(): string; getBuiltinModule(m: string): unknown } }).process;
const fs = proc.getBuiltinModule('node:fs') as Fs;

function wwCss(): string {
  for (const p of [`${proc.cwd()}/src/styles/ww.css`, `${proc.cwd()}/frontend/src/styles/ww.css`]) if (fs.existsSync(p)) return fs.readFileSync(p, 'utf8');
  throw new Error(`src/styles/ww.css not found from ${proc.cwd()}`);
}

function specificity(sel: string): [number, number, number] {
  const s = sel.replace(/::?(before|after|first-line|first-letter|marker|placeholder)\b/g, '');
  const ids = (s.match(/#[\w-]+/g) ?? []).length;
  const classes = (s.match(/\.[\w-]+/g) ?? []).length + (s.match(/\[[^\]]+\]/g) ?? []).length + (s.match(/:(?!:)[\w-]+/g) ?? []).length;
  const types = (s.replace(/\[[^\]]+\]/g, '').match(/(^|[\s>+~])[a-zA-Z][\w-]*/g) ?? []).length;
  return [ids, classes, types];
}

const cmp = (a: [number, number, number], b: [number, number, number]) => a[0] - b[0] || a[1] - b[1] || a[2] - b[2];

/** A media query that applies on a 412 px phone (print and wider-only rules do not). */
function mediaApplies(t: string): boolean {
  if (/print/i.test(t)) return false;
  const min = /min-width:\s*(\d+)px/i.exec(t);
  if (min && Number(min[1]) > PHONE) return false;
  const max = /max-width:\s*(\d+)px/i.exec(t);
  return !max || Number(max[1]) >= PHONE;
}

/** The value of <paramref name="prop"/> that wins the cascade for the element (document stylesheets incl. component styles, and the inline style). */
function winning(el: Element, prop: string): string | null {
  type Win = { important: boolean; spec: [number, number, number]; order: number; value: string };
  let best: Win | null = null;
  let order = 0;
  const visit = (rules: CSSRuleList) => {
    for (const rule of Array.from(rules)) {
      order++;
      const mr = rule as CSSMediaRule;
      if (mr.media && mr.cssRules) {
        if (mediaApplies(mr.media.mediaText)) visit(mr.cssRules);
        continue;
      }
      const sr = rule as CSSStyleRule;
      if (!sr.selectorText || !sr.style) continue;
      const value = sr.style.getPropertyValue(prop);
      const important = sr.style.getPropertyPriority(prop) === 'important';
      if (!value) continue;
      for (const sel of sr.selectorText.split(',').map((x) => x.trim())) {
        if (/::/.test(sel)) continue;
        let hit = false;
        try {
          hit = el.matches(sel);
        } catch {
          hit = false;
        }
        if (!hit) continue;
        const cand: Win = { important, spec: specificity(sel), order, value: value.trim() };
        const b: Win | null = best;
        if (!b || (cand.important !== b.important ? cand.important : cmp(cand.spec, b.spec) > 0 || (cmp(cand.spec, b.spec) === 0 && cand.order >= b.order))) best = cand;
      }
    }
  };
  for (const sheet of Array.from(document.styleSheets)) {
    try {
      visit(sheet.cssRules);
    } catch {
      /* an unreadable sheet is skipped */
    }
  }
  const inline = (el as HTMLElement).style?.getPropertyValue(prop);
  const won = best as Win | null;
  if (inline && !won?.important) return inline.trim();
  return won?.value ?? null;
}

const isZero = (v: string | null) => v !== null && /^0(px|%|rem|em)?$/.test(v);
const FLEXLIKE = /^(inline-)?(flex|grid)$/;

/** (a) the dialog box can shrink inside the overlay. */
function dialogShrinks(dialog: Element): { parentDisplay: string | null; minWidth: string | null; ok: boolean } {
  const parentDisplay = winning(dialog.parentElement as Element, 'display');
  const minWidth = winning(dialog, 'min-width');
  return { parentDisplay, minWidth, ok: !FLEXLIKE.test(parentDisplay ?? '') || isZero(minWidth) };
}

/** (b) the form's grid items can shrink. */
function formShrinks(form: Element): { columns: string | null; items: { el: string; minWidth: string | null }[]; ok: boolean } {
  const display = winning(form, 'display');
  const columns = winning(form, 'grid-template-columns');
  const items = Array.from(form.children).map((c) => ({ el: (c as HTMLElement).className || c.tagName, minWidth: winning(c, 'min-width') }));
  const ok = !FLEXLIKE.test(display ?? '') || (columns !== null && /^minmax\(\s*0(px)?\s*,/.test(columns)) || items.every((i) => isZero(i.minWidth));
  return { columns, items, ok };
}

/** (c) no control has a fixed min-width above 0. */
function controlsFree(form: Element): { el: string; minWidth: string | null }[] {
  return Array.from(form.querySelectorAll('input, select, textarea'))
    .map((c) => ({ el: c.id || c.tagName, minWidth: winning(c, 'min-width') }))
    .filter((x) => x.minWidth !== null && x.minWidth !== 'auto' && !isZero(x.minWidth));
}

@Component({
  imports: [WoDialog],
  template: `<ww-wo-dialog heading="Record a reading" intro="The reading is stored at the site's wall clock.">
    <form class="ww-form" data-ww-form="qa-sibling"><div class="ww-field"><label for="qa-at">Taken at</label><input class="ww-input" id="qa-at" type="datetime-local" /></div>
      <div class="ww-dialog-actions"><button class="ww-btn" type="button">Cancel</button><button class="ww-btn ww-btn--primary" type="submit">Save</button></div></form>
  </ww-wo-dialog>`,
})
class SiblingHost {}

describe('Run 12 R6b: the convert to incident dialog fits a 412 px phone (R6-D5, cascade guard)', () => {
  let style: HTMLStyleElement | undefined;

  beforeEach(() => {
    style = document.createElement('style');
    style.setAttribute('data-qa', 'ww-css');
    style.textContent = wwCss();
    document.head.appendChild(style);
  });

  afterEach(() => style?.remove());

  it('control: the cascade reader sees ww.css (.ww-overlay is flex, .ww-form is grid) around the incident form', async () => {
    const form = await openDialog();
    const dialog = form.closest('.ww-dialog');
    expect(dialog, 'the form is inside the dialog box').not.toBeNull();
    expect(dialog!.parentElement!.classList.contains('ww-overlay')).toBe(true);
    expect(winning(dialog!.parentElement!, 'display')).toBe('flex');
    expect(winning(form, 'display')).toBe('grid');
    expect(form.querySelector('input[type="datetime-local"]'), 'the occurred-at control').not.toBeNull();
  });

  it('control: with a probe rule (.ww-dialog{min-width:0} .ww-form>*{min-width:0}, test-local, not the fix) the checks are satisfiable', async () => {
    const probe = document.createElement('style');
    probe.textContent = '.ww-dialog{min-width:0}.ww-form>*{min-width:0}';
    document.head.appendChild(probe);
    try {
      const form = await openDialog();
      expect(dialogShrinks(form.closest('.ww-dialog')!).ok).toBe(true);
      expect(formShrinks(form).ok).toBe(true);
    } finally {
      probe.remove();
    }
  });

  it('R6B_D5_GivenThePhoneWidth_WhenTheConvertDialogIsOpen_ThenTheDialogBoxCanShrinkInsideTheOverlay', async () => {
    const form = await openDialog();
    const r = dialogShrinks(form.closest('.ww-dialog')!);
    expect(r).toEqual({ parentDisplay: r.parentDisplay, minWidth: r.minWidth, ok: true });
  });

  it('R6B_D5_GivenThePhoneWidth_WhenTheConvertDialogIsOpen_ThenTheFormItemsCanShrinkAndNoControlHasAFixedMinWidth', async () => {
    const form = await openDialog();
    const r = formShrinks(form);
    expect(r).toEqual({ columns: r.columns, items: r.items, ok: true });
    expect(controlsFree(form)).toEqual([]);
  });

  it('R6B_D5_SIBLING_GivenTheSharedDialogShellWithADatetimeField_WhenShown_ThenTheSameBoxesCanShrink', async () => {
    TestBed.configureTestingModule({});
    const fx = TestBed.createComponent(SiblingHost);
    fx.detectChanges();
    await tick();
    const form = (fx.nativeElement as HTMLElement).querySelector('form[data-ww-form="qa-sibling"]')!;
    const d = dialogShrinks(form.closest('.ww-dialog')!);
    expect(d).toEqual({ parentDisplay: d.parentDisplay, minWidth: d.minWidth, ok: true });
    const f = formShrinks(form);
    expect(f).toEqual({ columns: f.columns, items: f.items, ok: true });
  });
});
