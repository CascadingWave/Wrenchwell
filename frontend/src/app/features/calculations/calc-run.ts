import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { calc } from '../../core/strings/calculations';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { whenIn } from '../records/common';
import { WoDialog } from '../work-orders/dialog';
import { uuidv7 } from '../work-orders/client-id';
import { CalcFields, checkFields } from './calc-fields';
import { CALC_CORRECT_FORM } from './form-keys';
import { CalcDescriptor, CalcField, CalcReplay, CalcRun, fieldErrorsOf, fieldOf, itemsOf, labelOf } from './models';

/**
 * scr-calc-run-detail (/admin/calculations/runs/:id; PEN-06-AC1, AC2; calculations.view): a stored run as recorded - the calculation and
 * version, the parameter set, the inputs and results exactly as stored (text, never re-formatted), the events it emitted and the
 * supersedes chain (links to the run it corrects and the run that corrected it, with the reason). A run is never edited or deleted:
 * "Replay" runs the stored inputs again on the server and shows whether the results match; "Correct by addendum" (calculations.create)
 * stores a new run with the corrected inputs and a reason, which supersedes this one.
 */
@Component({
  selector: 'ww-calc-run',
  imports: [RouterLink, StateBanner, WoDialog, CalcFields],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/admin/calculations">{{ c.list }}</a></li>
      <li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') { <div class="ww-empty"><h2>{{ s.notFound }}</h2></div> }
      @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (run(); as r) {
      <section class="ww-card" aria-labelledby="run-h">
        <h2 id="run-h">{{ r.calculation }} v{{ r.version }}</h2>
        <dl class="ww-kv">
          <dt>{{ s.calculation }}</dt><dd>{{ r.calculation }}</dd>
          <dt>{{ s.version }}</dt><dd>v{{ r.version }}</dd>
          <dt>{{ s.parameterSet }}</dt><dd>@if (r.parameterSetId) { <a [routerLink]="['/admin/calculations/sets', r.parameterSetId]">{{ r.parameterSetCode }}</a> } @else { {{ r.parameterSetCode }} }
            @if (r.parameterSetVersion) { v{{ r.parameterSetVersion }} }</dd>
          <dt>{{ s.asOf }}</dt><dd>{{ r.asOfDate }}</dd>
          <dt>{{ s.occurredAt }}</dt><dd>{{ when(r.occurredAt) }}</dd>
          <dt>{{ s.recordedAt }}</dt><dd>{{ when(r.recordedAt ?? r.createdAt ?? null) }}</dd>
          <dt>{{ s.actor }}</dt><dd>{{ actor(r.actorKind) }}</dd>
        </dl>
        <h3>{{ s.inputs }}</h3>
        <dl class="ww-kv">@for (x of pairs(r.inputs); track x.name) { <dt>{{ x.label }}</dt><dd>{{ x.value }}</dd> }</dl>
        <h3>{{ s.results }}</h3>
        <dl class="ww-kv">@for (x of pairs(r.results); track x.name) { <dt>{{ x.label }} <span class="ww-muted">({{ x.name }})</span></dt><dd><b>{{ x.value }}</b></dd> }</dl>
        @if (r.emittedEvents.length) { <h3>{{ s.events }}</h3><ul>@for (x of r.emittedEvents; track x) { <li>{{ x }}</li> }</ul> }
        <h3>{{ s.chain }}</h3>
        <dl class="ww-kv">
          @if (r.supersedesRunId) { <dt>{{ s.supersedes }}</dt><dd><a [routerLink]="['/admin/calculations/runs', r.supersedesRunId]">{{ r.supersedesRunId }}</a></dd> }
          @if (r.correctionReason) { <dt>{{ s.correctionReason }}</dt><dd>{{ r.correctionReason }}</dd> }
          @if (r.supersededByRunId) { <dt>{{ s.supersededBy }}</dt><dd><a [routerLink]="['/admin/calculations/runs', r.supersededByRunId]">{{ r.supersededByRunId }}</a></dd> }
        </dl>
        @if (!r.supersededByRunId) { <p class="ww-hint">{{ s.current }}</p> }
        <div class="ww-actions">
          <button type="button" class="ww-btn" [disabled]="replaying()" (click)="replay()">{{ s.replay }}</button>
          <button type="button" class="ww-btn" [disabled]="!!correctWhy()" [attr.aria-describedby]="correctWhy() ? 'run-why' : null" (click)="openCorrect()">{{ s.correct }}</button>
          @if (replaying()) { <span role="status" class="ww-loading">{{ s.replaying }}</span> }
        </div>
        @if (correctWhy(); as why) { <span class="ww-btn-why" id="run-why">{{ why }}</span> }
        @if (failure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
        @if (replayed(); as p) {
          <div role="status" aria-live="polite">
            <p><b>{{ p.match ? s.replayMatch : s.replayNoMatch }}</b></p>
            <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.replay }}</caption>
              <thead><tr><th scope="col">{{ s.results }}</th><th scope="col">{{ s.stored }}</th><th scope="col">{{ s.replayed }}</th></tr></thead>
              <tbody>@for (x of pairs(p.storedResults); track x.name) { <tr><td> {{ x.label }}</td><td> {{ x.value }}</td><td> {{ p.replayedResults[x.name] ?? c.dash }}</td></tr> }</tbody>
            </table></div>
          </div>
        }
      </section>

      @if (correcting()) {
        <ww-wo-dialog [heading]="s.correctTitle" [intro]="s.correctIntro" (dismissed)="closeCorrect()">
          @let e = errors();
          <form class="ww-form" [attr.data-ww-form]="k.CALC_CORRECT_FORM" (submit)="$event.preventDefault(); correct()" novalidate>
            <ww-calc-fields prefix="cc-in" [fields]="fields()" [values]="values()" [errors]="e" (changed)="setValue($event.name, $event.value)" />
            <div class="ww-field" [class.is-invalid]="e['reason']"><label for="cc-reason">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="cc-reason" rows="3" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
                [attr.aria-invalid]="e['reason'] ? 'true' : null" aria-describedby="cc-reason-e"></textarea>
              @if (e['reason']) { <span class="ww-error" id="cc-reason-e">{{ e['reason'] }}</span> }</div>
            @if (dialogFailure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
            <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.save }}</button>
              <button class="ww-btn" type="button" (click)="closeCorrect()">{{ c.cancel }}</button></div>
          </form>
        </ww-wo-dialog>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div>
    }
  `,
})
export class CalcRunDetail implements OnInit {
  readonly s = calc.detail;
  readonly c = calc.common;
  readonly k = { CALC_CORRECT_FORM };
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly title = inject(Title);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  readonly canCreate = this.session.can('calculations.create');

  readonly run = signal<CalcRun | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly replaying = signal(false);
  readonly replayed = signal<CalcReplay | null>(null);
  readonly failure = signal<string | null>(null);
  readonly correcting = signal(false);
  readonly fields = signal<CalcField[]>([]);
  readonly values = signal<Record<string, string>>({});
  readonly reason = signal('');
  readonly errors = signal<Record<string, string>>({});
  readonly dialogFailure = signal<string | null>(null);
  readonly busy = signal(false);
  private operationId = uuidv7();

  readonly correctWhy = computed(() => (!this.canCreate ? this.s.needCreate : this.run()?.supersededByRunId ? this.s.alreadySuperseded : ''));

  when = (iso: string | null) => whenIn(iso, this.zone());
  pairs = (o: Record<string, string> | null | undefined) => Object.entries(o ?? {}).map(([name, value]) => ({ name, label: labelOf(name), value }));
  actor = (k: string) => this.s.actors[k] ?? k;

  private zone(): string {
    const r = this.run();
    const site = (this.session.me()?.sites ?? []).find((x) => x.id === r?.siteId);
    return site?.timeZone ?? this.session.me()?.organization.defaultTimeZone ?? 'UTC';
  }

  private readonly destroyRef = inject(DestroyRef);
  private runId = '';

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    // a link along the supersedes chain opens another run on the same page: load it
    const sub = this.route.paramMap.subscribe((m) => {
      this.runId = m.get('id') ?? '';
      this.run.set(null);
      this.correcting.set(false);
      void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.replayed.set(null);
    try {
      this.run.set(await this.api.get<CalcRun>(`/calculations/runs/${this.runId}`));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  /** PEN-06-AC1: the server runs the stored inputs again; the screen shows its answer, never its own arithmetic. */
  async replay(): Promise<void> {
    const r = this.run();
    if (!r || this.replaying()) return;
    this.failure.set(null);
    this.replayed.set(null);
    this.replaying.set(true);
    try {
      this.replayed.set(await this.api.post<CalcReplay>(`/calculations/runs/${r.id}/replay`, {}));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.failure.set(`${this.s.failed}. ${x.problem?.detail ?? ''}`.trim());
    } finally {
      this.replaying.set(false);
    }
  }

  async openCorrect(): Promise<void> {
    const r = this.run();
    if (!r || this.correctWhy()) return;
    this.errors.set({});
    this.dialogFailure.set(null);
    this.reason.set('');
    this.values.set({ ...r.inputs });
    this.operationId = uuidv7();
    let declared: CalcField[] = [];
    try {
      const list = itemsOf(await this.api.get<CalcDescriptor[] | { items: CalcDescriptor[] }>('/calculations'));
      const d = list.find((x) => x.name === r.calculation && x.version === r.version);
      declared = (d?.inputs ?? []).map(fieldOf);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
    }
    this.fields.set(declared.length ? declared : Object.keys(r.inputs).map((name) => ({ name })));
    this.correcting.set(true);
  }

  setValue(name: string, value: string): void {
    this.values.set({ ...this.values(), [name]: value });
  }

  closeCorrect(): void {
    this.dirty.clear(CALC_CORRECT_FORM);
    this.correcting.set(false);
  }

  /** PEN-06-AC2: a correction is a new run (an addendum) that supersedes this one; this run stays as recorded. */
  async correct(): Promise<void> {
    const r = this.run();
    if (!r || this.busy()) return;
    const e = checkFields(this.fields(), this.values(), calc.run.required);
    if (!this.reason().trim()) e['reason'] = this.s.reasonRequired;
    this.errors.set(e);
    this.dialogFailure.set(null);
    if (Object.keys(e).length) return;
    const inputs: Record<string, string> = {};
    for (const f of this.fields()) {
      const v = this.values()[f.name];
      if (v !== undefined && v !== '') inputs[f.name] = v;
    }
    this.busy.set(true);
    try {
      const res = await this.api.post<CalcRun>(`/calculations/runs/${r.id}/supersede`, { inputs, reason: this.reason().trim() }, { 'X-Client-Operation-Id': this.operationId });
      this.closeCorrect();
      this.toast.show(calc.run.stored);
      void this.router.navigate(['/admin/calculations/runs', res.id]);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = fieldErrorsOf(x);
      const known = new Set([...this.fields().map((f) => f.name), 'reason']);
      const mapped: Record<string, string> = {};
      for (const [k, v] of Object.entries(fe)) if (known.has(k)) mapped[k] = v;
      this.errors.set(mapped);
      if (!Object.keys(mapped).length) this.dialogFailure.set(`${this.s.failed}. ${x.problem?.detail ?? Object.values(fe)[0] ?? ''}`.trim());
    } finally {
      this.busy.set(false);
    }
  }
}
