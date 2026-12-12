import { pur } from './pur-strings';

/**
 * Run 5 R3b purchasing models (Wrenchwell.Modules.Purchasing.Contracts PurchasingViews.cs, JSON camelCase) and the pure logic of the screens.
 * The server owns every rule (duty separation, tolerance, approval level): canDecide, reasonCode, allowedActions and blockedReasons are shown,
 * never re-derived. Money keys are absent without the cost permission: they render as nothing, never as 0.
 */

/** The data-ww-form keys of the purchasing forms (PUR s.14 stable names plus the dialogs). */
export const PURCHASING_FORMS = {
  vendor: 'ven-form',
  contact: 'ven-contact',
  certificate: 'ven-certificate',
  partLink: 'ven-part',
  price: 'ven-price',
  deactivate: 'ven-deactivate',
  requisition: 'req-form',
  reqCancel: 'req-cancel',
  recordPurchase: 'req-record-purchase',
  approve: 'req-approve-form',
  reject: 'req-reject',
  po: 'po-form',
  poSend: 'po-send-form',
  poCancel: 'po-cancel-form',
  poClose: 'po-close',
  poShortClose: 'po-short-close',
  receive: 'rcv-wizard',
  hold: 'rcv-hold-form',
  ret: 'rcv-return-form',
  invoice: 'po-invoice-form',
  invoiceVoid: 'po-invoice-void',
} as const;

export interface OrderRef { id: string; number: string; state: string }

export interface VendorListRow {
  id: string; name: string; status: string; insuranceStatus: string; insuranceExpiresOn: string | null; primaryContactName: string | null; partCount: number; openOrderCount: number;
}
export interface VendorContactView { id: string; name: string; role: string | null; email: string | null; phone: string | null; isPrimary: boolean; notes: string | null }
export interface CertificateView { id: string; fileId: string; fileName: string | null; insurer: string | null; policyNumber: string | null; effectiveOn: string | null; expiresOn: string; status: string }
export interface PartLinkView {
  id: string; partId: string; partNumber: string; partDescription: string; vendorId: string; vendorName: string; vendorStatus: string; preferred: boolean; leadTimeDays: number | null;
  minOrderQty: number | null; orderMultiple: number | null; purchaseUnitId: string | null; purchaseUnitCode: string | null; active: boolean; currentPriceUsd?: number | null;
  priceEffectiveOn: string | null;
}
export interface PriceView {
  id: string; partId: string; partNumber: string; vendorId: string; vendorName: string; unitPriceUsd?: number | null; purchaseUnitId: string | null; effectiveOn: string; source: string;
  receiptLineId: string | null; recordedAt: string; recordedByName: string | null;
}
export interface VendorView {
  id: string; name: string; status: string; paymentTerms: string | null; taxId?: string | null; notes: string | null; deactivatedAt: string | null; deactivationReason: string | null;
  insuranceStatus: string; insuranceExpiresOn: string | null; contacts: VendorContactView[]; certificates: CertificateView[]; parts: PartLinkView[]; openOrders: OrderRef[];
  openRequisitions: number; similarNames: string[]; rowVersion: number;
}

