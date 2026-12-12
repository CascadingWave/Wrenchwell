import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MAT_DIALOG_DATA, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { ast } from '../../core/strings/assets';
import { food } from '../../core/strings/food'; // Run 15 R5 (FDA-05): lazy strings (the assets chunk)
import { RouterLink } from '@angular/router';
import { RETURN_REQUIRES_CALIBRATION, recordCalibrationLink } from '../parts/cal-r6'; // Run 15 R6 (FDA-28)
import { cal6 } from '../parts/cal-r6-strings';
import { StateBanner } from '../../shell/ui';
import { astR12 } from './assets-strings-r7'; // Run 12 R4 (lazy strings, F727)
import {
  AssetDetail, AssetLookups, CLOCK_SKEW_MS, OPERATING_STATUSES, amountOrBlank, localInZone, orNull, statusText, todayIn, zonedToMs,
} from './models';

export type DialogValues = Record<string, string | boolean>;

type Errors = Record<string, string>;
const none: Errors = {};

export interface DialogField {
  key: string;
  label: string;
  kind: 'text' | 'textarea' | 'select' | 'date' | 'datetime' | 'radio' | 'checkbox';
  options?: { value: string; label: string }[];
  /** A placeholder first option for a select ("Choose a reason"). */
  choose?: string;
  required?: boolean | ((v: DialogValues) => boolean);
  hint?: string;
  show?: (v: DialogValues) => boolean;
  maxlength?: number;
}

export interface ActionDialogData {
  title: string;
  intro: string;
  confirm: string;
  danger?: boolean;
  fields: DialogField[];
  initial: DialogValues;
  /** Client checks; the server repeats them. Keys are field keys. */
  validate: (v: DialogValues) => Record<string, string>;
  /** The call to make with the values. */
  request: (v: DialogValues) => { path: string; body: unknown };
  /** A list shown under the intro (for example the active child assets). */
  records?: string[];
  /**
   * Run 15 R5 (FDA-05): readable texts of coded refusals (the problem's code): with a field the text shows at that field, else as the banner.
   */
  codedErrors?: Record<string, { field?: string; text: string; link?: CodedLink }>;
}

/** Run 15 R6 (FDA-28): a link shown with a coded refusal (for example "Record a calibration" with the instrument). */
export interface CodedLink { label: string; route: string[]; queryParams?: Record<string, string> }

/** Run 15 R6 (FDA-28; spec 4.10): every return to service of an instrument is refused until an approved calibration passes (409 return_requires_calibration). */
export function returnCalibrationErrors(a: { id: string }): Record<string, { text: string; link: CodedLink }> {
  return { [RETURN_REQUIRES_CALIBRATION]: { text: cal6.ret.refused, link: recordCalibrationLink(a.id) } };
}

/**
 * One dialog for the asset record's actions (change status, change tag, retire, reactivate, dispose, pack flag,
 * downtime rate). It validates, makes the call itself, shows 422 errors at their fields and other failures as a
 * banner, and closes with the updated record. Focus moves to the first invalid field on a failed attempt.
 */
