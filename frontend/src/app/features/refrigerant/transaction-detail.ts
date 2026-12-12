import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { ref, refR2 } from '../../core/strings/refrigerant';
import { Saved } from '../../shell/feedback';
import { DirtyTracker } from '../../shell/dirty';
import { StateBanner } from '../../shell/ui';
import { WoDialog } from '../work-orders/dialog';
import { localInZone, uuidv7, zonedToMs } from '../assets/models';
import { ADDITION_REASONS, REMOVAL_REASONS, RefrigerantTransaction, TransactionCalculation, isUuid, poundsOk, reasonTextNeeded } from './refrigerant-models';
import { RefrigerantNav, keepsOp } from './refrigerant-pages';
import { calcReasonText, calcStateText } from './refrigerant-calc';
import { LeakRateResult, ResultPanel } from './refrigerant-r3';

type Dialog = 'reverse' | 'correct' | 'document' | null;
const KEYS: Record<NonNullable<Dialog>, string> = { reverse: 'ref-tx-reverse', correct: 'ref-tx-correct', document: 'ref-tx-doc' };

/** The message of a coded refusal of the transaction writes, else the server's sentence, else the fallback. */
export function txRefusal(x: unknown, fallback: string): string {
  const e = x as ApiError;
  const code = (e?.body as { code?: string } | null)?.code;
  return (code && refR2.tx.codes[code]) || e?.problem?.detail || (e instanceof ApiError && e.status === 0 ? ref.common.notSaved : fallback);
}

/** The chip of a transaction row: reversal, correction, late entry, contractor documentation pending or complete. */
export function txChips(t: RefrigerantTransaction): { text: string; tone: string }[] {
  const out: { text: string; tone: string }[] = [];
  if (t.reversesId) out.push({ text: refR2.tx.reversalChip, tone: 'neutral' });
  if (t.correctsId) out.push({ text: refR2.tx.correctionChip, tone: 'info' });
  if (t.lateEntry) out.push({ text: refR2.tx.lateChip, tone: 'warning' });
  if (t.source === 'contractor') out.push(t.documentationState === 'complete' ? { text: refR2.tx.docComplete, tone: 'success' } : { text: refR2.tx.docPending, tone: 'warning' });
  return out;
}

/**
 * Run 14 R2 (REF-11, REF-13, REF-16, REF-18; spec R2 sections 3.2, 3.3 and 8): /refrigerant/transactions/:id (refrigerant.view). Every field
 * of the entry, its lineage (reverses, corrects), the contractor documentation state, the calculation read (state and reason, results and
 * steps, inputs, parameter set and version, the run chain), and the Reverse and Correct dialogs (reason 10 to 500; nothing is deleted) and
 * the contractor documentation dialog (six items).
 */
