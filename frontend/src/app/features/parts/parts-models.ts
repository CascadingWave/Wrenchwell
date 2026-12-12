import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { ApiError } from '../../core/api';
import { isRetryableFailure, uuidv7 } from '../work-orders/client-id';
import { prt } from './parts-strings';

/**
 * Run 5 R1b parts and stock models (build contract r1_design.md sections 4, 9 and 10; backend records in Wrenchwell.Modules.Inventory,
 * JSON camelCase). Quantities are decimals from the server; the client never re-derives a stock rule (lesson 22): balances, availability,
 * criticality and the allowed transitions come from the API. Cost keys are absent without work_orders.view_costs.
 */

/** The data-ww-form keys of every inventory form (one constant; Cancel clears its key from the unsaved-changes tracker). */
export const INVENTORY_FORMS = {
  part: 'prt-form',
  conversion: 'prt-conversion',
  supplier: 'prt-supplier',
  storeroomSetting: 'prt-storeroom-setting',
  transition: 'prt-transition',
  criticality: 'prt-criticality',
  label: 'prt-label',
  room: 'stk-room',
  close: 'stk-close',
  adjust: 'stk-adjust',
  reverse: 'stk-reverse',
  settings: 'stk-settings',
  // Run 5 R2b: Parts to review, transfers and the part detail tabs Alternates and suitability, Attachments
  reviewLink: 'prt-review-link',
  reviewCreate: 'prt-review-create',
  reviewDismiss: 'prt-review-dismiss',
  transfer: 'stk-transfer',
  transferReceive: 'stk-transfer-receive',
  transferCancel: 'stk-transfer-cancel',
  alternate: 'prt-alternate',
  suitability: 'prt-suitability',
  attachment: 'prt-attachment',
  // Run 5 R4b: counts and calibration
  countPlan: 'cnt-plan',
  countCancel: 'cnt-cancel',
  countWizard: 'cnt-wizard',
  countReview: 'cnt-review',
  countReject: 'cnt-reject',
  calibration: 'cal-record',
  instrument: 'ast-instrument',
} as const;

export interface UnitView { id: string; code: string; name: string; kind: string; scale: number; active: boolean; seeded: boolean; inUse: boolean; rowVersion: number }

export interface PartListRow {
  id: string; partNumber: string; description: string; categoryId: string | null; categoryLabel: string | null; criticality: string | null;
  criticalityDerived: string | null; hazardous: boolean; status: string; shortCode: string; countTier: string | null; onHand: number; reserved: number;
  available: number; onOrder: number; inTransit: number; averageUnitCostUsd?: number | null; belowMin: boolean;
}

export interface ConversionView { id: string; unitId: string; unitCode: string; factorToBase: number; forPurchase: boolean; forIssue: boolean; retired: boolean }
export interface SupplierNumberView { id: string; supplierName: string | null; vendorId: string | null; supplierPartNumber: string; note: string | null }
export interface StoreroomSettingView {
  storeroomId: string; storeroomCode: string; siteId: string; minQuantity: number | null; maxQuantity: number | null; leadTimeDays: number | null;
  safetyStock: number | null; reorderEnabled: boolean; defaultBinId: string | null;
}

export interface PartView {
  id: string; partNumber: string; description: string; manufacturer: string | null; manufacturerPartNumber: string | null; categoryId: string | null;
  baseUnitId: string; baseUnitCode: string; baseUnitScale: number; hazardous: boolean; shelfLifeDays: number | null; criticality: string | null;
  criticalityDerived: string | null; criticalityOverride: string | null; criticalityOverrideReason: string | null; countTier: string | null;
  effectiveCountTier: string; shortCode: string; status: string; retiredReason: string | null; hasHistory: boolean; onHand: number; reserved: number;
  available: number; onOrder: number; inTransit: number; averageUnitCostUsd?: number | null; lastReceiptUnitCostUsd?: number | null;
  /** Run 16 R1 (INV-14c): cost viewers only. */
  costingMethod?: string | null; nextIssueUnitCostUsd?: number | null; valuationUnitCostUsd?: number | null; costingSince?: string | null;
  conversions: ConversionView[]; supplierNumbers: SupplierNumberView[]; storerooms: StoreroomSettingView[]; allowedTransitions: string[]; rowVersion: number;
  /** Run 9 R6 (AM-18-AC3, RS-19): food-grade as recorded (null: not recorded). */
  foodGrade?: boolean | null;
}

export interface BinStockRow {
  storeroomId: string; storeroomCode: string; storeroomName: string | null; binId: string; binCode: string; siteId: string; onHand: number; reserved: number;
  available: number; binStatus: string;
}

export interface UsedOnRow { assetId: string; assetLabel: string; shortCode: string; quantity: number; band: string | null }

export interface LocationView {
  id: string; kind: 'storeroom' | 'bin' | string; siteId: string; parentId: string | null; code: string; name: string | null; description: string | null;
  isDefault: boolean; shortCode: string | null; status: string; closedReason: string | null; binCount: number; onHandUnits: number; rowVersion: number;
}

