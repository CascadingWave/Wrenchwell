import { Api } from '../../core/api';
import { operationId } from '../pack-records/pack-models';
import { CLIENT_OPERATION_HEADER } from '../work-orders/client-id';

/**
 * Run 9 R4: one client operation id per form submit (X-Client-Operation-Id), kept until the write succeeds so a retry of the same
 * submit is replayed by the server instead of posting twice; a new id after a success.
 */
export class OperationIds {
  private readonly ids = new Map<string, string>();
  async run<T>(key: string, write: (headers: Record<string, string>) => Promise<T>): Promise<T> {
    let id = this.ids.get(key);
    if (!id) { id = operationId(); this.ids.set(key, id); }
    const result = await write({ [CLIENT_OPERATION_HEADER]: id });
    this.ids.delete(key);
    return result;
  }
}

/**
 * Run 9 R4 (PEN-29, PEN-30, PEN-32, PEN-33): the shapes of the people and access screens (IdentityR4Contracts.cs, VisibilityContracts.cs) and
 * the small helpers they share. Lazy only: imported by the R4 route files and the qualification section, never by the shell.
 */

export interface QualifiedPerson {
  qualificationId: string;
  userId: string;
  name: string;
  roleCode: string | null;
  status: string;
  expiresOn: string | null;
  scopeRevision: number | null;
  retrainingForRevision: number | null;
}

export interface Requirement {
  id: string;
  subjectKind: string;
  subjectId: string | null;
  subjectCode: string | null;
  /** Not in RequirementView yet (named from the lookups when absent). */
  subjectName?: string | null;
  qualificationTypeId: string;
  typeName: string;
  scopeKind: string | null;
  scopeRefId: string | null;
  scopeRevision: number | null;
  roleCode: string | null;
  slotCode: string | null;
  checkAt: string[];
  enforcement: string;
  enforcementReason?: string | null;
  retiredAt: string | null;
  retireReason?: string | null;
  rowVersion: number;
}

export interface VisibilityRule {
  id: string;
  subjectKind: string;
  subjectCode: string;
  fieldCode: string | null;
  roleId: string | null;
  roleName: string | null;
  effect: string;
  note?: string | null;
  source?: string | null;
  retiredAt: string | null;
  retireReason?: string | null;
  rowVersion: number;
}

export interface ExternalExtension {
  at: string;
  byName: string | null;
  oldExpiresOn: string | null;
  newExpiresOn: string | null;
  reason: string | null;
}

export interface ExternalAccount {
  id: string;
  userId: string;
  name: string;
  email: string;
  kind: string;
  status: string;
  roleId?: string | null;
  roleName?: string | null;
  siteIds: string[];
  /** Not in ExternalAccountView yet (named from the session's sites when absent). */
  siteNames?: string[];
  recordTypeCodes: string[];
  dateFrom: string | null;
  dateTo: string | null;
  expiresOn: string | null;
  extensionCount: number;
  lastExtensionReason?: string | null;
  deactivatedAt?: string | null;
  deactivatedReason?: string | null;
  rowVersion: number;
  /** Not in ExternalAccountView yet: the user's own row version (the deactivate route asks for it). */
  userRowVersion?: number | null;
  /** Not in ExternalAccountView yet: the extension history (shown when sent). */
  extensions?: ExternalExtension[];
  acceptPath?: string | null;
}

export interface Ref {
  id: string;
  name: string;
}

export interface TypeRef {
  code: string;
  name: string;
}

export function listOf<T>(b: unknown): T[] {
  if (Array.isArray(b)) return b as T[];
  const items = (b as { items?: unknown } | null)?.items;
  return Array.isArray(items) ? (items as T[]) : [];
}

/** The server's sentence of a failed call (the problem's detail), else the fallback. */
export function sentence(e: unknown, fallback: string): string {
  const x = e as { body?: { detail?: unknown } | null; problem?: { detail?: string | null } | null };
  const d = x?.body && typeof x.body.detail === 'string' ? x.body.detail : (x?.problem?.detail ?? null);
  return d || fallback;
}

/** id and name of a lookup row (name, title, fullName or code). */
export function refOf(r: Record<string, unknown>): Ref {
  const name = (r['name'] ?? r['title'] ?? r['fullName'] ?? r['code'] ?? r['id']) as string;
  return { id: String(r['id']), name: String(name) };
}

/** A lookup list as id and name (an empty list when the call fails). */
export async function refs(api: Api, path: string, query?: Record<string, string | number>): Promise<Ref[]> {
  try {
    return listOf<Record<string, unknown>>(await api.get<unknown>(path, query)).map(refOf);
  } catch {
    return [];
  }
}

/** The pack record types (code and name); empty when the call fails or the person cannot read them. */
export async function recordTypes(api: Api): Promise<TypeRef[]> {
  try {
    return listOf<TypeRef>(await api.get<unknown>('/pack-records/types')).map((t) => ({ code: t.code, name: t.name }));
  } catch {
    return [];
  }
}

/** The lookup of a qualification scope target (document, pack record procedure, asset class). */
export function scopeTargets(api: Api, kind: string): Promise<Ref[]> {
  if (kind === 'document') return refs(api, '/documents');
  if (kind === 'pack_record') return refs(api, '/pack-records');
  if (kind === 'asset_class') return refs(api, '/asset-classes/selectable');
  return Promise.resolve([]);
}

/** Today in yyyy-MM-dd (the browser's date; the server decides with the site zone). */
export const todayIso = (): string => new Date().toISOString().slice(0, 10);
