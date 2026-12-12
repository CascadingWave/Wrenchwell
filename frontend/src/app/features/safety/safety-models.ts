import { Api, ApiError } from '../../core/api';
import { PackLayout, itemsOf } from '../pack-records/pack-models';

// Run 12 R1e (SAF-16, SAF-17, SAF-19 to SAF-24, SAF-34, SAF-35; R1 spec sections 5 and 6): the API shapes of the Safety screens (camelCase
// JSON of SafetyR1cEndpoints, SafetyR1dEndpoints and the document routes; docs/api/openapi.v1.json).

/** The shipped procedure kind (pack code named by the Addendum, like the server's ProcedureSafetyCodes; F631). */
export const PROCEDURE_KIND = 'energy_control_procedure';
/** The notice code of every procedure and lockout route (data.noticeCode). */
export const NOTICE_CODE = 'energy_control_applicability';

/** GET /procedures: one row. */
export interface ProcedureRow {
  id: string;
  identifier: string;
  title: string;
  kind: string;
  siteId: string | null;
  currentRevisionNo: number | null;
  effectiveDate: string | null;
  status: string;
}

export interface ProcedureRevision {
  id: string;
  revisionNo: number;
  state: string;
  headerRecordId: string | null;
  effectiveDate: string | null;
  approvedBy: string | null;
  approvedByName: string | null;
  createdBy: string;
  minorEdit: boolean;
  revisionNote: string | null;
}

export interface ProcedureEntry {
  id: string;
  entryKind: string;
  seq: number;
  fields: Record<string, string | null>;
  status: string;
}

/** A document link (asset) with the R1d link type and location. */
export interface ProcedureLink {
  id: string;
  documentId: string;
  targetKind: string;
  targetId: string;
  targetLabel: string | null;
  createdAt: string;
  createdByName: string | null;
  endedAt: string | null;
  endedByName: string | null;
  linkType: string | null;
  locationText: string | null;
}

/** GET /procedures/{id}: the procedure, its revisions, the header and entries of the newest revision and its links. */
export interface ProcedureView {
  id: string;
  identifier: string;
  title: string;
  kind: string;
  siteId: string | null;
  status: string;
  currentRevisionNo: number | null;
  revisions: ProcedureRevision[];
  header: Record<string, string | null>;
  entries: ProcedureEntry[];
  links: ProcedureLink[];
}

/** GET /documents/{id}/revisions/{n}/print. */
export interface ProcedurePrint {
  documentId: string;
  identifier: string;
  title: string;
  revisionNo: number;
  state: string;
  effectiveDate: string | null;
  energySources: Record<string, string | null>[];
  isolationPoints: Record<string, string | null>[];
  sections: Record<string, string | null>;
  header: Record<string, string | null>;
  banner: string | null;
  workOrderId: string | null;
  printedAt: string;
  /** Run 12 R1f (F629, F630): the header record's own layout (section order and labels, entry columns); null when it has none. */
  layout?: PackLayout | null;
}

/** GET /assets/no-procedure. */
export interface NoProcedureRow {
  assetId: string;
  name: string;
  tag: string;
  siteId: string;
  flaggedBy: string | null;
  flaggedAt: string;
}

/** GET /retraining-tasks. */
export interface RetrainingTask {
  id: string;
  userId: string;
  userName: string | null;
  documentId: string;
  revisionNo: number;
  headerRecordId: string;
  dueOn: string | null;
  state: string;
  triggerKind: string;
  reason: string | null;
  createdAt: string;
  completedAt: string | null;
  qualificationId: string | null;
}

/** GET /qualifications/warnings. */
export interface WarningRow {
  shownAt: string;
  userId: string;
  userName: string | null;
  workOrderId: string;
  documentId: string | null;
  codes: string[];
  checkAt: string;
  acknowledged: boolean;
  overrideReason: string | null;
}

/** GET /qualifications/{id}/certificate (the training record page; never a certification wording). */
export interface TrainingRecord {
  qualificationId: string;
  heading: string;
  employeeName: string;
  roleCode: string | null;
  typeName: string;
  documentId: string | null;
  procedureIdentifier: string | null;
  procedureTitle: string | null;
  revisionNo: number | null;
  issuedOn: string | null;
  endedOn: string | null;
  trainerName: string | null;
  evidenceName: string | null;
  printedAt: string;
}

/** GET /role-templates. */
export interface RoleTemplate {
  code: string;
  label: string;
  family: string | null;
  perSite: boolean;
  grants: { area: string; verb: string }[];
  instances: { roleId: string; userId: string; siteId: string | null; reason: string; createdAt: string }[];
}

export interface Person {
  id: string;
  name: string;
}

/** The active people of the organization for a choice (GET /users; an empty list when the person may not read them). */
export async function readPeople(api: Api): Promise<Person[]> {
  try {
    const b = await api.get<unknown>('/users', { pageSize: 200, status: 'active' });
    return itemsOf<{ id: string; fullName?: string; name?: string }>(b).map((u) => ({ id: u.id, name: u.fullName ?? u.name ?? u.id }));
  } catch {
    return [];
  }
}

/** The procedures (GET /procedures), for names beside ids; an empty list on failure. */
export async function readProcedures(api: Api): Promise<ProcedureRow[]> {
  try {
    return itemsOf<ProcedureRow>(await api.get<unknown>('/procedures'));
  } catch {
    return [];
  }
}

/** The server's per-field messages of a refused write, keyed as the screen keys them (a map of server name -> screen name). */
export function mapFieldErrors(e: unknown, names: Record<string, string>): Record<string, string> {
  if (!(e instanceof ApiError)) return {};
  const out: Record<string, string> = {};
  for (const [k, v] of Object.entries(e.fieldErrors())) {
    const key = names[k] ?? names[k.charAt(0).toLowerCase() + k.slice(1)];
    if (key && !out[key]) out[key] = v;
  }
  return out;
}

/** The field codes a 422 required_fields_missing names (body.fields), else none. */
export function missingFields(e: unknown): string[] {
  const body = (e as ApiError | null)?.body as { code?: unknown; fields?: unknown } | null;
  return body?.code === 'required_fields_missing' && Array.isArray(body.fields) ? (body.fields as unknown[]).filter((x): x is string => typeof x === 'string') : [];
}

/** The newest revision of a procedure (the header and entries of the view are that revision's). */
export function newestRevision(p: ProcedureView | null | undefined): ProcedureRevision | null {
  const list = p?.revisions ?? [];
  return list.length ? list.reduce((a, b) => (b.revisionNo > a.revisionNo ? b : a)) : null;
}
