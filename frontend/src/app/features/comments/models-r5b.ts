import { fmt } from '../../core/i18n';
import { cm5 } from '../../core/strings/comments-r5b';
import { shortDateTime } from '../requests/models';

/**
 * Run 3 R5b models and pure helpers of the shared comment thread scr-cmt-thread (contract F76-F81, "Frontend"; Comments
 * spec 4-13). API shapes per backend Run3/R5bQa.cs H1-H8; members the contract leaves open are read defensively.
 * Lazily loaded with the thread (never in the initial bundle).
 */

export { CMT_THREAD_FORM } from './form-keys';

/** F80: the sealed-record line of the composer on a closed order (the addendum link arrives in R6). */
export const SEALED_NOTE = 'Comments do not change the record. To correct it, add an addendum.';

/** F77: the one generic refusal of a mention (shown as the server returns it; this is the fallback). */
export const MENTION_REFUSED = 'One or more people you mentioned cannot be notified about this record';

export type Visibility = 'internal' | 'requester';
export type SubjectType = 'request' | 'work_order';

export interface CommentAttachmentView {
  fileId?: string | null;
  id?: string | null;
  fileName?: string | null;
  label?: string | null;
  contentUrl?: string | null;
  url?: string | null;
  /** CSE-1 (F143): the server holds the bytes until the safety check clears them: no link. */
  held?: boolean | null;
  previewable?: boolean | null;
}

/** H1: one comment of a thread. */
export interface CommentView {
  id: string;
  body?: string | null;
  visibility: Visibility | string;
  kind?: string | null;
  authorKind?: 'user' | 'contact' | string | null;
  authorName?: string | null;
  author?: string | null;
  authorId?: string | null;
  authorUserId?: string | null;
  mine?: boolean | null;
  postedAt: string;
  status?: 'posted' | 'hidden' | string | null;
  editCount?: number | null;
  edited?: boolean | null;
  editedAt?: string | null;
  editableUntil?: string | null;
  afterSeal?: boolean | null;
  hiddenByName?: string | null;
  hiddenAt?: string | null;
  hideReason?: string | null;
  rowVersion?: number | null;
  attachments?: CommentAttachmentView[] | null;
  /** CSE-3 (F145): whether the server sent the text and the files of a hidden comment (comments.administer only). */
  textVisible?: boolean | null;
  filesVisible?: boolean | null;
  /** What the caller may do (backend CommentActions {edit, hide, unhide, makeVisible, revisions}) or a list of names. */
  actions?: CommentActionFlags | string[] | null;
  allowedActions?: string[] | null;
}

export interface CommentActionFlags {
  edit?: boolean;
  hide?: boolean;
  unhide?: boolean;
  makeVisible?: boolean;
  revisions?: boolean;
}

/** The thread's GET answer (backend CommentThreadView); every member but items is optional here. */
export interface ThreadInfo {
  items: CommentView[];
  editWindowMinutes: number | null;
  canPost: boolean | null;
  canAdminister: boolean | null;
  hasRequester: boolean | null;
  safetyFlagged: boolean | null;
  sealed: boolean | null;
}

/** H8: a mention candidate. */
export interface MentionCandidate {
  kind: 'user' | 'role' | string;
  id: string;
  name?: string | null;
  displayName?: string | null;
  label?: string | null;
  detail?: string | null;
  roleName?: string | null;
  siteName?: string | null;
  memberCount?: number | null;
}

/** H7: an earlier version of a comment. */
export interface CommentRevision {
  version: number;
  priorBody?: string | null;
  /** CSE-3 (F145): false when the comment is hidden and the caller is not a comment administrator (no text sent). */
  textVisible?: boolean | null;
  editedBy?: string | null;
  editedByName?: string | null;
  editedAt?: string | null;
}

export interface PickedMention {
  kind: 'user' | 'role';
  id: string;
  label: string;
}

/** The thread's GET answer: the thread view {items, editWindowMinutes, canPost, ...} or a bare array. */
export function threadOf(body: unknown): ThreadInfo {
  const none = { editWindowMinutes: null, canPost: null, canAdminister: null, hasRequester: null, safetyFlagged: null, sealed: null };
  if (Array.isArray(body)) return { items: body as CommentView[], ...none };
  const b = (body ?? {}) as Record<string, unknown>;
  const list = Array.isArray(b['items']) ? b['items'] : Array.isArray(b['comments']) ? b['comments'] : [];
  const num = (k: string) => (typeof b[k] === 'number' ? (b[k] as number) : null);
  const flag = (k: string) => (typeof b[k] === 'boolean' ? (b[k] as boolean) : null);
  return {
    items: list as CommentView[], editWindowMinutes: num('editWindowMinutes'), canPost: flag('canPost'), canAdminister: flag('canAdminister'),
    hasRequester: flag('hasRequester'), safetyFlagged: flag('safetyFlagged'), sealed: flag('sealed'),
  };
}