@Component({
  selector: 'ww-ref-transaction',
  imports: [RouterLink, StateBanner, RefrigerantNav, WoDialog, ResultPanel],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rt-dialog .ww-input,.rt-dialog .ww-textarea,.rt-dialog .ww-select{width:100%;max-width:100%;box-sizing:border-box}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/refrigerant/appliances">{{ n.appliances }}</a></li>
      <li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1>
      @if (tx(); as t) { <p class="ww-sub">@for (ch of chips(); track ch.text) { <span [class]="'ww-chip ww-chip--' + ch.tone">{{ ch.text }}</span> } </p> }</div>
      @if (tx(); as t) {
        <div class="ww-actions">
          @if (canWrite && !t.reversesId) {
            <button type="button" class="ww-btn" (click)="open('reverse')">{{ s.reverse }}</button>
            <button type="button" class="ww-btn" (click)="open('correct')">{{ s.correct }}</button>
          }
          @if (canWrite && t.source === 'contractor') { <button type="button" class="ww-btn ww-btn--primary" (click)="open('document')">{{ s.document }}</button> }
          <a class="ww-btn" [routerLink]="['/refrigerant/appliances', t.applianceId]">{{ s.appliance }}</a>
        </div>
      }</div>
    <ww-ref-nav />
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
    @if (tx(); as t) {
      <section class="ww-card" aria-labelledby="rt-f"><h2 id="rt-f">{{ s.fields }}</h2>
        <dl class="ww-kv" data-testid="ref-tx-fields">
          <dt>{{ s.occurred }}</dt><dd>{{ t.occurredTimeKnown ? t.occurredAt : (t.serviceDate ?? t.occurredAt) }} ({{ t.siteTimeZone }})</dd>
          <dt>{{ s.recorded }}</dt><dd>{{ t.recordedAt ?? c.dash }}</dd>
          <dt>{{ s.direction }}</dt><dd>{{ dirText(t.direction) }}</dd>
          <dt>{{ s.quantity }}</dt><dd>{{ t.quantityPounds }} lb @if (t.enteredOunces !== null && t.enteredOunces !== undefined) { ({{ entered(t) }}) }</dd>
          <dt>{{ s.type }}</dt><dd>{{ t.refrigerantType }}</dd>
          <dt>{{ s.reasonCode }}</dt><dd>{{ reasonText(t.reasonCode) }}</dd>
          @if (t.reasonText) { <dt>{{ s.reasonText }}</dt><dd>{{ t.reasonText }}</dd> }
          <dt>{{ s.eventRef }}</dt><dd>{{ t.serviceEventRef ?? c.dash }}</dd>
          <dt>{{ s.source }}</dt><dd>{{ t.source === 'contractor' ? r2.post.contractor : r2.post.own }}</dd>
          @if (t.contractorCompany) { <dt>{{ s.company }}</dt><dd>{{ t.contractorCompany }}</dd> }
          <dt>{{ s.performer }}</dt><dd>{{ t.performerName ?? c.dash }}</dd>
          <dt>{{ s.cylinder }}</dt><dd>@if (t.cylinderId) { <a [routerLink]="['/refrigerant/cylinders', t.cylinderId]">{{ t.cylinder ?? t.cylinderId }}</a> } @else { {{ t.cylinder ?? c.dash }} }</dd>
          <dt>{{ s.fullCharge }}</dt><dd>{{ t.fullChargePounds !== null && t.fullChargePounds !== undefined ? t.fullChargePounds + ' lb' : c.unknown }}</dd>
          <dt>{{ s.parts }}</dt><dd>{{ partsText(t) }}</dd>
          @if (t.lateEntry) { <dt>{{ s.lateReason }}</dt><dd>{{ t.lateReason ?? c.dash }}</dd> }
          @if (t.source === 'contractor') { <dt>{{ s.docState }}</dt><dd>{{ t.documentationState === 'complete' ? s.docComplete : s.docPending }}</dd> }
        </dl>
        <h3>{{ s.lineage }}</h3>
        <dl class="ww-kv" data-testid="ref-tx-lineage">
          <dt>{{ s.reverses }}</dt><dd>@if (t.reversesId) { <a [routerLink]="['/refrigerant/transactions', t.reversesId]">{{ s.open }}</a> } @else { {{ s.none }} }</dd>
          <dt>{{ s.corrects }}</dt><dd>@if (t.correctsId) { <a [routerLink]="['/refrigerant/transactions', t.correctsId]">{{ s.open }}</a> } @else { {{ s.none }} }</dd>
        </dl>
      </section>
      <ww-ref-result-panel [result]="result()" />
      <section class="ww-card" aria-labelledby="rt-c" data-testid="ref-tx-calculation"><h2 id="rt-c">{{ k.title }}</h2>
        @if (calc(); as r) {
          <dl class="ww-kv"><dt>{{ k.state }}</dt><dd>{{ stateText(r.state) }}</dd>
            @if (r.stateReason) { <dt>{{ k.reason }}</dt><dd>{{ calcReason(r.stateReason) }}</dd> }
            <dt>{{ k.parameterSet }}</dt><dd>{{ paramLine(r) }}</dd></dl>
          <h3>{{ k.results }}</h3>
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ k.results }}</caption>
            <thead><tr><th scope="col">{{ k.key }}</th><th scope="col">{{ k.value }}</th></tr></thead>
            <tbody>@for (e of entries(r.results); track e[0]) { <tr><td>{{ e[0] }}</td><td>{{ e[1] }}</td></tr> }</tbody></table></div>
          <h3>{{ k.inputs }}</h3>
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ k.inputs }}</caption>
            <thead><tr><th scope="col">{{ k.key }}</th><th scope="col">{{ k.value }}</th></tr></thead>
            <tbody>@for (e of entries(r.inputs); track e[0]) { <tr><td>{{ e[0] }}</td><td>{{ e[1] }}</td></tr> }</tbody></table></div>
          <h3>{{ k.chain }}</h3>
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="ref-calc-chain"><caption class="ww-sr">{{ k.chain }}</caption>
            <thead><tr><th scope="col">{{ k.run }}</th><th scope="col">{{ k.supersededBy }}</th><th scope="col">{{ k.actor }}</th><th scope="col">{{ k.why }}</th><th scope="col">{{ k.when }}</th></tr></thead>
            <tbody>@for (ch of r.chain; track ch.runId) {
              <tr><td>{{ ch.runId.slice(0, 8) }}@if (ch.runId === r.runId) { ({{ k.current }}) }</td><td>{{ ch.supersededByRunId ? ch.supersededByRunId.slice(0, 8) : c.dash }}</td>
                <td>{{ ch.actorKind }}</td><td>{{ ch.reason ?? c.dash }}</td><td>{{ ch.recordedAt }}</td></tr>
            }</tbody></table></div>
        } @else if (calcMissing()) { <p class="ww-muted">{{ k.unavailable }}</p> }
        @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
      </section>
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }

    @if (dialog(); as d) {
      <ww-wo-dialog [heading]="d === 'reverse' ? s.reverseTitle : d === 'correct' ? s.correctTitle : s.docTitle"
        [intro]="d === 'reverse' ? s.reverseIntro : d === 'correct' ? s.correctIntro : s.docIntro" (dismissed)="close()">
        <form class="rt-dialog" [attr.data-ww-form]="formKey(d)" (submit)="$event.preventDefault(); save(d)" novalidate>
          @if (d === 'document') {
            @for (f of docFields; track f.key) {
              <div class="ww-field"><label [for]="'rt-d-' + f.key">{{ f.label }} {{ c.req }}</label>
                <input class="ww-input" [type]="f.key === 'receivedOn' ? 'date' : 'text'" [id]="'rt-d-' + f.key" [name]="f.key" maxlength="200" [value]="doc()[f.key] ?? ''"
                  (input)="setDoc(f.key, $any($event.target).value)" [attr.aria-invalid]="err()[f.key] ? true : null" [attr.aria-describedby]="err()[f.key] ? 'rt-d-' + f.key + '-e' : null" />
                @if (f.key === 'documentId') { <span class="ww-hint">{{ s.documentHint }}</span> }
                @if (err()[f.key]) { <span class="ww-error" [id]="'rt-d-' + f.key + '-e'">{{ err()[f.key] }}</span> }</div>
            }
          } @else {
            @if (d === 'correct') {
              <p class="ww-hint">{{ s.keep }}</p>
              <div class="ww-field"><label for="rt-c-at">{{ atLabel() }}</label>
                <input class="ww-input" type="datetime-local" id="rt-c-at" name="occurredAt" [value]="newAt()" (input)="newAt.set($any($event.target).value)" /></div>
              <div class="ww-field"><label for="rt-c-q">{{ s.newQuantity }}</label>
                <input class="ww-input" id="rt-c-q" name="quantityPounds" inputmode="decimal" [value]="newQty()" (input)="newQty.set($any($event.target).value)"
                  [attr.aria-invalid]="err()['quantityPounds'] ? true : null" [attr.aria-describedby]="err()['quantityPounds'] ? 'rt-c-q-e' : null" />
                @if (err()['quantityPounds']) { <span class="ww-error" id="rt-c-q-e">{{ err()['quantityPounds'] }}</span> }</div>
              <div class="ww-field"><label for="rt-c-t">{{ s.type }}</label>
                <input class="ww-input" id="rt-c-t" name="refrigerantType" maxlength="60" [value]="newType()" (input)="newType.set($any($event.target).value)" /></div>
              <div class="ww-field"><label for="rt-c-rc">{{ s.reasonCode }}</label>
                <select class="ww-select" id="rt-c-rc" name="reasonCode" (change)="newReason.set($any($event.target).value)">
                  <option value="" [selected]="!newReason()">{{ s.keep }}</option>
                  @for (k of reasonCodes(); track k) { <option [value]="k" [selected]="newReason() === k">{{ r2.reasons[k] }}</option> }
                </select></div>
              @if (newReason() && newTextNeeded()) {
                <div class="ww-field"><label for="rt-c-rt">{{ r2.post.reasonText }} {{ c.req }}</label>
                  <textarea class="ww-textarea" id="rt-c-rt" name="reasonText" rows="2" maxlength="500" [value]="newReasonText()" (input)="newReasonText.set($any($event.target).value)"
                    [attr.aria-invalid]="err()['reasonText'] ? true : null"></textarea>
                  @if (err()['reasonText']) { <span class="ww-error" role="alert">{{ err()['reasonText'] }}</span> }</div>
              }
              <div class="ww-field"><label for="rt-c-ev">{{ s.eventRef }}</label>
                <input class="ww-input" id="rt-c-ev" name="serviceEventRef" maxlength="100" [value]="newEvent()" (input)="newEvent.set($any($event.target).value)" /></div>
            }
            <div class="ww-field"><label for="rt-reason">{{ s.reason }} {{ c.req }}</label>
              <textarea class="ww-textarea" id="rt-reason" name="reason" rows="3" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
                [attr.aria-invalid]="err()['reason'] ? true : null" [attr.aria-describedby]="err()['reason'] ? 'rt-reason-e' : null"></textarea>
              @if (err()['reason']) { <span class="ww-error" id="rt-reason-e">{{ err()['reason'] }}</span> }</div>
          }
          @if (failure()) { <p class="ww-error" role="alert">{{ failure() }}</p> }
          <div class="ww-actions"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? c.saving : s.save }}</button>
            <button type="button" class="ww-btn" (click)="close()">{{ c.cancel }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class TransactionDetailPage implements OnInit {
  readonly s = refR2.tx;
  readonly k = refR2.calc;
  readonly r2 = refR2;
  readonly c = ref.common;
  readonly n = ref.nav;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  readonly canWrite = this.session.can('refrigerant.create') || this.session.can('refrigerant.edit');
  readonly id = signal(this.route.snapshot.paramMap.get('id') ?? '');
  readonly tx = signal<RefrigerantTransaction | null>(null);
  readonly calc = signal<TransactionCalculation | null>(null);
  /** Run 14 R3 (spec 8 screen 1): the same read, interpreted (state, rates, shadow, restated). */
  readonly result = signal<LeakRateResult | null>(null);
  readonly calcMissing = signal(false);
  readonly error = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  readonly dialog = signal<Dialog>(null);
  readonly reason = signal('');
  readonly newAt = signal('');
  readonly newQty = signal('');
  readonly newType = signal('');
  readonly newReason = signal('');
  readonly newReasonText = signal('');
  readonly newEvent = signal('');
  readonly doc = signal<Record<string, string>>({});
  readonly err = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  private op: string | null = null;
  readonly docFields = [
    { key: 'contractorCompany', label: refR2.tx.company }, { key: 'performerName', label: refR2.post.technician },
    { key: 'certificationType', label: refR2.tx.certType }, { key: 'certificationNumber', label: refR2.tx.certNumber },
    { key: 'documentId', label: refR2.tx.documentId }, { key: 'receivedOn', label: refR2.tx.receivedOn },
  ];
  readonly chips = computed(() => { const t = this.tx(); return t ? txChips(t) : []; });
  readonly reasonCodes = computed<readonly string[]>(() => (this.tx()?.direction === 'add' ? ADDITION_REASONS : REMOVAL_REASONS));
  readonly newTextNeeded = computed(() => this.tx()?.direction === 'add' && reasonTextNeeded(this.newReason()));
  readonly zone = computed(() => this.tx()?.siteTimeZone || 'UTC');
  readonly atLabel = computed(() => fmt(refR2.tx.newDate, { zone: this.zone() }));
  formKey = (d: NonNullable<Dialog>) => KEYS[d];
  dirText = (d: string) => ref.directions[d] ?? d;
  reasonText = (code: string | null | undefined) => (code ? (refR2.reasons[code] ?? code) : ref.common.dash);
  entered = (t: RefrigerantTransaction) => fmt(refR2.tx.entered, { lb: String(t.enteredPounds ?? 0), oz: String(t.enteredOunces ?? 0) });
  partsText = (t: RefrigerantTransaction) => (t.parts?.length ? t.parts.map((p) => `${p.part ?? ''} ${p.service ?? ''}`.trim()).join(', ') : ref.post.notStated);
  stateText = calcStateText;
  calcReason = calcReasonText;
  paramLine = (r: TransactionCalculation) => fmt(refR2.calc.parameterLine, { code: r.parameterSetCode, version: r.parameterSetVersion });
  entries = (m: Record<string, string> | null | undefined) => Object.entries(m ?? {});

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.calc.set(null);
    this.result.set(null);
    this.calcMissing.set(false);
    try {
      this.tx.set(await this.api.get<RefrigerantTransaction>(`/refrigerant/transactions/${this.id()}`));
    } catch (x) {
      this.error.set(x as ApiError);
      return;
    }
    try {
      const read = await this.api.get<TransactionCalculation & LeakRateResult>(`/refrigerant/transactions/${this.id()}/calculation`);
      this.result.set(read);
      this.calc.set(read.runId ? read : null);
      if (!read.runId) this.calcMissing.set(true);
    } catch {
      this.calcMissing.set(true); // 404: no calculation stored for this entry (a removal, or no run)
    }
  }

  open(d: NonNullable<Dialog>): void {
    const t = this.tx();
    this.reason.set('');
    this.newAt.set('');
    this.newQty.set('');
    this.newType.set('');
    this.newReason.set('');
    this.newReasonText.set('');
    this.newEvent.set('');
    this.doc.set(d === 'document' && t ? { contractorCompany: t.contractorCompany ?? '', performerName: t.performerName ?? '' } : {});
    if (d === 'correct' && t) this.newAt.set(localInZone(Date.parse(t.occurredAt), this.zone()));
    this.err.set({});
    this.failure.set(null);
    this.notice.set(null);
    this.op = null;
    this.dialog.set(d);
  }

  close(): void {
    const d = this.dialog();
    if (d) this.dirty.clear(KEYS[d]);
    this.dialog.set(null);
  }

  setDoc(key: string, v: string): void {
    this.doc.update((m) => ({ ...m, [key]: v }));
  }

  private check(d: NonNullable<Dialog>): Record<string, string> {
    const e: Record<string, string> = {};
    if (d === 'document') {
      for (const f of this.docFields) if (!(this.doc()[f.key] ?? '').trim()) e[f.key] = this.s.docRequired;
      const id = (this.doc()['documentId'] ?? '').trim();
      if (id && !isUuid(id)) e['documentId'] = this.s.documentInvalid;
      return e;
    }
    const r = this.reason().trim();
    if (r.length < 10 || r.length > 500) e['reason'] = ref.common.reasonLength;
    if (d === 'correct') {
      if (this.newQty().trim() && !poundsOk(this.newQty())) e['quantityPounds'] = this.s.quantityInvalid;
      if (this.newReason() && this.newTextNeeded()) {
        const t = this.newReasonText().trim();
        if (t.length < 3 || t.length > 500) e['reasonText'] = refR2.post.reasonTextRequired;
      }
    }
    return e;
  }

  private body(d: NonNullable<Dialog>): Record<string, unknown> {
    if (d === 'document') {
      const m = this.doc();
      return { contractorCompany: m['contractorCompany'].trim(), performerName: m['performerName'].trim(), certificationType: m['certificationType'].trim(),
        certificationNumber: m['certificationNumber'].trim(), documentId: m['documentId'].trim(), receivedOn: m['receivedOn'], supersedesId: null };
    }
    const reason = this.reason().trim();
    if (d === 'reverse') return { reason };
    const t = this.tx()!;
    const at = this.newAt() ? new Date(zonedToMs(this.newAt(), this.zone())).toISOString() : null;
    return {
      reason,
      new: {
        occurredAt: at && at !== new Date(Date.parse(t.occurredAt)).toISOString() ? at : null,
        quantityPounds: this.newQty().trim() ? Number(this.newQty().trim()) : null,
        refrigerantType: this.newType().trim() || null, applianceAssetId: null,
        reasonCode: this.newReason() || null, reasonText: this.newReason() ? this.newReasonText().trim() || null : null,
        serviceEventRef: this.newEvent().trim() || null, cylinderId: null,
      },
    };
  }

  async save(d: NonNullable<Dialog>): Promise<void> {
    if (this.busy()) return;
    const e = this.check(d);
    this.err.set(e);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    this.failure.set(null);
    this.op ??= uuidv7();
    const path = d === 'document' ? 'documentation' : d;
    try {
      const res = await this.api.post<{ replacement?: { id: string } | null }>(`/refrigerant/transactions/${this.id()}/${path}`, this.body(d), { 'X-Client-Operation-Id': this.op });
      this.op = null;
      this.close();
      const done = d === 'reverse' ? this.s.reversed : d === 'correct' ? this.s.corrected : this.s.documented;
      this.saved.saved(done);
      this.notice.set(done);
      const next = d === 'correct' ? res?.replacement?.id : null;
      if (next) {
        this.id.set(next);
        void this.router.navigate(['/refrigerant/transactions', next]);
      }
      await this.load();
    } catch (x) {
      if (!keepsOp(x)) this.op = null;
      if (x instanceof ApiError && x.kind === 'validation') this.err.set(x.fieldErrors());
      this.failure.set(txRefusal(x, this.s.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
