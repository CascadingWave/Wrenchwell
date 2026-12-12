import { fmt } from '../../core/i18n';
import { rpt4 } from './reports-strings-r4';

/**
 * Run 6 R4b models (camelCase JSON of backend Modules.Reporting.Contracts/ReportingR4DeliveryContracts.cs and ReportingWebhookContracts.cs,
 * Imports.Contracts/OnboardingContracts.cs) and the small pure helpers of the R4 screens. The server owns every decision: next run times, the
 * skipped text, delivery links, tile values and notices, packet states, the secret (shown once), onboarding step states.
 */

export interface ScheduleRecipient { userId: string; name: string; live: boolean; removedReason: string | null; removedAt: string | null }
export interface ReportSchedule {
  id: string; name: string; kind: string; savedReportId: string | null; dashboardId: string | null; frequency: string; dayOfWeek: number | null; dayOfMonth: number | null;
  lastDay: boolean; timeOfDay: string; format: string; state: string; pausedReason: string | null; ownerUserId: string; ownerName: string; nextRunLocal: string | null;
  lastRunAt: string | null; recipients: ScheduleRecipient[]; skippedLastRun: number; skippedText: string | null; retiredAt: string | null; retiredReason: string | null;
  rowVersion: number;
}
export interface ReportDelivery {
  id: string; scheduleId: string | null; scheduleName: string | null; runId: string | null; recipientUserId: string; recipientName: string; periodKey: string | null;
  method: string | null; status: string; reasonCode: string | null; rowCount: number | null; costIncluded: boolean; deliveredAt: string; link: string | null;
}
export interface ExecTile {
  code: string; name: string; unit: string; siteId: string | null; siteName: string | null; value: number | null; definitionVersion: number | null; asOf: string | null;
  reason: string | null; notice: string | null; restricted: boolean; snapshotId: string | null; link: string | null;
}
export interface ExecSummary {
  month: string; title: string; siteId: string | null; scopeLabel: string; asOf: string | null; asOfText: string; tiles: ExecTile[]; printLink: string; note: string;
  canSend?: boolean;
}
export interface ExecSendRecipient { userId: string; status: string; reasonCode: string | null; methods: string[]; deliveryId: string | null }
export interface ExecSendResult { month: string; dashboardId: string; recipients: ExecSendRecipient[]; link: string }
export interface PacketView {
  id: string; kind: string; entityType: string; entityId: string; state: string; requestedAt: string; startedAt: string | null; finishedAt: string | null;
  bytes: number | null; fileCount: number | null; error: string | null; sha256: string | null;
}
export interface PacketListItem {
  id: string; recordType: string; recordId: string; recordNumber: string | null; status: string; requestedAt: string; expiresAt: string | null; downloadLink: string | null;
}
export interface WebhookEventType { code: string; label: string; sourcePermission: string }
export interface WebhookSubscription {
  id: string; name: string; serviceAccountId: string; serviceAccountName: string | null; eventTypes: string[]; siteIds: string[] | null; targetUrl: string | null;
  secretLast4: string; secretVersion: number; replayWindowSeconds: number; retryLimit: number; state: string; derivedState: string; pausedReason: string | null;
  revokedAt: string | null; revokeReason: string | null; lastPollAt: string | null; lastSeq: number; lastAckedSeq: number; openEvents: number; pushAvailable: boolean;
  createdAt: string; rowVersion: number;
}
export interface WebhookSecretShown { id: string; secret: string; secretVersion: number; subscription: WebhookSubscription }
export interface WebhookPull { id: string; outcome: string; eventSeq: number | null; fromSeq: number | null; toSeq: number | null; eventCount: number; at: string; reason: string | null }
export interface ServiceAccountItem { id: string; name: string; status: string }
export interface OnboardingStep {
  id: string; kind: string; position: number; state: string; batchId: string | null; rowsTotal: number | null; rowsOk: number | null; rowsError: number | null;
  skippedReason: string | null; needs: { permission: string } | null; blockedBy: string[]; link: string | null; rowVersion?: number;
}
export interface OnboardingView {
  sequence: { id: string; state: string; currentStep: number; startedAt: string; completedAt: string | null; rowVersion: number } | null;
  steps: OnboardingStep[]; rowVersion: number | null; asOf: string;
}
/** An import template as GET /imports/templates lists it (columns with a required flag; an older shape lists required and optional names). */
export interface ImportTemplateRow {
  kind: string; label?: string; importOrder?: number; order?: number; columns?: { name: string; required: boolean }[]; requiredColumns?: string[]; optionalColumns?: string[];
  canImport?: boolean;
}

/** A list answer as an array or a page envelope ({ items }). */
export function itemsOf<T>(body: unknown): T[] {
  if (Array.isArray(body)) return body as T[];
  const items = (body as { items?: unknown } | null)?.items;
  return Array.isArray(items) ? (items as T[]) : [];
}

/** "2026-11-16T07:00:00" (a local time of the organization zone, as the server sends it) as "2026-11-16 07:00". */
export function localWhen(v: string | null | undefined): string {
  if (!v) return '';
  const m = /^(\d{4}-\d{2}-\d{2})T(\d{2}:\d{2})/.exec(v);
  return m ? `${m[1]} ${m[2]}` : v;
}

export function frequencyText(s: Pick<ReportSchedule, 'frequency' | 'dayOfWeek' | 'dayOfMonth' | 'lastDay' | 'timeOfDay'>): string {
  const t = s.timeOfDay;
  if (s.frequency === 'weekly') return fmt(rpt4.schedules.weekly, { day: rpt4.days[(s.dayOfWeek ?? 1) - 1] ?? '', time: t });
  if (s.frequency === 'monthly') return s.lastDay ? fmt(rpt4.schedules.monthlyLast, { time: t }) : fmt(rpt4.schedules.monthly, { day: s.dayOfMonth ?? '', time: t });
  if (s.frequency === 'daily') return fmt(rpt4.schedules.daily, { time: t });
  return s.frequency;
}

export function stateText(s: Pick<ReportSchedule, 'state' | 'pausedReason'>): string {
  const w = rpt4.states[s.state] ?? s.state;
  return s.state === 'paused' && s.pausedReason ? `${w}: ${s.pausedReason}` : w;
}

export const recipientsText = (n: number) => (n === 1 ? rpt4.schedules.user : fmt(rpt4.schedules.users, { n }));

/** Bytes as "2.4 MB" (one decimal; at least 0.1). */
export function sizeText(bytes: number | null | undefined): string {
  if (typeof bytes !== 'number') return '';
  return fmt(rpt4.packets.mb, { n: Math.max(0.1, Math.round((bytes / 1048576) * 10) / 10).toFixed(1) });
}

/** "work_order:<id>" (the packet shortcut of the record screens) split, else null. */
export function recordRef(v: string | null | undefined): { type: string; id: string } | null {
  // Run 12 R6 (SAF-69, F531): the five record packet kinds of the pack records are handed over the same way
  const m = /^(work_order|asset|pm_schedule|procedure|pack_record|permit|certification|asset_safety):(.+)$/.exec(v ?? '');
  return m ? { type: m[1], id: m[2] } : null;
}

/** The template columns of an import template: required first (the built shape lists columns with a flag; an older one lists names). */
export function templateColumns(t: ImportTemplateRow): { required: string[]; optional: string[] } {
  if (Array.isArray(t.columns)) {
    return { required: t.columns.filter((c) => c.required).map((c) => c.name), optional: t.columns.filter((c) => !c.required).map((c) => c.name) };
  }
  return { required: [...(t.requiredColumns ?? [])], optional: [...(t.optionalColumns ?? [])] };
}
