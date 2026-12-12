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
import { OpAttempt, codeOf, decimal, messageOf } from '../parts/parts-models';
import { PURCHASING_FORMS, RequisitionView, approveState, money, price, qtyText } from './pur-models';
import { pur } from './pur-strings';

/**
 * scr-req-approve (/purchasing/requisitions/:id/approve; INV-23, PUR s.5.5-5.6): the requisition with its lines and an "Approved quantity" per
 * line. Approve (enabled only when the server's decision.canDecide is true; otherwise disabled with the reason text, "You raised this
 * requisition" for the requester), Change quantities (a reason; only quantities and removals) and Reject (a reason). Related requisitions in
 * the window need "I have seen the related requisitions". The amount sent with Approve is the one shown (a stale amount is refused 409).
 */
@Component({
  selector: 'ww-req-approve',
  imports: [RouterLink, StateBanner, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    .pur-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-start;margin-top:var(--ww-s3)}
    .pur-why{font-size:13px;color:var(--ww-mid);margin:4px 0 0;max-width:360px}
    .pur-facts{display:grid;grid-template-columns:repeat(auto-fill,minmax(180px,1fr));gap:var(--ww-s3)}.pur-facts dt{font-size:13px;color:var(--ww-mid)}.pur-facts dd{margin:0;font-weight:600;overflow-wrap:anywhere}
    .pur-qty{width:7rem;max-width:100%;box-sizing:border-box}
    .pur-dlg .ww-textarea,.pur-note .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}
    td{overflow-wrap:anywhere}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/purchasing/requisitions">{{ rl.title }}</a></li><li aria-current="page">{{ v()?.number ?? '' }}</li></ol></nav>
    @if (loadError(); as e) { <ww-state [error]="e" [what]="rq.what" (retry)="load()" /> }
    @else if (v(); as rv) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ fmtText(s.title, { number: rv.number }) }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
        <div><a class="ww-btn" [routerLink]="['/purchasing/requisitions', rv.id]">{{ s.open }}</a></div></div>
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.failed }}</h2><p>{{ f }}</p></div></div> }
      @if (done(); as d) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ d }}</p></div> }
      <dl class="pur-facts">
        <div><dt>{{ rl.state }}</dt><dd>{{ st[rv.state] ?? rv.state }}</dd></div>
        <div><dt>{{ rl.kind }}</dt><dd>{{ kinds[rv.kind] ?? rv.kind }}</dd></div>
        <div><dt>{{ rl.requester }}</dt><dd>{{ rv.requesterName ?? c.dash }}</dd></div>
        <div><dt>{{ rq.vendor }}</dt><dd>{{ rv.vendorName ?? c.dash }}</dd></div>
        <div><dt>{{ rq.site }}</dt><dd>{{ rv.siteName ?? c.dash }}</dd></div>
        @if (rv.workOrderNumber) { <div><dt>{{ rq.workOrder }}</dt><dd class="ww-mono">{{ rv.workOrderNumber }}</dd></div> }
        @if (money(rv.totalUsd)) { <div><dt>{{ rl.total }}</dt><dd class="ww-num">{{ money(rv.totalUsd) }}</dd></div> }
        @if (rv.justification) { <div><dt>{{ rq.justification }}</dt><dd>{{ rv.justification }}</dd></div> }
      </dl>
      <form class="ww-form" [attr.data-ww-form]="f.approve" (submit)="$event.preventDefault(); approve()" novalidate>
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ rq.linesTitle }}</caption>
          <thead><tr><th scope="col">#</th><th scope="col">{{ rq.part }}</th><th scope="col">{{ rq.description }}</th><th scope="col" class="ww-r">{{ rq.quantity }}</th>
            <th scope="col" class="ww-r">{{ rq.price }}</th><th scope="col" class="ww-r">{{ rq.lineTotal }}</th>@if (canDecide()) { <th scope="col">{{ s.change }}</th> }</tr></thead>
          <tbody>@for (l of live(); track l.id) {
            <tr><td>{{ l.lineNo }}</td><td class="ww-mono">{{ l.partNumber ?? c.dash }}</td><td>{{ l.description }}</td><td class="ww-r ww-num">{{ q(l.quantity) }}</td>
              <td class="ww-r ww-num">{{ unit(l.estimatedUnitPriceUsd) }}</td><td class="ww-r ww-num">{{ money(l.lineTotalUsd) }}</td>
              @if (canDecide()) {
                <td><label class="ww-sr" [for]="'ap-q-' + l.id">{{ fmtText(s.approvedQty, { n: l.lineNo }) }}</label>
                  <input class="ww-input ww-num pur-qty" [id]="'ap-q-' + l.id" name="quantity" inputmode="decimal" [value]="qtys()[l.id] ?? ''" (input)="setQty(l.id, $any($event.target).value)"></td>
              }</tr>
          }</tbody></table></div>
        @if (rv.decision.split.count > 0) {
          <div class="ww-banner ww-banner--hold" role="note"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><div>
            <p>{{ fmtText(s.split, { n: rv.decision.split.count, total: money(rv.decision.split.totalUsd) }) }}</p>
            @if (rv.decision.split.acknowledgeRequired) {
              <label class="ww-check" for="ap-split"><input type="checkbox" id="ap-split" name="splitAcknowledged" [checked]="splitAck()" (change)="splitAck.set($any($event.target).checked)"
                [attr.aria-describedby]="errs()['split'] ? 'ap-split-e' : null"> {{ s.splitAck }}</label>
              @if (errs()['split']) { <span class="ww-error" id="ap-split-e">{{ errs()['split'] }}</span> }
            }</div></div>
        }
        @if (askInsurance()) {
          <div class="ww-field pur-note" [class.is-invalid]="!!errs()['insurance']"><label for="ap-ins">{{ rq.insuranceReason }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-textarea" id="ap-ins" name="insuranceOverrideReason" rows="2" maxlength="500" [value]="insurance()" (input)="insurance.set($any($event.target).value)"
              [attr.aria-invalid]="errs()['insurance'] ? 'true' : null" [attr.aria-describedby]="errs()['insurance'] ? 'ap-ins-e' : null"></textarea>
            @if (errs()['insurance']) { <span class="ww-error" id="ap-ins-e">{{ errs()['insurance'] }}</span> }</div>
        }
        @if (canDecide()) {
          <div class="ww-field pur-note" [class.is-invalid]="!!errs()['note']"><label for="ap-note">{{ s.note }} <span class="ww-req">{{ c.opt }}</span></label>
            <textarea class="ww-textarea" id="ap-note" name="reason" rows="2" maxlength="500" [value]="note()" (input)="note.set($any($event.target).value)"
              [attr.aria-invalid]="errs()['note'] ? 'true' : null" [attr.aria-describedby]="errs()['note'] ? 'ap-note-e' : null"></textarea>
            @if (errs()['note']) { <span class="ww-error" id="ap-note-e">{{ errs()['note'] }}</span> }</div>
        }
        <div class="pur-acts">
          @let a = approveCtl();
          <div><button type="submit" class="ww-btn ww-btn--primary" [disabled]="!a.enabled || busy()" [attr.aria-describedby]="a.why ? 'ap-why' : null">{{ s.approve }}</button>
            @if (a.why) { <p class="pur-why" id="ap-why">{{ a.why }}</p> }</div>
          @if (canDecide()) {
            <button type="button" class="ww-btn" [disabled]="busy()" (click)="change()">{{ s.change }}</button>
            <button type="button" class="ww-btn ww-btn--danger" [disabled]="busy()" (click)="openReject()">{{ s.reject }}</button>
          }
        </div>
      </form>

      @if (rejecting()) {
        <ww-wo-dialog [heading]="fmtText(s.rejectTitle, { number: rv.number })" (dismissed)="closeReject()">
          <form class="ww-form pur-dlg" [attr.data-ww-form]="f.reject" (submit)="$event.preventDefault(); reject()" novalidate>
            @if (dlgError(); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
            <div class="ww-field" [class.is-invalid]="!!errs()['reason']"><label for="ap-rr">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="ap-rr" name="reason" rows="3" maxlength="500" [value]="rejectReason()" (input)="rejectReason.set($any($event.target).value)"
                [attr.aria-invalid]="errs()['reason'] ? 'true' : null" [attr.aria-describedby]="errs()['reason'] ? 'ap-rr-e' : null"></textarea>
              @if (errs()['reason']) { <span class="ww-error" id="ap-rr-e">{{ errs()['reason'] }}</span> }</div>
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="closeReject()">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ s.rejectSave }}</button></div>
          </form>
        </ww-wo-dialog>
      }
    } @else { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div> }
  `,
})
export class ReqApprove implements OnInit {
  readonly s = pur.approve;
  readonly rq = pur.requisition;
  readonly rl = pur.requisitions;
  readonly c = pur.common;
  readonly st = pur.reqStates;
  readonly kinds = pur.reqKinds;
  readonly f = PURCHASING_FORMS;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);
  private readonly title = inject(Title);
  private readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id') ?? '';
  private readonly attempt = new OpAttempt();

  readonly v = signal<RequisitionView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly done = signal<string | null>(null);
  readonly errs = signal<Record<string, string>>({});
  readonly busy = signal(false);
  readonly qtys = signal<Record<string, string>>({});
  readonly note = signal('');
  readonly splitAck = signal(false);
  readonly askInsurance = signal(false);
  readonly insurance = signal('');
  readonly rejecting = signal(false);
  readonly rejectReason = signal('');
  readonly dlgError = signal<string | null>(null);

  readonly live = computed(() => (this.v()?.lines ?? []).filter((l) => !l.removed));
  readonly canDecide = computed(() => !!this.v()?.decision.canDecide && this.v()?.state === 'submitted');
  readonly approveCtl = computed(() => {
    const rv = this.v();
    const a = approveState(rv?.decision);
    // Run 6 R4b (CO-R6-7 item 7): the server says why Approve cannot be sent (approve needs rowVersion and amountUsd); never a null amount
    // (an older server without the field: the same rule from the amount it sent, K321 fallback pattern)
    const blocked = rv?.approveBlockedReason !== undefined ? rv.approveBlockedReason : rv && typeof rv.totalUsd !== 'number' ? 'amount_unavailable' : null;
    if (a.enabled && blocked) return { enabled: false, why: pur.decisionReasons[blocked] ?? pur.decisionReasons['amount_unavailable'] };
    return a;
  });

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      const rv = await this.api.get<RequisitionView>(`/purchasing/requisitions/${this.id}`);
      this.v.set(rv);
      this.qtys.set(Object.fromEntries(rv.lines.map((l) => [l.id, String(l.quantity)])));
      this.askInsurance.set(rv.vendorInsuranceStatus === 'expired' || rv.vendorInsuranceStatus === 'none');
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  setQty(id: string, value: string): void {
    this.qtys.set({ ...this.qtys(), [id]: value });
  }

  private insuranceOk(): string | null | false {
    if (!this.askInsurance()) return null;
    const r = this.insurance().trim();
    if (r.length < 3 || r.length > 500) {
      this.errs.set({ ...this.errs(), insurance: this.c.reasonRequired });
      return false;
    }
    return r;
  }

  private async post(url: string, body: unknown, done: string): Promise<boolean> {
    if (this.busy()) return false;
    this.busy.set(true);
    this.failure.set(null);
    this.dlgError.set(null);
    try {
      const res = await this.op.post<RequisitionView>(url, body, this.attempt.op({ url, body }));
      this.attempt.done();
      this.dirty.clear(this.f.approve);
      this.toast.show(done);
      this.done.set(done);
      if (res && typeof res === 'object' && 'decision' in res) this.v.set(res);
      else await this.load();
      return true;
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      if (codeOf(x) === 'insurance_reason_required') this.askInsurance.set(true);
      const m = x.status === 412 ? this.c.conflict : messageOf(x, this.s.failed);
      if (this.rejecting()) this.dlgError.set(m);
      else this.failure.set(m);
      return false;
    } finally {
      this.busy.set(false);
    }
  }

  async approve(): Promise<void> {
    const rv = this.v();
    if (!rv || !this.approveCtl().enabled || typeof rv.totalUsd !== 'number') return;
    this.errs.set({});
    if (rv.decision.split.acknowledgeRequired && !this.splitAck()) {
      this.errs.set({ split: this.s.splitRequired });
      return;
    }
    const ins = this.insuranceOk();
    if (ins === false) return;
    await this.post(`/purchasing/requisitions/${rv.id}/approve`, { splitAcknowledged: this.splitAck(), rowVersion: rv.rowVersion, amountUsd: rv.totalUsd, insuranceOverrideReason: ins },
      fmt(this.s.approved, { number: rv.number }));
  }

  /** Change quantities: the lines whose approved quantity differs (0 removes the line), with a reason. */
  async change(): Promise<void> {
    const rv = this.v();
    if (!rv) return;
    const lines: { lineId: string; quantity: number | null; remove: boolean }[] = [];
    for (const l of this.live()) {
      const n = decimal(this.qtys()[l.id] ?? '');
      if (n === 'bad' || (typeof n === 'number' && n < 0)) {
        this.errs.set({ note: pur.requisition.qtyBad });
        return;
      }
      if (n === null || n === 0) lines.push({ lineId: l.id, quantity: null, remove: true });
      else if (n !== l.quantity) lines.push({ lineId: l.id, quantity: n, remove: false });
    }
    const reason = this.note().trim();
    const e: Record<string, string> = {};
    if (!lines.length) e['note'] = this.s.noChange;
    else if (reason.length < 3 || reason.length > 500) e['note'] = this.c.reasonRequired;
    this.errs.set(e);
    if (Object.keys(e).length) return;
    await this.post(`/purchasing/requisitions/${rv.id}/change`, { reason, lines, rowVersion: rv.rowVersion }, fmt(this.s.changed, { number: rv.number }));
  }

  openReject(): void {
    this.errs.set({});
    this.rejectReason.set('');
    this.dlgError.set(null);
    this.rejecting.set(true);
  }

  closeReject(): void {
    this.dirty.clear(this.f.reject);
    this.rejecting.set(false);
  }

  async reject(): Promise<void> {
    const rv = this.v();
    const reason = this.rejectReason().trim();
    if (!rv) return;
    if (reason.length < 3 || reason.length > 300) {
      this.errs.set({ reason: this.c.reasonRequired });
      return;
    }
    if (await this.post(`/purchasing/requisitions/${rv.id}/reject`, { reason }, fmt(this.s.rejected, { number: rv.number }))) this.closeReject();
  }

  money = (n: number | null | undefined) => money(n);
  unit = (n: number | null | undefined) => price(n);
  q = (n: number) => qtyText(n);
  fmtText = (t: string, v: Record<string, string | number | null | undefined>) => fmt(t, v);
}
