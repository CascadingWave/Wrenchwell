import { ChangeDetectionStrategy, Component, effect, inject, input, output, signal, untracked } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { WoDialog } from '../work-orders/dialog';
import { PLN_FORCE_READY_FORM } from './form-keys';
import { READINESS_KEYS, ReadinessComponent, ReadinessView } from './pln-models-r6b';
import { fieldErrorsOf } from './pln-models';
import { pl6 } from './pln-strings';
import { pl7 } from './pln-strings-r6b';

const ICON: Record<string, string> = { ok: 'check', not_ok: 'x', unknown: 'circle', not_applicable: 'dash', ready: 'check', not_ready: 'alert' };
const TONE: Record<string, string> = { ok: 'success', not_ok: 'warning', unknown: 'neutral', not_applicable: 'neutral', ready: 'success', not_ready: 'warning' };

/**
 * scr-pln-readiness (PLN-06; spec 7.8; K121): the readiness panel of one work order, on the work order detail and in a backlog row. Overall
 * Ready / Not ready / Not checked with an icon and a word, then each component (asset, qualification, permit and safety items, checklist,
 * access or shutdown window, parts) with its state chip and the server's reason ("permit expires 2026-11-09", "Parts not checked"). A
 * qualification gap is a warning only. Force ready (scheduling.edit; form pln-force-ready) asks for a reason and posts it; the server keeps a
 * permit that is not valid not ready. A forced order says so with the reason.
 */
