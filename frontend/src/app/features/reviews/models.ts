import { ApiError } from '../../core/api';
import { SiteSummary } from '../../core/session';
import { rvw } from '../../core/strings/reviews';

/**
 * Run 9 R1 review task shapes (backend ReviewContracts.cs, JSON camelCase; PEN-10). The screens read the server's state, due date and
 * late flag; the browser counts nothing. Names an older brief used (recordLabel, roleName, siteTzId, clock) are read when present.
 */
export interface ReviewExtension {
  id: string;
  status: string;
  newDueLocalDate: string;
  reason: string;
}

export interface ReviewTask {
  id: string;
  templateId?: string;
  templateCode?: string;
  templateName?: string;
  siteId?: string;
  subjectKind: string;
  subjectId?: string | null;
  batchRef?: string | null;
  batchItems?: string[] | null;
  recordLabel?: string | null;
  assigneeRoleName?: string | null;
  roleName?: string | null;
  state: string;
  late: boolean;
  clockId?: string | null;
  dueLocalDate?: string | null;
  dueAt?: string | null;
  clockStatus?: string | null;
  siteTzId?: string | null;
  claimedBy?: string | null;
  claimedByName?: string | null;
  outcome?: string | null;
  cancelReason?: string | null;
  createdAt?: string;
  clock?: { id?: string; dueLocalDate?: string; status?: string; explanation?: string[] } | null;
  extensions?: ReviewExtension[];
}

export interface ReviewTemplate {
  id: string;
  code: string;
  name: string;
  roleName?: string | null;
  assigneeRoleName?: string | null;
  clockTemplateCode: string;
  subjectKinds?: string[];
  batchAllowed?: boolean;
  signatureRequired?: boolean;
  status: string;
}

export function itemsOf<T>(b: T[] | { items?: T[] } | null | undefined): T[] {
  return Array.isArray(b) ? b : (b?.items ?? []);
}

export const subjectWord = (k: string) => rvw.subjects[k] ?? k.replace(/_/g, ' ');

/** The record a task reviews: its label, the batch reference, else the kind and the start of its id. */
export function recordText(t: ReviewTask): string {
  if (t.recordLabel) return t.recordLabel;
  if (t.batchRef) return t.batchRef;
  return t.subjectId ? `${subjectWord(t.subjectKind)} ${t.subjectId.slice(0, 8)}` : subjectWord(t.subjectKind);
}

export const roleOf = (x: { roleName?: string | null; assigneeRoleName?: string | null }) => x.roleName ?? x.assigneeRoleName ?? rvw.common.dash;

/** The site zone of a task: the task's own, else its site's (the session's sites), else the organization's. */
export function zoneOf(t: ReviewTask, sites: SiteSummary[], fallback: string): string {
  return t.siteTzId ?? sites.find((s) => s.id === t.siteId)?.timeZone ?? fallback;
}

/** The state word of a task: Late for an open task past its due date. */
export function stateWord(t: ReviewTask): string {
  return t.state === 'open' && t.late ? rvw.states['late'] : (rvw.states[t.state] ?? t.state);
}

export function stateTone(t: ReviewTask): 'success' | 'warning' | 'danger' | 'info' | 'neutral' {
  if (t.state === 'open') return t.late ? 'danger' : 'info';
  return t.state === 'done' ? 'success' : 'neutral';
}

export function problemText(x: ApiError): string {
  return x.problem?.detail ?? Object.values(x.fieldErrors())[0] ?? '';
}