export interface RequisitionLineView {
  id: string; lineNo: number; partId: string | null; partNumber: string | null; description: string; quantity: number; purchaseUnitId: string | null; purchaseUnitCode: string | null;
  conversionFactor: number; unitText: string | null; estimatedUnitPriceUsd?: number | null; lineTotalUsd?: number | null; categoryId: string | null; storeroomId: string | null;
  storeroomCode: string | null; neededBy: string | null; suggestedByReorder: boolean; removed: boolean; removedByApprover: boolean; orderedPoLineId: string | null; orderedPoNumber: string | null;
}
export interface DecisionView { canDecide: boolean; reasonCode: string | null; requiredLevel: string; split: { count: number; totalUsd?: number | null; acknowledgeRequired: boolean } }
export interface RequisitionDecisionRow { roundNo: number; decision: string; decidedBy: string; decidedByName: string | null; decidedAt: string; reason: string | null; amountUsd?: number | null }
export interface RequisitionView {
  id: string; number: string; kind: string; source: string; state: string; siteId: string; siteName: string | null; requesterUserId: string; requesterName: string | null;
  vendorId: string | null; vendorName: string | null; vendorInsuranceStatus: string | null; workOrderId: string | null; workOrderNumber: string | null; requiredBy: string | null;
  justification: string | null; totalUsd?: number | null; splitFlag: boolean; splitSiblingCount: number; insuranceOverrideReason: string | null; rejectedReason: string | null;
  cancelledReason: string | null; createdAt: string; submittedAt: string | null; approvedAt: string | null; approvedByName: string | null; lines: RequisitionLineView[];
  decisions: RequisitionDecisionRow[]; orders: OrderRef[]; linesOrdered: number; decision: DecisionView; allowedActions: string[]; rowVersion: number;
  /** Run 6 R4b (CO-R6-7 item 7, K325): why Approve cannot be sent (amount_unavailable); the server's decision, never computed here. */
  approveBlockedReason?: string | null;
}
export interface RequisitionListRow {
  id: string; number: string; kind: string; source: string; state: string; requesterUserId: string; requesterName: string | null; siteId: string; siteName: string | null;
  vendorId: string | null; vendorName: string | null; totalUsd?: number | null; lineCount: number; splitFlag: boolean; createdAt: string; submittedAt: string | null; ageDays: number;
}

export interface PoLineView {
  id: string; lineNo: number; partId: string | null; partNumber: string | null; vendorPartNumber: string | null; description: string; quantityOrdered: number; purchaseUnitCode: string | null;
  conversionFactor: number; unitPriceUsd?: number | null; amountUsd?: number | null; expectedDate: string | null; workOrderId: string | null; storeroomId: string | null; receivedQty: number;
  shortClosedQty: number; shortCloseReason: string | null; openQty: number; heldQty: number; cancelled: boolean;
}
export interface ReceiptListRow {
  id: string; number: string; kind: string; purchaseOrderId: string | null; purchaseOrderNumber: string | null; vendorName: string | null; siteId: string; receivedByName: string | null;
  receivedAt: string; lineCount: number; heldCount: number; packingSlipRef: string | null;
}
export interface PurchaseOrderView {
  id: string; number: string; state: string; vendorId: string; vendorName: string; vendorInsuranceStatus: string; requisitionId: string; requisitionNumber: string; shipToStoreroomId: string;
  shipToStoreroomCode: string; siteId: string; siteName: string | null; revisionNo: number; approvedTotalUsd?: number | null; totalUsd?: number | null; expectedDate: string | null;
  paymentTermsSnapshot: string | null; notes: string | null; approvedByName: string | null; approvedAt: string | null; sentAt: string | null; sentMethod: string | null; unsentRevision: boolean;
  cancelReason: string | null; closeNote: string | null; lines: PoLineView[]; revisions: { revisionNo: number; reason: string; changedByName: string | null; changedAt: string;
    totalBeforeUsd?: number | null; totalAfterUsd?: number | null }[]; sends: { revisionNo: number; method: string; reference: string | null; sentByName: string | null; sentAt: string }[];
  receipts: ReceiptListRow[]; allowedActions: string[]; blockedReasons: Record<string, string>; rowVersion: number;
  /** Run 16 R2 (INV-25b): absent for a caller without order prices. */
  invoiceSummary?: InvoiceSummaryView | null;
}
export interface PurchaseOrderListRow {
  id: string; number: string; state: string; vendorId: string; vendorName: string; siteId: string; siteName: string | null; shipToStoreroomCode: string; totalUsd?: number | null;
  expectedDate: string | null; overdue: boolean; requisitionNumber: string; createdAt: string;
  /** Run 16 R2 (INV-25b): none, recorded or differs; only for a caller who sees the order's prices. */
  invoiceStatus?: InvoiceStatus | null;
}

