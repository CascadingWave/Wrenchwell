import { ApiError } from '../../core/api';
import { rq2 } from '../../core/strings/requests-r2b';

/**
 * Run 3 R2b request models: categories and their versioned questions (F33), routing rules and site queues (F34), the
 * queue (F35) and the detail read view (F36). JSON camelCase as in the R2b contract; optional members are read
 * defensively where the contract leaves a name open (version or formVersion; history or versions).
 */

export const FIELD_TYPES = ['text', 'number', 'date', 'pick', 'checkbox', 'yesno'] as const;
export type FieldType = (typeof FIELD_TYPES)[number];

/** One question of a category form version. */
export interface CategoryField {
  key: string;
  label: string;
  type: FieldType | string;
  required: boolean;
  options: string[];
  visibleToAnonymous: boolean;
}

/** A category as the request forms offer it (GET /requests/lookups, GET /public/intake/{token}/form). */
export interface CategoryOption {
  id: string;
  name: string;
  version?: number;
  formVersion?: number;
  fields: CategoryField[];
}

export interface CategoryVersionView {
  version: number;
  createdAt?: string | null;
  createdByName?: string | null;
  note?: string | null;
  fields?: CategoryField[];
}

/** GET /admin/requests/categories[/{id}]. */
export interface CategoryView {
  id: string;
  name: string;
  active: boolean;
  systemCode: string | null;
  defaultTeamId: string | null;
  defaultTeamName?: string | null;
  sortOrder: number | null;
  version?: number;
  formVersion?: number;
  fields: CategoryField[];
  rowVersion: number;
  versions?: CategoryVersionView[];
  history?: CategoryVersionView[];
}

export interface RoutingRuleView {
  id: string;
  siteId: string;
  siteName?: string | null;
  categoryId: string | null;
  categoryName?: string | null;
  locationId: string | null;
  locationLabel?: string | null;
  teamId: string;
  teamName?: string | null;
  teamActive?: boolean;
  active: boolean;
  rowVersion: number;
}

export interface SiteQueueView {
  siteId?: string;
  teamId: string | null;
  teamName?: string | null;
}

export interface TeamOption {
  id: string;
  name: string;
  siteId: string | null;
  status?: string;
}

// ---------- queue (F35) ----------

export const QUEUE_TABS = ['needs_triage', 'held', 'needs_information', 'closed', 'spam'] as const;
export type QueueTab = (typeof QUEUE_TABS)[number];

export interface QueueItem {
  id: string;
  referenceCode: string;
  status: string;
  statusLabel: string;
  safetyFlag: boolean;
  siteName?: string | null;
  locationLabel: string;
  assetName?: string | null;
  categoryName?: string | null;
  suggestedUrgency?: string | null;
  requesterName?: string | null;
  ageDays?: number | null;
  submittedAt?: string | null;
  source: string;
  routedTeamName?: string | null;
  description?: string | null;
}

export interface QueueCounts {
  needsTriage?: number;
  held?: number;
  needsInformation?: number;
  closed?: number;
  spam?: number;
}

export interface QueuePage {
  items: QueueItem[];
  total: number;
  counts?: QueueCounts | null;
}

// ---------- detail (F36) ----------

export interface HistoryEntry {
  from: string | null;
  to: string;
  actorName?: string | null;
  at: string;
  reason?: string | null;
}

export interface DetailAttachment {
  id: string;
  held: boolean;
  name?: string | null;
  sniffedType?: string | null;
  ordinal?: number;
}

export interface RequestDetail {
  id: string;
  referenceCode: string;
  status: string;
  statusLabel: string;
  source: string;
  siteName: string;
  locationLabel: string;
  assetName: string | null;
  description: string;
  suggestedUrgency: string;
  safetyFlag: boolean;
  requesterName?: string | null;
  contactName?: string | null;
  contactEmail?: string | null;
  contactVerified?: boolean | null;
  submittedAt: string;
  category?: { id: string; name: string; version: number; fields: CategoryField[]; values: Record<string, unknown> | null } | null;
  routedTeam?: { id?: string; name: string } | string | null;
  routedTeamName?: string | null;
  history?: HistoryEntry[];
  attachments?: DetailAttachment[];
  rowVersion: number;
}

// ---------- helpers ----------

export function versionOf(c: { version?: number; formVersion?: number } | null | undefined): number {
  return c?.version ?? c?.formVersion ?? 1;
}

/** The entered answers keyed by question key: text, number and date as typed; pick as the option; checkbox 'true'/''; yes/no 'yes'/'no'/''. */
export type AnswerDraft = Record<string, string>;

