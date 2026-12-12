import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { INS_PREUSE_FORM } from './form-keys';
import { PreuseCheckView } from './ins-models';
import { ins } from './ins-strings';
import { problemErrors, refusalOf } from './pm-models';

type Answer = 'pass' | 'fail' | 'na';
const ANSWERS: Answer[] = ['pass', 'fail', 'na'];

/**
 * The pre-use check submit screen (/scheduling/inspections/preuse/:cycleId; PMS-23; spec 6.2; forks K81, K88, K89) on the
 * scr-chk-inspection-record layout (rulings F30-F35): the record's key/value block (day, asset, check) and, where the mockup has one Result
 * group for the record, one group per step of the PM's checklist (legend = the step label; Pass / Fail / Not applicable; nothing chosen).
 * Every step needs an answer before anything is posted. A Fail says before submit that a work order will be created. One submit
 * (a double tap posts once; the server answers an identical repeat with the same submission). Once submitted the record is read only:
 * who submitted it and when, each answer with its note, and the defect work order when a step failed. K98: "Inspection record" links the
 * submission's inspection instance (for a holder of scheduling.view; corrections are addenda there).
 */
@Component({
  selector: 'ww-ins-preuse',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0}
    .pu-step{border:1px solid var(--ww-border);border-radius:var(--ww-r1);padding:var(--ww-s3);margin:0 0 var(--ww-s3);min-width:0}
    .pu-step legend{font-weight:600;overflow-wrap:anywhere;max-width:100%}
    .pu-choices{display:flex;flex-wrap:wrap;gap:var(--ww-s1) var(--ww-s4)}
    .pu-choices .ww-radio{min-height:44px;display:flex;align-items:center}
    dd,td,p,legend{overflow-wrap:anywhere}
    .ww-kv{min-width:0}
    @media (max-width:480px){.ww-formfoot{flex-direction:column;align-items:stretch}}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/scheduling/inspections">{{ c.inspections }}</a></li>
      <li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}@if (view(); as v) { {{ ' ' + (v.assetLabel ?? '') }} }</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') { <div class="ww-empty"><h2>{{ s.notFound }}</h2></div> }
      @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (view(); as v) {
      @if (failure(); as f) {
        <div class="ww-banner ww-banner--error" role="alert" id="pu-fail" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.failed }}</h2><p>{{ f }}</p></div></div>
      }
      <dl class="ww-kv">
        <dt>{{ s.day }}</dt><dd>{{ v.dayLocalDate }} ({{ v.siteTzId }})</dd>
        <dt>{{ s.asset }}</dt><dd>{{ v.assetLabel || c.dash }}</dd>
        <dt>{{ s.check }}</dt><dd>{{ v.pmNumber }} {{ v.pmName }}</dd>
      </dl>
      @if (v.submissionId) {
        <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
          <div><h2>{{ submittedText(v) }}</h2>@if (v.allPass) { <p>{{ s.allPass }}</p> }</div></div>
        @if (v.defectWorkOrderId) {
          <p>{{ s.defect }}: <a class="ww-rec" [routerLink]="['/work-orders', v.defectWorkOrderId]">{{ v.defectWorkOrderNumber || v.defectWorkOrderId }}</a></p>
        }
        @if (v.inspectionId && session.can('scheduling.view')) {
          <p><a class="ww-rec" [routerLink]="['/scheduling/inspections', v.inspectionId]">{{ s.inspectionRecord }}</a></p>
        }
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.step }}</th><th scope="col">{{ s.result }}</th><th scope="col">{{ s.noteCol }}</th></tr></thead>
          <tbody>@for (r of v.results ?? []; track $index) {
            <tr><td>{{ r.label || c.dash }}</td><td>{{ answerText(r.result) }}</td><td>{{ r.note || c.dash }}</td></tr>
          }</tbody></table></div>
      } @else if (!v.steps.length) {
        <div class="ww-empty"><p>{{ s.noSteps }}</p></div>
      } @else {
        <form class="ww-form" [attr.data-ww-form]="key" [attr.aria-label]="s.label" (submit)="$event.preventDefault(); submit()" novalidate>
          @for (st of v.steps; track st.stepId; let i = $index) {
            <fieldset class="pu-step" [attr.aria-describedby]="missing()[st.stepId] ? 'pu-e-' + i : null">
              <legend>{{ st.label }}@if (st.safety) { <span class="ww-chip ww-chip--warning">{{ s.safety }}</span> }</legend>
              <div class="pu-choices">
                @for (a of answers; track a) {
                  <div class="ww-radio"><input type="radio" [name]="'pu-' + i" [id]="'pu-' + i + '-' + a" [value]="a" [checked]="chosen()[st.stepId] === a"
                    (change)="choose(st.stepId, a)" /><label [for]="'pu-' + i + '-' + a">{{ answerText(a) }}</label></div>
                }
              </div>
              @if (missing()[st.stepId]) { <span class="ww-error" [id]="'pu-e-' + i">{{ s.unanswered }}</span> }
              @if (chosen()[st.stepId] === 'fail') {
                <div class="ww-field"><label [for]="'pu-n-' + i">{{ noteLabel(st.label) }} <span class="ww-req">{{ c.opt }}</span></label>
                  <textarea class="ww-textarea" [id]="'pu-n-' + i" rows="2" maxlength="1000" [value]="notes()[st.stepId] ?? ''" (input)="note(st.stepId, $any($event.target).value)"></textarea></div>
              }
            </fieldset>
          }
          @if (anyMissing()) { <p class="ww-error" role="alert">{{ s.answerAll }}</p> }
          @if (anyFail()) { <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span><div><p>{{ s.failWarn }}</p></div></div> }
          @if (busy()) { <p class="ww-loading" role="status">{{ c.saving }}</p> }
          <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.submit }}</button></div>
        </form>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ s.loading }}</div></div>
    }
  `,
})
export class InsPreuse implements OnInit {
  readonly s = ins.preuse;
  readonly c = ins.common;
  readonly key = INS_PREUSE_FORM;
  readonly answers = ANSWERS;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly title = inject(Title);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  readonly session = inject(Session);

  readonly cycleId = signal('');
  readonly view = signal<PreuseCheckView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly chosen = signal<Record<string, Answer>>({});
  readonly notes = signal<Record<string, string>>({});
  readonly missing = signal<Record<string, boolean>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly anyFail = computed(() => Object.values(this.chosen()).includes('fail'));
  readonly anyMissing = computed(() => Object.values(this.missing()).some(Boolean));
  /** One device time per submit attempt (an identical repeat is the same submission). */
  private clientTime: string | null = null;

  answerText = (a: string | null) => (a === 'pass' ? this.s.pass : a === 'fail' ? this.s.fail : a === 'na' ? this.s.na : this.c.dash);
  noteLabel = (step: string) => fmt(this.s.note, { step });
  submittedText = (v: PreuseCheckView) => fmt(this.s.submitted, {
    name: v.submittedByName ?? this.c.dash, time: v.submittedAt ? `${new Date(v.submittedAt).toISOString().slice(0, 16).replace('T', ' ')} UTC` : this.c.dash,
  });

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    this.cycleId.set(this.route.snapshot.paramMap.get('cycleId') ?? '');
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.view.set(await this.api.get<PreuseCheckView>(`/scheduling/inspections/preuse/${this.cycleId()}`));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  choose(stepId: string, a: Answer): void {
    this.chosen.set({ ...this.chosen(), [stepId]: a });
    if (this.missing()[stepId]) this.missing.set({ ...this.missing(), [stepId]: false });
    this.clientTime = null;
  }

  note(stepId: string, value: string): void {
    this.notes.set({ ...this.notes(), [stepId]: value });
    this.clientTime = null;
  }

  async submit(): Promise<void> {
    const v = this.view();
    if (!v || this.busy() || v.submissionId) return;
    const steps = [...v.steps].sort((a, b) => a.sequence - b.sequence);
    const miss: Record<string, boolean> = {};
    for (const st of steps) if (!this.chosen()[st.stepId]) miss[st.stepId] = true;
    this.missing.set(miss);
    if (Object.keys(miss).length) {
      const i = v.steps.findIndex((st) => miss[st.stepId]);
      setTimeout(() => document.getElementById(`pu-${i}-pass`)?.focus());
      return;
    }
    this.busy.set(true);
    this.failure.set(null);
    this.clientTime ??= new Date().toISOString();
    try {
      const res = await this.api.post<PreuseCheckView>(`/scheduling/inspections/preuse/${v.cycleId}/submit`, {
        results: steps.map((st) => ({
          stepId: st.stepId, label: st.label, result: this.chosen()[st.stepId],
          note: this.chosen()[st.stepId] === 'fail' ? (this.notes()[st.stepId] ?? '').trim() || null : null,
        })),
        clientTime: this.clientTime, deviceId: null,
      });
      this.dirty.clear(INS_PREUSE_FORM);
      this.view.set(res);
      this.toast.show(fmt(this.s.done, { asset: res.assetLabel ?? '' }));
      setTimeout(() => document.getElementById('page-h')?.focus());
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = Object.values(problemErrors(x));
      this.failure.set(fe.join(' ') || refusalOf(x).detail || this.s.failed);
      setTimeout(() => document.getElementById('pu-fail')?.focus());
    } finally {
      this.busy.set(false);
    }
  }
}