export interface ReceiptLineView {
  id: string; lineNo: number; poLineId: string | null; partId: string | null; partNumber: string | null; description: string | null; kind: string; quantity: number; baseQuantity: number;
  receivedUnitPriceUsd?: number | null; orderedUnitPriceUsd?: number | null; priceVariancePct?: number | null; overReceipt: boolean; state: string; holdReason: string | null; binCode: string | null;
  decidedByName: string | null; decisionReason: string | null; returnReason: string | null; returnableQty: number; decision: { canDecide: boolean; reasonCode: string | null };
}
export interface ReceiptView {
  id: string; number: string; kind: string; purchaseOrderId: string | null; purchaseOrderNumber: string | null; purchaseOrderState: string | null; vendorName: string | null;
  receivedByName: string | null; receivedAt: string; packingSlipRef: string | null; note: string | null; lines: ReceiptLineView[];
}
export interface HeldLineRow {
  receiptId: string; receiptNumber: string; purchaseOrderId: string | null; purchaseOrderNumber: string | null; vendorName: string | null; receivedByName: string | null; receivedAt: string;
  line: ReceiptLineView;
}

export interface ReorderSuggestion {
  partId: string; partNumber: string; description: string; storeroomId: string; storeroomCode: string; siteId: string; onHand: number; reserved: number; available: number; onOrder: number;
  inTransit: number; openRequisition: number; min: number | null; max: number | null; reorderPoint: number | null; suggestedBase: number | null; suggestedPurchase: number | null;
  vendorId: string | null; vendorName: string | null; triggered: boolean; reasons: string[];
}
export interface ReorderDraftResult { requisitionId: string; number: string; created: boolean; siteId: string; vendorId: string | null; lines: number }

// ------------------------------------------------------------------------------------------------ pure logic