/** Client checks of the answers against the chosen version's questions (the server repeats them). Keys are the question keys. */
export function validateAnswers(fields: readonly CategoryField[], answers: AnswerDraft): Record<string, string> {
  const e: Record<string, string> = {};
  for (const f of fields) {
    const v = (answers[f.key] ?? '').trim();
    if (f.type === 'checkbox') continue; // an unticked box is the answer false (the server's rule)
    if (!v) {
      if (f.required) e[f.key] = rq2.fields.answerRequired;
      continue;
    }
    if (f.type === 'number' && !Number.isFinite(Number(v))) e[f.key] = rq2.fields.numberInvalid;
    else if (f.type === 'date' && !/^\d{4}-\d{2}-\d{2}$/.test(v)) e[f.key] = rq2.fields.dateInvalid;
    else if (f.type === 'pick' && !f.options.includes(v)) e[f.key] = rq2.fields.answerRequired;
  }
  return e;
}

/** The customValues JSON of a submit: number as a JSON number, date "yyyy-MM-dd", checkbox and yes/no as true/false; unanswered left out. */
export function customValuesOf(fields: readonly CategoryField[], answers: AnswerDraft): Record<string, unknown> {
  const out: Record<string, unknown> = {};
  for (const f of fields) {
    const v = (answers[f.key] ?? '').trim();
    if (f.type === 'checkbox') out[f.key] = v === 'true';
    else if (!v) continue;
    else if (f.type === 'number') out[f.key] = Number(v);
    else if (f.type === 'yesno') out[f.key] = v === 'yes';
    else out[f.key] = v;
  }
  return out;
}

/** A stored answer as words (detail view). */
export function answerText(f: CategoryField, v: unknown): string {
  if (v === null || v === undefined || v === '') return rq2.detail.noAnswer;
  if (typeof v === 'boolean') return v ? rq2.common.yes : rq2.common.no;
  if (f.type === 'yesno' || f.type === 'checkbox') return v === true || v === 'true' || v === 'yes' ? rq2.common.yes : rq2.common.no;
  return String(v);
}

/**
 * Server field errors of a submit mapped to question keys: customValues.<key>, customValues[<key>] or the bare key; and the
 * "missing" / "fields" list of a 422 category_field_required.
 */
export function answerErrorsOf(x: unknown, fields: readonly CategoryField[]): Record<string, string> {
  const e: Record<string, string> = {};
  if (!(x instanceof ApiError)) return e;
  const keys = new Set(fields.map((f) => f.key));
  for (const [k, msg] of Object.entries(x.fieldErrors())) {
    const m = /^customValues(?:\.|\[)?["']?([^"'\]]+)/i.exec(k);
    const key = m ? m[1] : k;
    if (keys.has(key)) e[key] = msg;
  }
  const body = (x.body ?? {}) as { missing?: unknown; fields?: unknown; key?: unknown };
  const problem = (x.problem ?? {}) as unknown as { missing?: unknown; fields?: unknown; key?: unknown };
  for (const list of [problem.missing, body.missing, problem.fields, body.fields]) {
    if (Array.isArray(list)) for (const k of list) if (typeof k === 'string' && keys.has(k) && !e[k]) e[k] = rq2.fields.answerRequired;
  }
  for (const k of [problem.key, body.key]) if (typeof k === 'string' && keys.has(k) && !e[k]) e[k] = rq2.fields.answerRequired;
  return e;
}

/** A stable question key from its text (lower case letters, digits and underscores), unique among the taken keys. */
export function keyFor(label: string, taken: ReadonlySet<string>): string {
  const base = (label.toLowerCase().normalize('NFKD').replace(/[^a-z0-9]+/g, '_').replace(/^_+|_+$/g, '').slice(0, 40)) || 'question';
  let key = /^[a-z]/.test(base) ? base : `q_${base}`.slice(0, 40);
  let n = 2;
  while (taken.has(key)) key = `${base.slice(0, 36)}_${n++}`;
  return key;
}

/** The age of a queue row as words. */
export function ageText(days: number | null | undefined, submittedAt?: string | null): string {
  let d = days;
  if ((d === null || d === undefined) && submittedAt) {
    const t = new Date(submittedAt).getTime();
    if (!Number.isNaN(t)) d = Math.max(0, Math.floor((Date.now() - t) / 86_400_000));
  }
  if (d === null || d === undefined) return rq2.common.dash;
  if (d < 1) return rq2.queue.ageToday;
  if (d === 1) return rq2.queue.ageOne;
  return rq2.queue.ageDays.replace('{days}', String(d));
}

/** Every page of a paged list (teams), up to a ceiling, as one array. */
export async function allPages<T>(get: (page: number) => Promise<{ items: T[]; total: number } | T[]>, max = 20): Promise<T[]> {
  const out: T[] = [];
  for (let page = 1; page <= max; page++) {
    const res = await get(page);
    if (Array.isArray(res)) return res;
    out.push(...res.items);
    if (!res.items.length || out.length >= res.total) break;
  }
  return out;
}

/** A list answer that may be a bare array or {items}. */
export function listOf<T>(body: T[] | { items?: T[] } | null | undefined): T[] {
  return Array.isArray(body) ? body : (body?.items ?? []);
}
