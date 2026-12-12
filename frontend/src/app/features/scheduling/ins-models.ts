import { ins } from './ins-strings';

/**
 * Run 4 R5b inspection models (camelCase of backend/src/Wrenchwell.Modules.Scheduling.Contracts/InspectionContracts.cs; forks K79-K89).
 * Overdue, Expiring and Expired are derived flags, never states. Lazy: only the scheduling chunks import this file.
 */
export const INS_STATES = ['due', 'scheduled', 'performed', 'passed', 'failed', 'sealed'] as const;

/** K88: the codes of InspectionView.allowedActions (the fixtures of the QA specs also carry "result" and "add_addendum"). */
export const INS_ACTIONS = { recordResult: 'record_result', addendum: 'addendum', correction: 'correction', schedule: 'schedule', seal: 'seal' } as const;

export interface InspectionListItem {
  id: string;
  number: string;
  tier: string;
  state: string;
  pmScheduleId: string | null;
  pmNumber: string | null;
  requirementName: string | null;
  authority: string | null;
  assetId: string | null;
  assetLabel: string | null;
  locationId: string | null;
  locationName: string | null;
  siteId: string;
  siteTzId: string;
  dueLocalDate: string | null;
  hardMaxLocalDate: string | null;
  performedLocalDate: string | null;
  result: string | null;
  certificateExpiryLocalDate: string | null;
  validThroughLocalDate: string | null;
  overdue: boolean;
  expiring: boolean;
  expired: boolean;
  source: string;
}

export interface InspectionTiles {
  due30: number;
  due60: number;
  due90: number;
  expiring30: number;
  expiring60: number;
  expiring90: number;
  formulaText: string;
}

export interface InspectionList {
  items: InspectionListItem[];
  tiles: InspectionTiles | null;
}

export interface InspectionAddendumView {
  id: string;
  kind: string;
  effectiveLocalDate: string | null;
  reason: string | null;
  fileId: string | null;
  fileName: string | null;
  actorId: string;
  actorName: string | null;
  recordedAt: string;
  before: Record<string, unknown> | null;
  after: Record<string, unknown> | null;
}

export interface InspectionView {
  id: string;
  number: string;
  tier: string;
  state: string;
  source: string;
  pmScheduleId: string | null;
  pmNumber: string | null;
  requirementName: string | null;
  requirementVersion: number | null;
  authority: string | null;
  requirementText: string | null;
  citation: string | null;
  certificateRequired: boolean;
  assetId: string | null;
  assetLabel: string | null;
  locationId: string | null;
  locationName: string | null;
  siteId: string;
  siteTzId: string;
  pmCycleId: string | null;
  workOrderId: string | null;
  workOrderNumber: string | null;
  dueLocalDate: string | null;
  hardMaxLocalDate: string | null;
  scheduledStart: string | null;
  scheduledEnd: string | null;
  performedLocalDate: string | null;
  performedAt: string | null;
  performedByKind: string | null;
  inspectorUserId: string | null;
  inspectorName: string | null;
  inspectorCompany: string | null;
  inspectorQualificationRef: string | null;
  result: string | null;
  certificateNumber: string | null;
  certificateFileId: string | null;
  certificateFileName: string | null;
  certificateExpiryLocalDate: string | null;
  validThroughLocalDate: string | null;
  nextDueLocalDate: string | null;
  expiresBeforeNextDue: boolean;
  sealedAt: string | null;
  sealedBy: string | null;
  findingLevel: string | null;
  failFinding: string | null;
  followUpWorkOrderId: string | null;
  followUpWorkOrderNumber: string | null;
  retestInstanceId: string | null;
  outOfServiceRequested: boolean;
  overdue: boolean;
  expired: boolean;
  expiredAt: string | null;
  remindersSent: number;
  addenda: InspectionAddendumView[];
  allowedActions: string[];
  rowVersion: number;
  /** K88: the person who recorded the result (separation of duties for corrections). */
  recordedBy?: string | null;
  recordedByName?: string | null;
}

/** One row of the Pre-use checks tab. status: due | done | not_done | defect. */
export interface PreuseCheckDue {
  cycleId: string;
  pmScheduleId: string;
  pmNumber: string;
  pmName: string;
  assetId: string;
  assetLabel: string | null;
  siteId: string;
  siteTzId: string;
  dayLocalDate: string;
  status: string;
  submissionId: string | null;
  defectWorkOrderId: string | null;
  defectWorkOrderNumber: string | null;
}

export interface PreuseResultLine {
  stepId: string | null;
  label: string | null;
  result: string | null;
  note: string | null;
}

export interface PreuseCheckStep {
  stepId: string;
  sequence: number;
  label: string;
  safety: boolean;
}

export interface PreuseCheckView {
  cycleId: string;
  pmNumber: string;
  pmName: string;
  assetId: string;
  assetLabel: string | null;
  siteId: string;
  siteTzId: string;
  dayLocalDate: string;
  steps: PreuseCheckStep[];
  submissionId: string | null;
  submittedBy: string | null;
  submittedByName: string | null;
  submittedAt: string | null;
  allPass: boolean | null;
  results: PreuseResultLine[] | null;
  defectWorkOrderId: string | null;
  defectWorkOrderNumber: string | null;
  /** K98: the submission's inspection instance (tier preuse, source preuse_submission). */
  inspectionId?: string | null;
}

export interface PmRouteStopView {
  targetId: string;
  sequence: number;
  assetId: string | null;
  assetLabel: string | null;
  locationId: string | null;
  locationName: string | null;
  checklistTemplateId: string | null;
  checklistTemplateName: string | null;
  assetRetired: boolean;
}

export interface PmRouteStopInput {
  assetId: string | null;
  locationId: string | null;
  checklistTemplateId: string | null;
  sequence: number;
}

/** A list answer as { items } or a bare array. */
export function itemsOf<T>(body: unknown): T[] {
  if (Array.isArray(body)) return body as T[];
  const items = (body as { items?: unknown } | null)?.items;
  return Array.isArray(items) ? (items as T[]) : [];
}

export const insStateText = (s: string | null | undefined) => (s ? (ins.states[s] ?? s) : ins.common.dash);

export function insStateTone(s: string): 'success' | 'warning' | 'neutral' | 'info' | 'danger' {
  if (s === 'sealed' || s === 'passed') return 'success';
  if (s === 'failed') return 'danger';
  if (s === 'due') return 'warning';
  if (s === 'scheduled' || s === 'performed') return 'info';
  return 'neutral';
}

export const resultText = (r: string | null | undefined) => (r ? (ins.results[r] ?? r) : ins.common.dash);
export const addendumKindText = (k: string) => ins.addendumKinds[k] ?? k;
export const preuseStatusText = (s: string) => ins.preuseStatus[s] ?? s;

/** The item's label: the asset, else the location. */
export const subjectText = (x: { assetLabel: string | null; locationName: string | null }) => x.assetLabel ?? x.locationName ?? ins.common.dash;

