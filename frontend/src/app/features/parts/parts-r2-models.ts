/**
 * Run 5 R2b models (backend records as built: CatalogueService, PartReviewService, TransferService, PartLineContracts; JSON camelCase).
 * Types only and no strings, so the work order, PM and asset chunks that import the picker do not pull the parts screen copy. The client
 * never re-derives a stock or approval rule: allowed actions and blocked reasons come from the server (lesson 22).
 */

/** One part as the picker answers it (a /parts row or a resolved P- code). */
export interface PickedPart { id: string; partNumber: string; description: string; hazardous: boolean; baseUnitCode?: string | null; status?: string | null }

export interface AlternateRow {
  id: string; partId: string; partNumber: string; direction: string; approved: boolean; approvedByName: string | null; addedByName: string | null; note: string | null;
  retired: boolean; canApprove: boolean; approveBlockedReason: string | null;
}
export interface SuitabilityRow { id: string; assetClassId: string; assetClassName: string; suitable: boolean }
export interface AttachmentRow {
  id: string; kind: string; title: string | null; isPrimary: boolean; superseded: boolean; addedAt: string; addedByName: string | null; contentType: string; held: boolean;
  /** Run 12 R6 (SAF-64): a sheet's revision label and date received (yyyy-MM-dd). */
  revisionLabel?: string | null; receivedOn?: string | null;
}
/** Run 12 R6 (SAF-64, F1006): an area where the chemical is used. */
export interface SdsUseArea { id: string; name: string }
export interface PartContextView {
  alternates: AlternateRow[]; suitability: SuitabilityRow[]; attachments: AttachmentRow[]; hazardous: boolean; currentSdsId: string | null;
  /** Run 12 R6 (SAF-64, F1006): the chemical's use areas (absent from an older answer: the editor is then not offered). */
  sdsUseAreas?: SdsUseArea[] | null;
}

/** The content URL of a part attachment (served through the file service, never inline). */
export const attachmentUrl = (partId: string, attId: string) => `/api/v1/parts/${partId}/attachments/${attId}/content`;

export interface ReviewRow {
  lineId: string; workOrderId: string; number: string; orderStatus: string; assetLabel: string | null; critical: boolean; description: string; quantity: number;
  unit: string | null; enteredBy: string; enteredByName: string | null; ageDays: number; reviewState: string; partId: string | null;
}

export interface TransferListRow {
  id: string; number: string; state: string; fromStoreroomId: string; fromStoreroomCode: string; toStoreroomId: string; toStoreroomCode: string; fromSiteId: string;
  toSiteId: string; lineCount: number; reference: string | null; createdAt: string; shippedAt: string | null; aged: boolean;
}
export interface TransferLineView {
  id: string; partId: string; partNumber: string; description: string; unitCode: string; fromBinId: string; fromBinCode: string; toBinId: string; toBinCode: string;
  quantityShipped: number; quantityReceived: number | null; shortfall: number | null; shortfallReasonCodeId: string | null; shortfallReason: string | null; unitCostUsd?: number | null;
}
export interface TransferView {
  id: string; number: string; state: string; fromStoreroomId: string; fromStoreroomCode: string; toStoreroomId: string; toStoreroomCode: string; fromSiteId: string;
  toSiteId: string; reference: string | null; note: string | null; createdAt: string; createdByName: string | null; shippedAt: string | null; shippedByName: string | null;
  receivedAt: string | null; receivedByName: string | null; cancelledAt: string | null; cancelledByName: string | null; cancelReason: string | null; aged: boolean;
  lines: TransferLineView[]; allowedActions: string[]; receiveBlockedReason: string | null; rowVersion: number;
}

/** The transfer Receive button: enabled only when the server offers receive; otherwise its reason (never re-derived beyond the permission). */
export function receiveState(t: Pick<TransferView, 'state' | 'allowedActions' | 'receiveBlockedReason'>, holdsTransfer: boolean, fallback: string): { show: boolean; enabled: boolean; why: string | null } {
  if (t.state !== 'in_transit') return { show: false, enabled: false, why: null };
  if (holdsTransfer && t.allowedActions.includes('receive')) return { show: true, enabled: true, why: null };
  return { show: true, enabled: false, why: t.receiveBlockedReason || fallback };
}
