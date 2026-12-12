import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { WoDialog } from '../work-orders/dialog';
import { INVENTORY_FORMS, OpAttempt, codeOf, messageOf, qtyIn, unitScales } from './parts-models';
import { CountReviewLine, CountReviewView, CountSheetView, actionState, counterLine, needsWaive, readReview } from './parts-r4-models';
import { p4 } from './parts-r4-strings';

type Ask = 'reject' | 'cancel' | null;

/**
 * scr-cnt-review (/parts/counts/:id/review; INV-28; K230, K231). GET .../review answers { sheet, reviewLines } to a person who counted no line on a
 * Submitted or later sheet (System quantity = expectedQuantity, Counted, Variance = varianceQuantity, Value when sent, Over threshold), and the
 * plain sheet to a counter (counted quantities only, the note that system quantities are hidden). The actions come from the sheet's
 * allowedActions: Approve variances (a waive note when the rule asks for a recount of a line over the threshold), Reject (reason; the selected
 * lines are recounted), Request recount (a rejected sheet), Post count, Cancel. For a counter (callerCounted) the decisions are disabled with that
 * reason; the server refuses them anyway (409 approver_is_counter). Every POST carries X-Client-Operation-Id.
 */
@Component({
  selector: 'ww-cnt-review',
  imports: [RouterLink, StateBanner, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    .cr-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-start;margin-top:var(--ww-s3)}
    .cr-why{font-size:13px;color:var(--ww-mid);margin:4px 0 0;max-width:340px}
    .cr-note .ww-textarea,.cr-dlg .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}
    td{overflow-wrap:anywhere}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/parts/counts">{{ cs.title }}</a></li><li aria-current="page">{{ sheet()?.number ?? '' }}</li></ol></nav>
    @if (loadError(); as e) { <ww-state [error]="e" [what]="cs.what" (retry)="load()" /> }
    @else if (sheet(); as sh) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ fmtText(s.title, { number: sh.number }) }}</h1>
        <p class="ww-sub">{{ fmtText(s.facts, { tier: tierWord(sh.tier), room: sh.storeroomCode, style: sh.blind ? s.blind : s.open }) }}, {{ st[sh.state] ?? sh.state }}</p>
        @if (sh.submittedByName) { <p class="ww-sub">{{ fmtText(s.countedBy, { names: sh.submittedByName }) }}</p> }</div></div>
      @if (done(); as d) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><div><p>{{ d }}</p>
        @if (sh.state === 'posted') { <p><a routerLink="/parts/stock/ledger">{{ s.openLedger }}</a></p> }</div></div> }
      @if (sh.rejectedReason && sh.state === 'rejected') { <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><p>{{ c.reason }}: {{ sh.rejectedReason }}</p></div> }
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.failed }}</h2><p>{{ f }}</p></div></div> }
      @if (review(); as rl) {
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ fmtText(s.caption, { number: sh.number }) }}</caption>
          <thead><tr>@if (rejectable()) { <th scope="col"><span class="ww-sr">{{ s.select }}</span></th> }<th scope="col">{{ s.part }}</th><th scope="col">{{ s.bin }}</th>
            <th scope="col" class="ww-r">{{ s.system }}</th><th scope="col" class="ww-r">{{ s.counted }}</th><th scope="col" class="ww-r">{{ s.variance }}</th>
            @if (hasValue()) { <th scope="col" class="ww-r">{{ s.value }}</th> }<th scope="col">{{ s.recount }}</th></tr></thead>
          <tbody>@for (l of rl; track l.id) {
            <tr>@if (rejectable()) { <td>@if (l.current) { <input type="checkbox" [id]="'cr-sel-' + l.id" [checked]="sel()[l.id] ?? false" [attr.aria-label]="fmtText(s.selectName, { part: l.partNumber, bin: l.binCode })"
                (change)="pick(l.id, $any($event.target).checked)"> }</td> }
              <td><a class="ww-rec ww-mono" [routerLink]="['/parts', l.partId]">{{ l.partNumber }}</a>@if (!l.current) { <span class="ww-hint"> {{ fmtText(s.round, { n: l.round }) }}</span> }</td>
              <td class="ww-mono">{{ l.binCode }}</td><td class="ww-r ww-num">{{ num(l.expectedQuantity, l.unitCode) }}</td><td class="ww-r ww-num">{{ num(l.countedQuantity, l.unitCode) }}</td>
              <td class="ww-r ww-num">{{ num(l.varianceQuantity, l.unitCode) }}@if (l.overThreshold) { <span class="ww-chip ww-chip--warning">{{ s.overThreshold }}</span> }</td>
              @if (hasValue()) { <td class="ww-r ww-num">{{ l.varianceValueUsd === null || l.varianceValueUsd === undefined ? '' : money(l.varianceValueUsd) }}</td> }
              <td>@if (l.recountRequested) { <span class="ww-chip ww-chip--info">{{ s.recountRequested }}</span> } @else if (l.varianceQuantity === 0) { {{ s.matched }} } @else { {{ c.dash }} }</td></tr>
          }</tbody></table></div>
      } @else {
        <p class="ww-hint">{{ s.hiddenSystem }}</p>
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ fmtText(s.caption, { number: sh.number }) }}</caption>
          <thead><tr><th scope="col">{{ s.part }}</th><th scope="col">{{ s.bin }}</th><th scope="col" class="ww-r">{{ s.counted }}</th><th scope="col">{{ s.recount }}</th></tr></thead>
          <tbody>@for (l of counterLines(); track l.id) {
            <tr><td class="ww-mono">{{ l.partNumber }}</td><td class="ww-mono">{{ l.binCode }}</td><td class="ww-r ww-num">{{ num(l.countedQuantity, unitOf(l.id)) }}</td>
              <td>@if (l.recountRequested) { <span class="ww-chip ww-chip--info">{{ s.recountRequested }}</span> } @else { {{ c.dash }} }</td></tr>
          }</tbody></table></div>
      }
      @if (waiveShown()) {
        <div class="ww-field cr-note" [class.is-invalid]="!!errs()['waive']"><label for="cr-waive">{{ s.waive }} <span class="ww-req">{{ c.req }}</span></label>
          <textarea class="ww-textarea" id="cr-waive" name="waiveNote" rows="2" maxlength="500" [value]="waive()" (input)="waive.set($any($event.target).value)"
            [attr.aria-invalid]="errs()['waive'] ? 'true' : null" [attr.aria-describedby]="errs()['waive'] ? 'cr-waive-h cr-waive-e' : 'cr-waive-h'"></textarea>
          <span class="ww-hint" id="cr-waive-h">{{ s.waiveHint }}</span>
          @if (errs()['waive']) { <span class="ww-error" id="cr-waive-e">{{ errs()['waive'] }}</span> }</div>
      }
      <div class="cr-acts">
        @if (sh.state === 'submitted') {
          @let ap = act('approve');
          <button type="button" class="ww-btn ww-btn--primary" [disabled]="!ap.enabled || busy()" [attr.aria-describedby]="ap.why ? 'cr-why' : null" (click)="approve()">{{ s.approve }}</button>
          @let rj = act('reject');
          <button type="button" class="ww-btn ww-btn--danger" [disabled]="!rj.enabled || busy()" [attr.aria-describedby]="rj.why ? 'cr-why' : null" (click)="openAsk('reject')">{{ s.reject }}</button>
        }
        @if (sh.state === 'rejected') {
          @let rc = act('recount');
          <button type="button" class="ww-btn ww-btn--primary" [disabled]="!rc.enabled || busy()" [attr.aria-describedby]="rc.why ? 'cr-why' : null" (click)="recount()">{{ s.requestRecount }}</button>
        }
        @if (sh.state === 'approved') {
          @let po = act('post');
          <button type="button" class="ww-btn ww-btn--primary" [disabled]="!po.enabled || busy()" [attr.aria-describedby]="po.why ? 'cr-why' : null" (click)="post()">{{ s.post }}</button>
        }
        @if (sh.allowedActions.includes('cancel')) { <button type="button" class="ww-btn" [disabled]="busy()" (click)="openAsk('cancel')">{{ s.cancel }}</button> }
        @if (why(); as w) { <p class="cr-why" id="cr-why">{{ w }}</p> }
      </div>

      @if (asking(); as a) {
        <ww-wo-dialog [heading]="fmtText(a === 'reject' ? s.rejectTitle : s.cancelTitle, { number: sh.number })" [intro]="a === 'reject' ? s.rejectIntro : ''" (dismissed)="closeAsk()">
          <form class="ww-form cr-dlg" [attr.data-ww-form]="a === 'reject' ? f.countReject : f.countCancel" (submit)="$event.preventDefault(); a === 'reject' ? reject() : cancel()" novalidate>
            @if (dlgError(); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
            <div class="ww-field" [class.is-invalid]="!!errs()['reason']"><label for="cr-reason">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="cr-reason" name="reason" rows="3" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
                [attr.aria-invalid]="errs()['reason'] ? 'true' : null" [attr.aria-describedby]="errs()['reason'] ? 'cr-reason-e' : null"></textarea>
              @if (errs()['reason']) { <span class="ww-error" id="cr-reason-e">{{ errs()['reason'] }}</span> }</div>
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="closeAsk()">{{ a === 'reject' ? c.cancel : s.keep }}</button>
              <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ a === 'reject' ? s.rejectSave : s.cancelSave }}</button></div>
          </form>
        </ww-wo-dialog>
      }
    } @else { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div> }
  `,
})
export class CntReview implements OnInit {
  readonly s = p4.review;
  readonly cs = p4.counts;
  readonly c = p4.common;
  readonly st = p4.countStates;
  readonly f = INVENTORY_FORMS;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);
  private readonly title = inject(Title);
  private readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id') ?? '';
  private readonly attempt = new OpAttempt();

  readonly sheet = signal<CountSheetView | null>(null);
  /** The variance lines (null: the caller counted on the sheet, or it is not submitted yet). */
  readonly review = signal<CountReviewLine[] | null>(null);
  readonly recountRule = signal(false);
  readonly loadError = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly done = signal<string | null>(null);
  readonly busy = signal(false);
  readonly errs = signal<Record<string, string>>({});
  readonly sel = signal<Record<string, boolean>>({});
  readonly waive = signal('');
  readonly forceWaive = signal(false);
  readonly asking = signal<Ask>(null);
  readonly reason = signal('');
  readonly dlgError = signal<string | null>(null);
  /** The unit scales by code (quantities show in their unit's precision). */
  readonly scales = signal<Record<string, number>>({});

  readonly counterLines = computed(() => (this.sheet()?.lines ?? []).filter((l) => l.current).map(counterLine));
  readonly hasValue = computed(() => (this.review() ?? []).some((l) => typeof l.varianceValueUsd === 'number'));
  readonly rejectable = computed(() => this.sheet()?.state === 'submitted' && !!this.sheet()?.allowedActions.includes('reject'));
  readonly waiveShown = computed(() => this.sheet()?.state === 'submitted' && !!this.sheet()?.allowedActions.includes('approve')
    && (this.forceWaive() || needsWaive(this.review() ?? [], this.recountRule())));
  /** The reason under the disabled decision of this state, if any. */
  readonly why = computed(() => {
    const sh = this.sheet();
    if (!sh) return null;
    const a = sh.state === 'submitted' ? 'approve' : sh.state === 'approved' ? 'post' : sh.state === 'rejected' ? 'recount' : null;
    return a ? actionState(sh, a).why : null;
  });

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void unitScales(this.api).then((m) => this.scales.set(m));
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.apply(await this.api.get<CountReviewView | CountSheetView>(`/inventory/counts/${this.id}/review`));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  private apply(body: CountReviewView | CountSheetView): void {
    const r = readReview(body);
    this.sheet.set(r.sheet);
    this.review.set(r.reviewLines);
    this.recountRule.set(r.recountOverThreshold);
  }

  act = (a: string) => {
    const sh = this.sheet();
    return sh ? actionState(sh, a) : { enabled: false, why: null };
  };

  pick(id: string, on: boolean): void {
    this.sel.set({ ...this.sel(), [id]: on });
  }

  private selected = () => Object.entries(this.sel()).filter(([, on]) => on).map(([id]) => id);

  /** A decision; every one answers the sheet view, so the variance view is read again afterwards. */
  private async decide(url: string, body: unknown, done: string): Promise<boolean> {
    if (this.busy()) return false;
    this.busy.set(true);
    this.failure.set(null);
    this.dlgError.set(null);
    try {
      await this.op.post<CountSheetView>(url, body, this.attempt.op({ url, body }));
      this.attempt.done();
      this.toast.show(done);
      this.done.set(done);
      this.sel.set({});
      await this.load();
      return true;
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      if (codeOf(x) === 'recount_required') this.forceWaive.set(true);
      const m = x.status === 412 ? this.c.conflict : messageOf(x, this.s.failed);
      if (this.asking()) this.dlgError.set(m);
      else this.failure.set(m);
      return false;
    } finally {
      this.busy.set(false);
    }
  }

  async approve(): Promise<void> {
    const sh = this.sheet();
    if (!sh) return;
    const note = this.waive().trim();
    if (this.waiveShown() && (note.length < 3 || note.length > 500)) {
      this.errs.set({ waive: this.s.waiveRequired });
      return;
    }
    this.errs.set({});
    await this.decide(`/inventory/counts/${sh.id}/approve`, { waiveNote: note || null }, fmt(this.s.approved, { number: sh.number }));
  }

  async recount(): Promise<void> {
    const sh = this.sheet();
    if (sh) await this.decide(`/inventory/counts/${sh.id}/recount`, {}, fmt(this.s.recounted, { number: sh.number }));
  }

  async post(): Promise<void> {
    const sh = this.sheet();
    if (sh) await this.decide(`/inventory/counts/${sh.id}/post`, {}, fmt(this.s.posted, { number: sh.number }));
  }

  openAsk(a: Ask): void {
    this.errs.set({});
    this.dlgError.set(null);
    this.reason.set('');
    this.asking.set(a);
  }

  closeAsk(): void {
    this.dirty.clear(this.asking() === 'reject' ? this.f.countReject : this.f.countCancel);
    this.asking.set(null);
  }

  private reasonOk(): string | null {
    const r = this.reason().trim();
    if (r.length < 3 || r.length > 500) {
      this.errs.set({ reason: this.c.reasonRequired });
      return null;
    }
    return r;
  }

  async reject(): Promise<void> {
    const sh = this.sheet();
    const reason = this.reasonOk();
    if (!sh || reason === null) return;
    if (await this.decide(`/inventory/counts/${sh.id}/reject`, { reason, recountLineIds: this.selected() }, fmt(this.s.rejected, { number: sh.number }))) this.closeAsk();
  }

  async cancel(): Promise<void> {
    const sh = this.sheet();
    const reason = this.reasonOk();
    if (!sh || reason === null) return;
    if (await this.decide(`/inventory/counts/${sh.id}/cancel`, { reason }, fmt(this.s.cancelled, { number: sh.number }))) this.closeAsk();
  }

  tierWord = (k: string) => p4.tiers[k] ?? k;
  num = (n: number | null | undefined, unit?: string | null) => (typeof n === 'number' ? qtyIn(n, unit ? this.scales()[unit] : null) : this.c.dash);
  unitOf = (lineId: string) => this.sheet()?.lines.find((l) => l.id === lineId)?.unitCode ?? null;
  money = (n: number) => n.toFixed(2);
  fmtText = (t: string, v: Record<string, string | number | null | undefined>) => fmt(t, v);
}
