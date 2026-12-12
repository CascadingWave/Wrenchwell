import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { OpAttempt, decimal, fieldErrors, messageOf } from '../parts/parts-models';
import { PURCHASING_FORMS, PurchaseOrderView, money } from './pur-models';
import { pur } from './pur-strings';

interface Row { lineId: string; lineNo: number; label: string; quantity: string; price: string; expected: string; hasPrice: boolean }

/**
 * scr-po-form (/purchasing/orders/:id/edit; ?revise=1 for a revision; INV-24, PUR s.6): a Draft order's expected date, notes and per line the
 * quantity, unit price and expected date (PUT, "Save draft"), or a revision of a Sent / Partially received order with a reason
 * ("Save revision n", POST revise with X-Client-Operation-Id). The server keeps the total within the approved requisition (409
 * exceeds_requisition_approval) and never below what was received (409 revision_below_received); its message is shown as sent.
 */
@Component({
  selector: 'ww-po-form',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .pur-form{min-width:0;max-width:100%}.pur-form .ww-input,.pur-form .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}
    .pur-line{border:1px solid var(--ww-border);border-radius:8px;padding:var(--ww-s3);margin:0 0 var(--ww-s3);min-width:0}.pur-line legend{font-weight:600;overflow-wrap:anywhere}
    .pur-row{display:flex;flex-wrap:wrap;gap:var(--ww-s3)}.pur-row > .ww-field{flex:1 1 160px;min-width:0}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/purchasing/orders">{{ ol.title }}</a></li><li aria-current="page">{{ v()?.number ?? '' }}</li></ol></nav>
    @if (loadError(); as e) { <ww-state [error]="e" [what]="o.what" (retry)="load()" /> }
    @else if (v(); as po) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ fmtText(revise ? s.titleRevise : s.titleEdit, { number: po.number }) }}</h1>
        @if (money(po.approvedTotalUsd)) { <p class="ww-sub">{{ fmtText(s.approvedLimit, { total: money(po.approvedTotalUsd) }) }}</p> }</div></div>
      <form class="ww-form pur-form" [attr.data-ww-form]="f.po" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); save()" novalidate>
        @if (failure(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ o.failed }}</h2><p>{{ m }}</p></div></div> }
        @let e = errs();
        @if (!revise) {
          <div class="pur-row">
            <div class="ww-field"><label for="pf-exp">{{ s.expected }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="pf-exp" name="expectedDate" type="date" [value]="expected()" (change)="expected.set($any($event.target).value)"></div>
          </div>
          <div class="ww-field"><label for="pf-notes">{{ s.notes }} <span class="ww-req">{{ c.opt }}</span></label>
            <textarea class="ww-textarea" id="pf-notes" name="notes" rows="2" maxlength="1000" [value]="notes()" (input)="notes.set($any($event.target).value)"></textarea></div>
        }
        @for (r of rows(); track r.lineId) {
          <fieldset class="pur-line"><legend>{{ r.lineNo }}. {{ r.label }}</legend>
            <div class="pur-row">
              <div class="ww-field" [class.is-invalid]="!!e[r.lineId + '.quantity']"><label [for]="'pf-q-' + r.lineId">{{ fmtText(s.quantity, { n: r.lineNo }) }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input ww-num" [id]="'pf-q-' + r.lineId" name="quantity" inputmode="decimal" [value]="r.quantity" (input)="set(r.lineId, 'quantity', $any($event.target).value)"
                  [attr.aria-invalid]="e[r.lineId + '.quantity'] ? 'true' : null" [attr.aria-describedby]="e[r.lineId + '.quantity'] ? 'pf-q-e-' + r.lineId : null">
                @if (e[r.lineId + '.quantity']) { <span class="ww-error" [id]="'pf-q-e-' + r.lineId">{{ e[r.lineId + '.quantity'] }}</span> }</div>
              @if (r.hasPrice) {
                <div class="ww-field" [class.is-invalid]="!!e[r.lineId + '.unitPriceUsd']"><label [for]="'pf-p-' + r.lineId">{{ fmtText(s.price, { n: r.lineNo }) }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input ww-num" [id]="'pf-p-' + r.lineId" name="unitPriceUsd" inputmode="decimal" [value]="r.price" (input)="set(r.lineId, 'price', $any($event.target).value)"
                    [attr.aria-invalid]="e[r.lineId + '.unitPriceUsd'] ? 'true' : null" [attr.aria-describedby]="e[r.lineId + '.unitPriceUsd'] ? 'pf-p-e-' + r.lineId : null">
                  @if (e[r.lineId + '.unitPriceUsd']) { <span class="ww-error" [id]="'pf-p-e-' + r.lineId">{{ e[r.lineId + '.unitPriceUsd'] }}</span> }</div>
              }
              <div class="ww-field"><label [for]="'pf-d-' + r.lineId">{{ fmtText(s.lineExpected, { n: r.lineNo }) }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" [id]="'pf-d-' + r.lineId" name="expectedDate" type="date" [value]="r.expected" (change)="set(r.lineId, 'expected', $any($event.target).value)"></div>
            </div>
          </fieldset>
        }
        @if (revise) {
          <div class="ww-field" [class.is-invalid]="!!e['reason']"><label for="pf-reason">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-textarea" id="pf-reason" name="reason" rows="2" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
              [attr.aria-invalid]="e['reason'] ? 'true' : null" [attr.aria-describedby]="e['reason'] ? 'pf-reason-e' : null"></textarea>
            @if (e['reason']) { <span class="ww-error" id="pf-reason-e">{{ e['reason'] }}</span> }</div>
        }
        <div class="ww-formfoot"><a class="ww-btn" [routerLink]="['/purchasing/orders', po.id]">{{ c.cancel }}</a>
          <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ saveLabel() }}</button></div>
      </form>
    } @else { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div> }
  `,
})
export class PoForm implements OnInit {
  readonly s = pur.poForm;
  readonly o = pur.order;
  readonly ol = pur.orders;
  readonly c = pur.common;
  readonly f = PURCHASING_FORMS;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly router = inject(Router);
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);
  private readonly title = inject(Title);
  private readonly route = inject(ActivatedRoute);
  private readonly id = this.route.snapshot.paramMap.get('id') ?? '';
  readonly revise = this.route.snapshot.queryParamMap.get('revise') === '1';
  private readonly attempt = new OpAttempt();

  readonly v = signal<PurchaseOrderView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly errs = signal<Record<string, string>>({});
  readonly busy = signal(false);
  readonly rows = signal<Row[]>([]);
  readonly expected = signal('');
  readonly notes = signal('');
  readonly reason = signal('');
  readonly saveLabel = computed(() => (this.revise ? fmt(this.s.saveRevision, { n: (this.v()?.revisionNo ?? 0) + 1 }) : this.s.saveDraft));

  ngOnInit(): void {
    this.title.setTitle(this.o.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      const po = await this.api.get<PurchaseOrderView>(`/purchasing/orders/${this.id}`);
      this.v.set(po);
      this.expected.set(po.expectedDate ?? '');
      this.notes.set(po.notes ?? '');
      this.rows.set(po.lines.filter((l) => !l.cancelled).map((l) => ({
        lineId: l.id, lineNo: l.lineNo, label: `${l.partNumber ?? ''} ${l.description}`.trim(), quantity: String(l.quantityOrdered),
        price: typeof l.unitPriceUsd === 'number' ? String(l.unitPriceUsd) : '', expected: l.expectedDate ?? '', hasPrice: typeof l.unitPriceUsd === 'number',
      })));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  set(lineId: string, field: 'quantity' | 'price' | 'expected', value: string): void {
    this.rows.set(this.rows().map((r) => (r.lineId === lineId ? { ...r, [field]: value } : r)));
  }

  async save(): Promise<void> {
    const po = this.v();
    if (!po || this.busy()) return;
    const e: Record<string, string> = {};
    const lines = this.rows().map((r) => {
      const q = decimal(r.quantity);
      const p = r.hasPrice ? decimal(r.price) : null;
      if (q === null || q === 'bad' || q <= 0) e[`${r.lineId}.quantity`] = this.s.qtyBad;
      if (r.hasPrice && (p === null || p === 'bad' || p < 0)) e[`${r.lineId}.unitPriceUsd`] = this.s.priceBad;
      return { lineId: r.lineId, quantity: typeof q === 'number' ? q : null, unitPriceUsd: typeof p === 'number' ? p : null, expectedDate: r.expected || null };
    });
    const reason = this.reason().trim();
    if (this.revise && (reason.length < 3 || reason.length > 500)) e['reason'] = this.c.reasonRequired;
    this.errs.set(e);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      if (this.revise) {
        const body = { reason, lines, rowVersion: po.rowVersion };
        await this.op.post(`/purchasing/orders/${po.id}/revise`, body, this.attempt.op(body));
        this.attempt.done();
        this.toast.show(fmt(this.s.revised, { number: po.number }));
      } else {
        await this.api.put(`/purchasing/orders/${po.id}`, { expectedDate: this.expected() || null, notes: this.notes().trim() || null, lines, rowVersion: po.rowVersion });
        this.toast.show(fmt(this.s.saved, { number: po.number }));
      }
      this.dirty.clear(this.f.po);
      void this.router.navigate(['/purchasing/orders', po.id]);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x);
      if (fe['reason']) this.errs.set({ reason: fe['reason'] });
      this.failure.set(x.status === 412 ? this.c.conflict : messageOf(x, this.o.failed));
    } finally {
      this.busy.set(false);
    }
  }

  money = (n: number | null | undefined) => money(n);
  fmtText = (t: string, v: Record<string, string | number | null | undefined>) => fmt(t, v);
}
