import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { OpApi } from '../work-orders/op-api';
import { WoDialog } from '../work-orders/dialog';
import {
  BinStockRow, INVENTORY_FORMS, LedgerRow, ListValue, LocationView, OpAttempt, OtherBin, PartListRow, PartView, StockPostResult, codeOf, decimal,
  fieldErrors, inventoryLists, itemsOf, messageOf, postedOf, qty,
} from './parts-models';
import { prt } from './parts-strings';

type Mode = 'receive' | 'adjust' | 'scrap';
type Errors = Partial<Record<'partId' | 'binId' | 'quantity' | 'unitId' | 'reasonCodeId' | 'reasonText' | 'unitCostUsd' | 'overrideReason', string>>;
type Shortage = { binOnHand: number | null; otherBins: OtherBin[] };

/**
 * scr-stk-adjust (dialog over the ledger page and the part page's Stock by bin tab; INV-11, INV-12, INV-14; data-ww-form stk-adjust, and
 * stk-reverse for a reversal opened from a ledger row). Modes Receive without PO (inventory.receive), Adjust (signed quantity) and Scrap
 * (inventory.adjust): part, bin (open bins of the caller's sites with this part's on-hand), quantity and unit (the base unit or a conversion),
 * reason (the inventory reason list) and note, unit cost on a receipt only with work_orders.view_costs. Every post carries X-Client-Operation-Id;
 * a retry after a lost answer reuses it. A 409 insufficient_stock shows the bin's on hand and the other bins holding the part (from the server);
 * a person with inventory.override then gives an Override reason and uses Override and post; the server decides (negative_stock_not_allowed,
 * override_not_permitted). Nothing is re-derived here: the server owns every stock rule.
 */