export interface LedgerRow {
  id: string; recordedAt: string; kind: string; partId: string; partNumber: string; binId: string; storeroomCode: string; binCode: string; siteId: string;
  quantityBase: number; unitCode: string; unitCostUsd?: number | null; reason: string | null; sourceType: string; sourceId: string | null; workOrderId: string | null;
  actorUserId: string; actorName: string | null; actorKind: string; negativeOverride: boolean; reversesTransactionId: string | null; reversedById: string | null;
  /** Run 9 R2 (PEN-18): a pack-typed movement names its type and target asset. */
  assetId?: string | null; packTypeCode?: string | null; packTypeLabel?: string | null;
  /** Run 9 R3-FIX X5: a typed movement whose type cannot be reversed carries false (absent or null on an untyped row). */
  reversalAllowed?: boolean | null;
  /** Run 16 R1 (INV-14c): the method the row was costed under (cost viewers only). */
  costingMethod?: string | null;
}

export interface OverrideReportRow {
  transactionId: string; recordedAt: string; partNumber: string; storeroomCode: string; binCode: string; quantity: number; balanceAfter: number;
  reason: string | null; userName: string | null; workOrderId: string | null; currentBalance: number;
}

export interface StockPostResult {
  transactionId: string; kind: string; partId: string; binId: string; quantityBase: number; balanceAfter: number; negativeOverride: boolean; unitCostUsd?: number | null;
}

/** A stock post answers { transaction, balance } (the ledger row and the bin balance after it); a bare result is read too. */
export function postedOf(body: unknown): StockPostResult {
  const b = (body ?? {}) as { transaction?: StockPostResult; balance?: number } & Partial<StockPostResult>;
  const t = (b.transaction ?? b) as StockPostResult;
  return { ...t, balanceAfter: t.balanceAfter ?? b.balance ?? 0 };
}

export interface PendingSettingsDraft { draftId: string; allowNegativeStock: boolean; draftedBy: string; draftedByName: string | null; draftedAt: string; status?: string; costingMethod?: string | null }
export interface SettingsView {
  allowNegativeStock: boolean; pendingDraft: PendingSettingsDraft | null;
  /** Run 16 R1 (INV-14): the costing method in force (latest cut-over; average when never switched) and when it took effect. */
  costingMethod?: 'average' | 'fifo' | string; costingSince?: string | null;
}

/** Run 16 R1 (INV-14): one costing method change. */
export interface CostingCutoverView { id: string; method: string; previousMethod: string; effectiveAt: string; approvedBy: string; approvedByName: string | null; draftId: string; reason: string }

/** Run 16 R1 (INV-14c): one part's cost layers (cost viewers only). */
export interface CostLayersView {
  partId: string; method: string; valuationUnitCostUsd: number | null; averageUnitCostUsd: number | null; nextIssueUnitCostUsd: number | null; uncoveredQty: number;
  layers: { id: string; seq: number; sourceKind: string; sourceTransactionId: string | null; createdAt: string; originalQty: number; remainingQty: number; unitCostUsd: number | null; state: string }[];
  consumptions: { id: string; layerId: string | null; transactionId: string; quantityBase: number; unitCostUsd: number | null; createdAt: string }[];
}

export interface ScanResolution {
  kind: 'part' | 'bin' | string; id: string; code: string; partNumber: string | null; description: string | null; status: string | null; storeroomCode: string | null;
  binCode: string | null; siteId: string | null;
}

export interface LabelDocument { contentType: string; content: string; zpl: string; labels: number }

export interface ListValue { id: string; code: string; label: string; system?: boolean }
export interface InventoryLists { reasons: ListValue[]; categories: ListValue[] }

/** GET /inventory/locations/{id}/stock: what one bin holds, per part. */
export interface BinContentRow { partId: string; partNumber: string; description: string; status: string; hazardous: boolean; onHand: number }

/** The other bins of a 409 insufficient_stock (extensions binOnHand and otherBins). */
export interface OtherBin { binId: string; binCode: string; storeroomCode?: string; onHand: number }

/** The server's error code (problem "code"), or ''. */
export function codeOf(x: ApiError): string {
  const b = (x.body && typeof x.body === 'object' ? x.body : {}) as Record<string, unknown>;
  return typeof b['code'] === 'string' ? (b['code'] as string) : '';
}

export function detailOf(x: ApiError, fallback: string): string {
  const b = (x.body && typeof x.body === 'object' ? x.body : {}) as Record<string, unknown>;
  return x.problem?.detail || (typeof b['detail'] === 'string' ? (b['detail'] as string) : '') || fallback;
}

/** The server message with its code in brackets ("Not enough stock ... (insufficient_stock)"). */
export function messageOf(x: ApiError, fallback: string): string {
  const code = codeOf(x);
  const d = detailOf(x, fallback);
  return code ? `${d} (${code})` : d;
}

