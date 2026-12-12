import { ChangeDetectionStrategy, Component, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { tec } from '../../core/strings/technician';
import { DirtyTracker } from '../../shell/dirty';
import { RestoreForm } from '../../shell/restore-form';
import { OrderSteps, StepGroup, outsideRange } from '../checklists/models';
import { CreateAttempt, isRetryableFailure } from './client-id';
import { WOM_EXECUTE_STEP_FORM } from './form-keys';
import { WorkOrderAssetLine, problemCode, problemDetail, problemField, siteTime } from './models';
import { ExecStep, PHOTO_ACCEPT, SignatureView, photoAllowed, stepLegend, stepSigner } from './models-r4b';
import { separationText } from './models-r6a';
import { OpApi } from './op-api';
import { FoodSourceOffers } from '../food/food-r7'; // Run 15 R7 (FDA-41): the confirm-only offers of a failed or skipped step
import { SourceOffer } from '../food/food-r7-models';

const PRE_START = ['approved', 'planned', 'scheduled'];

/** The entries of one step on this screen (kept across reloads of the step list, so a failed save keeps the entry). */
interface StepUi {
  value: string;
  choice: string;
  note: string;
  skipOpen: boolean;
  skipReason: string;
  photos: { id: string; name: string }[];
  uploading: string | null;
  busy: boolean;
  saved: boolean;
  error: string | null;
  /** The last save failed with no answer (status 0 or 5xx): Retry sends the same body with the same operation id. */
  retry: Record<string, unknown> | null;
  followUpExisting: string | null;
}

function blank(st: ExecStep): StepUi {
  return {
    value: st.valueText ?? (st.valueNumber === null || st.valueNumber === undefined ? '' : String(st.valueNumber)), choice: st.choiceValue ?? '',
    note: st.note ?? '', skipOpen: false, skipReason: '', photos: [], uploading: null, busy: false, saved: false, error: null, retry: null, followUpExisting: null,
  };
}

/**
 * The step panel of scr-wom-execute (WOM-13, WOM-14, WOM-16; Checklists spec 5.2, ST1-ST6; MOB-25): one form per step (its
 * own data-ww-form key and draft restore of the typed value and note), the control by type (Pass/Fail radios save on tap;
 * number with unit and range hint, kept as typed, "Outside range" flags without blocking; text; pick list; photos JPEG/PNG
 * only, HEIC and WebP refused before upload with the D6 message; signature through scr-sig-dialog), Skip with a reason,
 * an optional note, and "Create follow-up work order" on a failed step. Each result is its own PUT with a client operation id:
 * a lost answer shows "Not saved, no connection" with Retry and the retry stores exactly one result.
 */
@Component({
  selector: 'ww-wo-step-panel',
  imports: [RouterLink, RestoreForm, FoodSourceOffers],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0}
    .ww-chip{white-space:normal;max-width:100%;overflow-wrap:anywhere}
    .ww-sp-step{margin:0 0 var(--ww-s3)}
    .ww-sp-step fieldset{min-width:0}
    .ww-sp-step legend{overflow-wrap:anywhere;white-space:normal}
    .ww-sp-pf{display:flex;flex-wrap:wrap;gap:var(--ww-s3)}
    .ww-sp-pf .ww-radio{min-width:120px;padding:0 var(--ww-s3);border:1px solid var(--ww-control-border);border-radius:var(--ww-r1)}
    .ww-sp-pf input{width:24px;height:24px}
    .ww-sp-file{display:none}
    .ww-sp-num{display:flex;align-items:center;gap:var(--ww-s2)}
    .ww-sp-num .ww-input{max-width:200px}
    p{overflow-wrap:anywhere}
  `],
  template: `
    <section class="ww-card" aria-labelledby="sp-title">
      <h2 id="sp-title">{{ s.title }}</h2>
      @if (failed()) {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><p>{{ c.notSavedBody }}</p><div class="ww-actions"><button type="button" class="ww-btn" (click)="load()">{{ c.tryAgain }}</button></div></div></div>
      } @else if (data(); as d) {
        @if (!d.progress.total) {
          <p class="ww-muted">{{ s.none }}</p>
        } @else {
          <p><strong>{{ progress() }}</strong></p>
          @if (!live()) { <p class="ww-hint">{{ s.notYet }}</p> }
          @if (live() && hasPending()) {
            <div class="ww-actions"><button type="button" class="ww-btn" [disabled]="groupBusy()" (click)="nothingFound()">{{ s.nothingFound }}</button></div>
          }
          @if (groupMessage(); as m) { <p [class]="groupError() ? 'ww-error' : 'ww-hint'" [attr.role]="groupError() ? 'alert' : 'status'">{{ m }}</p> }
          @for (g of d.groups; track $index) {
            @if (d.groups.length > 1) { <h3>{{ groupName(g) }}</h3> }
            @for (st of steps(g); track st.id; let i = $index) {
              @let u = ui(st);
              <form class="ww-form ww-sp-step" [attr.data-ww-form]="key(st)" wwRestore [attr.data-ww-restore-context]="st.id" (submit)="$event.preventDefault(); save(st)" novalidate>
                <fieldset class="ww-fieldset">
                  <legend>{{ legend(i, st) }}</legend>
                  @if (st.helpText) { <p class="ww-hint">{{ st.helpText }}</p> }
                  <p class="ww-hint">{{ resultText(st) }}
                    @if (st.outOfTolerance) { <span class="ww-chip ww-chip--warning">{{ s.outside }}</span> }</p>
                  @switch (st.stepType) {
                    @case ('check') {
                      <div class="ww-sp-pf">
                        <div class="ww-radio"><input type="radio" data-ww-secret [id]="'sp-p-' + st.id" [name]="'sp-r-' + st.id" value="passed" [checked]="st.result === 'passed'" [disabled]="!editable(st) || u.busy" (change)="record(st, 'passed')" />
                          <label [for]="'sp-p-' + st.id">{{ s.pass }}</label></div>
                        <div class="ww-radio"><input type="radio" data-ww-secret [id]="'sp-f-' + st.id" [name]="'sp-r-' + st.id" value="failed" [checked]="st.result === 'failed'" [disabled]="!editable(st) || u.busy" (change)="record(st, 'failed')" />
                          <label [for]="'sp-f-' + st.id">{{ s.fail }}</label></div>
                      </div>
                    }
                    @case ('number') {
                      <div class="ww-field"><label [for]="'sp-v-' + st.id">{{ unitLabel(st) }} @if (st.required) { <span class="ww-req">{{ c.req }}</span> }</label>
                        <div class="ww-sp-num"><input class="ww-input" type="text" inputmode="decimal" [id]="'sp-v-' + st.id" [name]="'sp-v-' + st.id" [value]="u.value"
                          [disabled]="!editable(st)" (input)="set(st, { value: $any($event.target).value })" [attr.aria-describedby]="'sp-vh-' + st.id" />
                          @if (st.unit) { <span>{{ st.unit }}</span> }</div>
                        <span class="ww-hint" [id]="'sp-vh-' + st.id">{{ rangeText(st) }} @if (outside(st, u)) { <span class="ww-chip ww-chip--warning">{{ s.outside }}</span> }</span></div>
                    }
                    @case ('text') {
                      <div class="ww-field"><label [for]="'sp-v-' + st.id">{{ s.text }} @if (st.required) { <span class="ww-req">{{ c.req }}</span> }</label>
                        <input class="ww-input" [id]="'sp-v-' + st.id" [name]="'sp-v-' + st.id" [attr.maxlength]="st.maxLength ?? null" [value]="u.value" [disabled]="!editable(st)" (input)="set(st, { value: $any($event.target).value })" /></div>
                    }
                    @case ('pick_list') {
                      <div class="ww-field"><label [for]="'sp-c-' + st.id">{{ s.choice }} @if (st.required) { <span class="ww-req">{{ c.req }}</span> }</label>
                        <select class="ww-select" [id]="'sp-c-' + st.id" [name]="'sp-c-' + st.id" [disabled]="!editable(st)" (change)="set(st, { choice: $any($event.target).value })">
                          <option value="" [selected]="!u.choice">{{ s.choose }}</option>
                          @for (o of st.choices ?? []; track o.value) { <option [value]="o.value" [selected]="u.choice === o.value">{{ o.label || o.value }}</option> }
                        </select></div>
                    }
                    @case ('photo') {
                      <input class="ww-sp-file" type="file" [accept]="accept" capture="environment" [id]="'sp-cam-' + st.id" [attr.aria-label]="s.takePhoto" tabindex="-1" (change)="files(st, $event)" />
                      <input class="ww-sp-file" type="file" [accept]="accept" multiple [id]="'sp-gal-' + st.id" [attr.aria-label]="s.gallery" tabindex="-1" (change)="files(st, $event)" />
                      <div class="ww-actions">
                        <button type="button" class="ww-btn" [disabled]="!editable(st) || !!u.uploading" (click)="pick('sp-cam-' + st.id)">{{ s.takePhoto }}</button>
                        <button type="button" class="ww-btn" [disabled]="!editable(st) || !!u.uploading" (click)="pick('sp-gal-' + st.id)">{{ s.gallery }}</button>
                      </div>
                      @if (u.uploading) { <p class="ww-hint" role="status">{{ uploadingText(u) }}</p> }
                      @if (u.photos.length) { <p class="ww-hint">{{ photosText(u) }}</p> }
                      @else if (st.minCount) { <p class="ww-hint">{{ minText(st) }}</p> }
                    }
                    @case ('signature') {
                      @if (signer(st); as who) {
                        <p><span class="ww-chip ww-chip--success">{{ signedText(who) }}</span></p>
                        @if (who.changed) { <p class="ww-chip ww-chip--warning">{{ s.changed }}</p> }
                      } @else {
                        <p class="ww-hint">{{ s.signFirst }}</p>
                        <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" [disabled]="!editable(st)" (click)="sign.emit(st)">{{ s.sign }}</button></div>
                      }
                    }
                  }
                  @if (st.stepType !== 'signature') {
                    <div class="ww-field"><label [for]="'sp-n-' + st.id">{{ s.note }} <span class="ww-req">{{ c.opt }}</span></label>
                      <textarea class="ww-input ww-textarea" rows="2" maxlength="2000" [id]="'sp-n-' + st.id" [name]="'sp-n-' + st.id" [value]="u.note" [disabled]="!editable(st)" (input)="set(st, { note: $any($event.target).value })"></textarea></div>
                  }
                  @if (u.skipOpen) {
                    <div class="ww-field" [class.is-invalid]="u.error === s.skipRequired"><label [for]="'sp-s-' + st.id">{{ s.skipReason }} <span class="ww-req">{{ c.req }}</span></label>
                      <textarea class="ww-input ww-textarea" rows="2" maxlength="500" [id]="'sp-s-' + st.id" [name]="'sp-s-' + st.id" [value]="u.skipReason" (input)="set(st, { skipReason: $any($event.target).value })"></textarea></div>
                  }
                  @if (u.error) { <p class="ww-error" role="alert">{{ u.error }}</p> }
                  @if (u.saved) { <p class="ww-hint" role="status">{{ s.saved }}</p> }
                  @if (editable(st)) {
                    <div class="ww-actions">
                      @if (u.retry) { <button type="button" class="ww-btn ww-btn--primary" [disabled]="u.busy" (click)="retry(st)">{{ s.retry }}</button> }
                      @if (offersSave(st, u)) { <button type="submit" class="ww-btn ww-btn--primary" [disabled]="u.busy || !!u.uploading">{{ s.save }}</button> }
                      @if (u.skipOpen) { <button type="button" class="ww-btn" [disabled]="u.busy" (click)="skip(st)">{{ s.skipSave }}</button> }
                      @else if (st.result === 'pending') { <button type="button" class="ww-btn" (click)="set(st, { skipOpen: true })">{{ s.skip }}</button> }
                    </div>
                  }
                  @if (st.result === 'failed') {
                    @if (st.followUpWorkOrderId) { <p><a [routerLink]="['/work-orders', st.followUpWorkOrderId]">{{ s.followUpDone }}</a></p> }
                    @else if (offersFollowUp(st)) {
                      @if (u.followUpExisting) {
                        <p>{{ s.followUpExists }}: <a [routerLink]="['/work-orders', u.followUpExisting]">{{ s.useExisting }}</a></p>
                        <div class="ww-actions"><button type="button" class="ww-btn" [disabled]="u.busy" (click)="followUp(st, true)">{{ s.createNew }}</button></div>
                      } @else {
                        <div class="ww-actions"><button type="button" class="ww-btn" [attr.data-ww-follow-up]="st.id" [disabled]="u.busy" (click)="followUp(st, false)">{{ s.followUp }}</button></div>
                      }
                    }
                  }
                  <!-- Run 15 R7 (FDA-41; spec 4.7): the step's offers (a corrective action or a correction), created only after a person confirms -->
                  @if (stepOffers(st).length) { <ww-food-source-offers sourceKind="step" [sourceId]="st.id" [offers]="stepOffers(st)" /> }
                </fieldset>
              </form>
            }
          }
        }
      } @else {
        <div class="ww-loading" role="status">{{ c.loading }}</div>
      }
    </section>
  `,
})
export class WoStepPanel {
  readonly workOrderId = input.required<string>();
  readonly status = input.required<string>();
  readonly zone = input('UTC');
  readonly assets = input<WorkOrderAssetLine[]>([]);
  /** Changes when the order was read again (a transition): the steps are read again. */
  readonly rowVersion = input<number>(0);
  /** Signatures made on this screen by step id (shown until the step view carries the signer). */
  readonly signedHere = input<Record<string, SignatureView>>({});
  readonly sign = output<ExecStep>();
  /** A step result changed (the page may read the order again: the gate's before-start steps). */
  readonly recorded = output<void>();
  /** R6a F99: the order may be started by its first result (implicit start; nothing to acknowledge): the steps are live before the start. */
  readonly implicit = input(false);
  /** R6a MOB-24: "Nothing found - all steps pass" was recorded (tap 1 of the 3-tap path; the closeout sheet opens prefilled). */
  readonly nothingFoundRecorded = output<void>();

  readonly s = tec.steps;
  readonly c = tec.common;
  readonly accept = PHOTO_ACCEPT;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly dirty = inject(DirtyTracker);

  readonly data = signal<OrderSteps | null>(null);
  readonly failed = signal(false);
  private readonly uis = signal<Record<string, StepUi>>({});
  private readonly attempts = new Map<string, CreateAttempt>();
  readonly groupBusy = signal(false);
  readonly groupMessage = signal<string | null>(null);
  readonly groupError = signal(false);
  private readonly groupAttempt = new CreateAttempt();

  readonly live = computed(() => this.status() === 'in_progress' || this.implicit());
  readonly progress = computed(() => {
    const d = this.data();
    if (!d) return '';
    const all = d.groups.flatMap((g) => g.steps);
    const done = all.filter((x) => x.result !== 'pending').length;
    return fmt(this.s.progress, { done, total: all.length || d.progress.total });
  });
  readonly hasPending = computed(() => (this.data()?.groups ?? []).some((g) => g.steps.some((x) => x.result === 'pending')));

  constructor() {
    effect(() => {
      this.workOrderId();
      this.rowVersion();
      untracked(() => void this.load());
    });
  }

  steps = (g: StepGroup) => g.steps as ExecStep[];
  key = (st: ExecStep) => `${WOM_EXECUTE_STEP_FORM}-${st.id}`;
  legend = (i: number, st: ExecStep) => stepLegend(i + 1, st.label);
  resultText = (st: ExecStep) => this.s.results[st.result] ?? st.result;
  unitLabel = (st: ExecStep) => (st.unit ? fmt(this.s.unitValue, { unit: st.unit }) : this.s.value);
  minText = (st: ExecStep) => fmt(this.s.photoMin, { min: st.minCount ?? 1 });
  photosText = (u: StepUi) => fmt(this.s.photoCount, { count: u.photos.length, names: u.photos.map((p) => p.name).join(', ') });
  uploadingText = (u: StepUi) => fmt(this.s.uploading, { name: u.uploading ?? '' });
  signer = (st: ExecStep) => stepSigner(st, this.signedHere()[st.id]);
  signedText = (w: { name: string; at: string | null }) => (w.at ? fmt(this.s.signedBy, { name: w.name, time: siteTime(w.at, this.zone()) }) : fmt(this.s.signedNoTime, { name: w.name }));

  groupName(g: StepGroup): string {
    if (!g.workOrderAssetId && !g.assetId) return this.s.orderGroup;
    const a = this.assets().find((x) => x.lineId === g.workOrderAssetId || x.assetId === g.assetId);
    return `${g.equipmentIdentifier ?? a?.tag ?? ''} ${g.assetName ?? a?.name ?? ''}`.trim() || this.s.orderGroup;
  }

  rangeText(st: ExecStep): string {
    const unit = st.unit ?? '';
    const min = st.minValue;
    const max = st.maxValue;
    if (min !== null && min !== undefined && max !== null && max !== undefined) return fmt(this.s.range, { min, max, unit }).trim();
    if (min !== null && min !== undefined) return fmt(this.s.rangeMin, { min, unit }).trim();
    if (max !== null && max !== undefined) return fmt(this.s.rangeMax, { max, unit }).trim();
    return '';
  }

  outside(st: ExecStep, u: StepUi): boolean {
    return outsideRange(u.value, st.minValue ?? null, st.maxValue ?? null);
  }

  /** A step can be recorded In progress; a before-start step also before the start (ST1). Closed or completed: read only. */
  editable(st: ExecStep): boolean {
    if (this.live()) return true;
    return !!st.beforeStart && PRE_START.includes(this.status());
  }

  offersSave(st: ExecStep, u: StepUi): boolean {
    if (st.stepType === 'signature') return false;
    if (st.stepType === 'check') return st.result !== 'pending' && u.note !== (st.note ?? '');
    return !u.skipOpen;
  }

  /** Run 15 R7 (FDA-41): the offers of a failed or skipped step (the server lists them only then; empty otherwise). */
  stepOffers(st: ExecStep): SourceOffer[] {
    const o = (st as ExecStep & { offers?: SourceOffer[] | null }).offers;
    return Array.isArray(o) && (st.result === 'failed' || st.result === 'skipped') ? o : [];
  }

  offersFollowUp(st: ExecStep): boolean {
    return !st.onFail || st.onFail.includes('follow_up');
  }

  ui(st: ExecStep): StepUi {
    return this.uis()[st.id] ?? blank(st);
  }

  set(st: ExecStep, patch: Partial<StepUi>): void {
    const cur = this.ui(st);
    // an edited entry is a new attempt (its own operation id); a retry of the same entry keeps the id
    if ('value' in patch || 'choice' in patch || 'note' in patch || 'skipReason' in patch) this.attemptOf(st).reset();
    this.uis.set({ ...this.uis(), [st.id]: { ...cur, saved: false, ...(('value' in patch || 'choice' in patch) ? { retry: null } : {}), ...patch } });
  }

  private attemptOf(st: ExecStep): CreateAttempt {
    let a = this.attempts.get(st.id);
    if (!a) this.attempts.set(st.id, (a = new CreateAttempt()));
    return a;
  }

  async load(): Promise<void> {
    this.failed.set(false);
    try {
      this.data.set(await this.api.get<OrderSteps>(`/work-orders/${this.workOrderId()}/steps`));
    } catch {
      this.failed.set(true);
    }
  }

  // ------------------------------------------------------------------------------------------ recording

  record(st: ExecStep, result: 'passed' | 'failed'): void {
    void this.put(st, { result });
  }

  save(st: ExecStep): void {
    const u = this.ui(st);
    switch (st.stepType) {
      case 'check':
        if (st.result === 'passed' || st.result === 'failed') void this.put(st, { result: st.result });
        return;
      case 'number': {
        const t = u.value.trim();
        if (!t) return this.fail(st, this.s.numberRequired);
        if (!Number.isFinite(Number(t))) return this.fail(st, this.s.numberBad);
        // kept as typed (spec: stored unrounded with its unit); the server flags a value outside the range
        void this.put(st, { result: 'done', value: t });
        return;
      }
      case 'text':
        if (!u.value.trim()) return this.fail(st, this.s.textRequired);
        void this.put(st, { result: 'done', value: u.value.trim() });
        return;
      case 'pick_list': {
        if (!u.choice) return this.fail(st, this.s.choiceRequired);
        const fails = (st.choices ?? []).find((c) => c.value === u.choice)?.fails;
        void this.put(st, { result: fails ? 'failed' : 'done', choiceValue: u.choice });
        return;
      }
      case 'photo':
        if (u.photos.length < (st.minCount ?? 1)) return this.fail(st, this.minText(st));
        void this.put(st, { result: 'done', photoIds: u.photos.map((p) => p.id) });
        return;
    }
  }

  skip(st: ExecStep): void {
    const reason = this.ui(st).skipReason.trim();
    if (!reason) return this.fail(st, this.s.skipRequired);
    void this.put(st, { result: 'skipped', skipReason: reason });
  }

  retry(st: ExecStep): void {
    const body = this.ui(st).retry;
    if (body) void this.send(st, body);
  }

  private fail(st: ExecStep, message: string): void {
    this.set(st, { error: message });
  }

  private put(st: ExecStep, part: Record<string, unknown>): Promise<void> {
    const u = this.ui(st);
    const body = {
      result: part['result'], value: part['value'] ?? null, choiceValue: part['choiceValue'] ?? null, photoIds: part['photoIds'] ?? [],
      note: u.note.trim() || null, skipReason: part['skipReason'] ?? null, occurredAt: null, lateReason: null, rowVersion: st.rowVersion,
    };
    return this.send(st, body);
  }

  private async send(st: ExecStep, body: Record<string, unknown>): Promise<void> {
    const attempt = this.attemptOf(st);
    this.patch(st, { busy: true, error: null, saved: false });
    try {
      await this.op.put(`/work-orders/${this.workOrderId()}/steps/${st.id}`, body, attempt.current());
      attempt.reset();
      this.dirty.clear(this.key(st));
      this.patch(st, { busy: false, saved: true, retry: null, skipOpen: false, skipReason: '', photos: [] });
      await this.load();
      this.recorded.emit();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (isRetryableFailure(x)) {
        // the entry stays; Retry sends the same body with the same operation id
        this.patch(st, { busy: false, error: this.c.notSaved, retry: body });
        return;
      }
      attempt.reset();
      this.patch(st, { busy: false, retry: null, error: this.refusal(x) });
      if (x.status === 412 || x.status === 409) void this.load();
    }
  }

  private refusal(x: ApiError): string {
    const fields = Object.values(x.fieldErrors());
    if (fields.length) return fields.join(' ');
    // Run 15 R6 (FDA-15): a second-person refusal says why (the release setting), not a bare "denied"
    const sep = separationText(x);
    if (sep) return sep;
    if (x.status === 403) return this.c.denied;
    return problemDetail(x) || this.c.refused;
  }

  private patch(st: ExecStep, p: Partial<StepUi>): void {
    this.uis.set({ ...this.uis(), [st.id]: { ...this.ui(st), ...p } });
  }

  // ------------------------------------------------------------------------------------------ photos

  pick(id: string): void {
    (document.getElementById(id) as HTMLInputElement | null)?.click();
  }

  async files(st: ExecStep, e: Event): Promise<void> {
    const input = e.target as HTMLInputElement;
    const list = [...(input.files ?? [])];
    input.value = '';
    if (!list.length) return;
    // HEIC and WebP (and anything else) are refused here, before any upload, with the spec message
    if (list.some((f) => !photoAllowed(f))) {
      this.patch(st, { error: this.s.photoMessage, saved: false });
      return;
    }
    this.patch(st, { error: null, saved: false });
    for (const f of list) {
      this.patch(st, { uploading: f.name });
      try {
        const made = await this.op.upload<{ id: string }>(`/work-orders/${this.workOrderId()}/steps/${st.id}/photos`, f);
        this.patch(st, { photos: [...this.ui(st).photos, { id: made.id, name: f.name }] });
      } catch (x) {
        const refusedType = x instanceof ApiError && (x.status === 415 || x.status === 422);
        this.patch(st, { error: refusedType ? (problemDetail(x) || this.s.photoMessage) : isRetryableFailure(x as { status: number }) ? this.c.notSaved : this.s.photoFailed });
        break;
      } finally {
        this.patch(st, { uploading: null });
      }
    }
  }

  // ------------------------------------------------------------------------------------------ nothing found, follow-up

  async nothingFound(): Promise<void> {
    if (this.groupBusy()) return;
    this.groupBusy.set(true);
    this.groupMessage.set(null);
    try {
      await this.op.post(`/work-orders/${this.workOrderId()}/steps/nothing-found`, { workOrderAssetId: null }, this.groupAttempt.current());
      this.groupAttempt.reset();
      this.groupError.set(false);
      this.groupMessage.set(this.s.nothingFoundDone);
      await this.load();
      this.recorded.emit();
      this.nothingFoundRecorded.emit();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!isRetryableFailure(x)) this.groupAttempt.reset();
      this.groupError.set(true);
      this.groupMessage.set(isRetryableFailure(x) ? this.c.notSaved : problemDetail(x) || this.c.refused);
    } finally {
      this.groupBusy.set(false);
    }
  }

  /** The first failed step without a follow-up (More > Create follow-up); false when there is none. */
  firstFailed(): ExecStep | null {
    for (const g of this.data()?.groups ?? []) for (const st of g.steps as ExecStep[]) if (st.result === 'failed' && !st.followUpWorkOrderId && this.offersFollowUp(st)) return st;
    return null;
  }

  async followUp(st: ExecStep, createNew: boolean): Promise<void> {
    const others = (this.data()?.groups ?? []).flatMap((g) => g.steps).filter((x) => x.id !== st.id && x.result === 'failed' && !x.followUpWorkOrderId).map((x) => x.id);
    const attempt = this.attemptOf(st);
    this.patch(st, { busy: true, error: null });
    try {
      await this.op.post(`/work-orders/${this.workOrderId()}/steps/${st.id}/follow-up`, { otherStepIds: others, createNew }, attempt.current());
      attempt.reset();
      this.patch(st, { busy: false, followUpExisting: null, error: null });
      this.groupError.set(false);
      this.groupMessage.set(this.s.followUpMade);
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!isRetryableFailure(x)) attempt.reset();
      if (problemCode(x) === 'follow_up_exists') {
        this.patch(st, { busy: false, followUpExisting: problemField<string>(x, 'existingWorkOrderId') });
        return;
      }
      this.patch(st, { busy: false, error: isRetryableFailure(x) ? this.c.notSaved : this.refusal(x) });
    }
  }
}
