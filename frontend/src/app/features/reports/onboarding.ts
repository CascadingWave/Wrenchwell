import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { HeaderMap, headerCells, mapHeaders } from './header-map';
import { ONBOARDING_FORMS, OpAttempt, detailOf, fieldErrors } from './reports-models';
import { ImportTemplateRow, OnboardingStep, OnboardingView, itemsOf, templateColumns } from './reports-r4';
import { rpt } from './reports-strings';
import { rpt4 } from './reports-strings-r4';
import { rptR7 } from './reports-strings-r7';
import { Session } from '../../core/session';

/** Run 7 R3 (ONB-R7-3): the label page of a committed kind, and the permission its route needs. */
const LABEL_PAGES: Record<string, { path: string; permission: string }> = {
  locations: { path: '/locations/labels', permission: 'labels.create' },
  assets: { path: '/assets/labels', permission: 'labels.view' },
  parts: { path: '/parts/labels', permission: 'inventory.view' },
};

const NOT_IMPORTED = new Set(['people', 'review']);
const CLOSED = new Set(['committed', 'skipped', 'done']);

/**
 * scr-wiz-onboarding "Set up your starting data" (/reports/imports-exports/onboarding; PLT-54-AC1..AC6, A10, C-11): a seven-step checklist
 * over the EXISTING import wizard, one progress row per organization (GET /onboarding). Every step state, the rows imported and what a step
 * needs first are the server's. A ready import step opens /imports/new?kind=<kind> (no new import engine); People are never imported
 * (invitations on the Users screen); the current step can be skipped with a reason (POST /onboarding/steps/{id}/skip with the row version);
 * the review step finishes the setup (POST /onboarding/complete). The column check is browser-side only (header-map.ts): nothing is uploaded.
 * Forms: ONBOARDING_FORMS (prefix "onb-"); Cancel clears.
 */