@Component({
  selector: 'ww-stk-adjust',
  imports: [WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .stk-adjust{min-width:0;max-width:100%;overflow-wrap:anywhere}
    .stk-adjust .ww-input,.stk-adjust .ww-select,.stk-adjust .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}
    .stk-modes{border:0;padding:0;margin:0 0 var(--ww-s3)}.stk-modes legend{font-weight:600;margin-bottom:var(--ww-s1)}
    .stk-row{display:flex;flex-wrap:wrap;gap:var(--ww-s3)}.stk-row > .ww-field{flex:1 1 140px;min-width:0}
    .stk-why{font-size:13px;color:var(--ww-mid);margin:4px 0 0}
  `],
  template: `
    @if (reverse(); as r) {
      <ww-wo-dialog [heading]="a.reverseTitle" [intro]="a.reverseIntro" (dismissed)="dismiss(reverseKey)">
        <form class="ww-form stk-adjust" [attr.data-ww-form]="reverseKey" (submit)="$event.preventDefault(); postReverse(r)" novalidate>
          <p>{{ fmtText(a.original, { kind: kindWord(r.kind), q: q(r.quantityBase), unit: r.unitCode, part: r.partNumber, room: r.storeroomCode, bin: r.binCode, at: when(r.recordedAt) }) }}</p>
          @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ a.reverseFailed }}</h2><p>{{ f }}</p></div></div> }
          @if (reasons().length) {
            <div class="ww-field" [class.is-invalid]="!!errors().reasonCodeId"><label for="stk-rv-reason">{{ a.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="stk-rv-reason" name="reasonCodeId" (change)="reason.set($any($event.target).value)"
                [attr.aria-invalid]="errors().reasonCodeId ? 'true' : null" [attr.aria-describedby]="errors().reasonCodeId ? 'stk-rv-reason-e' : null">
                <option value="" [selected]="!reason()">{{ a.chooseReason }}</option>
                @for (v of reasons(); track v.id) { <option [value]="v.id" [selected]="reason() === v.id">{{ v.label }}</option> }
              </select>
              @if (errors().reasonCodeId; as m) { <span class="ww-error" id="stk-rv-reason-e">{{ m }}</span> }</div>
          }
          <div class="ww-field" [class.is-invalid]="!!errors().reasonText"><label for="stk-rv-note">{{ reasons().length ? a.note : a.reason }} <span class="ww-req">{{ reasons().length ? c.opt : c.req }}</span></label>
            <textarea class="ww-textarea" id="stk-rv-note" name="reasonText" rows="2" maxlength="520" [value]="note()" (input)="note.set($any($event.target).value)"
              [attr.aria-invalid]="errors().reasonText ? 'true' : null" [attr.aria-describedby]="errors().reasonText ? 'stk-rv-note-h stk-rv-note-e' : 'stk-rv-note-h'"></textarea>
            <span class="ww-hint" id="stk-rv-note-h">{{ a.noteOther }}</span>
            @if (errors().reasonText; as m) { <span class="ww-error" id="stk-rv-note-e">{{ m }}</span> }</div>
          <div class="ww-formfoot">
            <button type="button" class="ww-btn" (click)="dismiss(reverseKey)">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ a.reverseTitle }}</button>
          </div>
        </form>
      </ww-wo-dialog>
    } @else {
      <ww-wo-dialog [heading]="a.title" (dismissed)="dismiss(formKey)">
        <form class="ww-form stk-adjust" [attr.data-ww-form]="formKey" [attr.aria-label]="a.formLabel" (submit)="$event.preventDefault(); post(false)" novalidate>
          @let e = errors();
          @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ a.failed }}</h2><p>{{ f }}</p>
            @if (shortage(); as sh) {
              @if (sh.binOnHand !== null) { <p>{{ fmtText(a.insufficient, { q: q(sh.binOnHand) }) }}</p> }
              @if (sh.otherBins.length) { <p>{{ a.otherBins }}</p><ul>@for (o of sh.otherBins; track o.binId) { <li>{{ fmtText(a.otherBin, { room: o.storeroomCode ?? '', bin: o.binCode, q: q(o.onHand) }) }}</li> }</ul> }
              @else { <p>{{ a.noOtherBins }}</p> }
              @if (!canOverride) { <p>{{ a.overrideNeeded }}</p> }
            }</div></div> }
          <fieldset class="stk-modes"><legend>{{ a.mode }} <span class="ww-req">{{ c.req }}</span></legend>
            @for (m of modes; track m) {
              <label class="ww-radio" [for]="'stk-mode-' + m"><input type="radio" name="mode" [id]="'stk-mode-' + m" [value]="m" [checked]="mode() === m"
                [disabled]="!allowed(m)" (change)="setMode(m)"> {{ a.modes[m] }}</label>
            }
            @if (!allowed('receive') || !allowed('adjust')) { <p class="stk-why">{{ a.modeWhy }}</p> }
          </fieldset>
          <div class="ww-field" [class.is-invalid]="!!e.partId"><label for="stk-part">{{ a.part }} <span class="ww-req">{{ c.req }}</span></label>
            @if (partId(); as fixed) {
              <select class="ww-select" id="stk-part" name="partId" [disabled]="true"><option [value]="fixed" selected>{{ partLabel() }}</option></select>
            } @else {
              <select class="ww-select" id="stk-part" name="partId" (change)="choosePart($any($event.target).value)"
                [attr.aria-invalid]="e.partId ? 'true' : null" [attr.aria-describedby]="e.partId ? 'stk-part-e' : null">
                <option value="" [selected]="!chosenPart()">{{ a.choosePart }}</option>
                @for (p of parts(); track p.id) { <option [value]="p.id" [selected]="chosenPart() === p.id">{{ p.partNumber }} - {{ p.description }}</option> }
              </select>
            }
            @if (e.partId) { <span class="ww-error" id="stk-part-e">{{ e.partId }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e.binId"><label for="stk-bin">{{ a.bin }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="stk-bin" name="binId" (change)="bin.set($any($event.target).value)"
              [attr.aria-invalid]="e.binId ? 'true' : null" [attr.aria-describedby]="e.binId ? 'stk-bin-e' : null">
              <option value="" [selected]="!bin()">{{ a.chooseBin }}</option>
              @for (b of binOptions(); track b.id) { <option [value]="b.id" [selected]="bin() === b.id">{{ b.label }}</option> }
            </select>
            @if (e.binId) { <span class="ww-error" id="stk-bin-e">{{ e.binId }}</span> }</div>
          <div class="stk-row">
            <div class="ww-field" [class.is-invalid]="!!e.quantity"><label for="stk-qty">{{ a.quantity }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input ww-num" id="stk-qty" name="quantity" inputmode="decimal" [value]="quantity()" (input)="quantity.set($any($event.target).value)"
                [attr.aria-invalid]="e.quantity ? 'true' : null" [attr.aria-describedby]="e.quantity ? 'stk-qty-h stk-qty-e' : 'stk-qty-h'">
              <span class="ww-hint" id="stk-qty-h">{{ mode() === 'adjust' ? a.adjustHint : a.quantityHint }}</span>
              @if (e.quantity) { <span class="ww-error" id="stk-qty-e">{{ e.quantity }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!e.unitId"><label for="stk-unit">{{ a.unit }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="stk-unit" name="unitId" (change)="unit.set($any($event.target).value)"
                [attr.aria-invalid]="e.unitId ? 'true' : null" [attr.aria-describedby]="e.unitId ? 'stk-unit-e' : null">
                @for (u of unitOptions(); track u.id) { <option [value]="u.id" [selected]="unit() === u.id">{{ u.code }}</option> }
              </select>
              @if (e.unitId) { <span class="ww-error" id="stk-unit-e">{{ e.unitId }}</span> }</div>
          </div>
          @if (mode() === 'receive' && canSeeCosts) {
            <div class="ww-field" [class.is-invalid]="!!e.unitCostUsd"><label for="stk-cost">{{ a.unitCost }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input ww-num" id="stk-cost" name="unitCostUsd" inputmode="decimal" [value]="cost()" (input)="cost.set($any($event.target).value)"
                [attr.aria-invalid]="e.unitCostUsd ? 'true' : null" [attr.aria-describedby]="e.unitCostUsd ? 'stk-cost-h stk-cost-e' : 'stk-cost-h'">
              <span class="ww-hint" id="stk-cost-h">{{ a.unitCostHint }}</span>
              @if (e.unitCostUsd) { <span class="ww-error" id="stk-cost-e">{{ e.unitCostUsd }}</span> }</div>
          }
          @if (reasons().length) {
            <div class="ww-field" [class.is-invalid]="!!e.reasonCodeId"><label for="stk-reason">{{ a.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="stk-reason" name="reasonCodeId" (change)="reason.set($any($event.target).value)"
                [attr.aria-invalid]="e.reasonCodeId ? 'true' : null" [attr.aria-describedby]="e.reasonCodeId ? 'stk-reason-e' : null">
                <option value="" [selected]="!reason()">{{ a.chooseReason }}</option>
                @for (v of reasons(); track v.id) { <option [value]="v.id" [selected]="reason() === v.id">{{ v.label }}</option> }
              </select>
              @if (e.reasonCodeId) { <span class="ww-error" id="stk-reason-e">{{ e.reasonCodeId }}</span> }</div>
          }
          <div class="ww-field" [class.is-invalid]="!!e.reasonText"><label for="stk-note">{{ reasons().length ? a.note : a.reason }} <span class="ww-req">{{ reasons().length ? c.opt : c.req }}</span></label>
            <textarea class="ww-textarea" id="stk-note" name="reasonText" rows="2" maxlength="520" [value]="note()" (input)="note.set($any($event.target).value)"
              [attr.aria-invalid]="e.reasonText ? 'true' : null" [attr.aria-describedby]="e.reasonText ? 'stk-note-h stk-note-e' : 'stk-note-h'"></textarea>
            <span class="ww-hint" id="stk-note-h">{{ a.noteOther }}</span>
            @if (e.reasonText) { <span class="ww-error" id="stk-note-e">{{ e.reasonText }}</span> }</div>
          @if (shortage() && canOverride) {
            <div class="ww-field" [class.is-invalid]="!!e.overrideReason"><label for="stk-override">{{ a.overrideReason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="stk-override" name="overrideReason" rows="2" maxlength="520" [value]="overrideReason()" (input)="overrideReason.set($any($event.target).value)"
                [attr.aria-invalid]="e.overrideReason ? 'true' : null" [attr.aria-describedby]="e.overrideReason ? 'stk-override-h stk-override-e' : 'stk-override-h'"></textarea>
              <span class="ww-hint" id="stk-override-h">{{ a.overrideHint }}</span>
              @if (e.overrideReason) { <span class="ww-error" id="stk-override-e">{{ e.overrideReason }}</span> }</div>
          }
          <div class="ww-formfoot">
            <button type="button" class="ww-btn" (click)="dismiss(formKey)">{{ c.cancel }}</button>
            @if (shortage() && canOverride) { <button type="button" class="ww-btn ww-btn--danger" [disabled]="busy()" (click)="post(true)">{{ a.overridePost }}</button> }
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy() || !mode()">{{ a.post }}</button>
          </div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class StkAdjust implements OnInit {
  readonly a = prt.adjust;
  readonly c = prt.common;
  readonly formKey = INVENTORY_FORMS.adjust;
  readonly reverseKey = INVENTORY_FORMS.reverse;
  readonly modes: Mode[] = ['receive', 'adjust', 'scrap'];
  /** A fixed part (the part page); none = choose one (the ledger page). */
  readonly partId = input<string | null>(null);
  readonly binId = input<string | null>(null);
  /** A ledger row to reverse: the dialog shows the stk-reverse form instead. */
  readonly reverse = input<LedgerRow | null>(null);
  readonly done = output<StockPostResult>();
  readonly closed = output<void>();

  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  readonly canSeeCosts = this.session.can('work_orders.view_costs');
  readonly canOverride = this.session.can('inventory.override');
  private readonly attempt = new OpAttempt();

  readonly mode = signal<Mode | null>(null);
  readonly parts = signal<PartListRow[]>([]);
  readonly chosenPart = signal('');
  readonly part = signal<PartView | null>(null);
  readonly stock = signal<BinStockRow[]>([]);
  readonly locations = signal<LocationView[]>([]);
  readonly reasons = signal<ListValue[]>([]);
  readonly bin = signal('');
  readonly quantity = signal('');
  readonly unit = signal('');
  readonly cost = signal('');
  readonly reason = signal('');
  readonly note = signal('');
  readonly overrideReason = signal('');
  readonly errors = signal<Errors>({});
  readonly failure = signal<string | null>(null);
  readonly shortage = signal<Shortage | null>(null);
  readonly busy = signal(false);

  readonly partLabel = computed(() => {
    const p = this.part();
    return p ? `${p.partNumber} - ${p.description}` : this.partId() ?? '';
  });

  readonly binOptions = computed(() => {
    const rooms = new Map(this.locations().filter((l) => l.kind === 'storeroom').map((l) => [l.id, l]));
    const onHand = new Map(this.stock().map((s) => [s.binId, s.onHand]));
    return this.locations()
      .filter((l) => l.kind === 'bin' && l.status === 'active')
      .map((l) => ({ id: l.id, label: fmt(this.a.binOption, { room: rooms.get(l.parentId ?? '')?.code ?? '', bin: l.code, q: qty(onHand.get(l.id) ?? 0) }) }))
      .sort((x, y) => x.label.localeCompare(y.label));
  });

  readonly unitOptions = computed(() => {
    const p = this.part();
    if (!p) return [];
    return [{ id: p.baseUnitId, code: p.baseUnitCode }, ...p.conversions.filter((c) => !c.retired).map((c) => ({ id: c.unitId, code: c.unitCode }))];
  });

  ngOnInit(): void {
    this.mode.set(this.modes.find((m) => this.allowed(m)) ?? null);
    if (this.binId()) this.bin.set(this.binId()!);
    void inventoryLists(this.api).then((l) => this.reasons.set(l.reasons));
    if (this.reverse()) return;
    void this.api.get<unknown>('/inventory/locations').then((b) => this.locations.set(itemsOf<LocationView>(b)), () => undefined);
    if (this.partId()) void this.loadPart(this.partId()!);
    else void this.api.get<unknown>('/parts', { status: 'active' }).then((b) => this.parts.set(itemsOf<PartListRow>(b)), () => undefined);
  }

  allowed(m: Mode): boolean {
    return m === 'receive' ? this.session.can('inventory.receive') : this.session.can('inventory.adjust');
  }

  setMode(m: Mode): void {
    this.mode.set(m);
    this.shortage.set(null);
    this.failure.set(null);
  }

  choosePart(id: string): void {
    this.chosenPart.set(id);
    this.part.set(null);
    this.stock.set([]);
    this.unit.set('');
    if (id) void this.loadPart(id);
  }

  private async loadPart(id: string): Promise<void> {
    try {
      const [p, s] = await Promise.all([this.api.get<PartView>(`/parts/${id}`), this.api.get<unknown>(`/parts/${id}/stock`).catch(() => [])]);
      this.part.set(p);
      this.stock.set(itemsOf<BinStockRow>(s));
      if (!this.unit()) this.unit.set(p.baseUnitId);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.failure.set(messageOf(x, this.a.failed));
    }
  }

  dismiss(key: string): void {
    this.dirty.clear(key);
    this.closed.emit();
  }

  private reasonErrors(e: Errors): void {
    if (this.reasons().length) {
      if (!this.reason() && !this.note().trim()) e.reasonCodeId = this.a.reasonRequired;
    } else if (this.note().trim().length < 3) e.reasonText = this.a.reasonRequired;
    if (this.note().trim().length > 500) e.reasonText = this.c.reasonRequired;
  }

  private validate(withOverride: boolean): Errors {
    const e: Errors = {};
    const pid = this.partId() ?? this.chosenPart();
    if (!pid) e.partId = this.a.partRequired;
    if (!this.bin()) e.binId = this.a.binRequired;
    const n = decimal(this.quantity());
    if (n === null || n === 'bad' || n === 0) e.quantity = this.a.quantityBad;
    else if (this.mode() !== 'adjust' && n < 0) e.quantity = this.a.quantityPositive;
    const cost = decimal(this.cost());
    if (this.mode() === 'receive' && this.canSeeCosts && (cost === 'bad' || (typeof cost === 'number' && cost < 0))) e.unitCostUsd = this.a.costBad;
    this.reasonErrors(e);
    const ov = this.overrideReason().trim();
    if (withOverride && (ov.length < 3 || ov.length > 500)) e.overrideReason = this.a.overrideRequired;
    return e;
  }

  async post(withOverride: boolean): Promise<void> {
    const mode = this.mode();
    if (this.busy() || !mode) return;
    const e = this.validate(withOverride);
    this.errors.set(e);
    if (Object.keys(e).length) {
      setTimeout(() => (document.querySelector(`form[data-ww-form="${this.formKey}"] [aria-invalid="true"]`) as HTMLElement | null)?.focus());
      return;
    }
    const cost = decimal(this.cost());
    const body = {
      partId: this.partId() ?? this.chosenPart(), binId: this.bin(), quantity: decimal(this.quantity()) as number, unitId: this.unit() || null,
      unitCostUsd: mode === 'receive' && this.canSeeCosts && typeof cost === 'number' ? cost : null, expiresOn: null,
      reasonCodeId: this.reason() || null, reasonText: this.note().trim() || null, override: withOverride ? { reason: this.overrideReason().trim() } : null,
    };
    this.busy.set(true);
    this.failure.set(null);
    try {
      const res = postedOf(await this.op.post<unknown>(`/inventory/stock/${mode}`, body, this.attempt.op(body)));
      this.attempt.done();
      this.dirty.clear(this.formKey);
      const binLabel = this.binOptions().find((b) => b.id === body.binId)?.label.replace(/ \(.*\)$/, '') ?? '';
      this.toast.show(fmt(this.a.posted, { kind: this.a.modes[mode], part: this.part()?.partNumber ?? '', bin: binLabel, q: qty(res.balanceAfter) }));
      this.done.emit(res);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x) as Errors;
      if (Object.keys(fe).length) this.errors.set(fe);
      const b = (x.body && typeof x.body === 'object' ? x.body : {}) as Record<string, unknown>;
      if (codeOf(x) === 'insufficient_stock') {
        this.shortage.set({ binOnHand: typeof b['binOnHand'] === 'number' ? (b['binOnHand'] as number) : null, otherBins: Array.isArray(b['otherBins']) ? (b['otherBins'] as OtherBin[]) : [] });
      } else if (!withOverride) this.shortage.set(null);
      if (!Object.keys(fe).length || codeOf(x)) this.failure.set(x.status === 0 || x.status >= 500 ? `${messageOf(x, this.a.failed)} ${this.c.retryLost}` : messageOf(x, this.a.failed));
    } finally {
      this.busy.set(false);
    }
  }

  async postReverse(r: LedgerRow): Promise<void> {
    if (this.busy()) return;
    const e: Errors = {};
    this.reasonErrors(e);
    this.errors.set(e);
    if (Object.keys(e).length) return;
    const body = { reasonCodeId: this.reason() || null, reasonText: this.note().trim() || null };
    this.busy.set(true);
    this.failure.set(null);
    try {
      const res = postedOf(await this.op.post<unknown>(`/inventory/transactions/${r.id}/reverse`, body, this.attempt.op({ id: r.id, ...body })));
      this.attempt.done();
      this.dirty.clear(this.reverseKey);
      this.toast.show(this.a.reversedDone);
      this.done.emit(res);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x) as Errors;
      if (Object.keys(fe).length) this.errors.set(fe);
      this.failure.set(x.status === 0 || x.status >= 500 ? `${messageOf(x, this.a.reverseFailed)} ${this.c.retryLost}` : messageOf(x, this.a.reverseFailed));
    } finally {
      this.busy.set(false);
    }
  }

  q = (n: number) => qty(n);
  kindWord = (k: string) => prt.kinds[k] ?? k;
  fmtText = (t: string, v: Record<string, string | number | null | undefined>) => fmt(t, v);
  when = (iso: string) => {
    const zone = this.session.me()?.organization.defaultTimeZone ?? 'UTC';
    const t = new Date(iso);
    return Number.isNaN(t.getTime()) ? iso : `${t.toLocaleString('en-US', { dateStyle: 'medium', timeStyle: 'short', timeZone: zone })} (${zone})`;
  };
}
