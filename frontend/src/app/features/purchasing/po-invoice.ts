import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { OpAttempt, codeOf, fieldErrors, messageOf } from '../parts/parts-models';
import { INVOICE_KINDS, InvoiceKind, PURCHASING_FORMS, PurchaseOrderView, RecordInvoiceBody, VendorInvoiceView, invoiceTotal, money } from './pur-models';
import { pur } from './pur-strings';

type Row = { kind: InvoiceKind; description: string; amount: string };

/**
 * Run 16 R2 (INV-25d; spec 4.1, 4.2, 4.6; RC5, RC6): record a vendor invoice against a purchase order (/purchasing/orders/:id/invoices/new).
 * Header fields, a lines grid (kind, description, amount) with a live total, or "Enter one amount instead" (amount plus tax); the server computes
 * the stored totals (no total is sent). Recording is JSON; the optional document is a second request (form field "file"). A failed upload is
 * reported plainly while the invoice stays recorded: saving again only retries the upload, never a second record. Both POSTs carry
 * X-Client-Operation-Id. Information only: nothing is matched or paid.
 */
@Component({
  selector: 'ww-po-invoice',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .inv-grid{display:grid;grid-template-columns:minmax(110px,140px) minmax(160px,1fr) minmax(110px,150px) auto;gap:var(--ww-s2);align-items:end;margin-bottom:var(--ww-s2)}
    .inv-grid .ww-input,.inv-grid .ww-select{width:100%;box-sizing:border-box}
    .inv-head{display:grid;grid-template-columns:repeat(auto-fill,minmax(200px,1fr));gap:var(--ww-s3)}
    .inv-total{font-weight:600;margin:var(--ww-s3) 0}
    @media (max-width:600px){.inv-grid{grid-template-columns:1fr 1fr}}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/purchasing/orders">{{ ol.title }}</a></li>
      <li><a [routerLink]="['/purchasing/orders', id]">{{ po()?.number ?? '' }}</a></li><li aria-current="page">{{ s.save }}</li></ol></nav>
    @if (loadError(); as e) { <ww-state [error]="e" [what]="ol.title" (retry)="load()" /> }
    @else {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ text(s.title, { number: po()?.number ?? '' }) }}</h1><p class="ww-sub">{{ iv.note }}</p></div></div>
      @if (uploadFailed()) {
        <div class="ww-banner ww-banner--hold" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><div><p>{{ s.uploadFailed }}</p>
          <p><a [routerLink]="['/purchasing/orders', id]">{{ c.back }}</a></p></div></div>
      }
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ iv.failed }}</h2><p>{{ f }}</p></div></div> }
      <form class="ww-form" [attr.data-ww-form]="key" (submit)="$event.preventDefault(); save()" novalidate>
        <div class="inv-head">
          <div class="ww-field" [class.is-invalid]="!!errs()['invoiceNumber']"><label for="inv-number">{{ s.number }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="inv-number" [disabled]="locked()" name="invoiceNumber" maxlength="60" autocomplete="off" [value]="number()" (input)="number.set($any($event.target).value)"
              [attr.aria-invalid]="errs()['invoiceNumber'] ? 'true' : null" [attr.aria-describedby]="errs()['invoiceNumber'] ? 'inv-number-e' : null">
            @if (errs()['invoiceNumber']) { <span class="ww-error" id="inv-number-e">{{ errs()['invoiceNumber'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!errs()['invoiceDate']"><label for="inv-date">{{ s.invoiceDate }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" type="date" id="inv-date" [disabled]="locked()" name="invoiceDate" [value]="date()" (input)="date.set($any($event.target).value)" (change)="date.set($any($event.target).value)"
              [attr.aria-invalid]="errs()['invoiceDate'] ? 'true' : null" [attr.aria-describedby]="errs()['invoiceDate'] ? 'inv-date-e' : null">
            @if (errs()['invoiceDate']) { <span class="ww-error" id="inv-date-e">{{ errs()['invoiceDate'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!errs()['receivedOn']"><label for="inv-received">{{ s.receivedOn }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" type="date" id="inv-received" [disabled]="locked()" name="receivedOn" [value]="receivedOn()" (input)="receivedOn.set($any($event.target).value)" (change)="receivedOn.set($any($event.target).value)"
              [attr.aria-invalid]="errs()['receivedOn'] ? 'true' : null" [attr.aria-describedby]="errs()['receivedOn'] ? 'inv-received-e' : null">
            @if (errs()['receivedOn']) { <span class="ww-error" id="inv-received-e">{{ errs()['receivedOn'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!errs()['dueDate']"><label for="inv-due">{{ s.dueDate }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" type="date" id="inv-due" [disabled]="locked()" name="dueDate" [value]="dueDate()" (input)="dueDate.set($any($event.target).value)" (change)="dueDate.set($any($event.target).value)"
              [attr.aria-invalid]="errs()['dueDate'] ? 'true' : null" [attr.aria-describedby]="errs()['dueDate'] ? 'inv-due-e' : null">
            @if (errs()['dueDate']) { <span class="ww-error" id="inv-due-e">{{ errs()['dueDate'] }}</span> }</div>
        </div>

        <div class="ww-field ww-check"><input type="checkbox" id="inv-one" [disabled]="locked()" name="oneAmount" [checked]="oneAmount()" (change)="oneAmount.set($any($event.target).checked)"><label for="inv-one">{{ s.oneAmount }}</label></div>
        @if (oneAmount()) {
          <div class="inv-head">
            <div class="ww-field" [class.is-invalid]="!!errs()['amountUsd']"><label for="inv-amount">{{ s.amount }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="inv-amount" [disabled]="locked()" name="amountUsd" inputmode="decimal" [value]="amount()" (input)="amount.set($any($event.target).value)"
                [attr.aria-invalid]="errs()['amountUsd'] ? 'true' : null" [attr.aria-describedby]="errs()['amountUsd'] ? 'inv-amount-e' : null">
              @if (errs()['amountUsd']) { <span class="ww-error" id="inv-amount-e">{{ errs()['amountUsd'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!errs()['taxUsd']"><label for="inv-tax">{{ s.taxAmount }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="inv-tax" [disabled]="locked()" name="taxUsd" inputmode="decimal" [value]="tax()" (input)="tax.set($any($event.target).value)"
                [attr.aria-invalid]="errs()['taxUsd'] ? 'true' : null" [attr.aria-describedby]="errs()['taxUsd'] ? 'inv-tax-e' : null">
              @if (errs()['taxUsd']) { <span class="ww-error" id="inv-tax-e">{{ errs()['taxUsd'] }}</span> }</div>
          </div>
        } @else {
          <fieldset class="ww-field"><legend>{{ s.lines }}</legend>
            @for (r of rows(); track $index; let i = $index) {
              <div class="inv-grid">
                <select class="ww-select" [attr.aria-label]="text(s.lineKind, { n: i + 1 })" [disabled]="locked()" [value]="r.kind" (change)="setRow(i, 'kind', $any($event.target).value)">
                  @for (k of kinds; track k) { <option [value]="k" [selected]="k === r.kind">{{ iv.kinds[k] }}</option> }</select>
                <input class="ww-input" maxlength="200" [attr.aria-label]="text(s.lineDescription, { n: i + 1 })" [disabled]="locked()" [value]="r.description" (input)="setRow(i, 'description', $any($event.target).value)"
                  [attr.aria-invalid]="errs()['lines[' + i + '].description'] ? 'true' : null">
                <input class="ww-input" inputmode="decimal" [attr.aria-label]="text(s.lineAmount, { n: i + 1 })" [disabled]="locked()" [value]="r.amount" (input)="setRow(i, 'amount', $any($event.target).value)"
                  [attr.aria-invalid]="errs()['lines[' + i + '].amountUsd'] ? 'true' : null">
                @if (rows().length > 1) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="text(s.removeLine, { n: i + 1 })" [disabled]="locked()" (click)="removeRow(i)">&#10005;</button> } @else { <span></span> }
              </div>
              @if (errs()['lines[' + i + '].description'] || errs()['lines[' + i + '].amountUsd'] || errs()['lines[' + i + '].kind']) {
                <p class="ww-error">{{ errs()['lines[' + i + '].description'] ?? errs()['lines[' + i + '].amountUsd'] ?? errs()['lines[' + i + '].kind'] }}</p>
              }
            }
            @if (errs()['lines']) { <p class="ww-error">{{ errs()['lines'] }}</p> }
            <button type="button" class="ww-btn ww-btn-sm" (click)="addRow()" [disabled]="locked()">{{ s.addLine }}</button>
          </fieldset>
        }
        <p class="inv-total" id="inv-total" aria-live="polite">{{ s.total }}: {{ money(total()) }} {{ c.usd }}</p>

        <div class="ww-field" [class.is-invalid]="!!errs()['note']"><label for="inv-note">{{ s.note }} <span class="ww-req">{{ c.opt }}</span></label>
          <textarea class="ww-textarea" id="inv-note" [disabled]="locked()" name="note" rows="2" maxlength="500" [value]="note()" (input)="note.set($any($event.target).value)"></textarea>
          @if (errs()['note']) { <span class="ww-error">{{ errs()['note'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="!!errs()['file']"><label for="inv-file">{{ s.file }} <span class="ww-req">{{ c.opt }}</span></label>
          @if (locked()) { <p class="ww-hint" role="status" data-testid="inv-recorded-locked">{{ s.lockedNotice }}</p> }
          <input type="file" id="inv-file" name="file" accept=".pdf,.png,.jpg,.jpeg,.csv,.txt" aria-describedby="inv-file-h" (change)="pick($any($event.target))">
          <span class="ww-hint" id="inv-file-h">{{ s.fileHint }}</span>
          @if (errs()['file']) { <span class="ww-error">{{ errs()['file'] }}</span> }</div>
        <div class="ww-formfoot"><a class="ww-btn" [routerLink]="['/purchasing/orders', id]">{{ c.cancel }}</a>
          <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button></div>
      </form>
    }
  `,
})
export class PoInvoice implements OnInit {
  readonly s = pur.invoices.form;
  readonly iv = pur.invoices;
  readonly ol = pur.orders;
  readonly c = pur.common;
  readonly kinds = INVOICE_KINDS;
  readonly key = PURCHASING_FORMS.invoice;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly router = inject(Router);
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);
  private readonly title = inject(Title);
  readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id') ?? '';
  private readonly recordAttempt = new OpAttempt();
  private readonly uploadAttempt = new OpAttempt();
  private file: File | null = null;

  readonly po = signal<PurchaseOrderView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly number = signal('');
  readonly date = signal('');
  readonly receivedOn = signal('');
  readonly dueDate = signal('');
  readonly note = signal('');
  readonly oneAmount = signal(false);
  readonly amount = signal('');
  readonly tax = signal('');
  readonly rows = signal<Row[]>([{ kind: 'goods', description: '', amount: '' }]);
  readonly errs = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly uploadFailed = signal(false);
  readonly busy = signal(false);
  /** The invoice once recorded: saving again only retries the document upload (RC6). */
  private readonly recorded = signal<VendorInvoiceView | null>(null);
  /** OR9: once recorded, the invoice fields are locked (saving again only retries the document); the file and the save stay usable. */
  readonly locked = computed(() => this.recorded() !== null);

  readonly total = computed(() =>
    this.oneAmount() ? invoiceTotal([{ amountUsd: num(this.amount()) }, { amountUsd: num(this.tax()) }]) : invoiceTotal(this.rows().map((r) => ({ amountUsd: num(r.amount) }))));

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.po.set(await this.api.get<PurchaseOrderView>(`/purchasing/orders/${this.id}`));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  setRow(i: number, k: keyof Row, value: string): void {
    this.rows.set(this.rows().map((r, j) => (j === i ? { ...r, [k]: value } : r)));
  }

  addRow(): void {
    this.rows.set([...this.rows(), { kind: 'goods', description: '', amount: '' }]);
  }

  removeRow(i: number): void {
    this.rows.set(this.rows().filter((_, j) => j !== i));
  }

  pick(input: HTMLInputElement): void {
    this.file = input.files && input.files.length ? input.files[0] : null;
  }

  private body(): RecordInvoiceBody | null {
    const e: Record<string, string> = {};
    const number = this.number().trim();
    if (!number) e['invoiceNumber'] = this.s.numberRequired;
    if (!this.date()) e['invoiceDate'] = this.s.dateRequired;
    const body: RecordInvoiceBody = {
      invoiceNumber: number, invoiceDate: this.date(), receivedOn: this.receivedOn() || null, dueDate: this.dueDate() || null, note: this.note().trim() || null,
    };
    if (this.oneAmount()) {
      const amount = num(this.amount());
      if (amount === null || !cents(amount)) e['amountUsd'] = this.s.amountBad;
      const tax = this.tax().trim() ? num(this.tax()) : null;
      if (this.tax().trim() && (tax === null || !cents(tax))) e['taxUsd'] = this.s.amountBad;
      body.amountUsd = amount;
      body.taxUsd = tax;
    } else {
      body.lines = this.rows().map((r, i) => {
        const amount = num(r.amount);
        if (!r.description.trim()) e[`lines[${i}].description`] = this.s.descriptionRequired;
        if (amount === null || !cents(amount)) e[`lines[${i}].amountUsd`] = this.s.amountBad;
        return { kind: r.kind, description: r.description.trim(), amountUsd: amount };
      });
    }
    this.errs.set(e);
    return Object.keys(e).length ? null : body;
  }

  async save(): Promise<void> {
    if (this.busy()) return;
    const done = this.recorded();
    if (done) {
      await this.upload(done);
      return;
    }

    const body = this.body();
    if (!body) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      const url = `/purchasing/orders/${this.id}/invoices`;
      const invoice = await this.op.post<VendorInvoiceView>(url, body, this.recordAttempt.op({ url, body }));
      this.recordAttempt.done();
      this.recorded.set(invoice);
      this.dirty.clear(this.key);
      this.toast.show(fmt(this.s.recorded, { number: invoice.invoiceNumber }));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.recordAttempt.done(x);
      const fields = fieldErrors(x);
      if (Object.keys(fields).length) this.errs.set(fields);
      const code = codeOf(x);
      this.failure.set(code && this.iv.errors[code] ? this.iv.errors[code] : messageOf(x, this.iv.failed));
      this.busy.set(false);
      return;
    }
    this.busy.set(false);
    await this.upload(this.recorded()!);
  }

  private async upload(invoice: VendorInvoiceView): Promise<void> {
    if (!this.file) {
      await this.router.navigate(['/purchasing/orders', this.id]);
      return;
    }
    this.busy.set(true);
    this.uploadFailed.set(false);
    try {
      const url = `/purchasing/orders/${this.id}/invoices/${invoice.id}/document`;
      await this.op.uploadWith(url, this.file, {}, this.uploadAttempt.op({ url, name: this.file.name, size: this.file.size }));
      this.uploadAttempt.done();
      await this.router.navigate(['/purchasing/orders', this.id]);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.uploadAttempt.done(x);
      this.uploadFailed.set(true);
      const fields = fieldErrors(x);
      if (fields['file']) this.errs.set({ file: fields['file'] });
    } finally {
      this.busy.set(false);
    }
  }

  text = (t: string, v: Record<string, string | number>) => fmt(t, v);
  money = (n: number) => money(n);
}

/** A typed amount as a number, or null when empty or not a number. */
function num(v: string): number | null {
  // OR13: plain digits with an optional point and up to 2 decimals (commas only as thousands separators, "1,234.50"); never an exponent,
  // a hexadecimal, a sign or a decimal comma ("1e3", "0x10", "+5", "1,5" are refused, not read as another figure)
  const t = v.trim();
  // OR39: ".5" and "5." are read as 0.50 and 5.00; a currency sign or any other character is the field error
  if (!/^(?:(?:\d{1,3}(?:,\d{3})+|\d+)(?:\.\d{0,2})?|\.\d{1,2})$/.test(t)) return null;
  const n = Number(t.replace(/,/g, ''));
  return Number.isFinite(n) ? n : null;
}

/** 0.00 or more with at most 2 decimals (the server refuses more; it never rounds). */
const cents = (n: number) => n >= 0 && Math.abs(Math.round(n * 100) - n * 100) < 1e-6;
