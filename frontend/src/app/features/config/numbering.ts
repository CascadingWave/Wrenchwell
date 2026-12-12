import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { cfg } from '../../core/strings/config';
import { StateBanner } from '../../shell/ui';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { Saved } from '../../shell/feedback';
import { DirtyTracker } from '../../shell/dirty';
import { FormErrors, NumberingView, routeError, text, wholeOrBlank } from './common';

export interface NumberingDraft {
  prefix: string;
  digits: string;
  restartRule: NumberingView['restartRule'];
  nextNumber: string;
}

/** Digits are a whole number; a new next number may only increase (a number is never reused). */
export function validateNumbering(d: NumberingDraft, current: NumberingView): Record<string, string> {
  const e: Record<string, string> = {};
  const digits = wholeOrBlank(d.digits);
  if (digits === null || Number.isNaN(digits)) e['digits'] = cfg.numbering.digitsInvalid;
  const next = wholeOrBlank(d.nextNumber);
  if (Number.isNaN(next)) e['nextNumber'] = cfg.common.wholeNumber;
  else if (next !== null && next < current.nextNumber) e['nextNumber'] = fmt(cfg.numbering.nextLower, { next: current.nextNumber });
  return e;
}

/** ref-plt-numbering (REF-PLT-006). */
@Component({
  selector: 'ww-numbering',
  imports: [FormsModule, RouterLink, StateBanner, SortHeader, ListFoot, EmptyState],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/settings">{{ c.nav.admin }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ s.title }}</h1><p class="ww-sub">{{ s.intro }} @if (!canEdit) { <span class="ww-chip ww-chip--neutral">{{ readOnly }}</span> }</p></div></div>
    <p class="ww-hint">{{ s.hint }}</p>
    @if (form.summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ form.summary() }}</h2><p>{{ c.common.fixBelow }}</p></div></div> }
    <ww-state [error]="actionError()" [what]="s.what" (retry)="load()" />
    @if (loadError()) {
      <ww-state [error]="loadError()" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" (retry)="load()" />
    } @else if (rows(); as list) {
      @if (list.length === 0) {
        <ww-empty-state [title]="s.empty" />
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th wwSort="name" [state]="sort" [label]="s.name"></th><th wwSort="appliesTo" [state]="sort" [label]="s.appliesTo"></th><th wwSort="scope" [state]="sort" [label]="s.scope"></th><th wwSort="prefix" [state]="sort" [label]="s.prefix"></th><th wwSort="next" [state]="sort" [label]="s.next"></th>
            <th wwSort="digits" [state]="sort" [label]="s.digits"></th><th wwSort="restart" [state]="sort" [label]="s.restart"></th><th scope="col">{{ s.preview }}</th>@if (canEdit) { <th scope="col">{{ s.actions }}</th> }</tr></thead>
          <tbody>@for (n of sorted(); track n.id) {
            <tr><td>{{ n.name }}</td><td>{{ n.appliesTo }}</td><td>{{ n.siteName ?? c.common.organization }}</td><td class="ww-mono">{{ n.prefix }}</td><td class="ww-num">{{ n.nextNumber }}</td>
              <td class="ww-num">{{ n.digits }}</td><td>{{ restart(n.restartRule) }}</td><td class="ww-mono">{{ n.nextPreview }}</td>
              @if (canEdit) { <td><button type="button" class="ww-btn ww-btn-sm" (click)="edit(n)">{{ c.common.edit }}</button></td> }</tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="list.length" [total]="list.length" [noun]="u.nouns['sequences']" [showZone]="false" />
      }
      @if (editing(); as n) {
        <form data-ww-form="numbering-save" class="ww-form ww-form--wide" (ngSubmit)="save(n)" novalidate>
          <h2>{{ editTitle(n) }}</h2>
          <div class="ww-grid2">
            <div class="ww-field" [class.is-invalid]="e()['prefix']"><label for="np">{{ s.prefix }} <span class="ww-req">{{ opt }}</span></label>
              <input class="ww-input" id="np" name="np" type="text" maxlength="20" [(ngModel)]="draft.prefix" aria-describedby="np-e" />
              @if (e()['prefix']) { <span class="ww-error" id="np-e">{{ e()['prefix'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e()['digits']"><label for="nd">{{ s.digits }} <span class="ww-req">{{ req }}</span></label>
              <input class="ww-input" id="nd" name="nd" type="text" inputmode="numeric" [(ngModel)]="draft.digits" aria-describedby="nd-e" />
              @if (e()['digits']) { <span class="ww-error" id="nd-e">{{ e()['digits'] }}</span> }</div>
            <div class="ww-field"><label for="nr">{{ s.restart }}</label>
              <select class="ww-select" id="nr" name="nr" [(ngModel)]="draft.restartRule"><option value="never">{{ s.restartNever }}</option><option value="yearly">{{ s.restartYearly }}</option></select></div>
            <div class="ww-field" [class.is-invalid]="e()['nextNumber']"><label for="nn">{{ s.next }} <span class="ww-req">{{ opt }}</span></label>
              <input class="ww-input" id="nn" name="nn" type="text" inputmode="numeric" [(ngModel)]="draft.nextNumber" aria-describedby="nn-h nn-e" />
              <span class="ww-hint" id="nn-h">{{ nextHint(n) }}</span>
              @if (e()['nextNumber']) { <span class="ww-error" id="nn-e">{{ e()['nextNumber'] }}</span> }</div>
          </div>
          <div class="ww-field"><label for="nnote">{{ c.common.note }} <span class="ww-req">{{ opt }}</span></label>
            <textarea class="ww-textarea" id="nnote" name="nnote" maxlength="1000" [(ngModel)]="note" aria-describedby="nnote-h"></textarea><span class="ww-hint" id="nnote-h">{{ c.common.noteHint }}</span></div>
          <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ c.common.save }}</button><button class="ww-btn" type="button" (click)="cancel()">{{ c.common.cancel }}</button></div>
        </form>
      }
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ loading }}</div>
    }
  `,
})
export class NumberingPage implements OnInit {
  readonly c = cfg;
  readonly s = cfg.numbering;
  readonly req = en.common.required;
  readonly opt = en.common.optional;
  readonly readOnly = en.common.readOnly;
  readonly loading = fmt(cfg.common.loadingWhat, { what: cfg.numbering.what });
  readonly session = inject(Session);
  private readonly api = inject(Api);
  readonly canEdit = this.session.can('configuration.edit');
  readonly rows = signal<NumberingView[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  readonly busy = signal(false);
  readonly u = cfg.ux;
  readonly sort = new SortState('name');
  readonly sorted = computed(() => this.sort.apply(this.rows() ?? [], {
    name: (n) => n.name, appliesTo: (n) => n.appliesTo, scope: (n) => n.siteName ?? cfg.common.organization, prefix: (n) => n.prefix,
    next: (n) => n.nextNumber, digits: (n) => n.digits, restart: (n) => this.restart(n.restartRule),
  }));
  readonly editing = signal<NumberingView | null>(null);
  readonly form = new FormErrors();
  readonly e = this.form.err;
  draft: NumberingDraft = { prefix: '', digits: '', restartRule: 'never', nextNumber: '' };
  note = '';
  restart = (r: string) => (r === 'yearly' ? cfg.numbering.restartYearly : cfg.numbering.restartNever);
  editTitle = (n: NumberingView) => fmt(cfg.numbering.editTitle, { name: n.name });
  nextHint = (n: NumberingView) => fmt(cfg.numbering.nextHint, { next: n.nextNumber });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.rows.set(await this.api.get<NumberingView[]>('/config/numbering'));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  edit(n: NumberingView): void {
    this.editing.set(n);
    this.draft = { prefix: n.prefix, digits: text(n.digits), restartRule: n.restartRule, nextNumber: '' };
    this.form.clear();
    setTimeout(() => document.getElementById('np')?.focus());
  }

  /** Cancel closes the form and discards what was typed, so nothing is left unsaved. */
  cancel(): void {
    this.editing.set(null);
    this.form.clear();
    this.dirty.saved(); // review M2: only the form just used
  }

  async save(n: NumberingView): Promise<void> {
    if (this.form.set(validateNumbering(this.draft, n))) return;
    const next = wholeOrBlank(this.draft.nextNumber);
    this.busy.set(true);
    this.actionError.set(null);
    try {
      await this.api.put(`/config/numbering/${n.id}`, {
        prefix: this.draft.prefix.trim(), digits: Number(this.draft.digits.trim()), restartRule: this.draft.restartRule,
        nextNumber: next !== null && next !== n.nextNumber ? next : null, rowVersion: n.rowVersion, note: this.note.trim() || null,
      });
      this.note = '';
      this.editing.set(null);
      this.saved.saved(fmt(cfg.ux.sequenceSaved, { name: n.name }));
      this.rows.set(await this.api.get<NumberingView[]>('/config/numbering'));
    } catch (x) {
      routeError(x, this.form, this.actionError);
    } finally {
      this.busy.set(false);
    }
  }
}