/** A list answer as {items} or a bare array. */
export function listOf<T>(body: unknown): T[] {
  if (Array.isArray(body)) return body as T[];
  const items = (body as { items?: unknown } | null)?.items;
  return Array.isArray(items) ? (items as T[]) : [];
}

/** The candidate's display name. */
export function candidateName(c: MentionCandidate): string {
  return (c.name || c.displayName || c.label || '').trim();
}

/** Words, never a colour alone. */
export function visibilityLabel(v: Visibility | string): string {
  return v === 'requester' ? 'Visible to requester' : 'Internal';
}

/**
 * The typeahead query: the text after the last '@' before the caret when it has at least 2 non-blank characters and no
 * line break; otherwise null (no request is sent).
 */
export function mentionQuery(text: string, caret: number): string | null {
  const before = (text ?? '').slice(0, Math.max(0, caret));
  const at = before.lastIndexOf('@');
  if (at < 0) return null;
  const q = before.slice(at + 1);
  if (/[\r\n]/.test(q)) return null;
  if (q.replace(/\s/g, '').length < 2) return null;
  return q;
}

/** Whole minutes left in the edit window, rounded up; 0 when closed. */
export function editMinutesLeft(postedAt: string, now: Date, windowMinutes: number): number {
  const posted = Date.parse(postedAt);
  if (Number.isNaN(posted)) return 0;
  const left = posted + windowMinutes * 60_000 - now.getTime();
  return left <= 0 ? 0 : Math.ceil(left / 60_000);
}

/** Edit is offered to the author only, inside the window, not hidden, not after close (C2). */
export function canEdit(c: { mine: boolean; status: 'posted' | 'hidden'; afterSeal: boolean; postedAt: string }, now: Date, windowMinutes: number): boolean {
  return c.mine && c.status === 'posted' && !c.afterSeal && editMinutesLeft(c.postedAt, now, windowMinutes) > 0;
}

/** Spec 4: "Comment hidden by <name>, <time>, <reason>" (never the text). */
export function hiddenLine(c: { hiddenByName?: string | null; hiddenAt?: string | null; hideReason?: string | null }): string {
  return fmt(cm5.hiddenBy, { name: c.hiddenByName || cm5.hiddenByUnknown, time: shortDateTime(c.hiddenAt), reason: c.hideReason || '' }).replace(/,\s*$/, '');
}

/** Confirms before posting: none for internal, one for visible, two for visible on a safety-flagged subject (WOM-60-AC2). */
export function confirmSteps(visibility: Visibility, safetyFlagged: boolean): 0 | 1 | 2 {
  if (visibility !== 'requester') return 0;
  return safetyFlagged ? 2 : 1;
}

/** H2: the POST body; mentions carry ids only, never the display label. */
export function commentBody(f: {
  id: string; text: string; visibility: Visibility; mentions: { kind: 'user' | 'role'; id: string; label: string }[]; attachmentIds: string[]; confirmedSafety: boolean;
}): { id: string; body: string; visibility: Visibility; mentions: { kind: 'user' | 'role'; id: string }[]; attachmentIds: string[]; confirmSafety: boolean } {
  return {
    id: f.id,
    body: f.text.trim(),
    visibility: f.visibility,
    mentions: f.mentions.map((m) => ({ kind: m.kind, id: m.id })),
    attachmentIds: [...f.attachmentIds],
    confirmSafety: f.visibility === 'requester' && f.confirmedSafety,
  };
}

/** WOM-57-AC2: a lost connection or a server failure keeps the text with Retry; 429 says when; other 4xx are refusals. */
export function failureKind(status: number | 'offline'): 'retry' | 'rate_limited' | 'refused' {
  if (status === 'offline' || status === 0 || status >= 500) return 'retry';
  if (status === 429) return 'rate_limited';
  return 'refused';
}

/** The comment is hidden. */
export function isHidden(c: CommentView): boolean {
  return c.status === 'hidden';
}

/** The comment was edited (any of the shapes H1 allows). */
export function isEdited(c: CommentView): boolean {
  return (c.editCount ?? 0) > 0 || c.edited === true || !!c.editedAt;
}

/** The server's per-comment actions, when it sends them (flags object or a list), as names edit, hide, unhide, make_visible, revisions. */
export function actionsOf(c: CommentView): Set<string> | null {
  const a = c.actions ?? c.allowedActions;
  if (Array.isArray(a)) return new Set(a.map((x) => x.replace(/-/g, '_')));
  if (!a || typeof a !== 'object') return null;
  const out = new Set<string>();
  if (a.edit) out.add('edit');
  if (a.hide) out.add('hide');
  if (a.unhide) out.add('unhide');
  if (a.makeVisible) out.add('make_visible');
  if (a.revisions) out.add('revisions');
  return out;
}

/** The mentions still present in the text (one removed from the text is not sent). */
export function mentionsInText(text: string, picked: PickedMention[]): PickedMention[] {
  const seen = new Set<string>();
  return picked.filter((m) => {
    const k = `${m.kind}:${m.id}`;
    if (seen.has(k) || !text.includes(`@${m.label}`)) return false;
    seen.add(k);
    return true;
  });
}
