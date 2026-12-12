import { ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { tec } from '../../core/strings/technician';
import { OrderStep } from '../checklists/models';
import type { WorkOrderView } from './models';

// ---------- API shapes of Run 3 R4b (contract F61-F67; QA assumptions D1-D13 in backend tests Run3/R4bQa.cs) ----------

/** D6: one safety item of the order's panel. */
export interface SafetyItem {
  id?: string | null;
  kind: string;
  text: string;
  required?: boolean | null;
  ppeValueId?: string | null;
  permitTemplateId?: string | null;
  documentRevisionId?: string | null;
  documentRevisionLabel?: string | null;
  newerRevisionExists?: boolean | null;
  legallyRequired?: boolean | null;
  /** Run 12 R1d/R1e (SAF-20, SAF-22): a procedure's lockout item names its document, the revision shown, its effective date and the banner. */
  documentId?: string | null;
  revisionNo?: number | null;
  effectiveDate?: string | null;
  banner?: string | null;
  pinNote?: string | null;
}

/** Run 12 R1d (SAF-35-AC2): an authorized-employee warning answered by a start (never a block). */
export interface StartWarning {
  code: string;
  userId: string;
  documentId?: string | null;
  identifier?: string | null;
  message: string;
}

/** D6: a permit entered on the order. */
export interface WorkOrderPermit {
  id: string;
  permitTemplateId: string;
  name?: string | null;
  permitNumber?: string | null;
  issuedAt?: string | null;
  expiresAt?: string | null;
  status: string;
  current?: boolean | null;
  legallyRequired?: boolean | null;
  rowVersion?: number | null;
  /** Run 12 R2d (additive): the version the permit was entered under (the cancel dialog reads cancel_requires_signature from it). */
  permitTemplateVersionId?: string | null;
}

/** D6: one thing the start gate is missing. */
export interface GateMissing {
  kind?: string | null;
  name?: string | null;
  hard?: boolean | null;
  message?: string | null;
}

export interface SafetyState {
  items?: SafetyItem[] | null;
  acknowledged?: boolean | null;
  acknowledgedBy?: string | null;
  acknowledgedByName?: string | null;
  acknowledgedAt?: string | null;
  permits?: WorkOrderPermit[] | null;
  gate?: { ready?: boolean | null; missing?: GateMissing[] | null } | null;
}

/** The order view with the R4b safety block (absent on an older answer). */
export type ExecuteView = WorkOrderView & { safety?: SafetyState | null };

/** D11: a row of GET /work/my?tab=. Optional fields are read defensively. */
export interface MyWorkItem {
  id: string;
  number: string;
  title: string;
  status?: string | null;
  statusLabel?: string | null;
  priorityLabel?: string | null;
  priorityCode?: string | null;
  assetTag?: string | null;
  assetName?: string | null;
  assets?: { tag?: string | null; name?: string | null; shortCode?: string | null }[] | null;
  locationName?: string | null;
  locationPath?: string | null;
  siteName?: string | null;
  siteTimeZone?: string | null;
  dueDate?: string | null;
  overdue?: boolean | null;
  safetyFlag?: boolean | null;
  rowVersion?: number | null;
  assigneeInactive?: boolean | null;
}

export type MyWorkTab = 'assigned' | 'unassigned' | 'recent';
export const MY_WORK_TABS: readonly MyWorkTab[] = ['assigned', 'unassigned', 'recent'];

/** D3: what the signature dialog must ask for. */
export interface SignaturePolicy {
  level?: string | null;
  deviceClass?: string | null;
  requires?: string[] | null;
  meanings?: (string | { code?: string | null; label?: string | null; valueId?: string | null })[] | null;
}

/** D1: the signature view. */
export interface SignatureView {
  id: string;
  signerName: string;
  meaning?: string | null;
  signedAt?: string | null;
  level?: string | null;
  authMethod?: string | null;
  deviceClass?: string | null;
  changedAfterSigning?: boolean | null;
}

/** A step of the execute screen: the R4a view plus the fields R4b may add (read defensively). */
export type ExecStep = OrderStep & {
  note?: string | null;
  meaning?: string | null;
  minValue?: number | null;
  maxValue?: number | null;
  minCount?: number | null;
  maxLength?: number | null;
  choices?: { value: string; label?: string | null; fails?: boolean | null }[] | null;
  beforeStart?: boolean | null;
  onFail?: string | null;
  photoIds?: string[] | null;
  signatureId?: string | null;
  signature?: { signerName?: string | null; signedAt?: string | null; changedAfterSigning?: boolean | null } | null;
  signerName?: string | null;
  signedAt?: string | null;
  changedAfterSigning?: boolean | null;
};

// ---------- pure helpers ----------

export const PHOTO_ACCEPT = 'image/jpeg,image/png';

/**
 * F66 / note 5: only JPEG and PNG are taken (HEIC and WebP are refused before upload with the spec message; the server
 * refuses them too). A file with no type is judged by its extension.
 */
export function photoAllowed(file: { name: string; type: string }): boolean {
  const type = (file.type || '').toLowerCase();
  if (type) return type === 'image/jpeg' || type === 'image/png';
  return /\.(jpe?g|png)$/i.test(file.name || '');
}

/**
 * The dialog's one "Your password or PIN" field (simple level, shared device): a value of digits only is sent as the
 * person's PIN, anything else as the password. Part-11-style never takes a PIN (D9), so there it is always the password.
 */
export function secretBody(value: string, level: string | null | undefined): { credential: string | null; pin: string | null } {
  if (level !== 'part11' && /^\d{4,12}$/.test(value)) return { credential: null, pin: value };
  return { credential: value, pin: null };
}

/** The fields the dialog shows for a policy: none (confirm), one secret, or password and code (part11). */
export function sigFields(p: SignaturePolicy | null): 'confirm' | 'secret' | 'full' {
  const req = (p?.requires ?? []).map((r) => r.toLowerCase());
  if (req.includes('second_factor')) return 'full';
  if (req.length) return 'secret';
  return 'confirm';
}

/** The gate sentences a refused start lists (exactly what is missing, permit or step named). */
export function gateLines(missing: readonly GateMissing[]): string[] {
  return missing.map((m) => {
    const msg = (m.message ?? '').trim();
    const name = (m.name ?? '').trim();
    if (!msg) return name || (isAckKind(m.kind) ? tec.ex.ackMissing : '');
    if (isAckKind(m.kind) && !/read|acknowledg/i.test(msg)) return `${msg} ${tec.ex.ackMissing}`;
    return name && !msg.includes(name) ? `${name}: ${msg}` : msg;
  }).filter((x) => !!x);
}

function isAckKind(kind: string | null | undefined): boolean {
  return /ack|panel|safety_panel/i.test(kind ?? '');
}

/** The missing list of a 409 wo_gate_blocked (body.missing), or the detail as one line. */
export function refusedMissing(x: unknown): GateMissing[] {
  if (!(x instanceof ApiError)) return [];
  const body = x.body as { missing?: unknown } | null;
  const list = body && typeof body === 'object' && Array.isArray(body.missing) ? body.missing : [];
  const out: GateMissing[] = list.map((m) => (typeof m === 'string' ? { message: m } : (m as GateMissing)));
  if (!out.length && x.problem?.detail) out.push({ message: x.problem.detail });
  return out;
}

/** A gate whose every missing item is soft can be passed with a reason (never the acknowledgement, never a hard block). */
export function softOnly(missing: readonly GateMissing[]): boolean {
  return missing.length > 0 && missing.every((m) => m.hard === false && !isAckKind(m.kind));
}

export function permitCurrent(p: WorkOrderPermit, now = Date.now()): boolean {
  if (p.current !== undefined && p.current !== null) return p.current;
  return p.status === 'current' && !!p.expiresAt && Date.parse(p.expiresAt) > now;
}

/** The step's signer, from the step view or a signature just made on this screen. */
export function stepSigner(st: ExecStep, local?: SignatureView | null): { name: string; at: string | null; changed: boolean } | null {
  const name = st.signerName ?? st.signature?.signerName ?? local?.signerName ?? null;
  if (!name) return null;
  return { name, at: st.signedAt ?? st.signature?.signedAt ?? local?.signedAt ?? null, changed: !!(st.changedAfterSigning ?? st.signature?.changedAfterSigning ?? local?.changedAfterSigning) };
}

export function isSigned(st: ExecStep): boolean {
  return !!(st.signatureId ?? st.signature ?? st.signerName);
}

/** The asset words of a my-work row (tag and name of the first asset). */
export function rowAsset(r: MyWorkItem): string {
  const a = r.assets?.[0];
  const tag = r.assetTag ?? a?.tag ?? a?.shortCode ?? '';
  const name = r.assetName ?? a?.name ?? '';
  return `${tag} ${name}`.trim();
}

export function stepLegend(n: number, label: string): string {
  return fmt(tec.steps.stepLegend, { n, label });
}

export function meaningText(m: string | null | undefined): string {
  if (!m) return '';
  return tec.sig.meanings[m.toLowerCase()] ?? m;
}