@Component({
  selector: 'ww-asset-action',
  imports: [FormsModule, MatDialogModule, StateBanner, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <h2 mat-dialog-title>{{ data.title }}</h2>
    <form data-ww-form="dialogs-ok" (submit)="$event.preventDefault(); ok()" novalidate>
      <mat-dialog-content>
        <p>{{ data.intro }}</p>
        @if (data.records?.length) { <ul>@for (r of data.records; track r) { <li>{{ r }}</li> }</ul> }
        @if (codedText(); as t) { <p class="ww-error" role="alert" data-testid="dlg-coded">{{ t }}</p>
          @if (codedLink(); as l) { <p><a [routerLink]="l.route" [queryParams]="l.queryParams ?? null" data-testid="dlg-coded-link">{{ l.label }}</a></p> } }
        @else { <ww-state [error]="actionError()" [what]="'change'" [retryable]="false" /> }
        @for (f of data.fields; track f.key) {
          @if (visible(f)) {
            @switch (f.kind) {
              @case ('radio') {
                <fieldset class="ww-fieldset" [class.is-invalid]="!!e()[f.key]" [attr.aria-describedby]="'dlg-' + f.key + '-e'"><legend>{{ f.label }}</legend>
                  @for (o of f.options ?? []; track o.value) {
                    <div class="ww-radio"><input type="radio" [id]="'dlg-' + f.key + '-' + o.value" [name]="'dlg-' + f.key" [value]="o.value" [checked]="v[f.key] === o.value" (change)="set(f.key, o.value)" />
                      <label [for]="'dlg-' + f.key + '-' + o.value">{{ o.label }}</label></div>
                  }
                  @if (e()[f.key]) { <span class="ww-error" [id]="'dlg-' + f.key + '-e'">{{ e()[f.key] }}</span> }
                </fieldset>
              }
              @case ('checkbox') {
                <div class="ww-field" [class.is-invalid]="!!e()[f.key]">
                  <div class="ww-check"><input type="checkbox" [id]="'dlg-' + f.key" [name]="f.key" [checked]="v[f.key] === true" (change)="set(f.key, $any($event.target).checked)"
                    [attr.aria-invalid]="!!e()[f.key]" [attr.aria-describedby]="describedBy(f)" /> <label [for]="'dlg-' + f.key">{{ f.label }}</label></div>
                  @if (f.hint) { <span class="ww-hint" [id]="'dlg-' + f.key + '-h'">{{ f.hint }}</span> }
                  @if (e()[f.key]) { <span class="ww-error" [id]="'dlg-' + f.key + '-e'">{{ e()[f.key] }}</span> }
                </div>
              }
              @default {
                <div class="ww-field" [class.is-invalid]="!!e()[f.key]">
                  <label [for]="'dlg-' + f.key">{{ f.label }} <span class="ww-req">{{ isRequired(f) ? req : opt }}</span></label>
                  @switch (f.kind) {
                    @case ('select') {
                      <select class="ww-select" [id]="'dlg-' + f.key" [name]="f.key" [value]="v[f.key]" (change)="set(f.key, $any($event.target).value)" [attr.aria-invalid]="!!e()[f.key]" [attr.aria-describedby]="describedBy(f)">
                        @if (f.choose) { <option value="" [selected]="!v[f.key]">{{ f.choose }}</option> }
                        @for (o of f.options ?? []; track o.value) { <option [value]="o.value" [selected]="v[f.key] === o.value">{{ o.label }}</option> }
                      </select>
                    }
                    @case ('textarea') {
                      <textarea class="ww-textarea" [id]="'dlg-' + f.key" [name]="f.key" [attr.maxlength]="f.maxlength ?? 1000" [value]="v[f.key]" (input)="set(f.key, $any($event.target).value)" [attr.aria-invalid]="!!e()[f.key]" [attr.aria-describedby]="describedBy(f)"></textarea>
                    }
                    @default {
                      <input class="ww-input" [id]="'dlg-' + f.key" [name]="f.key" [type]="f.kind === 'datetime' ? 'datetime-local' : f.kind" [attr.maxlength]="f.kind === 'text' ? (f.maxlength ?? 200) : null"
                        [value]="v[f.key]" (input)="set(f.key, $any($event.target).value)" (change)="set(f.key, $any($event.target).value)" [attr.aria-invalid]="!!e()[f.key]" [attr.aria-describedby]="describedBy(f)" />
                    }
                  }
                  @if (f.hint) { <span class="ww-hint" [id]="'dlg-' + f.key + '-h'">{{ f.hint }}</span> }
                  @if (e()[f.key]) { <span class="ww-error" [id]="'dlg-' + f.key + '-e'">{{ e()[f.key] }}</span> }
                </div>
              }
            }
          }
        }
        @if (busy()) { <div role="status" class="ww-loading">{{ saving }}</div> }
      </mat-dialog-content>
      <mat-dialog-actions align="end">
        <button type="button" class="ww-btn" mat-dialog-close>{{ cancel }}</button>
        <button type="submit" class="ww-btn" [class.ww-btn--danger]="data.danger" [class.ww-btn--primary]="!data.danger" [disabled]="busy()">{{ data.confirm }}</button>
      </mat-dialog-actions>
    </form>
  `,
})
export class AssetActionDialog implements OnInit {
  readonly data = inject<ActionDialogData>(MAT_DIALOG_DATA);
  private readonly ref = inject(MatDialogRef<AssetActionDialog>);
  private readonly api = inject(Api);
  readonly req = ast.common.req;
  readonly opt = ast.common.opt;
  readonly cancel = ast.common.cancel;
  readonly saving = ast.dlg.saving;
  readonly e = signal<Record<string, string>>({});
  readonly busy = signal(false);
  readonly actionError = signal<ApiError | null>(null);
  /** Run 15 R5 (FDA-05): the readable text of a coded refusal with no field of its own. */
  readonly codedText = signal<string | null>(null);
  /** Run 15 R6 (FDA-28): the link of a coded refusal (record a calibration). */
  readonly codedLink = signal<CodedLink | null>(null);
  readonly tick = signal(0);
  v: DialogValues = {};

  ngOnInit(): void {
    this.v = { ...this.data.initial };
  }

  visible(f: DialogField): boolean {
    this.tick();
    return f.show ? f.show(this.v) : true;
  }

  isRequired(f: DialogField): boolean {
    this.tick();
    return typeof f.required === 'function' ? f.required(this.v) : !!f.required;
  }

  describedBy(f: DialogField): string {
    return `dlg-${f.key}-h dlg-${f.key}-e`;
  }

  set(key: string, value: string | boolean): void {
    this.v = { ...this.v, [key]: value };
    this.tick.update((n) => n + 1);
  }

  async ok(): Promise<void> {
    this.actionError.set(null);
    this.codedText.set(null);
    this.codedLink.set(null);
    const errors = this.data.validate(this.v);
    this.e.set(errors);
    if (Object.keys(errors).length) {
      this.focusError();
      return;
    }
    this.busy.set(true);
    try {
      const { path, body } = this.data.request(this.v);
      const result = await this.api.post<unknown>(path, body);
      this.ref.close(result);
    } catch (x) {
      const coded = this.data.codedErrors?.[codeOf(x) ?? ''];
      if (coded) {
        if (coded.field) {
          this.e.set({ [coded.field]: coded.text });
          this.focusError();
        } else {
          this.codedText.set(coded.text);
          this.codedLink.set(coded.link ?? null);
        }
      } else if (x instanceof ApiError && x.kind === 'validation' && Object.keys(x.problem?.errors ?? {}).length) {
        const fields = x.fieldErrors();
        const known = new Set(this.data.fields.map((f) => f.key));
        const mine: Record<string, string> = {};
        for (const [k, msg] of Object.entries(fields)) if (known.has(k)) mine[k] = msg;
        if (Object.keys(mine).length) {
          this.e.set(mine);
          this.focusError();
        } else this.actionError.set(x);
      } else if (x instanceof ApiError) this.actionError.set(x);
      else throw x;
    } finally {
      this.busy.set(false);
    }
  }

  private focusError(): void {
    setTimeout(() => document.querySelector<HTMLElement>('ww-asset-action .is-invalid input, ww-asset-action .is-invalid select, ww-asset-action .is-invalid textarea')?.focus());
  }
}

/** The code of a coded refusal (the problem's code extension, or the body's). */
function codeOf(x: unknown): string | null {
  if (!(x instanceof ApiError)) return null;
  const fromProblem = (x.problem as unknown as { code?: unknown } | null)?.code;
  const fromBody = (x.body as { code?: unknown } | null)?.code;
  return typeof fromProblem === 'string' ? fromProblem : typeof fromBody === 'string' ? fromBody : null;
}

/** Run 15 R5 (FDA-05; spec 4.2): the coded refusals of a flag set or clear (422 flag_reason_required at the note; 409 flag_family_conflict). */
export const FLAG_CODED_ERRORS: Record<string, { field?: string; text: string }> = {
  flag_reason_required: { field: 'note', text: food.flags.reasonRequired },
  flag_family_conflict: { text: food.flags.familyConflict },
};

/** Run 15 R5 (FDA-05): the readable text of a flag refusal, else null. */
export function flagProblemText(x: unknown): string | null {
  return FLAG_CODED_ERRORS[codeOf(x) ?? '']?.text ?? null;
}

// ---------- the dialogs of the asset record ----------

const opts = (items: { id: string; label: string; active: boolean }[]) => items.filter((i) => i.active).map((i) => ({ value: i.id, label: i.label }));

/** True when the effective time was changed from its prefilled "now" and lies before now beyond the clock skew. */
export function isBackdated(v: DialogValues, initial: DialogValues, zone: string, now: number): boolean {
  if (v['effectiveAt'] === initial['effectiveAt']) return false;
  const ms = zonedToMs(String(v['effectiveAt'] ?? ''), zone);
  return !Number.isNaN(ms) && ms < now - CLOCK_SKEW_MS;
}

/** The effective time to send: null (now) when left as prefilled, else the instant of the site-local time. */
export function effectiveIso(v: DialogValues, initial: DialogValues, zone: string): string | null {
  if (v['effectiveAt'] === initial['effectiveAt']) return null;
  const ms = zonedToMs(String(v['effectiveAt'] ?? ''), zone);
  return Number.isNaN(ms) ? null : new Date(ms).toISOString();
}

function effectiveErrors(v: DialogValues, initial: DialogValues, zone: string, now: number, e: Record<string, string>): void {
  if (v['effectiveAt'] === initial['effectiveAt']) return;
  const ms = zonedToMs(String(v['effectiveAt'] ?? ''), zone);
  if (Number.isNaN(ms)) e['effectiveAt'] = ast.dlg.effectiveRequired;
  else if (ms > now + CLOCK_SKEW_MS) e['effectiveAt'] = ast.dlg.future;
  else if (ms < now - CLOCK_SKEW_MS && !String(v['backdateReason'] ?? '').trim()) e['backdateReason'] = ast.dlg.backdateRequired;
}

function assetName(a: AssetDetail): string {
  return `${a.tag} ${a.name}`;
}

/** Run 9 R5 (PEN-38): the words of the mothballed choice (kept here, not in the shared string table: the initial bundle is at its budget). */
const MOTHBALL = {
  interval: 'Review after (days)', hint: 'A mothballed asset is reviewed after this many days.', required: 'Give the review interval in whole days above 0.',
};

/** The statuses offered from a status (PEN-38-AC2: mothballed and out of service never change into each other; K532). */
export function statusChoices(current: string): string[] {
  return [...OPERATING_STATUSES, 'mothballed'].filter((s) => {
    if (s === current && s !== 'out_of_service') return false;
    if (current === 'mothballed' && s === 'out_of_service') return false;
    if (current === 'out_of_service' && s === 'mothballed') return false;
    return true;
  });
}

/** AST-15: change status. Out of service needs a reason from the list; a back-dated effective time needs a reason; mothballed needs a review interval. */
export function statusDialog(a: AssetDetail, l: AssetLookups, now = Date.now()): ActionDialogData {
  const zone = a.siteTimeZone;
  const initial: DialogValues = {
    status: '', reasonValueId: '', reasonText: '', effectiveAt: localInZone(now, zone), backdateReason: '', mothballIntervalDays: a.mothballIntervalDays ? String(a.mothballIntervalDays) : '',
    idleSince: todayIn(zone, now),
  };
  // Run 14 R3 (spec 2.4, 8 screen 6): the class's status confirmations (content), one checkbox each, shown for their status and required there
  const confirms = (a.statusConfirmations ?? []).map((c, i) => ({ ...c, key: 'confirm_' + i }));
  for (const c of confirms) initial[c.key] = false;
  const choices = statusChoices(a.status).map((s) => ({ value: s, label: statusText(s) }));
  const mothballed = (v: DialogValues) => v['status'] === 'mothballed';
  // Run 12 R4 (SAF-60-AC4): a move to standby or mothballed records the site-local idle date (today by default, never later; the server repeats it)
  const idleMove = (v: DialogValues) => v['status'] === 'standby' || v['status'] === 'mothballed';
  return {
    title: fmt(ast.dlg.statusTitle, { asset: assetName(a) }), intro: ast.dlg.statusIntro, confirm: ast.dlg.statusConfirm, initial,
    codedErrors: returnCalibrationErrors(a), // Run 15 R6 (FDA-28): leaving out of service is a return to service
    fields: [
      { key: 'status', label: ast.dlg.newStatus, kind: 'select', choose: ast.dlg.chooseStatus, options: choices, required: true },
      { key: 'reasonValueId', label: ast.dlg.reason, kind: 'select', choose: ast.dlg.chooseReason, options: opts(l.outOfServiceReasons), required: true, show: (v) => v['status'] === 'out_of_service' },
      { key: 'mothballIntervalDays', label: MOTHBALL.interval, kind: 'text', maxlength: 5, hint: MOTHBALL.hint, required: true, show: mothballed },
      { key: 'idleSince', label: astR12.idleDate.label, kind: 'date', hint: astR12.idleDate.hint, required: true, show: idleMove },
      ...confirms.map((c) => ({ key: c.key, label: c.label, kind: 'checkbox' as const, required: true, show: (v: DialogValues) => v['status'] === c.status })),
      { key: 'reasonText', label: ast.dlg.reasonText, kind: 'textarea', hint: ast.dlg.reasonTextHint },
      { key: 'effectiveAt', label: ast.dlg.effective, kind: 'datetime', required: true, hint: fmt(ast.dlg.effectiveHint, { zone }) },
      { key: 'backdateReason', label: ast.dlg.backdate, kind: 'textarea', maxlength: 500, hint: ast.dlg.backdateHint, required: (v) => isBackdated(v, initial, zone, Date.now()) },
    ],
    validate: (v) => {
      const e: Record<string, string> = {};
      if (!v['status']) e['status'] = ast.dlg.statusRequired;
      for (const c of confirms) if (v['status'] === c.status && v[c.key] !== true) e[c.key] = `Confirm: ${c.label}.`;
      if (v['status'] === 'out_of_service' && !v['reasonValueId']) e['reasonValueId'] = ast.dlg.reasonRequired;
      if (mothballed(v) && !(/^\d+$/.test(String(v['mothballIntervalDays'] ?? '').trim()) && Number(String(v['mothballIntervalDays']).trim()) > 0)) e['mothballIntervalDays'] = MOTHBALL.required;
      if (idleMove(v)) {
        const idle = String(v['idleSince'] ?? '');
        if (!/^\d{4}-\d{2}-\d{2}$/.test(idle)) e['idleSince'] = astR12.idleDate.required;
        else if (idle > todayIn(zone, Date.now())) e['idleSince'] = astR12.idleDate.future;
      }
      effectiveErrors(v, initial, zone, Date.now(), e);
      return e;
    },
    request: (v) => ({
      path: `/assets/${a.id}/status`,
      body: {
        status: v['status'], reasonValueId: v['status'] === 'out_of_service' ? v['reasonValueId'] || null : null, reasonText: orNull(String(v['reasonText'])),
        effectiveAt: effectiveIso(v, initial, zone), backdateReason: isBackdated(v, initial, zone, Date.now()) ? orNull(String(v['backdateReason'])) : null, rowVersion: a.rowVersion,
        ...(mothballed(v) ? { mothballIntervalDays: Number(String(v['mothballIntervalDays']).trim()) } : {}),
        ...(idleMove(v) && v['idleSince'] ? { idleSince: String(v['idleSince']) } : {}),
        // Run 14 R3 (F1449): the confirmations are sent only when the chosen status asks for some (the body of every other change is unchanged)
        ...(confirms.some((c) => c.status === v['status']) ? { confirmations: confirms.filter((c) => c.status === v['status'] && v[c.key] === true).map((c) => c.code) } : {}),
      },
    }),
  };
}

/**
 * Run 12 R4 (SAF-59-AC3; spec 5): a person records that the asset was altered (POST /assets/{id}/altered {alteredOn, note}); an initial
 * inspection follows by pack data. The date is site-local, today by default, never later (the server repeats both checks).
 */
export function alteredDialog(a: AssetDetail, now = Date.now()): ActionDialogData {
  const zone = a.siteTimeZone;
  const w = astR12.altered;
  return {
    title: fmt(w.title, { asset: assetName(a) }), intro: w.intro, confirm: w.confirm, initial: { alteredOn: todayIn(zone, now), note: '' },
    fields: [
      { key: 'alteredOn', label: w.on, kind: 'date', required: true, hint: w.onHint },
      { key: 'note', label: w.note, kind: 'textarea', required: true, maxlength: 1000 },
    ],
    validate: (v) => {
      const e: Record<string, string> = {};
      const on = String(v['alteredOn'] ?? '');
      if (on && on > todayIn(zone, Date.now())) e['alteredOn'] = w.future;
      if (!String(v['note'] ?? '').trim()) e['note'] = w.noteRequired;
      return e;
    },
    request: (v) => ({ path: `/assets/${a.id}/altered`, body: { alteredOn: String(v['alteredOn'] ?? '') || null, note: String(v['note']).trim() } }),
  };
}

/** AST-05: a new tag with a reason; the old tag stays searchable in the tag history. */
export function tagDialog(a: AssetDetail): ActionDialogData {
  return {
    title: fmt(ast.dlg.tagTitle, { asset: assetName(a) }), intro: ast.dlg.tagIntro, confirm: ast.dlg.tagConfirm, initial: { tag: a.tag, reason: '' },
    fields: [
      { key: 'tag', label: ast.dlg.tag, kind: 'text', required: true, maxlength: 100, hint: ast.add.tagHint },
      { key: 'reason', label: ast.dlg.changeReason, kind: 'textarea', required: true, maxlength: 500 },
    ],
    validate: (v) => {
      const e: Record<string, string> = {};
      if (!String(v['tag']).trim()) e['tag'] = ast.dlg.tagRequired;
      if (!String(v['reason']).trim()) e['reason'] = ast.dlg.changeReasonRequired;
      return e;
    },
    request: (v) => ({ path: `/assets/${a.id}/tag`, body: { tag: String(v['tag']).trim(), reason: String(v['reason']).trim(), rowVersion: a.rowVersion } }),
  };
}

/** AST-16: retire with a reason; active children block unless retired or detached in the same action. */
export function retireDialog(a: AssetDetail, l: AssetLookups, now = Date.now()): ActionDialogData {
  const zone = a.siteTimeZone;
  const live = a.children.filter((c) => c.status !== 'retired' && c.status !== 'disposed');
  const initial: DialogValues = { reasonValueId: '', reasonText: '', effectiveAt: localInZone(now, zone), backdateReason: '', children: 'block' };
  const fields: DialogField[] = [
    { key: 'reasonValueId', label: ast.dlg.reason, kind: 'select', choose: ast.dlg.chooseReason, options: opts(l.retirementReasons), required: true },
    { key: 'reasonText', label: ast.dlg.reasonText, kind: 'textarea', hint: ast.dlg.reasonTextHint },
    { key: 'effectiveAt', label: ast.dlg.effective, kind: 'datetime', required: true, hint: fmt(ast.dlg.effectiveHint, { zone }) },
    { key: 'backdateReason', label: ast.dlg.backdate, kind: 'textarea', maxlength: 500, hint: ast.dlg.backdateHint, required: (v) => isBackdated(v, initial, zone, Date.now()) },
  ];
  if (live.length) {
    fields.push({
      key: 'children', label: fmt(ast.dlg.children, { count: live.length }), kind: 'radio',
      options: [{ value: 'retire', label: ast.dlg.childRetire }, { value: 'detach', label: ast.dlg.childDetach }, { value: 'block', label: ast.dlg.childBlock }],
    });
  }
  return {
    title: fmt(ast.dlg.retireTitle, { asset: assetName(a) }), intro: ast.dlg.retireIntro, confirm: ast.dlg.retireConfirm, danger: true, initial, fields,
    records: live.map((c) => `${c.tag} ${c.name}`),
    validate: (v) => {
      const e: Record<string, string> = {};
      if (!v['reasonValueId']) e['reasonValueId'] = ast.dlg.retireReasonRequired;
      effectiveErrors(v, initial, zone, Date.now(), e);
      return e;
    },
    request: (v) => ({
      path: `/assets/${a.id}/retire`,
      body: {
        reasonValueId: v['reasonValueId'] || null, reasonText: orNull(String(v['reasonText'])), effectiveAt: effectiveIso(v, initial, zone),
        backdateReason: isBackdated(v, initial, zone, Date.now()) ? orNull(String(v['backdateReason'])) : null, children: v['children'] || 'block', rowVersion: a.rowVersion,
      },
    }),
  };
}

/** AST-16 S5: a retired asset returns to service with a reason (and a new tag if its tag was reused meanwhile). */
export function reactivateDialog(a: AssetDetail): ActionDialogData {
  return {
    title: fmt(ast.dlg.reactivateTitle, { asset: assetName(a) }), intro: ast.dlg.reactivateIntro, confirm: ast.dlg.reactivateConfirm, initial: { reason: '', newTag: '' },
    codedErrors: returnCalibrationErrors(a), // Run 15 R6 (FDA-28): a reactivation is a return to service
    fields: [
      { key: 'reason', label: ast.dlg.reactivateReason, kind: 'textarea', required: true },
      { key: 'newTag', label: ast.dlg.newTag, kind: 'text', maxlength: 100, hint: ast.dlg.newTagHint },
    ],
    validate: (v): Errors => (String(v['reason']).trim() ? none : { reason: ast.dlg.reactivateReasonRequired }),
    request: (v) => ({ path: `/assets/${a.id}/reactivate`, body: { reason: String(v['reason']).trim(), newTag: orNull(String(v['newTag'])), rowVersion: a.rowVersion } }),
  };
}

/** AST-15 S6: disposed is terminal; date, method and value are recorded. */
export function disposeDialog(a: AssetDetail, l: AssetLookups, now = Date.now()): ActionDialogData {
  const today = todayIn(a.siteTimeZone, now);
  return {
    title: fmt(ast.dlg.disposeTitle, { asset: assetName(a) }), intro: ast.dlg.disposeIntro, confirm: ast.dlg.disposeConfirm, danger: true,
    initial: { disposalDate: today, disposalMethod: '', disposalValue: '', reasonValueId: '', reasonText: '' },
    fields: [
      { key: 'disposalDate', label: ast.dlg.disposalDate, kind: 'date', required: true },
      { key: 'disposalMethod', label: ast.dlg.disposalMethod, kind: 'text', maxlength: 100 },
      { key: 'disposalValue', label: ast.dlg.disposalValue, kind: 'text', maxlength: 20 },
      { key: 'reasonValueId', label: ast.dlg.reason, kind: 'select', choose: ast.dlg.chooseReason, options: opts(l.retirementReasons), required: true },
      { key: 'reasonText', label: ast.dlg.reasonText, kind: 'textarea', hint: ast.dlg.reasonTextHint },
    ],
    validate: (v) => {
      const e: Record<string, string> = {};
      if (!v['disposalDate']) e['disposalDate'] = ast.dlg.disposalDateRequired;
      if (Number.isNaN(amountOrBlank(String(v['disposalValue'])))) e['disposalValue'] = ast.common.money;
      if (!v['reasonValueId']) e['reasonValueId'] = ast.dlg.disposeReasonRequired;
      return e;
    },
    request: (v) => ({
      path: `/assets/${a.id}/dispose`,
      body: {
        disposalDate: v['disposalDate'], disposalMethod: orNull(String(v['disposalMethod'])), disposalValue: amountOrBlank(String(v['disposalValue'])),
        reasonValueId: v['reasonValueId'] || null, reasonText: orNull(String(v['reasonText'])), rowVersion: a.rowVersion,
      },
    }),
  };
}

/** A pack flag from the packs switched on for the asset's site. */
export function flagDialog(a: AssetDetail): ActionDialogData {
  const set = new Set(a.packFlags.map((f) => f.code));
  const options = a.availablePackFlags.filter((f) => !set.has(f.code)).map((f) => ({ value: f.code, label: `${f.name} - ${f.meaning}` }));
  return {
    title: fmt(ast.dlg.flagTitle, { asset: assetName(a) }), intro: ast.dlg.flagIntro, confirm: ast.dlg.flagConfirm, initial: { code: '', note: '' },
    fields: [
      { key: 'code', label: ast.dlg.flag, kind: 'select', choose: ast.dlg.chooseFlag, options, required: true },
      { key: 'note', label: ast.dlg.note, kind: 'textarea', maxlength: 500, hint: food.flags.noteHint },
    ],
    validate: (v): Errors => (v['code'] ? none : { code: ast.dlg.flagRequired }),
    request: (v) => ({ path: `/assets/${a.id}/flags`, body: { code: v['code'], note: orNull(String(v['note'])) } }),
    codedErrors: FLAG_CODED_ERRORS, // Run 15 R5 (FDA-05): a reason-required flag asks for the note at the note field
  };
}

/**
 * Run 15 R5 (FDA-05; spec 4.2): clear a pack flag with an optional note ({note}); a reason-required flag needs 3 to 500 characters (the server
 * says so with 422 flag_reason_required, shown at the note). A non-blank note under 3 characters is refused here too.
 */
export function clearFlagDialog(a: AssetDetail, f: { code: string; name: string }): ActionDialogData {
  return {
    title: fmt(food.flags.clearTitle, { flag: f.name, asset: assetName(a) }), intro: food.flags.clearIntro, confirm: food.flags.clearConfirm, danger: true,
    initial: { note: '' }, records: [f.name],
    fields: [{ key: 'note', label: food.flags.note, kind: 'textarea', maxlength: 500, hint: food.flags.noteHint }],
    validate: (v): Errors => {
      const note = String(v['note'] ?? '').trim();
      return note && note.length < 3 ? { note: food.flags.noteShort } : none;
    },
    request: (v) => ({ path: `/assets/${a.id}/flags/${encodeURIComponent(f.code)}/clear`, body: { note: orNull(String(v['note'] ?? '')) } }),
    codedErrors: FLAG_CODED_ERRORS,
  };
}

/** AST-23: the customer's own downtime cost rate for this asset (overrides the class rate). */
export function rateDialog(a: AssetDetail): ActionDialogData {
  return {
    title: fmt(ast.dlg.rateTitle, { asset: assetName(a) }), intro: ast.dlg.rateIntro, confirm: ast.dlg.rateConfirm,
    initial: { ratePerHour: a.downtimeRate.assetRate === null ? '' : String(a.downtimeRate.assetRate), note: '' },
    fields: [
      { key: 'ratePerHour', label: ast.dlg.rate, kind: 'text', required: true, maxlength: 20 },
      { key: 'note', label: ast.dlg.note, kind: 'textarea', maxlength: 500 },
    ],
    validate: (v): Errors => {
      const amount = amountOrBlank(String(v['ratePerHour']));
      if (amount === null) return { ratePerHour: ast.dlg.rateRequired };
      return Number.isNaN(amount) ? { ratePerHour: ast.common.money } : none;
    },
    request: (v) => ({ path: `/assets/${a.id}/downtime-rate`, body: { ratePerHour: amountOrBlank(String(v['ratePerHour'])), note: orNull(String(v['note'])) } }),
  };
}
