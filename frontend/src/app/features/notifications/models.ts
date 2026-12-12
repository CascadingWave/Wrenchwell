// API shapes of round R3 (camelCase JSON of the backend records in Wrenchwell.Modules.Notifications/Operations.Contracts).

export interface InboxItem {
  id: string;
  typeCode: string;
  typeName: string;
  subject: string;
  body: string;
  subjectRecordType: string | null;
  subjectRecordId: string | null;
  createdAt: string;
  readAt: string | null;
  acknowledgedAt: string | null;
  acknowledgedByName: string | null;
  emergency: boolean;
  requiresAcknowledgement: boolean;
}

export interface InboxPage {
  items: InboxItem[];
  total: number;
  pageNumber: number;
  pageSize: number;
  unread: number;
}

export interface NotificationTypeOption {
  code: string;
  name: string;
  emergency: boolean;
  defaultChannels: string[];
}

export interface PreferenceRow {
  typeCode: string;
  typeName: string;
  emergency: boolean;
  inApp: boolean;
  email: boolean;
  /** Run 8 WOM-33-R8: true only for the five work order types push is offered for, when the person has it on. */
  push?: boolean;
  defaultChannels: string[];
}

export interface PreferencesView {
  types: PreferenceRow[];
  quietHours: { start: string | null; end: string | null; days: number[] };
  digest: string;
  timeZone: string;
  version: number;
  locked: boolean;
  pushNote: string;
  /** Run 8 K8-62(7), additive: the organization has push enabled. The push column follows THIS, never the pushNote sentence. */
  pushEnabled?: boolean;
}

export interface DeliveryRow {
  id: string;
  attemptedAt: string;
  channel: string;
  recipientAddress: string;
  typeCode: string | null;
  typeName: string | null;
  outcome: string;
  failureReason: string | null;
  attempts: number;
  outboxMessageId: string | null;
  messageStatus: string | null;
  isTestSend: boolean;
  canRetry: boolean;
}

export interface DeliveryPage {
  items: DeliveryRow[];
  total: number;
  pageNumber: number;
  pageSize: number;
  mailConfigured: boolean;
}

export interface DeliveryDetail {
  entry: DeliveryRow;
  nextAttemptAt: string | null;
  lastError: string | null;
  attempts: DeliveryRow[];
}

export interface JobRow {
  id: string;
  kind: string;
  kindName: string;
  status: string;
  queuedAt: string;
  startedAt: string | null;
  finishedAt: string | null;
  attempts: number;
  failureDetail: string | null;
  relatedType: string | null;
  relatedId: string | null;
  canRetry: boolean;
  canCancel: boolean;
  alertRaised: boolean;
}

export interface JobPage {
  items: JobRow[];
  total: number;
  pageNumber: number;
  pageSize: number;
  /** Run 7 fix round 3 FR-R7-5: the running .NET runtime against the minimum (the API answer; absent in older answers). */
  runtime?: JobsRuntime;
}

/** Run 7 fix round 3 FR-R7-5: version and minimum as text, status ok or warn. */
export interface JobsRuntime { version: string; minimum: string; status: 'ok' | 'warn' | string }

export interface AboutView {
  productVersion: string;
  build: string;
  licenseeName: string;
  deploymentMode: string;
  installedAt: string | null;
  profileSource: string;
  /** C-15: the Data Protection key ring is encrypted at rest with the licensee certificate. */
  secretsProtectedAtRest?: boolean;
  /** Run 18 R2 (E1b C6): the active file and backup storage provider (Local, AzureBlob or S3); never an account or endpoint. */
  storageProvider?: string | null;
}

export interface DiagnosticBundle {
  id: string;
  reference: string;
  requestedAt: string;
  requestedByName: string;
  completedAt: string | null;
  fileCount: number | null;
  outputFileId: string | null;
}

/** Status chip tone for a delivery outcome (icon plus label plus colour, never colour alone). */
export function outcomeTone(outcome: string): string {
  return ({ sent: 'success', deferred: 'warning', failed: 'danger', bounced: 'danger', dead: 'danger' } as Record<string, string>)[outcome] ?? 'neutral';
}

export function jobTone(status: string): string {
  return ({ failed: 'danger', running: 'info', queued: 'warning', succeeded: 'success', cancelled: 'neutral' } as Record<string, string>)[status] ?? 'neutral';
}

/** HH:mm validation of the quiet-hours pair (mirrors the server rule; the server stays the authority). */
export function validateQuiet(start: string, end: string): Record<string, string> {
  const e: Record<string, string> = {};
  const hasStart = !!start.trim();
  const hasEnd = !!end.trim();
  if (hasStart !== hasEnd) e['quietHours'] = 'both';
  else if (hasStart && start.trim() === end.trim()) e['quietEnd'] = 'same';
  return e;
}