const m2 = new Intl.NumberFormat('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const m4 = new Intl.NumberFormat('en-US', { minimumFractionDigits: 4, maximumFractionDigits: 4 });
const q4 = new Intl.NumberFormat('en-US', { minimumFractionDigits: 0, maximumFractionDigits: 4 });

/** A money total: two decimals, or '' when the server omitted it (no cost permission) - never 0. */
export const money = (v: number | null | undefined): string => (typeof v === 'number' ? m2.format(v) : '');
/** A unit price: four decimals, or ''. */
export const price = (v: number | null | undefined): string => (typeof v === 'number' ? m4.format(v) : '');
export const qtyText = (v: number | null | undefined): string => (typeof v === 'number' ? q4.format(v) : '');
/** Whether the caller sees money at all on this record (the server sent the key). */
export const hasMoney = (v: unknown): boolean => typeof v === 'number';

/** The text of a server decision reason code ("You raised this requisition"), or the code itself when unknown; null when there is none. */
export function reasonText(code: string | null | undefined): string | null {
  if (!code) return null;
  return pur.decisionReasons[code] ?? code;
}

/** The Approve control of a requisition: enabled only when the server says the caller can decide; otherwise disabled with the reason. */
export function approveState(d: Pick<DecisionView, 'canDecide' | 'reasonCode'> | null | undefined): { enabled: boolean; why: string | null } {
  if (!d) return { enabled: false, why: null };
  return d.canDecide ? { enabled: true, why: null } : { enabled: false, why: reasonText(d.reasonCode) ?? pur.decisionReasons['missing_approve_permission'] };
}

/** One line as the receive wizard counts it. */
export interface CountLine { poLineId: string; open: number; count: number | null; orderedPrice?: number | null; slipPrice?: number | null }
export interface CountPreview { poLineId: string; accepted: number; held: number; backorderAfter: number; priceHeld: boolean }

/**
 * The receive preview at tolerance 0 (the seeded default; the server decides on the post): within the open quantity is accepted, the excess
 * is a separate held line; a price other than the ordered price holds the whole line. 10 ordered, 12 counted: 10 accepted, 2 held.
 */
export function receivePreview(lines: CountLine[]): CountPreview[] {
  return lines.map((l) => {
    const c = Math.max(0, l.count ?? 0);
    const priceHeld = c > 0 && typeof l.slipPrice === 'number' && typeof l.orderedPrice === 'number' && l.slipPrice !== l.orderedPrice;
    const within = Math.min(c, Math.max(0, l.open));
    const extra = Math.max(0, c - Math.max(0, l.open));
    return {
      poLineId: l.poLineId, accepted: priceHeld ? 0 : within, held: priceHeld ? c : extra, backorderAfter: Math.max(0, l.open - c), priceHeld,
    };
  });
}

/** How many units the preview holds for approval in total (step 3 "n will be held for approval"; step 3 is "Not needed" at 0). */
export const heldTotal = (p: CountPreview[]) => p.reduce((s, x) => s + x.held, 0);

/** The PO action buttons to draw: the allowed ones, plus the blocked ones (disabled with the server's reason). */
export function poAction(view: Pick<PurchaseOrderView, 'allowedActions' | 'blockedReasons'>, action: string): { show: boolean; enabled: boolean; why: string | null } {
  if (view.allowedActions.includes(action)) return { show: true, enabled: true, why: null };
  const why = view.blockedReasons?.[action] ?? null;
  return why ? { show: true, enabled: false, why } : { show: false, enabled: false, why: null };
}

/** A send reference is a note, never an email address (the server refuses one too). */
export const referenceOk = (r: string) => !r.includes('@') && r.length <= 200;

/** The receive wizard's step from the route (1..5, else 1). */
export const stepOf = (v: string | null | undefined): number => {
  const n = Number(v);
  return Number.isInteger(n) && n >= 1 && n <= 5 ? n : 1;
};

/** A list body: a bare array or { items }. */
export function listOf<T>(body: unknown): T[] {
  if (Array.isArray(body)) return body as T[];
  const items = (body as { items?: unknown } | null)?.items;
  return Array.isArray(items) ? (items as T[]) : [];
}

// ------------------------------------------------------------------ Run 16 R2 (INV-25): vendor invoices, information only

export type InvoiceStatus = 'none' | 'recorded' | 'differs';
export type InvoiceKind = 'goods' | 'freight' | 'tax' | 'other';
export const INVOICE_KINDS: InvoiceKind[] = ['goods', 'freight', 'tax', 'other'];

export interface InvoiceSummaryView {
  status: InvoiceStatus; count: number; goodsInvoicedUsd: number; otherInvoicedUsd: number; taxInvoicedUsd: number; totalInvoicedUsd: number;
  receivedValueUsd: number; differenceUsd: number; differencePct: number | null;
}

export interface InvoiceLineView { id: string; lineNo: number; kind: InvoiceKind; description: string; purchaseOrderLineId: string | null; quantity: number | null; amountUsd: number }

export interface VendorInvoiceView {
  id: string; purchaseOrderId: string; purchaseOrderNumber: string; vendorId: string; vendorName: string; invoiceNumber: string; invoiceDate: string; receivedOn: string | null;
  dueDate: string | null; goodsTotalUsd: number; otherTotalUsd: number; taxTotalUsd: number; totalUsd: number; note: string | null; state: 'recorded' | 'voided';
  hasDocument: boolean; documentName: string | null; recordedAt: string; recordedBy: string; recordedByName: string | null; voidedAt: string | null; voidedBy: string | null;
  voidedByName: string | null; voidReason: string | null; lines: InvoiceLineView[]; summary: InvoiceSummaryView; rowVersion: number;
}

export interface InvoiceListRow {
  id: string; purchaseOrderId: string; purchaseOrderNumber: string; vendorId: string; vendorName: string; siteId: string; invoiceNumber: string; invoiceDate: string;
  dueDate: string | null; taxTotalUsd: number; totalUsd: number; state: 'recorded' | 'voided'; hasDocument: boolean; recordedAt: string;
}

export interface InvoicePage { items: InvoiceListRow[]; page: number; pageSize: number; total: number }

export interface InvoiceLineBody { kind: InvoiceKind; description: string; amountUsd: number | null; purchaseOrderLineId?: string | null; quantity?: number | null }

export interface RecordInvoiceBody {
  invoiceNumber: string; invoiceDate: string; receivedOn?: string | null; dueDate?: string | null; note?: string | null;
  lines?: InvoiceLineBody[]; amountUsd?: number | null; taxUsd?: number | null;
}

/** The live total of the record form (the server computes the stored totals; this only previews them). Cents as integers: no float drift. */
export function invoiceTotal(lines: { amountUsd: number | null }[]): number {
  const cents = lines.reduce((sum, l) => sum + (l.amountUsd === null || Number.isNaN(l.amountUsd) ? 0 : Math.round(l.amountUsd * 100)), 0);
  return cents / 100;
}