export function fieldErrors(x: ApiError): Record<string, string> {
  const out: Record<string, string> = {};
  for (const [k, v] of Object.entries(x.fieldErrors())) out[k.charAt(0).toLowerCase() + k.slice(1)] = v;
  return out;
}

/** A list body: a bare array or { items }. */
export function itemsOf<T>(body: unknown): T[] {
  if (Array.isArray(body)) return body as T[];
  const items = (body as { items?: unknown } | null)?.items;
  return Array.isArray(items) ? (items as T[]) : [];
}

/** The values of the inventory list of a kind ('reason' or 'category'); [] when the lists cannot be read. */
/** GET /inventory/lists (inventory.view): the inventory reason and category lists; empty lists when they cannot be read. */
export async function inventoryLists(api: { get<T>(path: string): Promise<T> }): Promise<InventoryLists> {
  try {
    const l = await api.get<Partial<InventoryLists>>('/inventory/lists');
    return { reasons: l?.reasons ?? [], categories: l?.categories ?? [] };
  } catch {
    return { reasons: [], categories: [] };
  }
}

const q4 = new Intl.NumberFormat('en-US', { minimumFractionDigits: 4, maximumFractionDigits: 4 });
const money = new Intl.NumberFormat('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 4 });

/** Quantities are exact decimals shown to 4 places (spec 7.1). */
export const qty = (n: number | null | undefined) => (n === null || n === undefined ? prt.common.dash : q4.format(n));
/**
 * Run 5 R4b: a quantity in its unit's precision: at most `scale` decimals (the unit's scale), trailing zeros dropped (137, 136, -1 for EA;
 * 18.927 L). Without a known scale, up to 4 decimals, trailing zeros dropped. Exact decimals from the server are never rounded below the scale.
 */
export function qtyIn(n: number | null | undefined, scale?: number | null): string {
  if (n === null || n === undefined) return prt.common.dash;
  const max = typeof scale === 'number' && scale >= 0 && scale <= 4 ? scale : 4;
  return new Intl.NumberFormat('en-US', { minimumFractionDigits: 0, maximumFractionDigits: max }).format(n);
}

/** The scale of each unit code (GET /inventory/units), for qtyIn; an empty map when the units cannot be read. */
export async function unitScales(api: { get<T>(path: string): Promise<T> }): Promise<Record<string, number>> {
  try {
    return Object.fromEntries(itemsOf<UnitView>(await api.get<unknown>('/inventory/units')).map((u) => [u.code, u.scale]));
  } catch {
    return {};
  }
}
export const signedQty = (n: number) => (n > 0 ? `+${q4.format(n)}` : q4.format(n));
export const usd = (n: number | null | undefined) => (n === null || n === undefined ? prt.common.dash : `${money.format(n)} ${prt.common.usd}`);

/** A decimal typed by a person: a number, '' (empty) or 'bad'. */
export function decimal(v: string): number | null | 'bad' {
  const t = v.trim().replace(/,/g, '');
  if (!t) return null;
  if (!/^[-+]?\d*(\.\d+)?$/.test(t) || t === '-' || t === '+') return 'bad';
  const n = Number(t);
  return Number.isFinite(n) ? n : 'bad';
}

/**
 * One write attempt's client operation id (X-Client-Operation-Id; D29). A retry of the same body after a lost answer (no answer or a 5xx)
 * reuses the id, so the server answers the stored result and posts nothing twice; a definite answer or a changed body starts a new attempt.
 */
export class OpAttempt {
  private id: string | null = null;
  private body = '';

  /** The id to send with this body. */
  op(body: unknown): string {
    const b = JSON.stringify(body ?? {});
    if (b !== this.body) {
      this.id = null;
      this.body = b;
    }
    return (this.id ??= uuidv7());
  }

  /** The call ended: success or a definite refusal ends the attempt; a lost answer keeps it for Try again. */
  done(x?: { status: number } | null): void {
    if (x && isRetryableFailure(x)) return;
    this.id = null;
    this.body = '';
  }
}

export function partStatusLook(s: string): { tone: string; icon: string } {
  return s === 'active' ? { tone: 'success', icon: 'check' } : { tone: 'neutral', icon: 'archive' };
}

/** A part or location status word with its icon (rule 9.3: never colour alone). */
@Component({
  selector: 'ww-prt-status',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<span [class]="'ww-status ww-status--' + look().tone"><svg class="ww-ico" aria-hidden="true" focusable="false"><use [attr.href]="'#i-' + look().icon"></use></svg>{{ word() }}</span>`,
})
export class PrtStatus {
  readonly status = input.required<string>();
  readonly look = computed(() => partStatusLook(this.status() === 'closed' ? 'retired' : this.status()));
  readonly word = computed(() => prt.states[this.status()] ?? this.status());
}

export const KINDS = ['receive', 'issue', 'return', 'scrap', 'adjust', 'transfer_out', 'transfer_in', 'opening'];
