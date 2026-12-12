import { ChangeDetectionStrategy, Component, OnDestroy, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { fmt } from '../../core/i18n';
import { pk } from '../../core/strings/pack-records';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { WoDialog } from '../work-orders/dialog';
import { CLIENT_OPERATION_HEADER } from '../work-orders/client-id';
import { decimalError, messageOf, operationId } from '../pack-records/pack-models';
import { BinStockRow, itemsOf, qty } from './parts-models';
import { MatDialog } from '@angular/material/dialog';
import { withWarningReason } from './part-check-warning';

/** A pack transaction type of the organization (GET /inventory/transaction-types; PEN-18). */
export interface PackTransactionType {
  id: string;
  code: string;
  label: string;
  packCode: string;
  baseKind: string;
  targetKind: string;
  requiresReason: boolean;
  reversalAllowed: boolean;
}

interface AssetHit { id: string; tag: string; name: string; shortCode: string }

/** The stock route of a base kind (the verb of the base kind applies, PEN-18). */
const ROUTE_OF: Record<string, string> = { issue: '/inventory/stock/issue', receive: '/inventory/stock/receive', adjust: '/inventory/stock/adjust', scrap: '/inventory/stock/scrap' };

/** Run 9 R3-FIX X5: the verb of a base kind's stock route (InventoryEndpoints); a type is offered only to a holder of it. */
const VERB_OF: Record<string, string> = { issue: 'inventory.issue', receive: 'inventory.receive', adjust: 'inventory.adjust', scrap: 'inventory.adjust' };

/**
 * stk-pack (PEN-18; Functional Spec Pack enablement R2 sections 3.5 and 6): a stock movement of a pack transaction type, opened by the part
 * detail action "Pack transaction". Transaction type, bin (the part's bins), quantity (signed as stored), the appliance (the asset, when the
 * type targets one; a search list of matching assets) and the reason (when the type requires one). Posted through the base kind's stock route
 * with packTypeCode and X-Client-Operation-Id; the ledger row carries the type label and is reversed with the existing stk-reverse dialog.
 */
@Component({
  selector: 'ww-stk-pack',
  imports: [WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .stk-pack .ww-input,.stk-pack .ww-select,.stk-pack .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}
    .stk-hits{list-style:none;margin:4px 0 0;padding:0;border:1px solid var(--ww-border);border-radius:4px;max-height:200px;overflow:auto}
    .stk-hits li{padding:8px 12px;min-height:24px;cursor:pointer}.stk-hits li:hover,.stk-hits li:focus{background:var(--ww-surface-2, var(--ww-bg));outline:2px solid var(--ww-brand-dark)}
  `],
  template: `
    <ww-wo-dialog [heading]="s.title" [intro]="s.intro" (dismissed)="dismiss()">
      <form class="ww-form stk-pack" data-ww-form="stk-pack" (submit)="$event.preventDefault(); post()" novalidate>
        @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.failed }}</h2><p>{{ f }}</p></div></div> }
        @if (loaded() && types().length === 0) { <p class="ww-muted" role="status">{{ s.noTypes }}</p> }
        <div class="ww-field" [class.is-invalid]="err()['type']"><label for="stk-pk-type">{{ s.type }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="stk-pk-type" name="packTypeCode" [attr.aria-invalid]="err()['type'] ? 'true' : null" [attr.aria-describedby]="err()['type'] ? 'stk-pk-type-e' : null"
            (change)="typeCode.set($any($event.target).value)">
            <option value="" [selected]="!typeCode()">{{ s.chooseType }}</option>
            @for (t of types(); track t.code) { <option [value]="t.code" [selected]="typeCode() === t.code">{{ t.label }}</option> }
          </select>
          @if (err()['type']) { <span class="ww-error" id="stk-pk-type-e">{{ err()['type'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="err()['bin']"><label for="stk-pk-bin">{{ s.bin }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="stk-pk-bin" name="binId" [attr.aria-invalid]="err()['bin'] ? 'true' : null" (change)="binId.set($any($event.target).value)">
            <option value="" [selected]="!binId()">{{ s.chooseBin }}</option>
            @for (b of bins(); track b.binId) { <option [value]="b.binId" [selected]="binId() === b.binId">{{ b.storeroomCode }} / {{ b.binCode }} ({{ q(b.onHand) }})</option> }
          </select>
          @if (err()['bin']) { <span class="ww-error">{{ err()['bin'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="err()['quantity']"><label for="stk-pk-qty">{{ s.quantity }} <span class="ww-req">{{ c.req }}</span></label>
          <input class="ww-input ww-num" id="stk-pk-qty" name="quantity" inputmode="decimal" [value]="quantity()" aria-describedby="stk-pk-qty-h" [attr.aria-invalid]="err()['quantity'] ? 'true' : null"
            (input)="quantity.set($any($event.target).value)" /><span class="ww-hint" id="stk-pk-qty-h">{{ s.quantityHint }}</span>
          @if (err()['quantity']) { <span class="ww-error">{{ err()['quantity'] }}</span> }</div>
        @if (type()?.targetKind === 'asset') {
          <div class="ww-field" [class.is-invalid]="err()['asset']"><label for="stk-pk-asset">{{ s.appliance }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="stk-pk-asset" name="asset" type="text" role="combobox" autocomplete="off" aria-autocomplete="list" aria-controls="stk-pk-hits"
              [attr.aria-expanded]="hits().length > 0" aria-describedby="stk-pk-asset-h" [attr.aria-invalid]="err()['asset'] ? 'true' : null" [value]="assetText()"
              (input)="typed($any($event.target).value)" (keydown.enter)="$event.preventDefault(); pickFirst()" />
            <span class="ww-hint" id="stk-pk-asset-h">{{ s.applianceHint }}</span>
            @if (hits().length) {
              <ul class="stk-hits" id="stk-pk-hits" role="listbox">
                @for (h of hits(); track h.id) {
                  <li role="option" tabindex="0" [attr.aria-selected]="asset()?.id === h.id" (click)="pick(h)" (keydown.enter)="$event.preventDefault(); pick(h)">{{ h.tag }} {{ h.name }}</li>
                }
              </ul>
            }
            @if (err()['asset']) { <span class="ww-error">{{ err()['asset'] }}</span> }</div>
        }
        <div class="ww-field" [class.is-invalid]="err()['reason']"><label for="stk-pk-reason">{{ s.reason }} <span class="ww-req">{{ type()?.requiresReason ? c.req : c.opt }}</span></label>
          <textarea class="ww-textarea" id="stk-pk-reason" name="reasonText" rows="2" maxlength="500" [value]="reason()" [attr.aria-invalid]="err()['reason'] ? 'true' : null"
            (input)="reason.set($any($event.target).value)"></textarea>
          @if (err()['reason']) { <span class="ww-error">{{ err()['reason'] }}</span> }</div>
        <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss()">{{ c.cancel }}</button>
          <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.post }}</button></div>
      </form>
    </ww-wo-dialog>
  `,
})
export class StkPack implements OnInit, OnDestroy {
  readonly s = pk.stk;
  readonly c = pk.common;
  readonly partId = input.required<string>();
  readonly done = output<void>();
  readonly closed = output<void>();
  private readonly api = inject(Api);
  private readonly pcDialog = inject(MatDialog); // Run 9 R6 (PEN-46): the part check warning dialog
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  readonly types = signal<PackTransactionType[]>([]);
  readonly bins = signal<BinStockRow[]>([]);
  readonly loaded = signal(false);
  readonly typeCode = signal('');
  readonly binId = signal('');
  readonly quantity = signal('');
  readonly reason = signal('');
  readonly assetText = signal('');
  readonly asset = signal<AssetHit | null>(null);
  readonly hits = signal<AssetHit[]>([]);
  readonly err = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly type = computed(() => this.types().find((t) => t.code === this.typeCode()) ?? null);
  private timer: ReturnType<typeof setTimeout> | null = null;
  private op: string | null = null;
  q = qty;

  async ngOnInit(): Promise<void> {
    const [types, stock] = await Promise.all([
      this.api.get<unknown>('/inventory/transaction-types').catch(() => []),
      this.api.get<unknown>(`/parts/${this.partId()}/stock`).catch(() => []),
    ]);
    this.types.set(itemsOf<PackTransactionType>(types).filter((t) => !!VERB_OF[t.baseKind] && this.session.can(VERB_OF[t.baseKind])));
    this.bins.set(itemsOf<BinStockRow>(stock));
    if (this.bins().length === 1) this.binId.set(this.bins()[0].binId);
    this.loaded.set(true);
  }

  ngOnDestroy(): void {
    if (this.timer) clearTimeout(this.timer);
  }

  dismiss(): void {
    this.dirty.clear('stk-pack');
    this.closed.emit();
  }

  typed(v: string): void {
    this.assetText.set(v);
    this.asset.set(null);
    if (this.timer) clearTimeout(this.timer);
    if (v.trim().length >= 2) this.timer = setTimeout(() => void this.search(v.trim()), 250);
    else this.hits.set([]);
  }

  private async search(q: string): Promise<AssetHit[]> {
    try {
      const page = await this.api.get<unknown>('/assets', { search: q, page: 1, pageSize: 10 });
      const list = itemsOf<AssetHit>(page);
      if (this.assetText().trim() === q) this.hits.set(list);
      return list;
    } catch {
      this.hits.set([]);
      return [];
    }
  }

  pick(h: AssetHit): void {
    this.asset.set(h);
    this.assetText.set(`${h.tag} ${h.name}`);
    this.hits.set([]);
  }

  pickFirst(): void {
    const h = this.hits()[0];
    if (h) this.pick(h);
  }

  async post(): Promise<void> {
    const t = this.type();
    const e: Record<string, string> = {};
    if (!t) e['type'] = this.s.typeRequired;
    if (!this.binId()) e['bin'] = this.s.binRequired;
    const raw = this.quantity().trim();
    if (!raw || Number(raw) === 0) e['quantity'] = this.s.quantityRequired;
    else if (decimalError(raw, this.s.quantity, null, true)) e['quantity'] = this.s.quantityInvalid;
    if (t?.requiresReason && !this.reason().trim()) e['reason'] = this.s.reasonRequired;
    let asset = this.asset();
    if (t?.targetKind === 'asset' && !asset) {
      // a typed tag or short code without a pick: the one exact match, else the field says why
      const text = this.assetText().trim();
      if (!text) e['asset'] = this.s.assetRequired;
      else {
        const word = text.split(/\s+/)[0].toLowerCase();
        asset = (await this.search(word)).find((h) => h.tag.toLowerCase() === word || h.shortCode.toLowerCase() === word) ?? null;
        if (!asset) e['asset'] = fmt(this.s.assetNotFound, { tag: text });
      }
    }
    this.err.set(e);
    if (Object.keys(e).length || !t || this.busy()) return;
    const route = ROUTE_OF[t.baseKind];
    if (!route) {
      this.failure.set(this.s.failed);
      return;
    }
    this.busy.set(true);
    this.failure.set(null);
    this.op ??= operationId();
    try {
      const body = {
        partId: this.partId(), binId: this.binId(), quantity: Number(raw), unitId: null, unitCostUsd: null, expiresOn: null, reasonCodeId: null,
        reasonText: this.reason().trim() || null, override: null, packTypeCode: t.code, assetId: t.targetKind === 'asset' ? asset!.id : null,
      };
      // Run 9 R6 (PEN-46): an issue or receipt may warn (warning_reason_required); the reason is asked and sent again under a new operation id
      await withWarningReason(this.pcDialog, (warningReason) => {
        if (warningReason) this.op = operationId();
        return this.api.post(route, warningReason ? { ...body, warningReason } : body, { [CLIENT_OPERATION_HEADER]: this.op! });
      });
      this.op = null;
      this.dirty.clear('stk-pack');
      this.toast.show(fmt(this.s.posted, { type: t.label }));
      this.done.emit();
    } catch (x) {
      const ex = x as ApiError;
      if (ex.status && ex.status < 500) this.op = null;
      this.failure.set(messageOf(x, this.s.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