@Component({
  selector: 'ww-pln-readiness',
  imports: [StateBanner, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block}
    .rd-list{display:grid;grid-template-columns:minmax(8rem,max-content) 1fr;gap:var(--ww-s2) var(--ww-s3);margin:0}
    .rd-list dt{font-weight:600}
    .rd-list dd{margin:0;overflow-wrap:anywhere}
    .rd-why{margin-left:var(--ww-s2)}
    @media (max-width:480px){.rd-list{grid-template-columns:1fr}}
  `],
  template: `
    <section class="ww-card" [attr.aria-labelledby]="headId">
      <h2 [id]="headId">{{ s.title }}</h2>
      @if (error(); as e) {
        @if (e.kind === 'denied') {
          <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
            <div><h3>{{ s.deniedTitle }}</h3><p>{{ s.deniedBody }}</p></div></div>
        } @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
      } @else if (view(); as r) {
        <p>{{ s.overall }} <span [class]="'ww-status ww-status--' + tone(r.overall)"><svg class="ww-ico" aria-hidden="true" focusable="false"><use [attr.href]="'#i-' + icon(r.overall)"></use></svg>{{ overallWord(r.overall) }}</span></p>
        @if (r.forced) { <p><span class="ww-chip ww-chip--info">{{ s.forced }}</span> {{ forcedText(r) }}</p> }
        <dl class="rd-list">
          @for (c of components(r); track c.key) {
            <dt>{{ name(c.key) }}</dt>
            <dd><span [class]="'ww-status ww-status--' + tone(c.state)"><svg class="ww-ico" aria-hidden="true" focusable="false"><use [attr.href]="'#i-' + icon(c.state)"></use></svg>{{ stateWord(c.state) }}</span>
              @if (c.reason) { <span class="rd-why">{{ c.reason }}</span> }</dd>
          }
        </dl>
        @if (hasQualification(r)) { <p class="ww-hint">{{ s.qualificationNote }}</p> }
        @if (r.overall !== 'ready' && !r.forced) {
          <div class="ww-actions">
            <button type="button" class="ww-btn" [disabled]="!canEdit" [attr.aria-describedby]="canEdit ? null : whyId" (click)="openForce()">{{ s.force }}</button>
            @if (!canEdit) { <span class="ww-hint" [id]="whyId">{{ s.forceWhy }}</span> }
          </div>
        }
      } @else {
        <div role="status" aria-live="polite" class="ww-loading">{{ s.loading }}</div>
      }
    </section>
    @if (forcing()) {
      <ww-wo-dialog [heading]="s.forceTitle" [intro]="s.forceIntro" (dismissed)="closeForce()">
        @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h3>{{ s.failed }}</h3><p>{{ f }}</p></div></div> }
        <form class="ww-form" [attr.data-ww-form]="key" (submit)="$event.preventDefault(); force()" novalidate>
          <div class="ww-field" [class.is-invalid]="!!reasonError()"><label [attr.for]="reasonId">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-textarea" [id]="reasonId" rows="3" maxlength="500" [value]="reason()" (input)="setReason($any($event.target).value)"
              [attr.aria-invalid]="reasonError() ? 'true' : null" [attr.aria-describedby]="reasonId + '-h ' + reasonId + '-e'"></textarea>
            <span class="ww-hint" [id]="reasonId + '-h'">{{ s.reasonHint }}</span>
            @if (reasonError(); as re) { <span class="ww-error" [id]="reasonId + '-e'">{{ re }}</span> }</div>
          <div class="ww-formfoot">
            <button class="ww-btn" type="button" (click)="closeForce()">{{ c.cancel }}</button>
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.force }}</button>
          </div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class PlnReadiness {
  private static seq = 0;
  readonly s = pl7.readiness;
  readonly c = pl6.common;
  readonly key = PLN_FORCE_READY_FORM;
  readonly workOrderId = input.required<string>();
  readonly number = input('');
  /** After a force ready (the caller may reload its own list). */
  readonly changed = output<void>();
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  readonly canEdit = this.session.can('scheduling.edit');
  private readonly n = ++PlnReadiness.seq;
  readonly headId = `rd-h-${this.n}`;
  readonly whyId = `rd-why-${this.n}`;
  readonly reasonId = `rd-reason-${this.n}`;

  readonly view = signal<ReadinessView | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly forcing = signal(false);
  readonly reason = signal('');
  readonly reasonError = signal<string | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  private loaded = '';

  constructor() {
    effect(() => {
      const id = this.workOrderId();
      untracked(() => {
        if (id && id !== this.loaded) void this.load();
      });
    });
  }

  async load(): Promise<void> {
    const id = this.workOrderId();
    this.loaded = id;
    this.error.set(null);
    try {
      const r = await this.api.get<ReadinessView>(`/scheduling/work-orders/${id}/readiness`);
      if (id === this.workOrderId()) this.view.set({ ...r, components: r.components ?? [] });
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (id === this.workOrderId()) this.error.set(x);
    }
  }

  /** The components in the spec order; any further component the server adds follows. */
  components(r: ReadinessView): ReadinessComponent[] {
    const rank = (k: string) => (READINESS_KEYS.includes(k) ? READINESS_KEYS.indexOf(k) : READINESS_KEYS.length);
    return [...r.components].sort((a, b) => rank(a.key) - rank(b.key));
  }

  hasQualification = (r: ReadinessView) => r.components.some((c) => c.key === 'qualification' && c.state === 'not_ok');
  name = (k: string) => this.s.components[k] ?? k;
  stateWord = (st: string) => this.s.states[st] ?? st;
  overallWord = (st: string) => this.s.overallWords[st] ?? st;
  icon = (st: string) => ICON[st] ?? 'info';
  tone = (st: string) => TONE[st] ?? 'neutral';
  forcedText = (r: ReadinessView) => (r.forcedByName ? fmt(this.s.forcedBy, { name: r.forcedByName, reason: r.forcedReason ?? '' }) : fmt(this.s.forcedNoName, { reason: r.forcedReason ?? '' }));

  openForce(): void {
    if (!this.canEdit) return;
    this.reason.set('');
    this.reasonError.set(null);
    this.failure.set(null);
    this.forcing.set(true);
  }

  closeForce(): void {
    this.dirty.clear(this.key);
    this.forcing.set(false);
  }

  setReason(v: string): void {
    this.reason.set(v);
    if (this.reasonError()) this.reasonError.set(null);
  }

  async force(): Promise<void> {
    if (this.busy() || !this.canEdit) return;
    const reason = this.reason().trim();
    if (!reason) {
      this.reasonError.set(this.s.reasonRequired);
      setTimeout(() => document.getElementById(this.reasonId)?.focus());
      return;
    }
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.api.post<unknown>(`/scheduling/work-orders/${this.workOrderId()}/readiness/force`, { reason });
      this.closeForce();
      this.toast.show(this.number() ? fmt(this.s.forced_done, { number: this.number() }) : this.s.forcedDoneNoNumber);
      await this.load();
      this.changed.emit();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = fieldErrorsOf(x);
      if (fe['reason']) {
        this.reasonError.set(fe['reason']);
        setTimeout(() => document.getElementById(this.reasonId)?.focus());
      } else this.failure.set(x.problem?.detail || this.s.failed);
    } finally {
      this.busy.set(false);
    }
  }
}