@Component({
  selector: 'ww-rpt-onboarding',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`td{overflow-wrap:anywhere}.rpt-form{max-width:640px;min-width:0}.rpt-form .ww-input,.rpt-form .ww-select,.rpt-form .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}
    .rpt-steps{margin:0 0 var(--ww-s3);display:flex;flex-wrap:wrap;gap:var(--ww-s2)}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li><a routerLink="/reports/imports-exports">{{ rpt.impexp.title }}</a>&ngsp;</li>
      <li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (failure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
    @if (error(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (view(); as v) {
      @if (!v.sequence) {
        <section class="ww-card" aria-labelledby="onb-start-h"><h2 id="onb-start-h">{{ s.before }}</h2><p>{{ s.startIntro }}</p>
          <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="start()">{{ s.start }}</button></div></section>
      } @else {
        @let seq = v.sequence;
        @if (seq.completedAt || seq.state === 'done' || seq.state === 'completed') { <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><div><p>{{ s.complete }}</p></div></div> }
        <p class="ww-asof" role="status"><strong>{{ stepOf(v) }}</strong></p>
        <div class="rpt-steps" role="list" [attr.aria-label]="s.steps">
          @for (st of v.steps; track st.id) {
            <span role="listitem" class="ww-status ww-status--neutral" [attr.aria-current]="st.position === seq.currentStep ? 'step' : null">{{ st.position }} {{ label(st.kind) }}: {{ indicator(st, seq.currentStep) }}</span>
          }
        </div>
        <div class="ww-tablewrap"><table class="ww-table"><caption>{{ s.checklist }}</caption>
          <thead><tr><th scope="col">{{ s.step }}</th><th scope="col">{{ s.kind }}</th><th scope="col">{{ s.status }}</th><th scope="col">{{ s.rows }}</th>
            <th scope="col">{{ s.needs }}</th><th scope="col">{{ s.action }}</th></tr></thead>
          <tbody>
            @for (st of v.steps; track st.id) {
              <tr>
                <td>{{ st.position }}&ngsp;</td>
                <td>{{ label(st.kind) }}&ngsp;</td>
                <td><span [class]="'ww-status ww-status--' + (closed(st) ? 'success' : 'neutral')">{{ status(st) }}</span>&ngsp;</td>
                <td>{{ rowsText(st) }}&ngsp;</td>
                <td>{{ needsText(st) }}&ngsp;</td>
                <td>
                  @if (st.kind === 'people') { <span class="ww-hint">{{ canImportPeople ? r7.peopleNote : s.people }}</span> <a [routerLink]="st.link || '/admin/users'">{{ s.peopleLink }}</a>
                    <!-- Run 7 R3 (ONB-R7-1): the users import (pending invitations only) -->
                    @if (canImportPeople) { <a routerLink="/imports/new" [queryParams]="{ kind: 'users' }">{{ r7.importPeople }}</a> } }
                  @else if (st.kind === 'review') {
                    @if (canFinish(v)) { <button type="button" class="ww-btn ww-btn-sm ww-btn--primary" [disabled]="busy()" (click)="finish()">{{ s.finish }}</button> }
                    @else if (!seq.completedAt) { <span><button type="button" class="ww-btn ww-btn-sm" disabled aria-describedby="onb-fin-why">{{ s.finish }}</button>
                      <span class="ww-hint" id="onb-fin-why">{{ finishWhy(v) }}</span></span> }
                  }
                  @else if (st.state === 'ready') { <a [routerLink]="['/imports/new']" [queryParams]="{ kind: st.kind }">{{ s.openImport }}</a> }
                  @if (labelPage(st); as lp) { <a [routerLink]="lp" [attr.aria-label]="printLabelsFor(st)">{{ r7.printLabels }}</a> }
                  @if (st.position === seq.currentStep && !closed(st) && st.kind !== 'review') {
                    <button type="button" class="ww-btn ww-btn-sm" (click)="askSkip(st)">{{ s.skip }}</button>
                  }
                </td>
              </tr>
            }
          </tbody></table></div>
        <p class="ww-hint">{{ s.later }}</p>
        @if (templates().length) {
          <section class="ww-card" aria-labelledby="onb-hdr-h">
            <h2 id="onb-hdr-h">{{ s.headers }}</h2>
            <p class="ww-hint">{{ s.headersIntro }}</p>
            <form class="ww-form rpt-form" [attr.data-ww-form]="forms.headers" novalidate (submit)="$event.preventDefault()">
              <div class="ww-field"><label for="onb-hk">{{ s.headersKind }}</label>
                <select class="ww-select" id="onb-hk" name="kind" (change)="hkind.set($any($event.target).value)">
                  @for (t of templates(); track t.kind) { <option [value]="t.kind" [selected]="hkind() === t.kind">{{ t.label ?? label(t.kind) }}</option> }
                </select></div>
              <div class="ww-field"><label for="onb-hf">{{ s.headersFile }}</label>
                <input class="ww-input" id="onb-hf" type="file" name="file" accept=".csv,text/csv" (change)="readFile($event)"></div>
              <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="clearHeaders()">{{ c.cancel }}</button></div>
            </form>
            @if (noHeader()) { <p class="ww-error" role="alert">{{ s.noHeader }}</p> }
            @if (mapped(); as m) {
              <p role="status">{{ m.missing.length ? missingText(m) : s.allFound }}</p>
              @if (m.unknown.length) { <p class="ww-hint">{{ unknownText(m) }}</p> }
              <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.headersCaption }}</caption>
                <thead><tr><th scope="col">{{ s.column }}</th><th scope="col">{{ s.required }}</th><th scope="col">{{ s.fromFile }}</th></tr></thead>
                <tbody>@for (x of m.columns; track x.column) {
                  <tr><td>{{ x.column }}</td><td>{{ x.required ? rpt.yes : s.optional }}</td><td>{{ x.header ?? (x.required ? s.missing : c.none) }}</td></tr>
                }</tbody></table></div>
            }
          </section>
        }
      }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
    @if (skipping(); as st) {
      <section class="ww-card" role="dialog" aria-modal="false" aria-labelledby="onb-skip-h">
        <h2 id="onb-skip-h">{{ skipTitle(st) }}</h2>
        <p>{{ s.skipBody }}</p>
        <form class="ww-form rpt-form" [attr.data-ww-form]="forms.skip" novalidate (submit)="$event.preventDefault(); skip(st)">
          @if (skipFailure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
          <div class="ww-field" [class.is-invalid]="!!reasonErr()"><label for="onb-reason">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-textarea" id="onb-reason" name="reason" rows="2" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value); reasonErr.set(null)"
              [attr.aria-invalid]="reasonErr() ? 'true' : null" [attr.aria-describedby]="reasonErr() ? 'onb-reason-e' : null"></textarea>
            @if (reasonErr(); as re) { <span class="ww-error" id="onb-reason-e">{{ re }}</span> }</div>
          <div class="ww-formfoot">
            <button type="button" class="ww-btn" (click)="cancelSkip()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.skipSubmit }}</button>
          </div>
        </form>
      </section>
    }
  `,
})
export class OnboardingPage implements OnInit {
  readonly rpt = rpt;
  readonly c = rpt.common;
  readonly s = rpt4.onboarding;
  readonly forms = ONBOARDING_FORMS;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);
  private readonly attempt = new OpAttempt();

  readonly view = signal<OnboardingView | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly skipping = signal<OnboardingStep | null>(null);
  readonly reason = signal('');
  readonly reasonErr = signal<string | null>(null);
  readonly skipFailure = signal<string | null>(null);
  readonly templates = signal<ImportTemplateRow[]>([]);
  readonly hkind = signal('');
  readonly headers = signal<string[] | null>(null);
  readonly noHeader = signal(false);
  readonly mapped = computed<HeaderMap | null>(() => {
    const h = this.headers();
    const t = this.templates().find((x) => x.kind === this.hkind());
    if (!h || !h.length || !t) return null;
    const cols = templateColumns(t);
    return mapHeaders(h, cols.required, cols.optional);
  });

  label = (kind: string) => this.s.labels[kind] ?? kind;
  // ---------- Run 7 R3: Import people (ONB-R7-1) and Print labels after a committed step (ONB-R7-3) ----------
  readonly r7 = rptR7.onboarding;
  private readonly session = inject(Session);
  readonly canImportPeople = this.session.can('users.create') && this.session.can('imports.create');
  labelPage = (st: OnboardingStep): string | null => {
    const lp = LABEL_PAGES[st.kind];
    return lp && st.state === 'committed' && this.session.can(lp.permission) ? lp.path : null;
  };
  printLabelsFor = (st: OnboardingStep) => fmt(rptR7.onboarding.printLabelsFor, { label: this.label(st.kind) });
  closed = (st: OnboardingStep) => CLOSED.has(st.state);
  status = (st: OnboardingStep) => (st.kind === 'people' && !this.closed(st) ? this.s.notImported : (this.s.states[st.state] ?? st.state));
  rowsText = (st: OnboardingStep) => {
    if (typeof st.rowsOk === 'number' && st.state === 'committed') return fmt(this.s.imported, { n: st.rowsOk }) + (st.rowsError ? `, ${fmt(this.s.errors, { n: st.rowsError })}` : '');
    if (st.state === 'skipped' && st.skippedReason) return st.skippedReason;
    return this.c.none;
  };
  needsText = (st: OnboardingStep) => (st.blockedBy?.length ? st.blockedBy.map((k) => this.label(k)).join(', ') : this.c.none);
  indicator = (st: OnboardingStep, current: number) =>
    this.closed(st) ? (st.state === 'skipped' ? this.s.indicator['skipped'] : this.s.indicator['done']) : st.position === current ? this.s.indicator['current'] : this.s.indicator['upcoming'];
  stepOf = (v: OnboardingView) => {
    const n = v.sequence?.currentStep ?? 1;
    return fmt(this.s.stepOf, { n, total: v.steps.length || 7, label: this.label(v.steps.find((x) => x.position === n)?.kind ?? '') });
  };
  canFinish = (v: OnboardingView) => !v.sequence?.completedAt && v.steps.find((x) => x.kind === 'review')?.state === 'ready';
  finishWhy = (v: OnboardingView) => {
    const review = v.steps.find((x) => x.kind === 'review');
    const open = review?.blockedBy?.length ? review.blockedBy : v.steps.filter((x) => x.kind !== 'review' && !this.closed(x)).map((x) => x.kind);
    return fmt(this.s.finishWhy, { steps: open.map((k) => this.label(k)).join(', ') });
  };
  skipTitle = (st: OnboardingStep) => fmt(this.s.skipTitle, { label: this.label(st.kind) });
  missingText = (m: HeaderMap) => fmt(this.s.missingCols, { cols: m.missing.join(', ') });
  unknownText = (m: HeaderMap) => fmt(this.s.unknownCols, { cols: m.unknown.join(', ') });

  ngOnInit(): void {
    void this.load();
    this.api.get<unknown>('/imports/templates').then((l) => {
      const t = itemsOf<ImportTemplateRow>(l).filter((x) => !NOT_IMPORTED.has(x.kind));
      t.sort((a, b) => (a.importOrder ?? a.order ?? 0) - (b.importOrder ?? b.order ?? 0));
      this.templates.set(t);
      if (t.length && !this.hkind()) this.hkind.set(t[0].kind);
    }, () => this.templates.set([]));
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.view.set(await this.api.get<OnboardingView>('/onboarding'));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }

  /** The server's answer is the new view when it carries the steps; otherwise the view is read again. */
  private async applied(r: unknown): Promise<void> {
    const v = r as OnboardingView | null;
    if (v && Array.isArray(v.steps) && v.steps.length) this.view.set(v);
    else await this.load();
  }

  private rowVersion(): number | null {
    const v = this.view();
    return v?.rowVersion ?? v?.sequence?.rowVersion ?? null;
  }

  async start(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    const body = { kinds: null };
    try {
      const r = await this.op.post<OnboardingView>('/onboarding', body, this.attempt.op({ start: true }));
      this.attempt.done();
      this.toast.show(this.s.started);
      await this.applied(r);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      this.failure.set(detailOf(x, this.c.failed));
      if (x.status === 409) await this.load();
    } finally {
      this.busy.set(false);
    }
  }

  askSkip(st: OnboardingStep): void {
    this.reason.set('');
    this.reasonErr.set(null);
    this.skipFailure.set(null);
    this.skipping.set(st);
    setTimeout(() => document.getElementById('onb-reason')?.focus());
  }

  cancelSkip(): void {
    this.dirty.clear(this.forms.skip);
    this.skipping.set(null);
  }

  async skip(st: OnboardingStep): Promise<void> {
    if (this.busy()) return;
    const reason = this.reason().trim();
    if (!reason) {
      this.reasonErr.set(this.s.reasonRequired);
      return;
    }
    const body = { reason, rowVersion: this.rowVersion() };
    this.busy.set(true);
    this.skipFailure.set(null);
    try {
      const r = await this.op.post<OnboardingView>(`/onboarding/steps/${encodeURIComponent(st.id)}/skip`, body, this.attempt.op({ step: st.id, ...body }));
      this.attempt.done();
      this.dirty.clear(this.forms.skip);
      this.skipping.set(null);
      this.toast.show(fmt(this.s.skipped, { label: this.label(st.kind) }));
      await this.applied(r);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x);
      if (fe['reason']) this.reasonErr.set(fe['reason']);
      else this.skipFailure.set(detailOf(x, x.status === 409 || x.status === 412 ? this.c.conflict : this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  async finish(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      const r = await this.op.post<OnboardingView>('/onboarding/complete', {}, this.attempt.op({ complete: this.rowVersion() }));
      this.attempt.done();
      this.toast.show(this.s.finished);
      await this.applied(r);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      this.failure.set(detailOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  async readFile(ev: Event): Promise<void> {
    const file = (ev.target as HTMLInputElement).files?.[0];
    this.noHeader.set(false);
    if (!file) {
      this.headers.set(null);
      return;
    }
    const head = await file.slice(0, 64 * 1024).text();
    const cells = headerCells(head);
    this.headers.set(cells);
    this.noHeader.set(!cells.some((c) => c !== ''));
  }

  clearHeaders(): void {
    this.dirty.clear(this.forms.headers);
    this.headers.set(null);
    this.noHeader.set(false);
    const input = document.getElementById('onb-hf') as HTMLInputElement | null;
    if (input) input.value = '';
  }
}
