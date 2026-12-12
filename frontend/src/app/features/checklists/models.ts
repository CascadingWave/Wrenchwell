import { ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { chk } from '../../core/strings/checklists';

/**
 * API shapes and pure helpers of the checklist screens (Run 3 R4a; contract F54-F60, QA assumptions C1-C12 in
 * backend tests Run3/R4aQa.cs). Optional fields are read defensively: an older or leaner answer still renders.
 */

export type StepType = 'check' | 'number' | 'text' | 'photo' | 'signature' | 'pick_list';
export const STEP_TYPES: readonly StepType[] = ['check', 'number', 'text', 'photo', 'signature', 'pick_list'];
export const ON_FAIL = ['none', 'follow_up', 'notify', 'follow_up_and_notify'] as const;
export const MEANINGS = ['completed', 'inspected', 'verified', 'acknowledged'] as const;
export const BLOCK_MODES = ['hard', 'warn_reason'] as const;
export const SAFETY_KINDS = ['hazard', 'ppe', 'permit', 'loto'] as const;
/** Run 9 R6 (PEN-43): pack_flag attaches by an asset flag (the target is the pack flag definition id). */
export const RULE_KINDS = ['work_order_type', 'asset_class', 'pack_flag'] as const;

export interface Choice { value: string; label: string; fails: boolean }

/** A step definition (spec 4.1) as the version GET answers it and the version PUT takes it. */
export interface StepDef {
  id?: string | null;
  sequence?: number | null;
  stepType: string;
  label: string;
  helpText?: string | null;
  required: boolean;
  beforeStart: boolean;
  blockMode?: string | null;
  repeatPerAsset: boolean;
  unitValueId?: string | null;
  /** The unit's words when the server sends them (code or label). */
  unitCode?: string | null;
  unitLabel?: string | null;
  minValue?: number | null;
  maxValue?: number | null;
  meterId?: string | null;
  maxLength?: number | null;
  minCount?: number | null;
  allowBeforeAfter?: boolean | null;
  meaning?: string | null;
  signerRole?: string | null;
  choices?: Choice[] | null;
  onFail: string;
  notifyRoleIds?: string[] | null;
  notifyUserIds?: string[] | null;
  offerOutOfService?: boolean | null;
}

export interface SafetyItemDef {
  id?: string | null;
  kind: string;
  text: string;
  ppeValueId?: string | null;
  permitTemplateId?: string | null;
  documentRevisionId?: string | null;
  required: boolean;
}

export interface AttachmentRule { id?: string | null; targetKind: string; targetId: string; autoAttach: boolean; targetLabel?: string | null; targetName?: string | null }

export interface VersionSummary { id: string; versionNo: number; state: string; publishedAt?: string | null; changeNote?: string | null; publishedByName?: string | null }

export interface TemplateView {
  id: string;
  name: string;
  kind: string;
  description?: string | null;
  producesInspectionRecord?: boolean | null;
  status: string;
  currentVersionId?: string | null;
  rowVersion: number;
  attachments?: AttachmentRule[] | null;
  versions: VersionSummary[];
}

export interface VersionView {
  id: string;
  versionNo: number;
  state: string;
  rowVersion: number;
  changeNote?: string | null;
  steps: StepDef[];
  safetyItems: SafetyItemDef[];
  /** The publish problems of a draft as the server sees them (TV3). */
  problems?: { sequence?: number | null; stepLabel?: string | null; message: string }[] | null;
}

export interface TemplateListItem {
  id: string;
  name: string;
  kind: string;
  status: string;
  currentVersionId?: string | null;
  currentVersionNo?: number | null;
  lastPublishedAt?: string | null;
  hasDraft?: boolean | null;
  attachments?: AttachmentRule[] | null;
  rowVersion?: number | null;
}

export interface WorkOrderTemplateView {
  id: string;
  name: string;
  title: string;
  description?: string | null;
  typeId: string | null;
  typeLabel?: string | null;
  priorityId: string | null;
  priorityLabel?: string | null;
  assetClassId?: string | null;
  estimatedHours?: number | null;
  checklistTemplateId?: string | null;
  checklistTemplateName?: string | null;
  requiredQualificationTypeIds?: string[] | null;
  plannedWork?: boolean | null;
  status?: string | null;
  rowVersion?: number | null;
}

export interface PermitTemplateView {
  id: string;
  name: string;
  legallyRequired: boolean;
  validityHours?: number | null;
  requiresNumber: boolean;
  active: boolean;
  rowVersion?: number | null;
}

export interface Reading {
  label: string;
  valueText?: string | null;
  valueNumber?: number | null;
  unit?: string | null;
  toleranceMin?: number | null;
  toleranceMax?: number | null;
  inTolerance?: boolean | null;
}

export interface InspectionRecordView {
  id: string;
  workOrderId?: string | null;
  workOrderNumber?: string | null;
  occurredAt: string;
  recordedAt?: string | null;
  inspectorName: string;
  equipmentIdentifier: string;
  assetName?: string | null;
  description?: string | null;
  result: string;
  state?: string | null;
  supersededBy?: string | null;
  readings?: Reading[] | null;
  siteTimeZone?: string | null;
}

/** A step on an order (C5). */
export interface OrderStep {
  id: string;
  sequence: number;
  stepType: string;
  label: string;
  helpText?: string | null;
  required: boolean;
  result: string;
  valueText?: string | null;
  valueNumber?: number | null;
  unit?: string | null;
  outOfTolerance?: boolean | null;
  choiceValue?: string | null;
  skipReason?: string | null;
  followUpWorkOrderId?: string | null;
  rowVersion: number;
}

export interface StepGroup { workOrderAssetId?: string | null; assetId?: string | null; assetName?: string | null; equipmentIdentifier?: string | null; steps: OrderStep[] }
export interface OrderSteps { progress: { done: number; total: number }; groups: StepGroup[] }

/** A list answer that is a bare array or {items} (C1, C11). */
export function itemsOf<T>(body: unknown): T[] {
  if (Array.isArray(body)) return body as T[];
  const items = (body as { items?: unknown } | null)?.items;
  return Array.isArray(items) ? (items as T[]) : [];
}

// ---------- words ----------

/** The step panel's progress, "7 of 12 done" (spec 5.2). */
export function progressText(done: number, total: number): string {
  return fmt(chk.progress, { done, total });
}

/**
 * The "Outside range" hint of a number step (spec 5.2, 7.2): inclusive bounds; an open bound never flags; a value that is
 * not a number is not "outside" (the field's own check reports it).
 */
export function outsideRange(typed: string, min: number | null, max: number | null): boolean {
  const t = (typed ?? '').trim();
  if (!t) return false;
  const n = Number(t);
  if (!Number.isFinite(n)) return false;
  if (min !== null && min !== undefined && n < min) return true;
  if (max !== null && max !== undefined && n > max) return true;
  return false;
}

export function stepTypeLabel(type: string): string {
  return chk.stepType[type] ?? type;
}

/** Pass / Fail / Flagged (spec 9); never a compliance statement. */
export function inspectionResultLabel(result: string): string {
  return chk.inspectionResult[result] ?? result;
}

export function versionStateLabel(state: string): string {
  return chk.versionState[state] ?? state;
}

/** The editor grid's Type cell: the type word with its unit, choices or meaning. */
export function stepTypeCell(s: StepDef, unitName: (id: string | null | undefined) => string): string {
  const e = chk.editor;
  if (s.stepType === 'number' && s.unitValueId) return fmt(e.typeNumberUnit, { unit: unitName(s.unitValueId) || s.unitLabel || s.unitCode || '' });
  if (s.stepType === 'pick_list') {
    const choices = (s.choices ?? []).map((c) => c.label || c.value).filter((x) => !!x);
    return choices.length ? fmt(e.typePick, { choices: choices.join(', ') }) : e.typePickEmpty;
  }
  if (s.stepType === 'signature' && s.meaning) return fmt(e.typeSignature, { meaning: chk.step.meanings[s.meaning] ?? s.meaning });
  return stepTypeLabel(s.stepType);
}

/** Blank definition of a new step (required, no fail behaviour). */
export function blankStep(): StepDef {
  return {
    id: null, sequence: null, stepType: 'check', label: '', helpText: null, required: true, beforeStart: false, blockMode: null, repeatPerAsset: false,
    unitValueId: null, minValue: null, maxValue: null, meterId: null, maxLength: null, minCount: null, allowBeforeAfter: false, meaning: null,
    signerRole: null, choices: null, onFail: 'none', notifyRoleIds: [], notifyUserIds: [], offerOutOfService: false,
  };
}

/**
 * The publish checks of TV3 the screen can make before calling (the server repeats them and adds its own): at least one
 * step; every step has text; number steps have a unit; pick lists two or more choices; signature steps a meaning; steps
 * done before start a block mode; safety items have text and a lockout/tagout item a pinned revision.
 */
export function publishProblems(steps: readonly StepDef[], safety: readonly SafetyItemDef[]): string[] {
  const e = chk.editor;
  const out: string[] = [];
  if (!steps.length) out.push(e.vNoSteps);
  steps.forEach((s, i) => {
    const n = i + 1;
    const label = s.label.trim();
    if (!label) out.push(fmt(e.vText, { n }));
    if (s.stepType === 'number' && !s.unitValueId) out.push(fmt(e.vUnit, { n, label }));
    if (s.stepType === 'pick_list' && (s.choices ?? []).length < 2) out.push(fmt(e.vChoices, { n, label }));
    if (s.stepType === 'signature' && !s.meaning) out.push(fmt(e.vMeaning, { n, label }));
    if (s.beforeStart && !s.blockMode) out.push(fmt(e.vBlock, { n, label }));
  });
  safety.forEach((x, i) => {
    if (!x.text.trim()) out.push(fmt(e.vSafetyText, { n: i + 1 }));
    if (x.kind === 'loto' && !x.documentRevisionId) out.push(fmt(e.vLoto, { n: i + 1 }));
  });
  return out;
}

/** The messages of a refused publish (422): the detail, the field errors and any list the body carries. */
export function refusalMessages(x: unknown): string[] {
  if (!(x instanceof ApiError)) return [];
  const out: string[] = [];
  const add = (m: unknown) => {
    const o = m && typeof m === 'object' ? (m as { message?: unknown; detail?: unknown; sequence?: unknown; stepLabel?: unknown }) : null;
    const raw = typeof m === 'string' ? m : o ? (o.message ?? o.detail) : null;
    if (typeof raw !== 'string' || !raw.trim()) return;
    let text = raw.trim();
    // a problem of one step is named by its number and text (TV3: "Publish is refused with the step named")
    if (o && typeof o.stepLabel === 'string' && o.stepLabel && !text.includes(o.stepLabel)) {
      text = fmt(chk.editor.problemAt, { n: typeof o.sequence === 'number' ? o.sequence : '', label: o.stepLabel, message: text });
    }
    if (!out.includes(text)) out.push(text);
  };
  // a list in the body (publish: problems [{sequence, stepLabel, message}]) names each thing; the detail repeats them
  const body = x.body as Record<string, unknown> | null;
  if (body && typeof body === 'object') {
    for (const key of ['problems', 'issues', 'missing', 'messages']) {
      const list = body[key];
      if (Array.isArray(list)) for (const m of list) add(m);
    }
  }
  if (out.length) return out;
  add(x.problem?.detail);
  for (const v of Object.values(x.problem?.errors ?? {})) for (const m of v) add(m);
  return out;
}

/** Text of a decimal entered in a form field; null when empty, NaN when unreadable. */
export function numberOrNull(v: string): number | null {
  const t = v.trim();
  if (!t) return null;
  const n = Number(t);
  return Number.isFinite(n) ? n : NaN;
}

export function lines(v: string): string[] {
  return v.split(/\r?\n/).map((x) => x.trim()).filter((x) => !!x);
}

/** "2026-11-02 09:05" in a zone (the inspection record and version history). */
export function zonedTime(iso: string | null | undefined, zone: string | null | undefined): string {
  if (!iso) return chk.common.dash;
  const ms = Date.parse(iso);
  if (Number.isNaN(ms)) return chk.common.dash;
  const parts = new Intl.DateTimeFormat('en-CA', {
    timeZone: zone || 'UTC', year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23',
  }).formatToParts(new Date(ms));
  const p = (t: string) => parts.find((x) => x.type === t)?.value ?? '';
  return `${p('year')}-${p('month')}-${p('day')} ${p('hour')}:${p('minute')}`;
}

export function browserZone(): string {
  try {
    return Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC';
  } catch {
    return 'UTC';
  }
}
